package repository

import (
	"errors"
	"fmt"
	"time"

	"github.com/jackc/pgx/v5/pgconn"
	"github.com/vshengur/bookings.room-service/internal/models"
	"gorm.io/gorm"
	"gorm.io/gorm/clause"
)

// RoomRepository interface defines room repository methods
type RoomRepository interface {
	Catalogue() (*models.Catalogue, error)
	CreateDraft(*models.Hotel, *models.Room) error
	Publish(int64) error
	Create(room *models.Room) error
	GetByID(id int64) (*models.Room, error)
	GetByAccommodationNumber(hotelID int64, roomNumber string) (*models.Room, error)
	GetHotels() ([]models.Hotel, error)
	GetAll(page, pageSize int) ([]models.Room, int64, error)
	Update(room *models.Room) error
	Delete(id int64) error
	Search(req *models.SearchRoomsRequest) ([]models.Room, int64, error)

	// Availability methods
	CheckAvailability(roomID int64, checkIn, checkOut time.Time) (bool, error)
	ReserveRoom(roomID int64, checkIn, checkOut time.Time, bookingReference string, reservedUntil time.Time) (*models.RoomAvailability, error)
	ReleaseRoom(roomID int64, bookingReference string) error
	ConfirmRoom(roomID int64, bookingReference string) error
	GetAvailabilities(roomID int64, checkIn, checkOut time.Time) ([]models.RoomAvailability, error)
	CleanupExpiredReservations() error
}

type roomRepository struct {
	db *gorm.DB
}

// NewRoomRepository creates a new room repository instance
func NewRoomRepository(db *gorm.DB) RoomRepository {
	return &roomRepository{db: db}
}

// Create creates a new room
func (r *roomRepository) Create(room *models.Room) error {
	return accommodationWriteError(r.db.Create(room).Error)
}

func accommodationWriteError(err error) error {
	var pgErr *pgconn.PgError
	if errors.As(err, &pgErr) && pgErr.Code == "23505" && pgErr.ConstraintName == "idx_rooms_hotel_number" {
		return fmt.Errorf("%w: duplicate room number", models.ErrReservationConflict)
	}
	if errors.As(err, &pgErr) && pgErr.Code == "23514" && pgErr.Message == "Entire accommodation cannot be combined with rooms or villas in the same property" {
		return fmt.Errorf("%w: %s", models.ErrReservationConflict, pgErr.Message)
	}
	return err
}

// GetByID retrieves a room by ID with its relationships
func (r *roomRepository) GetByID(id int64) (*models.Room, error) {
	var room models.Room
	err := r.db.Preload("Hotel.Images", func(db *gorm.DB) *gorm.DB { return db.Order("sort_order ASC, id ASC") }).Preload("Amenities").Preload("Images").First(&room, id).Error
	if err != nil {
		return nil, err
	}
	return &room, nil
}

func (r *roomRepository) GetHotels() ([]models.Hotel, error) {
	var hotels []models.Hotel
	err := r.db.Preload("Images", func(db *gorm.DB) *gorm.DB { return db.Order("sort_order ASC, id ASC") }).
		Where("EXISTS (SELECT FROM rooms WHERE rooms.hotel_id=hotels.id AND rooms.is_active)").Order("name ASC").Find(&hotels).Error
	return hotels, err
}

// GetByAccommodationNumber retrieves an accommodation by its hotel-local number.
func (r *roomRepository) GetByAccommodationNumber(hotelID int64, roomNumber string) (*models.Room, error) {
	var room models.Room
	err := r.db.Where("hotel_id = ? AND room_number = ?", hotelID, roomNumber).First(&room).Error
	if err != nil {
		return nil, err
	}
	return &room, nil
}

// GetAll retrieves all rooms with pagination
func (r *roomRepository) GetAll(page, pageSize int) ([]models.Room, int64, error) {
	var rooms []models.Room
	var total int64

	offset := (page - 1) * pageSize

	if err := r.db.Model(&models.Room{}).Where("is_active = ?", true).Count(&total).Error; err != nil {
		return nil, 0, err
	}

	err := r.db.Preload("Hotel.Images", func(db *gorm.DB) *gorm.DB { return db.Order("sort_order ASC, id ASC") }).Preload("Amenities").Preload("Images").
		Where("is_active = ?", true).
		Offset(offset).
		Limit(pageSize).
		Find(&rooms).Error

	if err != nil {
		return nil, 0, err
	}

	return rooms, total, nil
}

// Update updates a room
func (r *roomRepository) Update(room *models.Room) error {
	return accommodationWriteError(r.db.Omit("Hotel").Session(&gorm.Session{FullSaveAssociations: true}).Save(room).Error)
}

