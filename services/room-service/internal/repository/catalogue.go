package repository

import (
	"time"

	"github.com/vshengur/bookings.room-service/internal/models"
	"gorm.io/gorm"
	"gorm.io/gorm/clause"
)

func photoOrder(db *gorm.DB) *gorm.DB {
	return db.Order("is_primary DESC NULLS LAST, sort_order, id")
}

func (r *roomRepository) Catalogue() (*models.Catalogue, error) {
	var data models.Catalogue
	if err := r.hotels(r.db, "id").Preload("Images", photoOrder).Order("name, id").Find(&data.Hotels).Error; err != nil {
		return nil, err
	}
	err := r.hotels(r.db, "hotel_id").Preload("Amenities", func(db *gorm.DB) *gorm.DB { return db.Order("name, id") }).Preload("Images", photoOrder).Order("hotel_id, room_number").Find(&data.Rooms).Error
	return &data, err
}

func checkProperty(tx *gorm.DB, hotel *models.Hotel) error {
	// Serialise creates and edits of the same natural identity.
	if err := tx.Exec("LOCK TABLE hotels IN SHARE ROW EXCLUSIVE MODE").Error; err != nil {
		return err
	}
	var count int64
	if err := tx.Model(&models.Hotel{}).Where("id<>? AND lower(name)=lower(?) AND lower(address)=lower(?) AND lower(city)=lower(?) AND lower(country)=lower(?)",
		hotel.ID, hotel.Name, hotel.Address, hotel.City, hotel.Country).Count(&count).Error; err != nil {
		return err
	}
	if count > 0 {
		return models.ErrReservationConflict
	}
	return nil
}

