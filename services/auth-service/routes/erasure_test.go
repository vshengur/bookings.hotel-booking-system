package routes

import (
	"io"
	"net/http"
	"net/http/httptest"
	"os"
	"strings"
	"testing"

	"github.com/gin-gonic/gin"
	"github.com/google/uuid"
	"github.com/vshengur/bookings.auth-service/config"
	"github.com/vshengur/bookings.auth-service/models"
	"github.com/vshengur/bookings.auth-service/repository"
	"github.com/vshengur/bookings.auth-service/utils"
	"gorm.io/driver/postgres"
	"gorm.io/gorm"
)

type fixtureTransport func(*http.Request) (*http.Response, error)

func (f fixtureTransport) RoundTrip(r *http.Request) (*http.Response, error) { return f(r) }

func TestAccountErasure(t *testing.T) {
	dsn := os.Getenv("AUTH_TEST_DATABASE_URL")
	if dsn == "" {
		t.Skip("use deploy/scripts/test-guest.ps1")
	}
	if !strings.HasSuffix(dsn, "/auth_test?sslmode=disable") {
		t.Fatal("auth_test required")
	}
	db, err := gorm.Open(postgres.Open(dsn), &gorm.Config{})
	if err != nil {
		t.Fatal(err)
	}
	pool, err := db.DB()
	if err != nil {
		t.Fatal(err)
	}
	defer pool.Close()
	if err = db.AutoMigrate(&models.User{}); err != nil {
		t.Fatal(err)
	}
	old := config.AppConfig
	defer func() { config.AppConfig = old }()
	config.AppConfig = &config.Config{JWTSecret: uuid.NewString()}
	users := repository.NewUserRepository(db)
	guest, err := users.CreateUser(&models.User{Email: "test@example.invalid", FullName: "Test User"})
	if err != nil {
		t.Fatal(err)
	}
	admin, err := users.CreateUser(&models.User{Email: "admin@example.invalid", Role: "admin"})
	if err != nil {
		t.Fatal(err)
	}
	token, err := utils.GenerateJWT(guest)
	if err != nil {
		t.Fatal(err)
	}
	privileged, err := utils.GenerateJWT(admin)
	if err != nil {
		t.Fatal(err)
	}
	r := gin.New()
	call := func(method, path, bearer, body string, want int) {
		t.Helper()
		req := httptest.NewRequest(method, path, strings.NewReader(body))
		req.Header.Set("Authorization", "Bearer "+bearer)
		req.Header.Set("Content-Type", "application/json")
		result := httptest.NewRecorder()
		r.ServeHTTP(result, req)
		if result.Code != want {
			t.Fatalf("%s %s: got %d expected %d", method, path, result.Code, want)
		}
	}
	var hosts []string
	mode := "blocked"
	client := &http.Client{Transport: fixtureTransport(func(req *http.Request) (*http.Response, error) {
		if req.Method != "DELETE" || req.URL.Path != "/internal/guests/me" || req.Header.Get("Authorization") != "Bearer "+token || req.Header.Get("X-Confirm-Erasure") != "DELETE" {
			t.Fatal("unexpected cleanup request")
		}
		call("GET", "/validate-token", token, "", 200)
		hosts = append(hosts, req.URL.Host)
		code, body := 204, ""
		if mode == "blocked" {
			code, body = 409, `{"code":"active_booking"}`
		}
		if mode == "down" && req.URL.Host == "notification-service:8080" {
			code = 503
		}
		return &http.Response{StatusCode: code, Body: io.NopCloser(strings.NewReader(body))}, nil
	})}
	setup(r, db, repository.Accounts{DB: db}, client)
	const confirmation = `{"confirm":"DELETE"}`
	call("DELETE", "/me", "invalid", confirmation, 401)
	call("DELETE", "/me", privileged, confirmation, 403)
	call("DELETE", "/me?guestId="+admin.UserID, token, confirmation, 400)
	for _, body := range []string{"", `{}`, `{"confirm":"delete"}`, confirmation + "{}", `{"confirm":"DELETE","id":"other"}`} {
		call("DELETE", "/me", token, body, 400)
	}
	if len(hosts) > 0 {
		t.Fatal("unexpected cleanup")
	}
	call("DELETE", "/me", token, confirmation, 409)
	if strings.Join(hosts, ",") != "bookings-service" {
		t.Fatal(hosts)
	}
	mode = "down"
	hosts = nil
	call("DELETE", "/me", token, confirmation, 503)
	if strings.Join(hosts, ",") != "bookings-service,notification-service:8080" {
		t.Fatal(hosts)
	}
	call("GET", "/validate-token", token, "", 200)
	mode = "ok"
	hosts = nil
	call("DELETE", "/me", token, confirmation, 204)
	if strings.Join(hosts, ",") != "bookings-service,notification-service:8080,guest-service:8080" {
		t.Fatal(hosts)
	}
	call("GET", "/validate-token", token, "", 401)
	call("GET", "/validate-admin", privileged, "", 204)
	var count int64
	if err = db.Unscoped().Model(&models.User{}).Where("user_id=?", guest.UserID).Count(&count).Error; err != nil || count != 0 {
		t.Fatal("identity retained")
	}
	again, err := users.FindOrCreate(&models.User{Email: guest.Email})
	if err != nil || again.UserID == guest.UserID {
		t.Fatal("reused old subject")
	}
	call("GET", "/validate-token", token, "", 401)
}
