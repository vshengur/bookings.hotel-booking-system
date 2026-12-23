package services

import (
	"fmt"
	"strings"
	"time"
	"unicode/utf8"

	"github.com/vshengur/bookings.room-service/internal/models"
	"github.com/vshengur/bookings.room-service/internal/repository"
	"github.com/vshengur/bookings.room-service/pkg/logger"
	"go.uber.org/zap"
)

// RoomService interface defines room service methods
type RoomService interface {
	ForManager(string) RoomService
	AllowRate(int64) error
	RateUnits([]int64) ([]models.RateUnit, error)
	Managers(int64) ([]string, error)
	SetManager(int64, string, bool, func() error) error
	AssignedProperties(string) ([]int64, error)
	EditProperty(int64, *models.PropertyEdit) error
	EditUnit(int64, *models.UnitEdit) error
	Catalogue() (*models.Catalogue, error)
	CreateDraft(*models.DraftRequest) (*models.Room, error)
	Publish(int64) error
	CreateRoom(req *models.CreateRoomRequest) (*models.Room, error)
	GetRoomByID(id int64) (*models.Room, error)
	GetHotels() ([]models.Hotel, error)
	GetAllRooms(page, pageSize int) (*models.SearchRoomsResponse, error)
	UpdateRoom(id int64, req *models.UpdateRoomRequest) (*models.Room, error)
	DeleteRoom(id int64) error
	SearchRooms(req *models.SearchRoomsRequest) (*models.SearchRoomsResponse, error)

	// Availability methods
	Occupancy(hotelID int64, period models.DateRange) ([]models.OccupancyRow, error)
	Calendar(roomID int64) ([]models.CalendarPeriod, error)
	BlockDates(roomID int64, period *models.DateRange) error
	ReopenDates(roomID, blockID int64) error
	CheckAvailability(req *models.CheckAvailabilityRequest) (*models.AvailabilityResponse, error)
	ReserveRoom(req *models.ReserveRoomRequest) (*models.ReserveRoomResponse, error)
	ReleaseRoom(req *models.ReleaseRoomRequest) error
	ConfirmRoom(req *models.ReleaseRoomRequest) error
}

type roomService struct {
	repo repository.RoomRepository
}

// NewRoomService creates a new room service instance
func NewRoomService(repo repository.RoomRepository) RoomService {
	return &roomService{
		repo: repo,
	}
}

// CreateRoom creates a new room
func (s *roomService) CreateRoom(req *models.CreateRoomRequest) (*models.Room, error) {
	logger.Log.Info("Creating new room", zap.String("room_number", req.RoomNumber))

	// Check if room number already exists
	existing, err := s.repo.GetByAccommodationNumber(req.HotelID, req.RoomNumber)
	if err == nil && existing != nil {
		return nil, fmt.Errorf("accommodation with number %s already exists in this hotel", req.RoomNumber)
	}

	room, err := newRoom(req)
	if err != nil {
		return nil, err
	}
	room.IsActive = true
	if err := s.repo.Create(room); err != nil {
		logger.Log.Error("Failed to create room", zap.Error(err))
		return nil, err
	}
	return room, nil
}

func newRoom(req *models.CreateRoomRequest) (*models.Room, error) {
	room := &models.Room{
		HotelID:           req.HotelID,
		RoomNumber:        req.RoomNumber,
		AccommodationType: req.AccommodationType,
		RoomType:          req.RoomType,
		Floor:             req.Floor,
		Capacity:          req.Capacity,
		BedType:           req.BedType,
		Size:              req.Size,
		Description:       req.Description,
	}

	amenities, err := amenitiesForRoom(0, req.Amenities)
	if err != nil {
		return nil, err
	}
	room.Amenities = amenities

	// Add images
	for _, imageReq := range req.Images {
		image := models.RoomImage{
			URL:         imageReq.URL,
			Title:       imageReq.Title,
			Description: imageReq.Description,
			IsPrimary:   imageReq.IsPrimary,
			SortOrder:   imageReq.SortOrder,
		}
		room.Images = append(room.Images, image)
	}

	return room, nil
}

func (s *roomService) GetHotels() ([]models.Hotel, error) { return s.repo.GetHotels() }

// GetRoomByID retrieves a room by ID
func (s *roomService) GetRoomByID(id int64) (*models.Room, error) {
	logger.Log.Info("Getting room by ID", zap.Int64("room_id", id))
	room, err := s.repo.GetByID(id)
	if err == nil && !room.IsActive {
		return nil, models.ErrInvalidReservation
	}
	return room, err
}

