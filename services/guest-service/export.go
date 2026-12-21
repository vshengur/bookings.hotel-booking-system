package main

import (
	"context"
	"encoding/json"
	"errors"
	"io"
	"net/http"
	"time"

	"github.com/gin-gonic/gin"
	"github.com/google/uuid"
	"gorm.io/gorm"
)

// Use explicit fields, so a new internal response field cannot silently become public.
type stayItem struct {
	RoomID         int64         `json:"roomId"`
	Adults         int           `json:"adults"`
	Children       int           `json:"children"`
	Nights         int           `json:"nights"`
	NightlyAmount  json.Number   `json:"nightlyAmount"`
	NightlyAmounts []json.Number `json:"nightlyAmounts,omitempty"`
	SubtotalAmount json.Number   `json:"subtotalAmount,omitempty"`
	Currency       string        `json:"currency"`
}
type stay struct {
	ID           uuid.UUID  `json:"id"`
	CheckInDate  string     `json:"checkInDate"`
	CheckOutDate string     `json:"checkOutDate"`
	Status       string     `json:"status"`
	CreatedAt    time.Time  `json:"createdAtUtc"`
	HoldMinutes  int        `json:"holdMinutes"`
	ConfirmedAt  *time.Time `json:"confirmedAtUtc"`
	CancelledAt  *time.Time `json:"cancelledAtUtc"`
	Items        []stayItem `json:"items"`
}
type payment struct {
	BookingID   uuid.UUID `json:"bookingId"`
	AmountMinor int64     `json:"amountMinor"`
	Currency    string    `json:"currency"`
	Status      string    `json:"status"`
	CreatedAt   time.Time `json:"createdAt"`
}
type notice struct {
	ID        uuid.UUID  `json:"id"`
	BookingID uuid.UUID  `json:"bookingId"`
	Status    string     `json:"status"`
	CheckIn   string     `json:"checkIn"`
	CheckOut  string     `json:"checkOut"`
	CreatedAt time.Time  `json:"createdAt"`
	ReadAt    *time.Time `json:"readAt"`
}
type staysExport struct {
	Owner    uuid.UUID
	Bookings []stay
	Payments []payment
}
type inboxExport struct {
	Owner         uuid.UUID
	EmailEnabled  *bool
	Notifications []notice
}

func (a *api) fetchExport(ctx context.Context, url, bearer string, target any) bool {
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, url, nil)
	if err != nil {
		return false
	}
	req.Header.Set("Authorization", bearer)
	resp, err := a.client.Do(req)
	if err != nil {
		return false
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		return false
	}
	input := &io.LimitedReader{R: resp.Body, N: 16 << 20}
	decoder := json.NewDecoder(input)
	return decoder.Decode(target) == nil && decoder.Decode(new(any)) == io.EOF && input.N > 0
}

func (a *api) export(c *gin.Context) {
	if c.Request.URL.RawQuery != "" {
		c.Status(400)
		return
	}
	owner := c.MustGet("owner").(uuid.UUID)
	claims := c.MustGet("identity").(identity)
	ctx, cancel := context.WithTimeout(c.Request.Context(), 12*time.Second)
	defer cancel()
	var profile *Guest
	guest, err := a.profiles.get(ctx, owner)
	if err == nil {
		profile = &guest
	} else if !errors.Is(err, gorm.ErrRecordNotFound) {
		c.Status(503)
		return
	}
	history, err := a.profiles.decisions(a.profiles.db.WithContext(ctx), owner, false)
	if err != nil {
		c.Status(503)
		return
	}
	var stays staysExport
	var inbox inboxExport
	bearer := c.GetHeader("Authorization")
	if !a.fetchExport(ctx, "http://bookings-service/internal/guests/me/bookings", bearer, &stays) ||
		stays.Owner != owner || stays.Bookings == nil || stays.Payments == nil ||
		!a.fetchExport(ctx, "http://notification-service:8080/internal/guests/me/notifications", bearer, &inbox) ||
		inbox.Owner != owner || inbox.EmailEnabled == nil || inbox.Notifications == nil {
		c.Status(503)
		return
	}
	c.Header("Content-Disposition", `attachment; filename="my-hotel-data.json"`)
	c.Header("X-Content-Type-Options", "nosniff")
	c.JSON(200, gin.H{
		"version": 1, "exportedAt": time.Now().UTC(),
		"account": gin.H{"id": owner, "email": claims.Email, "name": claims.Name, "role": claims.Role},
		"profile": profile, "bookings": stays.Bookings, "payments": stays.Payments,
		"roomOrderConsent": currentDecision(history), "consentHistory": history,
		"emailEnabled": *inbox.EmailEnabled, "notifications": inbox.Notifications,
	})
}
