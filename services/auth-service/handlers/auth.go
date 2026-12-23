package handlers

import (
	"crypto/rand"
	"crypto/subtle"
	"encoding/base64"
	"errors"
	"io"
	"net/http"
	"strings"

	"github.com/gin-gonic/gin"
	"github.com/vshengur/bookings.auth-service/config"
	"github.com/vshengur/bookings.auth-service/repository"
	"github.com/vshengur/bookings.auth-service/services"
	"github.com/vshengur/bookings.auth-service/utils"
)

type AuthHandler struct {
	AuthService *services.AuthService
	UserRepo    repository.UserRepository
}

// Генерация ссылки для авторизации
func (h *AuthHandler) Login(c *gin.Context) {
	stateBytes := make([]byte, 32)
	if _, err := io.ReadFull(rand.Reader, stateBytes); err != nil {
		c.JSON(http.StatusInternalServerError, gin.H{"error": "Unable to start authentication"})
		return
	}
	state := base64.RawURLEncoding.EncodeToString(stateBytes)
	http.SetCookie(c.Writer, &http.Cookie{Name: "oauth_state", Value: state, Path: "/", MaxAge: 600, HttpOnly: true, Secure: c.Request.TLS != nil || (config.AppConfig != nil && strings.HasPrefix(config.AppConfig.GoogleRedirectURL, "https://")), SameSite: http.SameSiteLaxMode})
	authURL := h.AuthService.GenerateAuthURL(state)
	c.JSON(http.StatusOK, gin.H{"auth_url": authURL})
}

func (h *AuthHandler) GoogleCallback(c *gin.Context) {
	cookie, err := c.Request.Cookie("oauth_state")
	http.SetCookie(c.Writer, &http.Cookie{Name: "oauth_state", Path: "/", MaxAge: -1, HttpOnly: true, Secure: c.Request.TLS != nil || (config.AppConfig != nil && strings.HasPrefix(config.AppConfig.GoogleRedirectURL, "https://")), SameSite: http.SameSiteLaxMode})
	state := c.Query("state")
	if err != nil || state == "" || subtle.ConstantTimeCompare([]byte(cookie.Value), []byte(state)) != 1 {
		c.JSON(http.StatusBadRequest, gin.H{"error": "Invalid OAuth state"})
		return
	}
	code := c.Query("code")
	if code == "" {
		c.JSON(http.StatusBadRequest, gin.H{"error": "Invalid code"})
		return
	}

	user, err := h.AuthService.HandleGoogleCallback(code)
	if err != nil {
		c.JSON(http.StatusInternalServerError, gin.H{"error": err.Error()})
		return
	}

	dbUser, err := h.UserRepo.FindOrCreate(user)
	if errors.Is(err, repository.ErrStaffAccount) {
		c.Status(403)
		return
	}
	if errors.Is(err, repository.ErrPending) {
		c.JSON(http.StatusConflict, gin.H{"error": "Account deletion in progress"})
		return
	}
	if err != nil {
		c.JSON(http.StatusInternalServerError, gin.H{"error": "Unable to save user"})
		return
	}
	token, err := utils.GenerateJWT(dbUser)
	if err != nil {
		c.JSON(http.StatusInternalServerError, gin.H{"error": "Failed to generate token"})
		return
	}

	frontendURL := config.AppConfig.FrontendURL
	if frontendURL == "" {
		frontendURL = "http://localhost:5173"
	}
	c.Redirect(http.StatusFound, frontendURL+"?token="+token)
}
