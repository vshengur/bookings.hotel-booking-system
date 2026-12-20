package handlers

import (
	"bytes"
	"context"
	"encoding/json"
	"io"
	"net/http"
	"time"

	"github.com/gin-gonic/gin"
	"github.com/vshengur/bookings.auth-service/services"
)

type AccountHandler struct{ Erasure services.Erasure }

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
	status, code := h.Erasure.Start(ctx, claims["sub"].(string), claims["email"].(string), role, c.GetHeader("Authorization"))
	if status == 409 {
		c.JSON(status, gin.H{"code": code})
		return
	}
	c.Status(status)
}
