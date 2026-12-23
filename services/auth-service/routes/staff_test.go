package routes

import (
	"bytes"
	"encoding/json"
	"errors"
	"net/http/httptest"
	"strings"
	"testing"

	"github.com/gin-gonic/gin"
	"github.com/google/uuid"
	"github.com/vshengur/bookings.auth-service/config"
	"github.com/vshengur/bookings.auth-service/models"
	"github.com/vshengur/bookings.auth-service/repository"
	"github.com/vshengur/bookings.auth-service/services"
)

func TestStaffLogin(t *testing.T) {
	db := accountTestDB(t)
	old := config.AppConfig
	defer func() { config.AppConfig = old }()
	config.AppConfig = &config.Config{JWTSecret: uuid.NewString()}
	router := gin.New()
	SetupRoutes(router, db)
	repo := repository.NewUserRepository(db)
	accounts := repository.Accounts{DB: db}
	email := uuid.NewString() + "@example.invalid"
	password := uuid.NewString()
	if err := services.ProvisionStaff(accounts, email, "manager", "Local", password, false); err != nil {
		t.Fatal(err)
	}
	defer db.Unscoped().Where("email=?", email).Delete(&models.User{})
	if _, err := repo.FindOrCreate(&models.User{Email: email}); !errors.Is(err, repository.ErrStaffAccount) {
		t.Fatal("linked OAuth")
	}
	if services.ProvisionStaff(accounts, email, "admin", "Local", password, true) == nil {
		t.Fatal("role changed")
	}
	request := func(path, token string, data map[string]string, want int) string {
		t.Helper()
		method := "GET"
		if data != nil {
			method = "POST"
		}
		body, _ := json.Marshal(data)
		req := httptest.NewRequest(method, path, bytes.NewReader(body))
		req.Header.Set("Content-Type", "application/json")
		if token != "" {
			req.Header.Set("Authorization", "Bearer "+token)
		}
		w := httptest.NewRecorder()
		router.ServeHTTP(w, req)
		if w.Code != want || strings.Contains(w.Body.String(), password) || strings.Contains(w.Body.String(), "$2a$") {
			t.Fatalf("%s got %d, expected %d or sensitive response", path, w.Code, want)
		}
		if data != nil && w.Header().Get("Cache-Control") != "no-store" {
			t.Fatal("cacheable")
		}
		var result struct{ Token string }
		_ = json.Unmarshal(w.Body.Bytes(), &result)
		return result.Token
	}
	login := "/staff/login"
	creds := map[string]string{"email": strings.ToUpper(email), "password": password}
	request(login, "", map[string]string{"email": email, "password": password, "role": "admin"}, 400)
	request(login, "", map[string]string{"email": email, "password": "bad"}, 401)
	token := request(login, "", creds, 200)
	request("/validate-catalogue", token, nil, 200)
	request("/managers", token, nil, 403)
	if err := services.ProvisionStaff(accounts, email, "manager", "Local", uuid.NewString(), true); err != nil {
		t.Fatal(err)
	}
	request("/validate-catalogue", token, nil, 401)
	request(login, "", creds, 401)
	for i := 0; i < 17; i++ {
		request(login, "", map[string]string{}, 401)
	}
	request(login, "", creds, 429)
}
