package services

import (
	"strings"
	"unicode/utf8"

	"github.com/vshengur/bookings.room-service/internal/models"
)

func amenitiesForRoom(id int64, input []models.AmenityRequest) ([]models.RoomAmenity, error) {
	if input == nil {
		return nil, nil
	}
	if len(input) > 32 {
		return nil, models.ErrInvalidReservation
	}
	result := make([]models.RoomAmenity, 0, len(input))
	seen := make(map[string]bool)
	for _, a := range input {
		name := strings.Join(strings.Fields(a.Name), " ")
		key := strings.ToLower(name)
		kind := strings.TrimSpace(a.AmenityType)
		if key == "" || seen[key] || utf8.RuneCountInString(name) > 200 ||
			kind == "" || utf8.RuneCountInString(kind) > 100 || utf8.RuneCountInString(a.Description) > 1000 ||
			(a.IconURL != "" && (len(a.IconURL) > 500 || !validPhoto(a.IconURL))) ||
			strings.ContainsRune(name+kind+a.Description+a.IconURL, 0) {
			return nil, models.ErrInvalidReservation
		}
		seen[key] = true
		result = append(result, models.RoomAmenity{RoomID: id, Name: name, AmenityType: kind, Description: a.Description, IconURL: a.IconURL})
	}
	return result, nil
}
