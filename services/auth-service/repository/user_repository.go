package repository

import (
	"errors"
	"github.com/google/uuid"
	"github.com/vshengur/bookings.auth-service/models"
	"gorm.io/gorm"
	"gorm.io/gorm/clause"
)

type UserRepository interface {
	FindByEmail(email string) (*models.User, error)
	FindOrCreate(user *models.User) (*models.User, error)
	Managers(subject string) ([]models.User, error)
	GetAllUsers() ([]models.User, error)
	GetUserByID(id uint) (*models.User, error)
	CreateUser(user *models.User) (*models.User, error)
	UpdateUser(id uint, user *models.User) (*models.User, error)
	DeleteUser(id uint) error
}
type userRepository struct{ db *gorm.DB }

func NewUserRepository(db *gorm.DB) UserRepository { return &userRepository{db: db} }
func (r *userRepository) FindByEmail(email string) (*models.User, error) {
	var user models.User
	if err := r.db.Where("email = ?", email).First(&user).Error; err != nil {
		return nil, err
	}
	return &user, nil
}
func (r *userRepository) FindOrCreate(user *models.User) (*models.User, error) {
	existing, err := r.FindByEmail(user.Email)
	if err == nil {
		if existing.PasswordHash != "" {
			return nil, ErrStaffAccount
		}
		if existing.ErasurePhase == Cleanup {
			return nil, ErrPending
		}
		return existing, nil
	}
	if !errors.Is(err, gorm.ErrRecordNotFound) {
		return nil, err
	}
	return r.CreateUser(user)
}
func (r *userRepository) GetAllUsers() ([]models.User, error) {
	var users []models.User
	err := r.db.Find(&users).Error
	return users, err
}
func (r *userRepository) GetUserByID(id uint) (*models.User, error) {
	var user models.User
	if err := r.db.First(&user, id).Error; err != nil {
		return nil, err
	}
	return &user, nil
}
func (r *userRepository) CreateUser(user *models.User) (*models.User, error) {
	if user.UserID == "" {
		user.UserID = uuid.New().String()
	}
	if err := r.db.Create(user).Error; err != nil {
		return nil, err
	}
	return user, nil
}
func (r *userRepository) UpdateUser(id uint, updated *models.User) (*models.User, error) {
	user, err := r.GetUserByID(id)
	if err != nil {
		return nil, err
	}
	if user.PasswordHash != "" {
		return nil, ErrStaffAccount
	}
	if user.ErasureID != "" {
		return nil, ErrPending
	}
	if (user.Role == "manager" || updated.Role == "manager") && user.Role != updated.Role {
		return nil, ErrAccountChanged
	}
	oldVersion := user.RoleVersion
	if user.Role != updated.Role || user.Email != updated.Email {
		user.RoleVersion = uuid.NewString()
	}
	user.Email, user.FullName, user.Role = updated.Email, updated.FullName, updated.Role
	updatedRow := r.db.Model(user).Where("erasure_id = '' AND role_version=?", oldVersion).Select("email", "full_name", "role", "role_version").Updates(user)
	if updatedRow.Error != nil {
		return nil, updatedRow.Error
	}
	if updatedRow.RowsAffected != 1 {
		return nil, ErrPending
	}
	return user, nil
}
func (r *userRepository) DeleteUser(id uint) error {
	result := r.db.Where("erasure_id = '' AND password_hash = '' AND coalesce(role,'') <> 'manager'").Delete(&models.User{}, id)
	if result.Error != nil {
		return result.Error
	}
	if result.RowsAffected == 0 {
		return gorm.ErrRecordNotFound
	}
	return nil
}
func (r *userRepository) Managers(subject string) ([]models.User, error) {
	var users []models.User
	q := r.db.Select("user_id", "full_name", "email").Where("role = ? AND erasure_id = ''", "manager")
	if subject != "" {
		// Не подтверждаем назначение в процессе смены роли.
		q = q.Where("user_id = ?", subject).Clauses(clause.Locking{Strength: "SHARE", Options: "SKIP LOCKED"})
	}
	err := q.Order("full_name, email").Find(&users).Error
	return users, err
}
