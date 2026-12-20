package main

import (
	"context"
	"crypto/subtle"
	"encoding/json"
	"errors"
	"io"
	"net/http"
	"strings"
	"time"

	"github.com/gin-gonic/gin"
	"github.com/google/uuid"
	"github.com/prometheus/client_golang/prometheus"
	"github.com/prometheus/client_golang/prometheus/promhttp"
	guestv1 "github.com/vshengur/bookings.guest-service/gen/guest/v1"
	"google.golang.org/grpc/codes"
	"google.golang.org/grpc/metadata"
	"google.golang.org/grpc/status"
	"gorm.io/gorm"
)

type identity struct {
	Name    string `json:"name"`
	Subject string `json:"sub"`
	Email   string `json:"email"`
	Expires int64  `json:"exp"`
	Role    string `json:"role"`
}

type api struct {
	guestv1.UnimplementedGuestServiceServer
	profiles   store
	authURL    string
	client     *http.Client
	serviceKey string
}

func (a *api) authenticate(c *gin.Context) {
	bearer := c.GetHeader("Authorization")
	if !strings.HasPrefix(bearer, "Bearer ") || len(bearer) <= 7 {
		c.AbortWithStatus(401)
		return
	}
	req, err := http.NewRequestWithContext(c.Request.Context(), http.MethodGet, a.authURL, nil)
	if err != nil {
		c.AbortWithStatus(503)
		return
	}
	req.Header.Set("Authorization", bearer)
	if c.Request.Method == http.MethodDelete && c.FullPath() == "/internal/guests/me" {
		req.Header.Set("X-Erasure-Scope", "profile")
	}
	resp, err := a.client.Do(req)
	if err != nil {
		c.AbortWithStatus(503)
		return
	}
	defer resp.Body.Close()
	if resp.StatusCode == 401 || resp.StatusCode == 403 {
		c.AbortWithStatus(401)
		return
	}
	if resp.StatusCode != 200 {
		c.AbortWithStatus(503)
		return
	}
	var data struct {
		Claims identity `json:"claims"`
	}
	if json.NewDecoder(io.LimitReader(resp.Body, 16384)).Decode(&data) != nil {
		c.AbortWithStatus(401)
		return
	}
	id, err := uuid.Parse(data.Claims.Subject)
	if err != nil || id == uuid.Nil || data.Claims.Expires <= time.Now().Unix() || !validEmail(data.Claims.Email) {
		c.AbortWithStatus(401)
		return
	}
	c.Set("owner", id)
	c.Set("identity", data.Claims)
}

func respond(c *gin.Context, guest Guest, err error, success int) {
	switch {
	case errors.Is(err, gorm.ErrRecordNotFound):
		c.Status(404)
	case errors.Is(err, closed):
		c.Status(410)
	case errors.Is(err, conflict):
		c.Status(409)
	case err != nil:
		c.Status(503)
	default:
		c.JSON(success, guest)
	}
}

func (a *api) read(c *gin.Context) {
	id := c.MustGet("owner").(uuid.UUID)
	if raw := c.Param("id"); raw != "" {
		if c.MustGet("identity").(identity).Role != "admin" {
			c.Status(403)
			return
		}
		parsed, err := uuid.Parse(raw)
		if err != nil || parsed == uuid.Nil {
			c.Status(400)
			return
		}
		id = parsed
	}
	guest, err := a.profiles.get(c.Request.Context(), id)
	respond(c, guest, err, 200)
}

func (a *api) write(c *gin.Context) {
	var profile Profile
	decoder := json.NewDecoder(http.MaxBytesReader(c.Writer, c.Request.Body, 16384))
	decoder.DisallowUnknownFields()
	if decoder.Decode(&profile) != nil || decoder.Decode(new(any)) != io.EOF || !profile.validate(time.Now().UTC()) {
		c.Status(400)
		return
	}
	g := Guest{ID: c.MustGet("owner").(uuid.UUID), Email: c.MustGet("identity").(identity).Email, Profile: profile}
	if c.Request.Method == http.MethodPost {
		err := a.profiles.create(c.Request.Context(), &g)
		respond(c, g, err, 201)
	} else {
		err := a.profiles.update(c.Request.Context(), &g)
		respond(c, g, err, 200)
	}
}

func (a *api) router() *gin.Engine {
	router := gin.New()
	registry := prometheus.NewRegistry()
	requests := prometheus.NewCounterVec(prometheus.CounterOpts{Name: "guest_http_requests_total", Help: "Completed requests by route and status."}, []string{"route", "method", "status"})
	registry.MustRegister(requests)
	router.GET("/health", func(c *gin.Context) {
		ctx, cancel := context.WithTimeout(c.Request.Context(), 2*time.Second)
		defer cancel()
		if a.profiles.db.WithContext(ctx).Exec("SELECT 1 FROM guests LIMIT 1").Error != nil {
			c.Status(503)
			return
		}
		c.Status(200)
	})
	router.GET("/metrics", gin.WrapH(promhttp.HandlerFor(registry, promhttp.HandlerOpts{})))
	group := router.Group("/api/guests", func(c *gin.Context) {
		c.Header("Cache-Control", "no-store")
		c.Next()
		requests.WithLabelValues(c.FullPath(), c.Request.Method, http.StatusText(c.Writer.Status())).Inc()
	}, a.authenticate)
	router.DELETE("/internal/guests/me", a.authenticate, func(c *gin.Context) {
		c.Header("Cache-Control", "no-store")
		role := c.MustGet("identity").(identity).Role
		if role != "" && role != "guest" {
			c.Status(403)
			return
		}
		if c.Request.URL.RawQuery != "" || c.GetHeader("X-Confirm-Erasure") != "DELETE" {
			c.Status(400)
			return
		}
		if err := a.profiles.erase(c.Request.Context(), c.MustGet("owner").(uuid.UUID)); err != nil {
			c.Status(503)
			return
		}
		c.Status(204)
	})
	group.POST("", a.write)
	group.GET("/me", a.read)
	group.GET("/me/export", a.export)
	group.GET("/me/consents/room-order", a.roomOrder)
	group.PUT("/me/consents/room-order", a.roomOrder)
	group.PUT("/me", a.write)
	group.GET("/:id", a.read)
	return router
}

func (a *api) GetGuestEmail(ctx context.Context, req *guestv1.GetGuestEmailRequest) (*guestv1.GetGuestEmailResponse, error) {
	keys := metadata.ValueFromIncomingContext(ctx, "x-service-key")
	if len(keys) != 1 || len(a.serviceKey) < 32 || subtle.ConstantTimeCompare([]byte(keys[0]), []byte(a.serviceKey)) != 1 {
		return nil, status.Error(codes.Unauthenticated, "service authentication required")
	}
	id, err := uuid.Parse(req.GetGuestId())
	if err != nil || id == uuid.Nil {
		return nil, status.Error(codes.InvalidArgument, "invalid guest id")
	}
	guest, err := a.profiles.get(ctx, id)
	if errors.Is(err, gorm.ErrRecordNotFound) {
		return nil, status.Error(codes.NotFound, "guest not found")
	}
	if err != nil {
		return nil, status.Error(codes.Unavailable, "profile store unavailable")
	}
	return &guestv1.GetGuestEmailResponse{Email: guest.Email}, nil
}
