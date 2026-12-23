package repository

import (
	"database/sql"
	"time"

	"github.com/vshengur/bookings.room-service/internal/models"
	"gorm.io/gorm"
	"gorm.io/gorm/clause"
)

// A checkout on the first closed night and an arrival on the reopening date are both valid.
func unavailable(db *gorm.DB, now time.Time) *gorm.DB {
	return db.Model(&models.RoomAvailability{}).
		Where("status IN ?", []string{models.AvailabilityStatusReserved, models.AvailabilityStatusOccupied, models.AvailabilityStatusBlocked}).
		Where("reserved_until IS NULL OR reserved_until > ?", now)
}

func conflicts(db *gorm.DB, start, end, now time.Time) *gorm.DB {
	return unavailable(db, now).Where("check_in_date < ? AND check_out_date > ?", end.UTC(), start.UTC())
}

func removeExpiredHolds(tx *gorm.DB, roomID int64, now time.Time) error {
	return tx.Where("room_id = ? AND status = ? AND reserved_until <= ?", roomID, models.AvailabilityStatusReserved, now).
		Delete(&models.RoomAvailability{}).Error
}

func (r *roomRepository) Calendar(roomID int64, today time.Time) ([]models.RoomAvailability, error) {
	var periods []models.RoomAvailability
	if err := r.hotels(r.db, "hotel_id").Select("id").First(&models.Room{}, roomID).Error; err != nil {
		return nil, err
	}
	err := unavailable(r.db, time.Now().UTC()).Select("id", "status", "check_in_date", "check_out_date", "reserved_until").
		Where("room_id = ? AND check_out_date > ?", roomID, today).Order("check_in_date, id").Find(&periods).Error
	return periods, err
}

// Назначение, опубликованные номера и занятые ночи читаем в одном снимке БД.
func (r *roomRepository) Occupancy(hotelID int64, start, end, now time.Time) ([]models.Room, error) {
	var rooms []models.Room
	err := r.db.Transaction(func(tx *gorm.DB) error {
		if err := r.hotels(tx, "id").Select("id").First(&models.Hotel{}, hotelID).Error; err != nil {
			return err
		}
		return tx.Select("id", "room_number", "room_type").
			Where("hotel_id=? AND is_active AND deleted_at IS NULL", hotelID).
			Preload("Availabilities", func(q *gorm.DB) *gorm.DB {
				return conflicts(q, start, end, now).Select("room_id", "status", "check_in_date", "check_out_date", "reserved_until").Order("check_in_date")
			}).Order("room_number, id").Find(&rooms).Error
	}, &sql.TxOptions{Isolation: sql.LevelRepeatableRead, ReadOnly: true})
	return rooms, err
}

func (r *roomRepository) BlockDates(roomID int64, start, end time.Time) error {
	return r.db.Transaction(func(tx *gorm.DB) error {
		if err := r.lockUnit(tx, roomID); err != nil {
			return err
		}
		// Use the same lock as ReserveRoom even when there are no entries yet.
		if err := tx.Clauses(clause.Locking{Strength: "UPDATE"}).First(&models.Room{}, roomID).Error; err != nil {
			return err
		}
		now := time.Now().UTC()
		if err := removeExpiredHolds(tx, roomID, now); err != nil {
			return err
		}
		var count int64
		if err := conflicts(tx, start, end, now).Where("room_id = ?", roomID).Count(&count).Error; err != nil {
			return err
		}
		if count != 0 {
			return models.ErrReservationConflict
		}
		return tx.Create(&models.RoomAvailability{RoomID: roomID, CheckInDate: start, CheckOutDate: end, Status: models.AvailabilityStatusBlocked}).Error
	})
}

func (r *roomRepository) ReopenDates(roomID, blockID int64) error {
	return r.db.Transaction(func(tx *gorm.DB) error {
		if err := r.lockUnit(tx, roomID); err != nil {
			return err
		}
		result := tx.Where("id = ? AND room_id = ? AND status = ? AND booking_reference IS NULL AND booking_id IS NULL", blockID, roomID, models.AvailabilityStatusBlocked).
			Delete(&models.RoomAvailability{})
		if result.Error != nil {
			return result.Error
		}
		if result.RowsAffected == 0 {
			return gorm.ErrRecordNotFound
		}
		return nil
	})
}
