package repository

import (
	"context"
	"github.com/google/uuid"
	"github.com/vshengur/bookings.auth-service/models"
	"gorm.io/gorm"
	"gorm.io/gorm/clause"
)

func (a Accounts) RoleCandidates(ctx context.Context) ([]models.User, error) {
	var users []models.User
	err := a.DB.WithContext(ctx).Select("user_id", "full_name", "email", "role", "role_version").
		Where("password_hash = '' AND erasure_id = '' AND coalesce(role,'') IN ('','guest','manager')").Order("role DESC NULLS LAST, email").Find(&users).Error
	return users, err
}

// Пока идёт проверка назначений, Auth не подтверждает новые назначения для этого аккаунта.
func (a Accounts) ChangeRole(ctx context.Context, subject, version, target string, check func() error) error {
	return a.DB.WithContext(ctx).Transaction(func(tx *gorm.DB) error {
		var u models.User
		if err := tx.Clauses(clause.Locking{Strength: "UPDATE"}).Where("user_id=? AND password_hash='' AND erasure_id=''", subject).First(&u).Error; err != nil {
			return err
		}
		allowed := (target == "manager" && (u.Role == "" || u.Role == "guest")) || (target == "guest" && u.Role == "manager")
		if !allowed || version != u.RoleVersion {
			return ErrAccountChanged
		}
		if err := check(); err != nil {
			return err
		}
		return tx.Model(&u).Updates(map[string]any{"role": target, "role_version": uuid.NewString()}).Error
	})
}
