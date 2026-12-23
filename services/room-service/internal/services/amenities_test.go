package services

import (
	"strings"
	"testing"

	"github.com/vshengur/bookings.room-service/internal/models"
)

func TestAmenitiesForRoom(t *testing.T) {
	wifi := models.AmenityRequest{AmenityType: "basic", Name: "  Free   WiFi ", Description: "In room", IconURL: "https://example.invalid/wifi"}
	valid, err := amenitiesForRoom(9, []models.AmenityRequest{wifi})
	if err != nil || len(valid) != 1 || valid[0].Name != "Free WiFi" || valid[0].RoomID != 9 || valid[0].Description != wifi.Description {
		t.Fatalf("invalid normalization: %v %v", valid, err)
	}
	for _, bad := range [][]models.AmenityRequest{
		{wifi, {AmenityType: "basic", Name: "free wifi"}},
		{{Name: "  ", AmenityType: "basic"}}, {{Name: "TV"}}, {{Name: strings.Repeat("x", 201), AmenityType: "basic"}},
		{{Name: "TV", AmenityType: "basic", IconURL: "javascript:alert(1)"}}, make([]models.AmenityRequest, 33),
	} {
		if _, err = amenitiesForRoom(9, bad); err != models.ErrInvalidReservation {
			t.Fatal("invalid amenities accepted")
		}
	}
}