// GetAllRooms retrieves all rooms with pagination
func (s *roomService) GetAllRooms(page, pageSize int) (*models.SearchRoomsResponse, error) {
	logger.Log.Info("Getting all rooms", zap.Int("page", page), zap.Int("page_size", pageSize))

	rooms, total, err := s.repo.GetAll(page, pageSize)
	if err != nil {
		logger.Log.Error("Failed to get all rooms", zap.Error(err))
		return nil, err
	}

	totalPages := int(total) / pageSize
	if int(total)%pageSize > 0 {
		totalPages++
	}

	response := &models.SearchRoomsResponse{
		Rooms:      s.mapRoomsToResponse(rooms),
		TotalCount: total,
		Page:       page,
		PageSize:   pageSize,
		TotalPages: totalPages,
	}

	return response, nil
}

// UpdateRoom updates a room
func (s *roomService) UpdateRoom(id int64, req *models.UpdateRoomRequest) (*models.Room, error) {
	logger.Log.Info("Updating room", zap.Int64("room_id", id))

	room, err := s.repo.GetByID(id)
	if err != nil {
		logger.Log.Error("Room not found", zap.Int64("room_id", id), zap.Error(err))
		return nil, err
	}

	// Update fields if provided
	if req.RoomNumber != nil {
		room.RoomNumber = *req.RoomNumber
	}
	if req.HotelID != nil {
		room.HotelID = *req.HotelID
	}
	if req.AccommodationType != nil {
		room.AccommodationType = *req.AccommodationType
	}
	if req.RoomType != nil {
		room.RoomType = *req.RoomType
	}
	if req.Floor != nil {
		room.Floor = *req.Floor
	}
	if req.Capacity != nil {
		room.Capacity = *req.Capacity
	}
	if req.BedType != nil {
		room.BedType = *req.BedType
	}
	if req.Size != nil {
		room.Size = *req.Size
	}
	if req.Description != nil {
		room.Description = *req.Description
	}
	if req.IsActive != nil {
		if !room.IsActive && *req.IsActive {
			if err := checkPublishedRate(id); err != nil {
				return nil, err
			}
		}
		room.IsActive = *req.IsActive
	}

	if req.Amenities != nil {
		room.Amenities, err = amenitiesForRoom(id, req.Amenities)
		if err != nil {
			return nil, err
		}
	}

	// Update images if provided
	if req.Images != nil {
		room.Images = []models.RoomImage{}
		for _, imageReq := range req.Images {
			image := models.RoomImage{
				RoomID:      room.ID,
				URL:         imageReq.URL,
				Title:       imageReq.Title,
				Description: imageReq.Description,
				IsPrimary:   imageReq.IsPrimary,
				SortOrder:   imageReq.SortOrder,
			}
			room.Images = append(room.Images, image)
		}
	}

	if err := s.repo.Update(room); err != nil {
		logger.Log.Error("Failed to update room", zap.Error(err))
		return nil, err
	}

	logger.Log.Info("Room updated successfully", zap.Int64("room_id", id))
	return room, nil
}

// DeleteRoom deletes a room
func (s *roomService) DeleteRoom(id int64) error {
	logger.Log.Info("Deleting room", zap.Int64("room_id", id))

	if err := s.repo.Delete(id); err != nil {
		logger.Log.Error("Failed to delete room", zap.Error(err))
		return err
	}

	logger.Log.Info("Room deleted successfully", zap.Int64("room_id", id))
	return nil
}

// SearchRooms searches for rooms based on criteria
func (s *roomService) SearchRooms(req *models.SearchRoomsRequest) (*models.SearchRoomsResponse, error) {
	logger.Log.Info("Searching rooms", zap.Any("request", req))
	if len(req.Amenities) > 32 {
		return nil, models.ErrInvalidReservation
	}
	seen := make(map[string]bool)
	names := make([]string, 0, len(req.Amenities))
	for _, name := range req.Amenities {
		name = strings.Join(strings.Fields(name), " ")
		if name == "" || utf8.RuneCountInString(name) > 200 || strings.ContainsRune(name, 0) {
			return nil, models.ErrInvalidReservation
		}
		if !seen[name] {
			names = append(names, name)
			seen[name] = true
		}
	}
	req.Amenities = names

	// Validate dates if provided
	if req.CheckIn != nil && req.CheckOut != nil {
		if req.CheckOut.Before(*req.CheckIn) || req.CheckOut.Equal(*req.CheckIn) {
			return nil, fmt.Errorf("%w: checkout date must be after checkin date", models.ErrInvalidReservation)
		}
	}

	rooms, total, err := s.repo.Search(req)
	if err != nil {
		logger.Log.Error("Failed to search rooms", zap.Error(err))
		return nil, err
	}

	pageSize := req.PageSize
	if pageSize < 1 {
		pageSize = 10
	}

	totalPages := int(total) / pageSize
	if int(total)%pageSize > 0 {
		totalPages++
	}

	response := &models.SearchRoomsResponse{
		Rooms:      s.mapRoomsToResponse(rooms),
		TotalCount: total,
		Page:       req.Page,
		PageSize:   pageSize,
		TotalPages: totalPages,
	}

	logger.Log.Info("Search completed", zap.Int64("total_count", total))
	return response, nil
}

