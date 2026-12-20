package main

import (
	"context"
	"database/sql"
	"errors"
	"strings"

	"github.com/google/uuid"
	"gorm.io/driver/postgres"
	"gorm.io/gorm"
	"gorm.io/gorm/logger"
)

type recoveryReport struct {
	closures, profiles, decisions, disabled int64
}

// Keep staging databases off HTTP and gRPC even if pointed at by mistake.
func (s store) checkServingDatabase() error {
	var name string
	if err := s.db.Raw("SELECT current_database()").Scan(&name).Error; err != nil {
		return err
	}
	if strings.HasSuffix(name, "_restored") {
		return errors.New("recovery staging database")
	}
	return nil
}

// Offline only. Never auto-migrate a missing or incomplete backup into an empty database.
func reconcileRestore(ctx context.Context, target, key, source string) (recoveryReport, error) {
	var report recoveryReport
	if target == "" || source == "" || target == source {
		return report, errors.New("both databases are required")
	}
	box, err := profileCipher(key)
	if err != nil {
		return report, err
	}
	open := func(dsn string) (*gorm.DB, error) {
		return gorm.Open(postgres.Open(dsn), &gorm.Config{Logger: logger.Default.LogMode(logger.Silent)})
	}
	db, err := open(target)
	if err != nil {
		return report, err
	}
	pool, err := db.DB()
	if err != nil {
		return report, err
	}
	defer pool.Close()
	booking, err := open(source)
	if err != nil {
		return report, err
	}
	reader, err := booking.DB()
	if err != nil {
		return report, err
	}
	defer reader.Close()
	s := store{db, box}
	err = db.WithContext(ctx).Transaction(func(tx *gorm.DB) error {
		var name string
		if err := tx.Raw("SELECT current_database()").Scan(&name).Error; err != nil || !strings.HasSuffix(name, "_restored") {
			return errors.New("an isolated _restored database is required")
		}
		if err := tx.Exec("SET LOCAL search_path TO pg_catalog, pg_temp, public").Error; err != nil {
			return err
		}
		if err := tx.Exec("LOCK TABLE guest_storage, guests, room_order_decisions, closed_guests IN ACCESS EXCLUSIVE MODE NOWAIT").Error; err != nil {
			return err
		}
		if err := s.checkKey(tx); err != nil {
			return err
		}
		if err := importClosures(ctx, tx, reader); err != nil {
			return err
		}
		if err := tx.Table("closed_guests").Count(&report.closures).Error; err != nil {
			return err
		}
		for _, step := range []struct {
			query string
			count *int64
		}{
			{"DELETE FROM room_order_decisions USING closed_guests WHERE sha256(uuid_send(owner))=subject_hash", &report.decisions},
			{"DELETE FROM guests USING closed_guests WHERE sha256(uuid_send(id))=subject_hash", &report.profiles},
		} {
			result := tx.Exec(step.query)
			if result.Error != nil {
				return result.Error
			}
			*step.count = result.RowsAffected
		}
		// Only validate retained data. A closed subject must be removable even
		// if its old encrypted payload is unreadable.
		var profiles []storedGuest
		if err := tx.FindInBatches(&profiles, 100, func(_ *gorm.DB, _ int) error {
			for _, profile := range profiles {
				if _, err := s.decode(profile); err != nil {
					return err
				}
			}
			return nil
		}).Error; err != nil {
			return err
		}
		return s.resetRestoredGrants(tx, &report)
	})
	if err != nil {
		return recoveryReport{}, err
	}
	return report, nil
}

// Booking closes the subject before Auth requests erasure in the downstream services.
// Copy only the closure hashes. Require a consistent source containing every known closure.
func importClosures(ctx context.Context, tx *gorm.DB, reader *sql.DB) error {
	if err := tx.Exec("CREATE TEMP TABLE recovery_closures (subject_hash bytea PRIMARY KEY CHECK (octet_length(subject_hash)=32)) ON COMMIT DROP").Error; err != nil {
		return err
	}
	src, err := reader.BeginTx(ctx, &sql.TxOptions{ReadOnly: true, Isolation: sql.LevelRepeatableRead})
	if err != nil {
		return err
	}
	defer src.Rollback()
	if _, err := src.ExecContext(ctx, "SET LOCAL row_security = off"); err != nil {
		return err
	}
	var valid bool
	if err := src.QueryRowContext(ctx, "SELECT to_regclass('public.bookings') IS NOT NULL AND NOT pg_is_in_recovery()").Scan(&valid); err != nil || !valid {
		return errors.New("expected the Booking primary")
	}
	rows, err := src.QueryContext(ctx, "SELECT subject_hash FROM public.closed_guests")
	if err != nil {
		return err
	}
	defer rows.Close()
	type closure struct{ SubjectHash []byte }
	batch := make([]closure, 0, 500)
	flush := func() error {
		if len(batch) == 0 {
			return nil
		}
		err := tx.Table("recovery_closures").Create(&batch).Error
		batch = batch[:0]
		return err
	}
	for rows.Next() {
		var c closure
		if err := rows.Scan(&c.SubjectHash); err != nil {
			return err
		}
		batch = append(batch, c)
		if len(batch) == cap(batch) {
			if err := flush(); err != nil {
				return err
			}
		}
	}
	if err := rows.Err(); err != nil {
		return err
	}
	if err := src.Commit(); err != nil {
		return err
	}
	if err := flush(); err != nil {
		return err
	}
	var missing bool
	if err := tx.Raw("SELECT EXISTS (SELECT subject_hash FROM closed_guests EXCEPT SELECT subject_hash FROM recovery_closures)").Scan(&missing).Error; err != nil || missing {
		return errors.New("incomplete Booking closures")
	}
	return tx.Exec("INSERT INTO closed_guests SELECT subject_hash FROM recovery_closures ON CONFLICT DO NOTHING").Error
}

// A grant in the backup may have been withdrawn since the dump. Preserve its history
// and require a fresh opt-in, even for guests who have no profile row.
func (s store) resetRestoredGrants(tx *gorm.DB, report *recoveryReport) error {
	var cursor uuid.UUID
	for {
		var owners []uuid.UUID
		q := tx.Table("room_order_decisions").Distinct("owner").Order("owner").Limit(100)
		if cursor != uuid.Nil {
			q = q.Where("owner > ?", cursor)
		}
		if err := q.Pluck("owner", &owners).Error; err != nil || len(owners) == 0 {
			return err
		}
		for _, owner := range owners {
			history, err := s.decisions(tx, owner, false)
			if err != nil {
				return err
			}
			for i, d := range history {
				if d.Revision != int64(i+1) || d.Purpose != "room-order" || d.Version != roomOrderVersion {
					return errors.New("unsupported or incomplete consent history")
				}
			}
			if current := currentDecision(history); current.Granted {
				if _, err := s.appendDecision(tx, owner, current, false, "restore"); err != nil {
					return err
				}
				report.disabled++
			}
		}
		cursor = owners[len(owners)-1]
		if len(owners) < 100 {
			return nil
		}
	}
}
