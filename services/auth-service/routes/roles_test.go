package routes

import (
	"context"
	"errors"
	"testing"
	"time"

	"github.com/google/uuid"
	"github.com/vshengur/bookings.auth-service/models"
	"github.com/vshengur/bookings.auth-service/repository"
)

func TestAssignmentDuringRoleChange(t *testing.T) {
	db := accountTestDB(t)
	users := repository.NewUserRepository(db)
	accounts := repository.Accounts{DB: db}
	u, err := users.CreateUser(&models.User{Email: uuid.NewString() + "@example.invalid", Role: "manager"})
	if err != nil {
		t.Fatal(err)
	}
	defer db.Unscoped().Delete(u)
	if _, err = users.UpdateUser(u.ID, &models.User{Email: u.Email, Role: "guest"}); !errors.Is(err, repository.ErrAccountChanged) {
		t.Fatalf("unexpected role update: %v", err)
	}
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	unavailable := errors.New("room unavailable")
	err = accounts.ChangeRole(ctx, u.UserID, "", "guest", func() error {
		// Запрос от Room, пока Auth удерживает строку аккаунта в другой транзакции.
		managers, err := users.Managers(u.UserID)
		if err != nil || len(managers) != 0 {
			t.Errorf("granted access during role change: %v", err)
		}
		return unavailable
	})
	if !errors.Is(err, unavailable) {
		t.Fatalf("unexpected error: %v", err)
	}
	if managers, err := users.Managers(u.UserID); err != nil || len(managers) != 1 {
		t.Fatalf("role lost on rollback: %v", err)
	}
}
