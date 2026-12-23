package handlers

import (
	"encoding/json"
	"errors"
	"io"
	"net/http"
	"sync"
	"time"

	"github.com/gin-gonic/gin"
	"github.com/vshengur/bookings.auth-service/services"
	"github.com/vshengur/bookings.auth-service/utils"
)

type StaffHandler struct {
	Login    services.StaffLogin
	mu       sync.Mutex
	attempts []time.Time
	active   int
}

// Ограничиваем число дорогих проверок на экземпляр Auth независимо от заголовков прокси.
func (h *StaffHandler) acquire() bool {
	h.mu.Lock()
	defer h.mu.Unlock()
	now := time.Now()
	for len(h.attempts) > 0 && now.Sub(h.attempts[0]) >= time.Minute {
		h.attempts = h.attempts[1:]
	}
	if len(h.attempts) >= 20 || h.active >= 2 {
		return false
	}
	h.attempts = append(h.attempts, now)
	h.active++
	return true
}

func (h *StaffHandler) SignIn(c *gin.Context) {
	c.Header("Cache-Control", "no-store")
	var input struct{ Email, Password string }
	d := json.NewDecoder(http.MaxBytesReader(c.Writer, c.Request.Body, 1024))
	d.DisallowUnknownFields()
	if c.ContentType() != "application/json" || d.Decode(&input) != nil || d.Decode(new(any)) != io.EOF {
		c.Status(400)
		return
	}
	if !h.acquire() {
		c.Header("Retry-After", "60")
		c.Status(429)
		return
	}
	defer func() { h.mu.Lock(); h.active--; h.mu.Unlock() }()
	user, err := h.Login.Verify(input.Email, input.Password)
	if errors.Is(err, services.ErrBadLogin) {
		c.Status(401)
		return
	}
	if err != nil {
		c.Status(503)
		return
	}
	token, err := utils.GenerateJWT(user)
	if err != nil {
		c.Status(503)
		return
	}
	c.JSON(200, gin.H{"token": token})
}
