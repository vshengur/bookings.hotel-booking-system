package routes

import (
	"context"
	"errors"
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

func accountTestDB(t *testing.T) *gorm.DB {
	t.Helper()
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
	t.Cleanup(func() { pool.Close() })
	if err = db.AutoMigrate(&models.User{}); err != nil {
		t.Fatal(err)
	}
	return db
}

func TestAccountErasure(t *testing.T) {
	db := accountTestDB(t)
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
	call := func(method, path, bearer, body string, want int, scope ...string) {
		t.Helper()
		req := httptest.NewRequest(method, path, strings.NewReader(body))
		req.Header.Set("Authorization", "Bearer "+bearer)
		req.Header.Set("Content-Type", "application/json")
		if len(scope) > 0 {
			req.Header.Set("X-Erasure-Scope", scope[0])
		}
		result := httptest.NewRecorder()
		r.ServeHTTP(result, req)
		if result.Code != want {
			t.Fatalf("%s %s: got %d expected %d", method, path, result.Code, want)
		}
	}
	var hosts []string
	mode := "blocked"
	client := &http.Client{Transport: fixtureTransport(func(req *http.Request) (*http.Response, error) {
		hosts = append(hosts, req.URL.Host)
		code, body := 204, ""
		bearer := strings.TrimPrefix(req.Header.Get("Authorization"), "Bearer ")
		if req.Method == "DELETE" && req.URL.Path == "/internal/guests/me" && req.Header.Get("X-Confirm-Erasure") == "DELETE" {
			if req.URL.Host == "bookings-service" {
				if bearer != token {
					t.Fatal("background unlink attempted")
				}
				call("GET", "/validate-token", token, "", 200)
				if mode == "lost" {
					return nil, io.ErrUnexpectedEOF
				}
			} else {
				scope := map[string]string{"guest-service:8080": "profile", "notification-service:8080": "notification"}[req.URL.Host]
				call("GET", "/validate-token", token, "", 401)
				call("GET", "/validate-token", bearer, "", 401)
				call("GET", "/validate-token", bearer, "", 401, "closure")
				call("GET", "/validate-token", bearer, "", 200, scope)
				call("DELETE", "/me", bearer, "", 401, scope)
			}
		} else if req.Method == "GET" && req.URL.String() == "http://bookings-service/internal/guests/me/closure" {
			call("GET", "/validate-token", bearer, "", 200, "closure")
			code, body = 200, `{"closed":false}`
			if mode == "closed" {
				body = `{"closed":true}`
			}
			if mode == "malformed" {
				body = `{}`
			}
		} else {
			t.Fatal("unexpected request")
		}
		if mode == "blocked" {
			code, body = 409, `{"code":"active_booking"}`
		}
		if mode == "down" && req.URL.Host == "notification-service:8080" {
			code = 503
		}
		return &http.Response{StatusCode: code, Body: io.NopCloser(strings.NewReader(body))}, nil
	})}
	worker := setup(r, db, repository.Accounts{DB: db}, client)
	ctx := context.Background()
	run := func(due, want bool) {
		t.Helper()
		if due {
			if err := db.Exec("UPDATE users SET retry_at=now() WHERE erasure_id<>''").Error; err != nil {
				t.Fatal(err)
			}
		}
		if processed, err := worker.ResumeNext(ctx); err != nil || processed != want {
			t.Fatalf("processed %v, want %v, err %v", processed, want, err)
		}
	}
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
	run(true, false)
	mode = "lost"
	hosts = nil
	call("DELETE", "/me", token, confirmation, 503)
	run(false, false)
	mode = "malformed"
	run(true, true)
	mode = "open"
	run(true, true)
	run(true, false)
	call("GET", "/validate-token", token, "", 200)
	if strings.Join(hosts, ",") != "bookings-service,bookings-service,bookings-service" {
		t.Fatal(hosts)
	}

	mode = "down"
	hosts = nil
	call("DELETE", "/me", token, confirmation, 202)
	if strings.Join(hosts, ",") != "bookings-service,notification-service:8080" {
		t.Fatal(hosts)
	}
	call("GET", "/validate-token", token, "", 401)
	if _, err := users.FindOrCreate(&models.User{Email: guest.Email}); !errors.Is(err, repository.ErrPending) {
		t.Fatal("login during cleanup")
	}
	if _, err := users.UpdateUser(guest.ID, admin); !errors.Is(err, repository.ErrPending) {
		t.Fatal("changed owner during cleanup")
	}
	if err := users.DeleteUser(guest.ID); err == nil {
		t.Fatal("lost job on admin delete")
	}
	run(false, false)
	// A competing worker must skip the locked job.
	if err := db.Exec("UPDATE users SET retry_at=now() WHERE erasure_id<>''").Error; err != nil {
		t.Fatal(err)
	}
	if err := db.Transaction(func(tx *gorm.DB) error {
		if err := tx.Exec("SELECT id FROM users WHERE erasure_id<>'' FOR UPDATE").Error; err != nil {
			return err
		}
		run(false, false)
		return nil
	}); err != nil {
		t.Fatal(err)
	}
	mode = "ok"
	hosts = nil
	run(false, true)
	run(true, false)
	if strings.Join(hosts, ",") != "notification-service:8080,guest-service:8080" {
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
	token, err = utils.GenerateJWT(again)
	if err != nil {
		t.Fatal(err)
	}
	mode = "lost"
	call("DELETE", "/me", token, confirmation, 503)
	mode = "closed"
	run(true, true)
	call("GET", "/validate-token", token, "", 401)
	run(false, true)
	run(true, false)
	fresh, err := users.FindOrCreate(&models.User{Email: guest.Email})
	if err != nil || fresh.UserID == again.UserID {
		t.Fatal("closure marker ignored")
	}
	token, err = utils.GenerateJWT(fresh)
	if err != nil {
		t.Fatal(err)
	}
	call("DELETE", "/me", token, confirmation, 204)
	run(true, false)
}
