package services

import (
	"encoding/json"
	"errors"
	"fmt"
	"math"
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

func propertyDetails(p models.PropertyFields) (*models.Hotel, error) {
	h := &models.Hotel{Name: strings.TrimSpace(p.Name), PropertyType: p.PropertyType,
		Country: strings.TrimSpace(p.Country), City: strings.TrimSpace(p.City), Address: strings.TrimSpace(p.Address)}
	if h.Name == "" || h.Country == "" || h.City == "" || h.Address == "" {
		return nil, models.ErrInvalidReservation
	}
	return h, nil
}

func validGallery(photos []models.GalleryPhoto) bool {
	seen := make(map[string]bool)
	for i := range photos {
		p := &photos[i]
		p.URL, p.Title = strings.TrimSpace(p.URL), strings.TrimSpace(p.Title)
		if !validPhoto(p.URL) || seen[p.URL] {
			return false
		}
		seen[p.URL] = true
	}
	return true
}

func (s *roomService) EditProperty(id int64, input *models.PropertyEdit) error {
	h, err := propertyDetails(input.PropertyFields)
	if err != nil || !validGallery(input.Photos) {
		return models.ErrInvalidReservation
	}
	h.ID, h.UpdatedAt = id, input.UpdatedAt
	for i, p := range input.Photos {
		if p.Description != "" {
			return models.ErrInvalidReservation
		}
		h.Images = append(h.Images, models.HotelImage{HotelID: id, URL: p.URL, Title: p.Title, IsPrimary: i == 0, SortOrder: i})
	}
	return s.repo.EditProperty(h)
}

func (s *roomService) EditUnit(id int64, input *models.UnitEdit) error {
	r := &models.Room{ID: id, UpdatedAt: input.UpdatedAt, RoomNumber: strings.TrimSpace(input.RoomNumber),
		RoomType: strings.TrimSpace(input.RoomType), Capacity: input.Capacity, Size: input.Size, BedType: strings.TrimSpace(input.BedType)}
	if input.Floor == nil || input.Description == nil || r.RoomType == "" || r.RoomNumber == "" || r.BedType == "" ||
		math.Round(r.Size*100)/100 != r.Size || !validGallery(input.Photos) {
		return models.ErrInvalidReservation
	}
	amenities, err := amenitiesForRoom(id, input.Amenities)
	if err != nil {
		return err
	}
	r.Amenities = amenities
	r.Floor, r.Description = *input.Floor, strings.TrimSpace(*input.Description)
	for i, p := range input.Photos {
		r.Images = append(r.Images, models.RoomImage{RoomID: id, URL: p.URL, Title: p.Title, Description: p.Description, IsPrimary: i == 0, SortOrder: i})
	}
	return s.repo.EditUnit(r)
}

func (s *roomService) CreateDraft(req *models.DraftRequest) (*models.Room, error) {
	if (req.Property == nil) != (req.HotelID > 0) || req.Room == nil {
		return nil, models.ErrInvalidReservation
	}
	var property *models.Hotel
	if p := req.Property; p != nil {
		var err error
		property, err = propertyDetails(p.PropertyFields)
		if err != nil {
			return nil, err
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
		len(r.Images) > 1 || (len(r.Images) > 0 && (!validPhoto(r.Images[0].URL) || len(r.Images[0].URL) > 1000)) {
		return nil, models.ErrInvalidReservation
	}
	room, err := newRoom(&models.CreateRoomRequest{HotelID: req.HotelID, RoomFields: *r})
	if err != nil {
		return nil, err
	}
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
	if err := s.repo.AllowRate(id); err != nil {
		return err
	}
	if err := checkPublishedRate(id); err != nil {
		return err
	}
	return s.repo.Publish(id)
}
func (s *roomService) ForManager(subject string) RoomService {
	return NewRoomService(s.repo.ForManager(subject))
}
func (s *roomService) AllowRate(id int64) error            { return s.repo.AllowRate(id) }
func (s *roomService) Managers(id int64) ([]string, error) { return s.repo.Managers(id) }
func (s *roomService) SetManager(id int64, subject string, grant bool, check func() error) error {
	return s.repo.SetManager(id, subject, grant, check)
}
func (s *roomService) AssignedProperties(subject string) ([]int64, error) {
	return s.repo.AssignedProperties(subject)
}

func (s *roomService) RateUnits(ids []int64) ([]models.RateUnit, error) {
	return s.repo.RateUnits(ids)
}
