package repository

import (
	"context"
	"errors"
	"github.com/vshengur/bookings.auth-service/models"
	"gorm.io/gorm"
	"gorm.io/gorm/clause"
)

type Accounts struct{ DB *gorm.DB }

// Ordinary reads must not take a row lock. Downstream services validate the
// session again while Erase holds the exclusive lock on the account.
func (a Accounts) Active(ctx context.Context, sub, email, role string) (bool, error) {
	var found bool
	err := a.DB.WithContext(ctx).Model(&models.User{}).Select("true").
		Where("user_id = ? AND email = ? AND coalesce(role,'') = ?", sub, email, role).Limit(1).Scan(&found).Error
	return found, err
}

var ErrAccountChanged = errors.New("account changed")

func (a Accounts) Erase(ctx context.Context, sub, email, role string, cleanup func() error) error {
	return a.DB.WithContext(ctx).Transaction(func(tx *gorm.DB) error {
		var u models.User
		err := tx.Clauses(clause.Locking{Strength: "UPDATE"}).Where("user_id = ?", sub).First(&u).Error
		if errors.Is(err, gorm.ErrRecordNotFound) {
			return ErrAccountChanged
		}
		if err != nil {
			return err
		}
		if u.Email != email || u.Role != role || (role != "" && role != "guest") {
			return ErrAccountChanged
		}
		if err := cleanup(); err != nil {
			return err
		}
		// A soft delete would retain both the address and its unique index entry.
		return tx.Unscoped().Delete(&u).Error
	})
}
