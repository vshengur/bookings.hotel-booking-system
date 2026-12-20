package services

import (
	"encoding/json"
	"errors"
	"fmt"
	"net/http"
	"net/url"
	"strings"
	"time"
	"unicode/utf8"

	"github.com/vshengur/bookings.room-service/internal/models"
)

func (s *roomService) Catalogue() (*models.Catalogue, error) { return s.repo.Catalogue() }

func validPhoto(raw string) bool {
	u, err := url.Parse(raw)
	return err == nil && u.Scheme == "https" && u.Hostname() != "" && u.User == nil
}

func (s *roomService) CreateDraft(req *models.DraftRequest) (*models.Room, error) {
	if (req.Property == nil) != (req.HotelID > 0) || req.Room == nil {
		return nil, models.ErrInvalidReservation
	}
	var property *models.Hotel
	if p := req.Property; p != nil {
		property = &models.Hotel{Name: strings.TrimSpace(p.Name), PropertyType: p.PropertyType,
			Country: strings.TrimSpace(p.Country), City: strings.TrimSpace(p.City), Address: strings.TrimSpace(p.Address)}
		if property.Name == "" || property.Country == "" || property.City == "" || property.Address == "" {
			return nil, models.ErrInvalidReservation
		}
		if p.Photo != "" {
			if !validPhoto(p.Photo) {
				return nil, models.ErrInvalidReservation
			}
			property.Images = []models.HotelImage{{URL: p.Photo, Title: property.Name, IsPrimary: true}}
		}
	}
	r := req.Room
	r.RoomNumber, r.RoomType = strings.TrimSpace(r.RoomNumber), strings.TrimSpace(r.RoomType)
	if r.RoomNumber == "" || r.RoomType == "" || utf8.RuneCountInString(r.RoomType) > 50 || r.Size <= 0 || r.Size > 99999999 ||
		len(r.Amenities) > 0 || len(r.Images) > 1 || (len(r.Images) > 0 && (!validPhoto(r.Images[0].URL) || len(r.Images[0].URL) > 1000)) {
		return nil, models.ErrInvalidReservation
	}
	room := newRoom(&models.CreateRoomRequest{HotelID: req.HotelID, RoomFields: *r})
	if err := s.repo.CreateDraft(property, room); err != nil {
		return nil, err
	}
	return room, nil
}

var ErrPricingUnavailable = errors.New("pricing unavailable")

func checkPublishedRate(id int64) error {
	client := http.Client{Timeout: 4 * time.Second}
	resp, err := client.Get(fmt.Sprintf("http://pricing-service:5003/api/pricing/room/%d", id))
	if err != nil {
		return ErrPricingUnavailable
	}
	defer resp.Body.Close()
	if resp.StatusCode == http.StatusNotFound {
		return models.ErrReservationConflict
	}
	var rate struct {
		RoomID    int64
		BasePrice float64
		IsActive  bool
		Currency  string
	}
	if resp.StatusCode != http.StatusOK || json.NewDecoder(resp.Body).Decode(&rate) != nil {
		return ErrPricingUnavailable
	}
	if rate.RoomID != id || !rate.IsActive || rate.BasePrice <= 0 || len(rate.Currency) != 3 {
		return models.ErrReservationConflict
	}
	return nil
}

func (s *roomService) Publish(id int64) error {
	if err := checkPublishedRate(id); err != nil {
		return err
	}
	return s.repo.Publish(id)
}