// Delete soft deletes a room
func (r *roomRepository) Delete(id int64) error {
	return r.db.Delete(&models.Room{}, id).Error
}

// Search searches for rooms based on criteria
func (r *roomRepository) Search(req *models.SearchRoomsRequest) ([]models.Room, int64, error) {
	query := r.db.Model(&models.Room{}).Where("is_active = ?", true)
	if req.HotelID > 0 {
		query = query.Where("hotel_id = ?", req.HotelID)
	}
	if req.HotelQuery != "" {
		pattern := "%" + req.HotelQuery + "%"
		query = query.Joins("JOIN hotels ON hotels.id = rooms.hotel_id").
			Where("hotels.name ILIKE ? OR hotels.city ILIKE ? OR hotels.country ILIKE ?", pattern, pattern, pattern)
	}
	if req.PropertyType != "" {
		query = query.Where("rooms.hotel_id IN (?)", r.db.Model(&models.Hotel{}).Select("id").Where("property_type = ?", req.PropertyType))
	}
	if req.AccommodationType != "" {
		query = query.Where("accommodation_type = ?", req.AccommodationType)
	}

	// Filter by room type
	if req.RoomType != "" {
		query = query.Where("room_type = ?", req.RoomType)
	}

	// Filter by minimum capacity
	totalGuests := req.Adults + req.Children
	if totalGuests > 0 {
		query = query.Where("capacity >= ?", totalGuests)
	} else if req.MinCapacity > 0 {
		query = query.Where("capacity >= ?", req.MinCapacity)
	}

	// Filter by price range
	if req.MinPrice != nil {
		query = query.Where("base_price >= ?", *req.MinPrice)
	}
	if req.MaxPrice != nil {
		query = query.Where("base_price <= ?", *req.MaxPrice)
	}

	// Filter by availability if dates are provided
	if req.CheckIn != nil && req.CheckOut != nil {
		// Subquery to find rooms that have conflicting reservations
		subQuery := r.db.Model(&models.RoomAvailability{}).
			Select("room_id").
			Where("status IN ?", []string{models.AvailabilityStatusReserved, models.AvailabilityStatusOccupied}).
			Where("reserved_until IS NULL OR reserved_until > ?", time.Now().UTC()).
			Where("(check_in_date < ? AND check_out_date > ?)", req.CheckOut.UTC(), req.CheckIn.UTC())

		query = query.Where("rooms.id NOT IN (?)", subQuery)
	}

	// Filter by amenities
	if len(req.Amenities) > 0 {
		// Subquery to find rooms that have all requested amenities
		subQuery := r.db.Model(&models.RoomAmenity{}).
			Select("room_id").
			Where("name IN ?", req.Amenities).
			Group("room_id").
			Having("COUNT(DISTINCT name) = ?", len(req.Amenities))

		query = query.Where("rooms.id IN (?)", subQuery)
	}

	// Count total matching rooms
	var total int64
	if err := query.Count(&total).Error; err != nil {
		return nil, 0, err
	}

	// Apply sorting
	switch req.SortBy {
	case "price_asc":
		query = query.Order("base_price ASC")
	case "price_desc":
		query = query.Order("base_price DESC")
	case "capacity_asc":
		query = query.Order("capacity ASC")
	case "capacity_desc":
		query = query.Order("capacity DESC")
	default:
		query = query.Order("room_number ASC")
	}

	// Apply pagination
	page := req.Page
	if page < 1 {
		page = 1
	}
	pageSize := req.PageSize
	if pageSize < 1 {
		pageSize = 10
	}
	offset := (page - 1) * pageSize

	var rooms []models.Room
	err := query.Preload("Hotel.Images", func(db *gorm.DB) *gorm.DB { return db.Order("sort_order ASC, id ASC") }).Preload("Amenities").Preload("Images").
		Offset(offset).
		Limit(pageSize).
		Find(&rooms).Error

	if err != nil {
		return nil, 0, err
	}

	return rooms, total, nil
}

// CheckAvailability checks if a room is available for the given dates
func (r *roomRepository) CheckAvailability(roomID int64, checkIn, checkOut time.Time) (bool, error) {
	var count int64
	err := r.db.Model(&models.RoomAvailability{}).
		Where("room_id = ?", roomID).
		Where("status IN ?", []string{models.AvailabilityStatusReserved, models.AvailabilityStatusOccupied}).
		Where("reserved_until IS NULL OR reserved_until > ?", time.Now().UTC()).
		Where("check_in_date < ? AND check_out_date > ?", checkOut.UTC(), checkIn.UTC()).
		Count(&count).Error

	if err != nil {
		return false, err
	}

	return count == 0, nil
}