// CheckAvailability checks if a room is available
func (s *roomService) CheckAvailability(req *models.CheckAvailabilityRequest) (*models.AvailabilityResponse, error) {
	logger.Log.Info("Checking availability",
		zap.Int64("room_id", req.RoomID),
		zap.Time("check_in", req.CheckIn),
		zap.Time("check_out", req.CheckOut))

	// Validate dates
	if req.CheckOut.Before(req.CheckIn) || req.CheckOut.Equal(req.CheckIn) {
		return nil, fmt.Errorf("%w: checkout date must be after checkin date", models.ErrInvalidReservation)
	}

	// Check if room exists
	_, err := s.GetRoomByID(req.RoomID)
	if err != nil {
		return nil, err
	}

	// Check availability
	available, err := s.repo.CheckAvailability(req.RoomID, req.CheckIn, req.CheckOut)
	if err != nil {
		return nil, err
	}

	response := &models.AvailabilityResponse{
		RoomID:      req.RoomID,
		IsAvailable: available,
		CheckIn:     req.CheckIn,
		CheckOut:    req.CheckOut,
	}

	return response, nil
}

// ReserveRoom reserves a room for booking
func (s *roomService) ReserveRoom(req *models.ReserveRoomRequest) (*models.ReserveRoomResponse, error) {
	logger.Log.Info("Reserving room",
		zap.Int64("room_id", req.RoomID),
		zap.String("booking_reference", req.BookingReference))

	// Validate dates
	if req.CheckOut.Before(req.CheckIn) || req.CheckOut.Equal(req.CheckIn) {
		return nil, fmt.Errorf("%w: checkout date must be after checkin date", models.ErrInvalidReservation)
	}

	reservedUntil, err := holdDeadline(req.ReservedUntil, time.Now().UTC())
	if err != nil {
		return nil, err
	}

	availability, err := s.repo.ReserveRoom(req.RoomID, req.CheckIn, req.CheckOut, req.BookingReference, reservedUntil)
	if err != nil {
		logger.Log.Error("Failed to reserve room", zap.Error(err))
		return nil, err
	}

	response := &models.ReserveRoomResponse{
		ReservationID:    availability.ID,
		RoomID:           availability.RoomID,
		BookingReference: req.BookingReference,
		CheckIn:          availability.CheckInDate,
		CheckOut:         availability.CheckOutDate,
		ReservedUntil:    availability.ReservedUntil,
		Status:           availability.Status,
	}

	logger.Log.Info("Room reserved successfully",
		zap.Int64("reservation_id", availability.ID),
		zap.Time("reserved_until", reservedUntil))

	return response, nil
}

func holdDeadline(requested *time.Time, now time.Time) (time.Time, error) {
	// Legacy booking images omit the field during a rolling deployment.
	if requested == nil {
		return now.Add(15 * time.Minute), nil
	}
	deadline := requested.UTC().Truncate(time.Microsecond)
	if !deadline.After(now) || deadline.After(now.Add(24*time.Hour)) {
		return time.Time{}, fmt.Errorf("%w: invalid hold deadline", models.ErrInvalidReservation)
	}
	return deadline, nil
}

// ConfirmRoom makes a live hold permanent.
func (s *roomService) ConfirmRoom(req *models.ReleaseRoomRequest) error {
	return s.repo.ConfirmRoom(req.RoomID, req.BookingReference)
}

// ReleaseRoom releases a room reservation
func (s *roomService) ReleaseRoom(req *models.ReleaseRoomRequest) error {
	logger.Log.Info("Releasing room reservation",
		zap.Int64("room_id", req.RoomID),
		zap.String("booking_reference", req.BookingReference))

	if err := s.repo.ReleaseRoom(req.RoomID, req.BookingReference); err != nil {
		logger.Log.Error("Failed to release room", zap.Error(err))
		return err
	}

	logger.Log.Info("Room released successfully")
	return nil
}

// Helper function to map Room models to RoomResponse
func (s *roomService) mapRoomsToResponse(rooms []models.Room) []models.RoomResponse {
	responses := make([]models.RoomResponse, len(rooms))
	for i, room := range rooms {
		responses[i] = models.RoomResponse{
			ID:                room.ID,
			HotelID:           room.HotelID,
			Hotel:             room.Hotel,
			RoomNumber:        room.RoomNumber,
			AccommodationType: room.AccommodationType,
			RoomType:          room.RoomType,
			Floor:             room.Floor,
			Capacity:          room.Capacity,
			BedType:           room.BedType,
			Size:              room.Size,
			Description:       room.Description,
			IsActive:          room.IsActive,
			Amenities:         room.Amenities,
			Images:            room.Images,
			CreatedAt:         room.CreatedAt,
			UpdatedAt:         room.UpdatedAt,
		}
	}
	return responses
}
