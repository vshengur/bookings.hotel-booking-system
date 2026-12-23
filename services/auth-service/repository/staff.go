package repository

import (
	"context"
	"errors"
	"github.com/google/uuid"
	"github.com/vshengur/bookings.auth-service/models"
	"gorm.io/gorm"
	"gorm.io/gorm/clause"
)

var ErrStaffAccount = errors.New("separate staff account required")

// Только локальная команда оператора. Не связываем вход сотрудника с аккаунтом Google по совпадению адреса.
func (a Accounts) ProvisionStaff(ctx context.Context, user models.User, rotate bool) error {
	return a.DB.WithContext(ctx).Transaction(func(tx *gorm.DB) error {
		var current models.User
		err := tx.Unscoped().Clauses(clause.Locking{Strength: "UPDATE"}).Where("lower(email)=?", user.Email).First(&current).Error
		if errors.Is(err, gorm.ErrRecordNotFound) && !rotate {
			user.UserID = uuid.NewString()
			user.RoleVersion = uuid.NewString()
			return tx.Create(&user).Error
		}
		if err != nil || !rotate || current.PasswordHash == "" || current.Email != user.Email || current.Role != user.Role || current.DeletedAt.Valid || current.ErasureID != "" {
			return ErrStaffAccount
		}
		return tx.Model(&current).Updates(map[string]any{"password_hash": user.PasswordHash, "role_version": uuid.NewString()}).Error
	})
}
