package handlers

import (
	"context"
	"net/http"
	"strings"

	"github.com/gin-gonic/gin"
	"github.com/vshengur/bookings.auth-service/repository"
	"github.com/vshengur/bookings.auth-service/utils"
)

type AccountStore interface {
	Active(context.Context, string, string, string, string, string, string) (bool, error)
}

type TokenHandler struct{ Accounts AccountStore }

func (h TokenHandler) Authenticate(c *gin.Context) {
	c.Header("Cache-Control", "no-store")
	token, ok := strings.CutPrefix(c.GetHeader("Authorization"), "Bearer ")
	if !ok {
		c.AbortWithStatus(401)
		return
	}
	claims, err := utils.ValidateJWT(token)
	if err != nil {
		c.AbortWithStatus(401)
		return
	}
	sub, _ := claims["sub"].(string)
	email, _ := claims["email"].(string)
	role, ok := claims["role"].(string)
	if !ok || email == "" {
		c.AbortWithStatus(401)
		return
	}
	job, phase := "", ""
	if id, internal := claims["erasure"]; internal {
		job, _ = id.(string)
		scope, _ := claims["scope"].(string)
		if c.FullPath() != "/validate-token" || job == "" || c.GetHeader("X-Erasure-Scope") != scope || (role != "" && role != "guest") {
			c.AbortWithStatus(401)
			return
		}
		switch scope {
		case "closure":
			phase = repository.Verify
		case "notification", "profile":
			phase = repository.Cleanup
		default:
			c.AbortWithStatus(401)
			return
		}
	}
	version, _ := claims["role_version"].(string)
	active, err := h.Accounts.Active(c.Request.Context(), sub, email, role, job, phase, version)
	if err != nil {
		c.AbortWithStatus(503)
		return
	}
	if !active {
		c.AbortWithStatus(401)
		return
	}
	c.Set("claims", map[string]any(claims))
}

func (h TokenHandler) ValidateToken(c *gin.Context) {
	c.JSON(http.StatusOK, gin.H{"message": "Token is valid", "claims": c.MustGet("claims")})
}