// ReserveRoom reserves a room for the given dates
func (r *roomRepository) ReserveRoom(roomID int64, checkIn, checkOut time.Time, bookingReference string, reservedUntil time.Time) (*models.RoomAvailability, error) {
	// PostgreSQL TIMESTAMP stores microseconds without an offset; use UTC consistently.
	checkIn = checkIn.UTC().Truncate(time.Microsecond)
	checkOut = checkOut.UTC().Truncate(time.Microsecond)
	reservedUntil = reservedUntil.UTC().Truncate(time.Microsecond)
	if !checkOut.After(checkIn) || bookingReference == "" {
		return nil, fmt.Errorf("%w: valid dates and booking reference required", models.ErrInvalidReservation)
	}
	var availability models.RoomAvailability
	err := r.db.Transaction(func(tx *gorm.DB) error {
		// Lock the parent row: it exists even when there are no reservations yet.
		var room models.Room
		if err := tx.Clauses(clause.Locking{Strength: "UPDATE"}).First(&room, roomID).Error; err != nil {
			return err
		}
		now := time.Now().UTC()
		if !reservedUntil.After(now) {
			return fmt.Errorf("%w: hold expiry must be in the future", models.ErrInvalidReservation)
		}
		if err := tx.Where("room_id = ? AND status = ? AND reserved_until <= ?", roomID, models.AvailabilityStatusReserved, now).
			Delete(&models.RoomAvailability{}).Error; err != nil {
			return err
		}
		// A retry must return the original hold without extending its lifetime.
		err := tx.Where("room_id = ? AND booking_reference = ?", roomID, bookingReference).First(&availability).Error
		if err == nil {
			if !availability.CheckInDate.Equal(checkIn) || !availability.CheckOutDate.Equal(checkOut) {
				return fmt.Errorf("%w: booking reference already used for different dates", models.ErrReservationConflict)
			}
			return nil
		}
		if err != gorm.ErrRecordNotFound {
			return err
		}
		if !room.IsActive {
			return fmt.Errorf("%w: accommodation is not published", models.ErrReservationConflict)
		}
		var count int64
		if err := tx.Model(&models.RoomAvailability{}).Where("room_id = ?", roomID).
			Where("status IN ?", []string{models.AvailabilityStatusReserved, models.AvailabilityStatusOccupied}).
			Where("check_in_date < ? AND check_out_date > ?", checkOut, checkIn).Count(&count).Error; err != nil {
			return err
		}
		if count != 0 {
			return fmt.Errorf("%w: room is not available for the selected dates", models.ErrReservationConflict)
		}
		availability = models.RoomAvailability{RoomID: roomID, CheckInDate: checkIn, CheckOutDate: checkOut,
			Status: models.AvailabilityStatusReserved, BookingReference: &bookingReference, ReservedUntil: &reservedUntil}
		return tx.Create(&availability).Error
	})
	return &availability, err
}

// ConfirmRoom atomically converts a live hold into a permanent reservation.
// Repeating confirmation succeeds; an expired or released hold cannot be revived.
func (r *roomRepository) ConfirmRoom(roomID int64, bookingReference string) error {
	result := r.db.Model(&models.RoomAvailability{}).
		Where("room_id = ? AND booking_reference = ? AND status = ?", roomID, bookingReference, models.AvailabilityStatusReserved).
		Where("reserved_until IS NULL OR reserved_until > ?", time.Now().UTC()).
		Updates(map[string]interface{}{"reserved_until": nil})
	if result.Error != nil {
		return result.Error
	}
	if result.RowsAffected == 0 {
		return fmt.Errorf("%w: live reservation hold not found", models.ErrReservationConflict)
	}
	return nil
}

// ReleaseRoom releases a room reservation
func (r *roomRepository) ReleaseRoom(roomID int64, bookingReference string) error {
	return r.db.Where("room_id = ? AND booking_reference = ?", roomID, bookingReference).
		Delete(&models.RoomAvailability{}).Error
}

// GetAvailabilities retrieves availabilities for a room in a date range
func (r *roomRepository) GetAvailabilities(roomID int64, checkIn, checkOut time.Time) ([]models.RoomAvailability, error) {
	var availabilities []models.RoomAvailability
	err := r.db.Where("room_id = ?", roomID).
		Where("check_in_date < ? AND check_out_date > ?", checkOut, checkIn).
		Find(&availabilities).Error

	if err != nil {
		return nil, err
	}

	return availabilities, nil
}

// CleanupExpiredReservations removes expired temporary reservations
func (r *roomRepository) CleanupExpiredReservations() error {
	now := time.Now().UTC()
	return r.db.Where("status = ? AND reserved_until <= ?", models.AvailabilityStatusReserved, now).
		Delete(&models.RoomAvailability{}).Error
}