func (r *roomRepository) CreateDraft(hotel *models.Hotel, room *models.Room) error {
	return accommodationWriteError(r.db.Transaction(func(tx *gorm.DB) error {
		if r.manager != "" && hotel != nil {
			return gorm.ErrRecordNotFound
		}
		if err := r.lockProperty(tx, room.HotelID); err != nil {
			return err
		}
		if hotel != nil {
			if err := checkProperty(tx, hotel); err != nil {
				return err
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

// Call after locking the same room rows as ReserveRoom. Confirmed holds have no deadline.
func requireNoStays(tx *gorm.DB, roomIDs []int64) error {
	if len(roomIDs) == 0 {
		return nil
	}
	now := time.Now().UTC()
	var busy bool
	err := tx.Raw(`SELECT EXISTS(SELECT FROM room_availabilities WHERE room_id IN ?
		AND check_out_date > ? AND status IN ('reserved','occupied')
		AND (reserved_until IS NULL OR reserved_until > ?))`, roomIDs, now, now).Scan(&busy).Error
	if err != nil {
		return err
	}
	if busy {
		return models.ErrBookedListing
	}
	return nil
}

func (r *roomRepository) EditProperty(h *models.Hotel) error {
	return r.db.Transaction(func(tx *gorm.DB) error {
		if err := r.lockProperty(tx, h.ID); err != nil {
			return err
		}
		if err := checkProperty(tx, h); err != nil {
			return err
		}
		var prev models.Hotel
		if err := tx.Clauses(clause.Locking{Strength: "UPDATE"}).First(&prev, h.ID).Error; err != nil {
			return err
		}
		if !prev.UpdatedAt.Equal(h.UpdatedAt) {
			return models.ErrStaleListing
		}
		if prev.City != h.City || prev.Country != h.Country || prev.Address != h.Address || prev.PropertyType != h.PropertyType {
			var ids []int64
			if err := tx.Model(&models.Room{}).Clauses(clause.Locking{Strength: "UPDATE"}).Where("hotel_id = ?", h.ID).Order("id").Pluck("id", &ids).Error; err != nil {
				return err
			}
			if err := requireNoStays(tx, ids); err != nil {
				return err
			}
		}
		if err := tx.Model(&prev).Select("Name", "City", "Country", "Address", "PropertyType", "UpdatedAt").Updates(h).Error; err != nil {
			return err
		}
		if err := tx.Where("hotel_id=?", h.ID).Delete(&models.HotelImage{}).Error; err != nil {
			return err
		}
		if len(h.Images) > 0 {
			return tx.Create(&h.Images).Error
		}
		return nil
	})
}

func checkUnitEdit(tx *gorm.DB, r *models.Room, legacy bool) error {
	var prev models.Room
	if err := tx.Clauses(clause.Locking{Strength: "UPDATE"}).First(&prev, r.ID).Error; err != nil {
		return err
	}
	if !prev.UpdatedAt.Equal(r.UpdatedAt) {
		return models.ErrStaleListing
	}
	if prev.RoomNumber != r.RoomNumber || prev.RoomType != r.RoomType || prev.Capacity != r.Capacity ||
		prev.Floor != r.Floor || prev.BedType != r.BedType || prev.Size != r.Size ||
		(legacy && (prev.HotelID != r.HotelID || prev.AccommodationType != r.AccommodationType || prev.IsActive != r.IsActive)) {
		return requireNoStays(tx, []int64{r.ID})
	}
	return nil
}

// Вызывается после блокировки номера и проверки версии. Пропущенное поле сохраняет список.
func saveAmenities(tx *gorm.DB, room *models.Room) error {
	if room.Amenities == nil {
		return nil
	}
	var old []models.RoomAmenity
	if err := tx.Where("room_id=?", room.ID).Find(&old).Error; err != nil {
		return err
	}
	byName := make(map[string]int, len(room.Amenities))
	for i, a := range room.Amenities {
		byName[a.Name] = i
	}
	var remove []int64
	for _, a := range old {
		i, ok := byName[a.Name]
		if ok {
			item := room.Amenities[i]
			if a.AmenityType == item.AmenityType && a.Description == item.Description && a.IconURL == item.IconURL {
				room.Amenities[i] = a
				delete(byName, a.Name)
				continue
			}
		}
		remove = append(remove, a.ID)
	}
	if len(remove) > 0 {
		if err := requireNoStays(tx, []int64{room.ID}); err != nil {
			return err
		}
		if err := tx.Where("room_id=? AND id IN ?", room.ID, remove).Delete(&models.RoomAmenity{}).Error; err != nil {
			return err
		}
	}
	for _, i := range byName {
		a := &room.Amenities[i]
		a.ID, a.RoomID = 0, room.ID
		if err := tx.Create(a).Error; err != nil {
			return err
		}
	}
	return nil
}

func (r *roomRepository) EditUnit(room *models.Room) error {
	return accommodationWriteError(r.db.Transaction(func(tx *gorm.DB) error {
		if err := r.lockUnit(tx, room.ID); err != nil {
			return err
		}
		if err := checkUnitEdit(tx, room, false); err != nil {
			return err
		}
		if err := saveAmenities(tx, room); err != nil {
			return err
		}
		if err := tx.Model(&models.Room{}).Where("id=?", room.ID).
			Select("RoomNumber", "RoomType", "Capacity", "Floor", "BedType", "Size", "Description", "UpdatedAt").Updates(room).Error; err != nil {
			return err
		}
		if err := tx.Where("room_id=?", room.ID).Delete(&models.RoomImage{}).Error; err != nil {
			return err
		}
		if len(room.Images) > 0 {
			return tx.Create(&room.Images).Error
		}
		return nil
	}))
}

func (r *roomRepository) Publish(id int64) error {
	return r.db.Transaction(func(tx *gorm.DB) error {
		if err := r.lockUnit(tx, id); err != nil {
			return err
		}
		result := tx.Model(&models.Room{}).Where("id = ?", id).Update("is_active", true)
		if result.Error == nil && result.RowsAffected == 0 {
			return gorm.ErrRecordNotFound
		}
		return result.Error
	})
}
