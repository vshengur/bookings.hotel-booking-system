package services

import (
	"errors"
	"testing"
	"time"

	"github.com/vshengur/bookings.room-service/internal/models"
)

func TestHoldDeadline(t *testing.T) {
	now := time.Date(2030, 1, 1, 10, 0, 0, 0, time.UTC)
	legacy, err := holdDeadline(nil, now)
	if err != nil || !legacy.Equal(now.Add(15*time.Minute)) {
		t.Fatal("legacy default changed")
	}
	until := now.Add(7 * time.Minute).In(time.FixedZone("east", 7200))
	actual, err := holdDeadline(&until, now.Add(3*time.Second))
	if err != nil || !actual.Equal(until) || actual.Location() != time.UTC {
		t.Fatal("deadline changed in transit")
	}
	for _, bad := range []time.Time{now, now.Add(-time.Second), now.Add(25 * time.Hour)} {
		if _, err := holdDeadline(&bad, now); !errors.Is(err, models.ErrInvalidReservation) {
			t.Fatal("invalid deadline accepted")
		}
	}
}
