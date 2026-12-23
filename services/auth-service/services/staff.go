package services

import (
	"context"
	"errors"
	"net/mail"
	"strings"
	"time"
	"unicode/utf8"

	"github.com/vshengur/bookings.auth-service/models"
	"github.com/vshengur/bookings.auth-service/repository"
	"golang.org/x/crypto/bcrypt"
	"gorm.io/gorm"
)

const staffCost = 12

var ErrBadLogin = errors.New("invalid staff credentials")

func ProvisionStaff(accounts repository.Accounts, email, role, name, password string, rotate bool) error {
	email = strings.ToLower(strings.TrimSpace(email))
	addr, err := mail.ParseAddress(email)
	if err != nil || addr.Address != email || len(email) > 254 || strings.TrimSpace(name) == "" || len(name) > 200 ||
		(role != "admin" && role != "manager") || len(password) > 72 || utf8.RuneCountInString(strings.TrimSpace(password)) < 16 {
		return ErrBadLogin
	}
	hash, err := bcrypt.GenerateFromPassword([]byte(password), staffCost)
	if err != nil {
		return err
	}
	ctx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
	defer cancel()
	return accounts.ProvisionStaff(ctx, models.User{Email: email, Role: role, FullName: name, PasswordHash: string(hash)}, rotate)
}

type StaffLogin struct {
	Users repository.UserRepository
	dummy []byte
}

func NewStaffLogin(users repository.UserRepository) StaffLogin {
	dummy, err := bcrypt.GenerateFromPassword([]byte("no account"), staffCost)
	if err != nil {
		panic("staff login initialization failed")
	}
	return StaffLogin{Users: users, dummy: dummy}
}

func (s StaffLogin) Verify(email, password string) (*models.User, error) {
	email = strings.ToLower(strings.TrimSpace(email))
	if len(email) > 254 || email == "" || len(password) > 72 || password == "" {
		return nil, ErrBadLogin
	}
	user, err := s.Users.FindByEmail(email)
	if err != nil && !errors.Is(err, gorm.ErrRecordNotFound) {
		return nil, err
	}
	valid := err == nil && user.PasswordHash != "" && user.ErasureID == "" && (user.Role == "manager" || user.Role == "admin")
	hash := s.dummy
	if valid {
		hash = []byte(user.PasswordHash)
	}
	if bcrypt.CompareHashAndPassword(hash, []byte(password)) != nil || !valid {
		return nil, ErrBadLogin
	}
	return user, nil
}
