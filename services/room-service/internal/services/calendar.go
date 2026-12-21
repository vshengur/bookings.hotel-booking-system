package services

import (
	"time"

	"github.com/vshengur/bookings.room-service/internal/models"
)

func (s *roomService) Calendar(roomID int64) ([]models.CalendarPeriod, error) {
	rows, err := s.repo.Calendar(roomID, time.Now().UTC().Truncate(24*time.Hour))
	if err != nil {
		return nil, err
	}
	periods := make([]models.CalendarPeriod, 0, len(rows))
	for _, row := range rows {
		p := models.CalendarPeriod{Status: "booked", DateRange: models.DateRange{Start: row.CheckInDate.UTC().Format(time.DateOnly), End: row.CheckOutDate.UTC().Format(time.DateOnly)}}
		switch {
		case row.Status == models.AvailabilityStatusBlocked:
			p.Status, p.BlockID = "blocked", row.ID
		case row.Status == models.AvailabilityStatusReserved && row.ReservedUntil != nil:
			p.Status = "held"
		}
		periods = append(periods, p)
	}
	return periods, nil
}

func (s *roomService) BlockDates(roomID int64, period *models.DateRange) error {
	start, err := time.Parse(time.DateOnly, period.Start)
	end, endErr := time.Parse(time.DateOnly, period.End)
	if err != nil || endErr != nil || start.Before(time.Now().UTC().Truncate(24*time.Hour)) || !end.After(start) {
		return models.ErrInvalidReservation
	}
	return s.repo.BlockDates(roomID, start, end)
}

func (s *roomService) ReopenDates(roomID, blockID int64) error {
	return s.repo.ReopenDates(roomID, blockID)
}
