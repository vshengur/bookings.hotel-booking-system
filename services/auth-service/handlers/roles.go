package handlers

import (
	"encoding/json"
	"errors"
	"github.com/gin-gonic/gin"
	"github.com/google/uuid"
	"github.com/vshengur/bookings.auth-service/repository"
	"io"
	"net/http"
)

type RoleHandler struct {
	Accounts repository.Accounts
	Client   *http.Client
}

func (h RoleHandler) List(c *gin.Context) {
	users, err := h.Accounts.RoleCandidates(c.Request.Context())
	if err != nil {
		userRepositoryError(c, err)
		return
	}
	out := make([]gin.H, 0, len(users))
	for _, u := range users {
		if u.Role == "" {
			u.Role = "guest"
		}
		out = append(out, gin.H{"id": u.UserID, "name": u.FullName, "email": u.Email, "role": u.Role, "version": u.RoleVersion})
	}
	c.JSON(200, out)
}

func (h RoleHandler) Change(c *gin.Context) {
	var change struct {
		Role    string  `json:"role"`
		Version *string `json:"version"`
	}
	id, err := uuid.Parse(c.Param("subject"))
	d := json.NewDecoder(http.MaxBytesReader(c.Writer, c.Request.Body, 1024))
	d.DisallowUnknownFields()
	if err != nil || id == uuid.Nil || c.ContentType() != "application/json" || d.Decode(&change) != nil || d.Decode(new(any)) != io.EOF ||
		change.Version == nil || (change.Role != "guest" && change.Role != "manager") {
		c.Status(400)
		return
	}
	if c.MustGet("claims").(map[string]any)["sub"] == id.String() {
		c.Status(403)
		return
	}
	unavailable := errors.New("room unavailable")
	assigned := errors.New("properties still assigned")
	ctx := c.Request.Context()
	err = h.Accounts.ChangeRole(ctx, id.String(), *change.Version, change.Role, func() error {
		req, err := http.NewRequestWithContext(ctx, "GET", "http://room-service:8083/api/rooms/catalogue/managers/"+id.String()+"/properties", nil)
		if err != nil {
			return unavailable
		}
		req.Header.Set("Authorization", c.GetHeader("Authorization"))
		response, err := h.Client.Do(req)
		if err != nil {
			return unavailable
		}
		defer response.Body.Close()
		var ids []int64
		if response.StatusCode != 200 || json.NewDecoder(response.Body).Decode(&ids) != nil || ids == nil {
			return unavailable
		}
		if len(ids) != 0 {
			return assigned
		}
		return nil
	})
	switch {
	case err == nil:
		c.Status(204)
	case errors.Is(err, assigned):
		c.JSON(409, gin.H{"code": "properties_assigned"})
	case errors.Is(err, repository.ErrAccountChanged):
		c.JSON(409, gin.H{"code": "role_changed"})
	case errors.Is(err, unavailable):
		c.Status(503)
	default:
		userRepositoryError(c, err)
	}
}
