package handlers

import (
	"encoding/json"
	"errors"
	"io"
	"net/http"
	"strconv"

	"github.com/gin-gonic/gin"
	"github.com/gin-gonic/gin/binding"
	"github.com/vshengur/bookings.room-service/internal/models"
	"github.com/vshengur/bookings.room-service/internal/services"
	"gorm.io/gorm"
)

func catalogueError(c *gin.Context, err error) {
	switch {
	case errors.Is(err, models.ErrStaleListing):
		c.Status(http.StatusPreconditionFailed)
	case errors.Is(err, models.ErrBookedListing):
		c.JSON(409, gin.H{"code": "active_stay"})
	case errors.Is(err, models.ErrInvalidReservation):
		c.Status(400)
	case errors.Is(err, gorm.ErrRecordNotFound):
		c.Status(404)
	case errors.Is(err, models.ErrReservationConflict):
		c.Status(409)
	case errors.Is(err, services.ErrPricingUnavailable):
		c.Status(503)
	default:
		c.Status(500)
	}
}

func saveCatalogueChange[T any](c *gin.Context, edit func(int64, *T) error) {
	id, err := strconv.ParseInt(c.Param("id"), 10, 64)
	var input T
	decoder := json.NewDecoder(http.MaxBytesReader(c.Writer, c.Request.Body, 192<<10))
	decoder.DisallowUnknownFields()
	if err != nil || id < 1 || c.ContentType() != "application/json" || decoder.Decode(&input) != nil ||
		decoder.Decode(new(any)) != io.EOF || binding.Validator.ValidateStruct(&input) != nil {
		c.Status(400)
		return
	}
	if err := edit(id, &input); err != nil {
		catalogueError(c, err)
		return
	}
	c.Status(204)
}

func (h *RoomHandler) EditProperty(c *gin.Context) {
	saveCatalogueChange(c, catalogueService(c).EditProperty)
}
func (h *RoomHandler) EditUnit(c *gin.Context) { saveCatalogueChange(c, catalogueService(c).EditUnit) }
func (h *RoomHandler) BlockDates(c *gin.Context) {
	saveCatalogueChange(c, catalogueService(c).BlockDates)
}

func (h *RoomHandler) Occupancy(c *gin.Context) {
	c.Header("Cache-Control", "no-store")
	id, err := strconv.ParseInt(c.Param("id"), 10, 64)
	if err != nil || id < 1 {
		c.Status(400)
		return
	}
	rows, err := catalogueService(c).Occupancy(id, models.DateRange{Start: c.Query("start"), End: c.Query("end")})
	if err != nil {
		catalogueError(c, err)
		return
	}
	c.JSON(200, rows)
}

func (h *RoomHandler) Calendar(c *gin.Context) {
	c.Header("Cache-Control", "no-store")
	roomID, err := strconv.ParseInt(c.Param("id"), 10, 64)
	if err != nil || roomID <= 0 {
		c.Status(400)
		return
	}
	periods, err := catalogueService(c).Calendar(roomID)
	if err != nil {
		catalogueError(c, err)
		return
	}
	c.JSON(200, periods)
}

func (h *RoomHandler) ReopenDates(c *gin.Context) {
	roomID, err := strconv.ParseInt(c.Param("id"), 10, 64)
	blockID, blockErr := strconv.ParseInt(c.Param("block"), 10, 64)
	if err != nil || blockErr != nil || roomID <= 0 || blockID <= 0 {
		c.Status(400)
		return
	}
	if err = catalogueService(c).ReopenDates(roomID, blockID); err != nil {
		catalogueError(c, err)
		return
	}
	c.Status(204)
}

func (h *RoomHandler) Catalogue(c *gin.Context) {
	c.Header("Cache-Control", "no-store")
	data, err := catalogueService(c).Catalogue()
	if err != nil {
		catalogueError(c, err)
		return
	}
	c.JSON(200, data)
}

func (h *RoomHandler) CreateDraft(c *gin.Context) {
	var req models.DraftRequest
	c.Request.Body = http.MaxBytesReader(c.Writer, c.Request.Body, 32<<10)
	if c.ShouldBindJSON(&req) != nil {
		c.Status(400)
		return
	}
	if c.GetBool("manager") && (req.Property != nil || req.HotelID < 1) {
		c.Status(403)
		return
	}
	room, err := catalogueService(c).CreateDraft(&req)
	if err != nil {
		catalogueError(c, err)
		return
	}
	c.JSON(201, room)
}

func (h *RoomHandler) Publish(c *gin.Context) {
	id, err := strconv.ParseInt(c.Param("id"), 10, 64)
	if err != nil || id <= 0 {
		c.Status(400)
		return
	}
	if err = catalogueService(c).Publish(id); err != nil {
		catalogueError(c, err)
		return
	}
	c.Status(204)
}
