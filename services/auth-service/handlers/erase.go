package handlers

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"io"
	"net/http"
	"time"

	"github.com/gin-gonic/gin"
	"github.com/vshengur/bookings.auth-service/repository"
)

type AccountHandler struct {
	Accounts AccountStore
	Client   *http.Client
}

var unavailable = errors.New("erasure unavailable")
var blocked = errors.New("erasure blocked")

// A retry repeats each step in the same order. Keep the account available
// until every service has acknowledged cleanup, even if a response was lost.
func (h AccountHandler) Erase(c *gin.Context) {
	claims := c.MustGet("claims").(map[string]any)
	role := claims["role"].(string)
	if role != "" && role != "guest" {
		c.Status(403)
		return
	}
	data, err := io.ReadAll(http.MaxBytesReader(c.Writer, c.Request.Body, 64))
	var confirmation struct {
		Confirm string `json:"confirm"`
	}
	decoder := json.NewDecoder(bytes.NewReader(data))
	decoder.DisallowUnknownFields()
	if err != nil || c.Request.URL.RawQuery != "" || c.ContentType() != "application/json" || decoder.Decode(&confirmation) != nil || confirmation.Confirm != "DELETE" || decoder.Decode(new(any)) != io.EOF {
		c.Status(400)
		return
	}
	ctx, cancel := context.WithTimeout(c.Request.Context(), 16*time.Second)
	defer cancel()
	code := ""
	err = h.Accounts.Erase(ctx, claims["sub"].(string), claims["email"].(string), role, func() error {
		for _, host := range []string{"bookings-service", "notification-service:8080", "guest-service:8080"} {
			req, err := http.NewRequestWithContext(ctx, http.MethodDelete, "http://"+host+"/internal/guests/me", nil)
			if err != nil {
				return err
			}
			req.Header.Set("Authorization", c.GetHeader("Authorization"))
			req.Header.Set("X-Confirm-Erasure", "DELETE")
			res, err := h.Client.Do(req)
			if err != nil {
				return err
			}
			defer res.Body.Close()
			if host == "bookings-service" && res.StatusCode == 409 {
				var reason struct{ Code string }
				if json.NewDecoder(io.LimitReader(res.Body, 512)).Decode(&reason) == nil && (reason.Code == "active_booking" || reason.Code == "unsettled_payment") {
					code = reason.Code
					return blocked
				}
			}
			if res.StatusCode != 204 {
				return unavailable
			}
		}
		return nil
	})
	switch {
	case errors.Is(err, blocked):
		c.JSON(409, gin.H{"code": code})
	case errors.Is(err, repository.ErrAccountChanged):
		c.Status(401)
	case err != nil:
		c.Status(503)
	default:
		c.Status(204)
	}
}
