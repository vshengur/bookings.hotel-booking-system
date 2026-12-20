package handlers

import (
	"net/http"
	"net/http/httptest"
	"net/url"
	"testing"

	"github.com/gin-gonic/gin"
	"github.com/vshengur/bookings.auth-service/services"
)

func TestOAuthStateIsRandomAndRejectsMismatch(t *testing.T) {
	gin.SetMode(gin.TestMode)
	h := AuthHandler{AuthService: services.NewAuthService("client", "secret", "http://example.test/callback")}
	router := gin.New()
	router.GET("/login", h.Login)
	router.GET("/callback", h.GoogleCallback)
	first := httptest.NewRecorder()
	router.ServeHTTP(first, httptest.NewRequest(http.MethodGet, "/login", nil))
	second := httptest.NewRecorder()
	router.ServeHTTP(second, httptest.NewRequest(http.MethodGet, "/login", nil))
	a, b := first.Result().Cookies(), second.Result().Cookies()
	if len(a) != 1 || len(b) != 1 || a[0].Value == "" || a[0].Value == b[0].Value || !a[0].HttpOnly || a[0].Path != "/" {
		t.Fatal("state cookie must be random, HttpOnly and cover the gateway callback")
	}
	req := httptest.NewRequest(http.MethodGet, "/callback?code=x&state="+url.QueryEscape(b[0].Value), nil)
	req.AddCookie(a[0])
	result := httptest.NewRecorder()
	router.ServeHTTP(result, req)
	if result.Code != http.StatusBadRequest {
		t.Fatalf("got %d", result.Code)
	}
	if len(result.Result().Cookies()) == 0 || result.Result().Cookies()[0].MaxAge >= 0 {
		t.Fatal("state cookie was not cleared")
	}
}
