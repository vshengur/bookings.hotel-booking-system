package main

import (
	_ "embed"
	"errors"
	"reflect"

	"gorm.io/gorm"
)

//go:embed migrations/001_guests.sql
var legacySchema string

//go:embed migrations/002_private_profiles.sql
var privateSchema string

const keyMarker = "guest-service/profile/v2"

func (s store) checkKey(tx *gorm.DB) error {
	var marker struct{ KeyCheck []byte }
	if err := tx.Raw("SELECT key_check FROM guest_storage WHERE version=2").Scan(&marker).Error; err != nil {
		return err
	}
	plain, err := s.box.Open(nil, nil, marker.KeyCheck, []byte(keyMarker))
	if err != nil || string(plain) != keyMarker {
		return errors.New("profile key mismatch")
	}
	return nil
}

func (s store) migrate() error {
	return s.db.Transaction(func(tx *gorm.DB) error {
		if err := tx.Exec("SELECT pg_advisory_xact_lock(701299846)").Error; err != nil {
			return err
		}
		if err := tx.Exec("CREATE TABLE IF NOT EXISTS closed_guests (subject_hash bytea PRIMARY KEY)").Error; err != nil {
			return err
		}
		if err := tx.Exec(`CREATE TABLE IF NOT EXISTS room_order_decisions (
			owner uuid NOT NULL, revision bigint NOT NULL CHECK (revision > 0),
			payload bytea NOT NULL, PRIMARY KEY (owner, revision)
		)`).Error; err != nil {
			return err
		}
		var installed struct{ Guests, Private bool }
		if err := tx.Raw("SELECT to_regclass('guests') IS NOT NULL AS guests, to_regclass('guest_storage') IS NOT NULL AS private").Scan(&installed).Error; err != nil {
			return err
		}
		if installed.Private {
			if !installed.Guests {
				return errors.New("profile table missing")
			}
			return s.checkKey(tx)
		}
		if installed.Guests {
			if err := tx.Exec("ALTER TABLE guests RENAME TO guests_previous").Error; err != nil {
				return err
			}
			var columns string
			if err := tx.Raw("SELECT string_agg(attname, ',' ORDER BY attname) FROM pg_attribute WHERE attrelid='guests_previous'::regclass AND attnum>0 AND NOT attisdropped").Scan(&columns).Error; err != nil {
				return err
			}
			if columns != "city,country,created_at,date_of_birth,email,first_name,id,last_name,phone,postal_code,street,updated_at" {
				return errors.New("unsupported legacy profile schema")
			}
		}
		if err := tx.Exec(privateSchema).Error; err != nil {
			return err
		}
		check := s.box.Seal(nil, nil, []byte(keyMarker), []byte(keyMarker))
		if err := tx.Exec("INSERT INTO guest_storage(version,key_check) VALUES (2,?)", check).Error; err != nil {
			return err
		}
		if err := s.checkKey(tx); err != nil {
			return err
		}
		if !installed.Guests {
			return nil
		}
		return s.copyProfiles(tx, false)
	})
}

// This offline operation is only for an explicit rollback to a pre-v2 image.
func (s store) restoreLegacy() error {
	return s.db.Transaction(func(tx *gorm.DB) error {
		if err := tx.Exec("SELECT pg_advisory_xact_lock(701299846)").Error; err != nil {
			return err
		}
		if err := s.checkKey(tx); err != nil {
			return err
		}
		if err := tx.Exec("ALTER TABLE guests RENAME TO guests_previous").Error; err != nil {
			return err
		}
		if err := tx.Exec(legacySchema).Error; err != nil {
			return err
		}
		if err := s.copyProfiles(tx, true); err != nil {
			return err
		}
		return tx.Exec("DROP TABLE guest_storage").Error
	})
}

// Migrate under the table lock, verify each round trip before commit and
// bound memory usage even when the table contains more than one batch.
func (s store) copyProfiles(tx *gorm.DB, reverse bool) error {
	// Distinct projections prevent pgx reusing a SELECT * plan across schema versions.
	tx = tx.Session(&gorm.Session{QueryFields: true})
	var batch []storedGuest
	err := tx.Table("guests_previous").Select("id").FindInBatches(&batch, 100, func(_ *gorm.DB, _ int) error {
		for _, item := range batch {
			var before, after Guest
			var row storedGuest
			if reverse {
				if err := tx.Table("guests_previous").First(&row, "id = ?", item.ID).Error; err != nil {
					return err
				}
				guest, err := s.decode(row)
				if err != nil {
					return err
				}
				if guest.Preferences != nil && *guest.Preferences != (Preferences{}) {
					return errors.New("legacy schema cannot store room preferences")
				}
				guest.Preferences = nil
				before = guest
				if err := tx.Create(&guest).Error; err != nil {
					return err
				}
				if err := tx.First(&after, "id = ?", item.ID).Error; err != nil {
					return err
				}
			} else {
				if err := tx.Table("guests_previous").First(&before, "id = ?", item.ID).Error; err != nil {
					return err
				}
				encoded, err := s.encode(before)
				if err != nil {
					return err
				}
				if err := tx.Create(&encoded).Error; err != nil {
					return err
				}
				if err := tx.First(&row, "id = ?", item.ID).Error; err != nil {
					return err
				}
				after, err = s.decode(row)
				if err != nil {
					return err
				}
			}
			if !reflect.DeepEqual(before, after) {
				return errors.New("profile migration mismatch")
			}
		}
		return nil
	}).Error
	if err != nil {
		return err
	}
	var match bool
	if err := tx.Raw("SELECT (SELECT count(*) FROM guests_previous) = (SELECT count(*) FROM guests)").Scan(&match).Error; err != nil {
		return err
	}
	if !match {
		return errors.New("profile count mismatch")
	}
	return tx.Exec("DROP TABLE guests_previous").Error
}
