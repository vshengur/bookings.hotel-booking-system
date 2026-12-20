package repository

import (
	"github.com/vshengur/bookings.room-service/internal/models"
	"gorm.io/gorm"
)

func (r *roomRepository) Catalogue() (*models.Catalogue, error) {
	var data models.Catalogue
	if err := r.db.Preload("Images").Order("name, id").Find(&data.Hotels).Error; err != nil {
		return nil, err
	}
	err := r.db.Preload("Images").Order("hotel_id, room_number").Find(&data.Rooms).Error
	return &data, err
}

func (r *roomRepository) CreateDraft(hotel *models.Hotel, room *models.Room) error {
	return accommodationWriteError(r.db.Transaction(func(tx *gorm.DB) error {
		if hotel != nil {
			// Serialise retries, including after a client loses a successful response.
			if err := tx.Exec("LOCK TABLE hotels IN SHARE ROW EXCLUSIVE MODE").Error; err != nil {
				return err
			}
			var count int64
			if err := tx.Model(&models.Hotel{}).Where("lower(name)=lower(?) AND lower(address)=lower(?) AND lower(city)=lower(?) AND lower(country)=lower(?)",
				hotel.Name, hotel.Address, hotel.City, hotel.Country).Count(&count).Error; err != nil {
				return err
			}
			if count > 0 {
				return models.ErrReservationConflict
			}
			if err := tx.Create(hotel).Error; err != nil {
				return err
			}
			room.HotelID = hotel.ID
		} else {
			if err := tx.Select("id").First(&models.Hotel{}, room.HotelID).Error; err != nil {
				return err
			}
		}
		room.IsActive = false
		return tx.Omit("Hotel").Create(room).Error
	}))
}

func (r *roomRepository) Publish(id int64) error {
	result := r.db.Model(&models.Room{}).Where("id = ?", id).Update("is_active", true)
	if result.Error == nil && result.RowsAffected == 0 {
		return gorm.ErrRecordNotFound
	}
	return result.Error
}
