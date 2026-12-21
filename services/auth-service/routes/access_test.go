package routes

import (
	"context"
	"github.com/gin-gonic/gin"
	"github.com/vshengur/bookings.auth-service/config"
	"github.com/vshengur/bookings.auth-service/models"
	"github.com/vshengur/bookings.auth-service/utils"
	"net/http"
	"net/http/httptest"
	"testing"
)

type activeAccount struct{}

func (activeAccount) Active(context.Context, string, string, string, string, string, string) (bool, error) {
	return true, nil
}
func TestAccess(t *testing.T) {
	old := config.AppConfig
	defer func() { config.AppConfig = old }()
	config.AppConfig = &config.Config{JWTSecret: "test-only"}
	r := gin.New()
	setup(r, nil, activeAccount{}, http.DefaultClient)
	for _, tc := range []struct {
		path, role string
		status     int
	}{
		{"/validate-catalogue", "guest", 403}, {"/validate-catalogue", "manager", 200}, {"/validate-catalogue", "admin", 200},
		{"/property-roles", "manager", 403}, {"/property-roles", "guest", 403},
		{"/validate-admin", "manager", 403}, {"/users", "manager", 403}, {"/managers", "manager", 403}, {"/managers/1", "manager", 403},
		{"/users", "demo", 401}, {"/users", "guest", 403}, {"/validate-token", "guest", 200}, {"/validate-admin", "admin", 204}, {"/validate-admin", "guest", 403},
	} {
		token, err := utils.GenerateJWT(&models.User{UserID: "10000000-0000-4000-8000-000000000001", Role: tc.role, Email: "test@example.invalid"})
		if err != nil {
			t.Fatal(err)
		}
		if tc.role == "demo" {
			token = "demo"
		}
		req := httptest.NewRequest("GET", tc.path, nil)
		req.Header.Set("Authorization", "Bearer "+token)
		w := httptest.NewRecorder()
		r.ServeHTTP(w, req)
		if w.Code != tc.status {
			t.Errorf("%v got %d", tc, w.Code)
		}
	}
}
