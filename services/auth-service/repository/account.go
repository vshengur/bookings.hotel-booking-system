package repository

import (
	"context"
	"errors"

	"github.com/google/uuid"
	"github.com/vshengur/bookings.auth-service/models"
	"gorm.io/gorm"
	"gorm.io/gorm/clause"
)

type Accounts struct{ DB *gorm.DB }

const (
	Verify  = "verify"
	Cleanup = "cleanup"
)

var ErrAccountChanged = errors.New("account changed")
var ErrPending = errors.New("account cleanup pending")

// Introspection must not take a row lock while the worker waits for a service.
func (a Accounts) Active(ctx context.Context, sub, email, role, job, phase, version string) (bool, error) {
	var found bool
	q := a.DB.WithContext(ctx).Model(&models.User{}).Select("true").
		Where("user_id = ? AND email = ? AND coalesce(role,'') = ? AND role_version = ?", sub, email, role, version)
	if job == "" {
		q = q.Where("erasure_phase <> ?", Cleanup)
	} else {
		q = q.Where("erasure_id = ? AND erasure_phase = ?", job, phase)
	}
	err := q.Limit(1).Scan(&found).Error
	return found, err
}

// Commit intent before the first remote side effect. The worker can only
// inspect Booking's marker, never initiate a new booking unlink.
func (a Accounts) Begin(ctx context.Context, sub, email, role string) (string, error) {
	job := uuid.NewString()
	result := a.DB.WithContext(ctx).Model(&models.User{}).
		Where("user_id = ? AND email = ? AND coalesce(role,'') = ? AND erasure_id = ''", sub, email, role).
		Where("coalesce(role,'') IN ('','guest')").
		Updates(map[string]any{"erasure_id": job, "erasure_phase": Verify, "retry_at": gorm.Expr("now() + interval '10 seconds'")})
	if result.Error != nil {
		return "", result.Error
	}
	if result.RowsAffected != 1 {
		return "", ErrAccountChanged
	}
	return job, nil
}

type Outcome int

const (
	Retry Outcome = iota
	Open
	Closed
	Removed
)

type Step func(*models.User) Outcome

// A specific job runs synchronously. The background worker skips busy rows.
// Returning false means that no eligible row was found.
func (a Accounts) Advance(ctx context.Context, job string, step Step) (bool, error) {
	found := false
	err := a.DB.WithContext(ctx).Transaction(func(tx *gorm.DB) error {
		q := tx.Where("erasure_id <> '' AND coalesce(role,'') IN ('','guest')")
		lock := clause.Locking{Strength: "UPDATE"}
		if job == "" {
			lock.Options = "SKIP LOCKED"
			q = q.Where("retry_at <= now()").Order("retry_at")
		} else {
			q = q.Where("erasure_id = ?", job)
		}
		var u models.User
		if err := q.Clauses(lock).Limit(1).Find(&u).Error; err != nil {
			return err
		}
		if u.ID == 0 {
			return nil
		}
		found = true
		changes := map[string]any{"attempts": 0}
		switch step(&u) {
		case Open:
			if u.ErasurePhase != Verify {
				return ErrAccountChanged
			}
			changes["erasure_id"], changes["erasure_phase"], changes["retry_at"] = "", "", nil
		case Closed:
			if u.ErasurePhase != Verify {
				return ErrAccountChanged
			}
			changes["erasure_phase"], changes["retry_at"] = Cleanup, gorm.Expr("now()")
		case Removed:
			if u.ErasurePhase != Cleanup {
				return ErrAccountChanged
			}
			return tx.Unscoped().Delete(&u).Error
		default:
			seconds := min(300, 5<<min(u.Attempts, 6))
			changes["attempts"] = u.Attempts + 1
			changes["retry_at"] = gorm.Expr("clock_timestamp() + ? * interval '1 second'", seconds)
		}
		return tx.Model(&u).Updates(changes).Error
	})
	return found, err
}
