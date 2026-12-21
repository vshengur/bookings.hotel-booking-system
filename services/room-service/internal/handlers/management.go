package handlers

import (
	"encoding/json"
	"errors"
	"gorm.io/gorm"
	"net/http"
	"strconv"
	"time"

	"github.com/gin-gonic/gin"
	"github.com/vshengur/bookings.room-service/internal/services"
)

var catalogueAuth = &http.Client{Timeout: 3 * time.Second, CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse }}

func authRequest(c *gin.Context, path string) (*http.Response, error) {
	req, err := http.NewRequestWithContext(c.Request.Context(), "GET", "http://auth-service:8080"+path, nil)
	if err != nil {
		return nil, err
	}
	req.Header.Set("Authorization", c.GetHeader("Authorization"))
	return catalogueAuth.Do(req)
}

func (h *RoomHandler) CatalogueAccess(c *gin.Context) {
	c.Header("Cache-Control", "no-store")
	resp, err := authRequest(c, "/validate-catalogue")
	if err != nil {
		c.AbortWithStatus(503)
		return
	}
	defer resp.Body.Close()
	if resp.StatusCode == 401 || resp.StatusCode == 403 {
		c.AbortWithStatus(403)
		return
	}
	var identity struct{ Sub, Role string }
	if resp.StatusCode != 200 || json.NewDecoder(resp.Body).Decode(&identity) != nil || identity.Sub == "" {
		c.AbortWithStatus(503)
		return
	}
	switch identity.Role {
	case "admin":
		c.Set("catalogue", h.service)
	case "manager":
		c.Set("manager", true)
		c.Set("catalogue", h.service.ForManager(identity.Sub))
	default:
		c.AbortWithStatus(403)
	}
}

func catalogueService(c *gin.Context) services.RoomService {
	return c.MustGet("catalogue").(services.RoomService)
}

func (h *RoomHandler) RateAccess(c *gin.Context) {
	id, err := strconv.ParseInt(c.Param("id"), 10, 64)
	if err != nil || id < 1 {
		c.Status(400)
		return
	}
	if err := catalogueService(c).AllowRate(id); err != nil {
		catalogueError(c, err)
		return
	}
	c.Status(204)
}

func (h *RoomHandler) Managers(c *gin.Context) {
	c.Header("Cache-Control", "no-store")
	id, err := strconv.ParseInt(c.Param("id"), 10, 64)
	if err != nil || id < 1 {
		c.Status(400)
		return
	}
	ids, err := h.service.Managers(id)
	if err != nil {
		catalogueError(c, err)
		return
	}
	c.JSON(200, ids)
}

func (h *RoomHandler) RateUnits(c *gin.Context) {
	var ids []int64
	c.Request.Body = http.MaxBytesReader(c.Writer, c.Request.Body, 4096)
	if c.ShouldBindJSON(&ids) != nil || len(ids) < 1 || len(ids) > 100 {
		c.Status(400)
		return
	}
	units, err := catalogueService(c).RateUnits(ids)
	if err != nil {
		catalogueError(c, err)
		return
	}
	c.JSON(200, units)
}

func (h *RoomHandler) SetManager(c *gin.Context) {
	var path struct {
		ID      int64  `uri:"id" binding:"required,min=1"`
		Subject string `uri:"subject" binding:"required,uuid"`
	}
	if c.ShouldBindUri(&path) != nil {
		c.Status(400)
		return
	}
	grant := c.Request.Method == http.MethodPut
	unavailable := errors.New("auth unavailable")
	check := func() error {
		resp, err := authRequest(c, "/managers/"+path.Subject)
		if err != nil {
			return unavailable
		}
		defer resp.Body.Close()
		if resp.StatusCode == 404 {
			return gorm.ErrRecordNotFound
		}
		if resp.StatusCode != 204 {
			return unavailable
		}
		return nil
	}
	if err := h.service.SetManager(path.ID, path.Subject, grant, check); err != nil {
		if errors.Is(err, unavailable) {
			c.Status(503)
			return
		}
		catalogueError(c, err)
		return
	}
	c.Status(204)
}

func (h *RoomHandler) AssignedProperties(c *gin.Context) {
	c.Header("Cache-Control", "no-store")
	var path struct {
		Subject string `uri:"subject" binding:"required,uuid"`
	}
	if c.ShouldBindUri(&path) != nil {
		c.Status(400)
		return
	}
	ids, err := h.service.AssignedProperties(path.Subject)
	if err != nil {
		catalogueError(c, err)
		return
	}
	c.JSON(200, ids)
}
