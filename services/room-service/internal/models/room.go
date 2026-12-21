package models

import (
	"time"
)

// Hotel is the property that owns bookable accommodations.
type Hotel struct {
	ID           int64        `json:"id" gorm:"primaryKey;autoIncrement"`
	Name         string       `json:"name" gorm:"not null;size:200"`
	PropertyType string       `json:"property_type" gorm:"not null;size:50"`
	City         string       `json:"city" gorm:"not null;size:100"`
	Country      string       `json:"country" gorm:"not null;size:100"`
	Address      string       `json:"address" gorm:"size:300"`
	Images       []HotelImage `json:"images" gorm:"foreignKey:HotelID"`
	CreatedAt    time.Time    `json:"created_at" gorm:"autoCreateTime"`
	UpdatedAt    time.Time    `json:"updated_at" gorm:"autoUpdateTime"`
}

func (Hotel) TableName() string { return "hotels" }

// HotelImage belongs to the property and is distinct from room photography.
type HotelImage struct {
	ID        int64  `json:"id" gorm:"primaryKey;autoIncrement"`
	HotelID   int64  `json:"hotel_id" gorm:"not null;index"`
	URL       string `json:"url" gorm:"not null;size:1000"`
	Title     string `json:"title" gorm:"size:200"`
	IsPrimary bool   `json:"is_primary" gorm:"default:false"`
	SortOrder int    `json:"sort_order" gorm:"default:0"`
}

func (HotelImage) TableName() string { return "hotel_images" }

// Room is a bookable accommodation. The legacy name is retained because
// reservation and booking contracts identify it by room_id.
// Note: Pricing information has been moved to Pricing Service
type Room struct {
	ID                int64      `json:"id" gorm:"primaryKey;autoIncrement"`
	HotelID           int64      `json:"hotel_id" gorm:"not null;index"`
	Hotel             Hotel      `json:"hotel" gorm:"foreignKey:HotelID"`
	RoomNumber        string     `json:"room_number" gorm:"not null;size:50"`
	AccommodationType string     `json:"accommodation_type" gorm:"not null;default:'room';size:50"`
	RoomType          string     `json:"room_type" gorm:"not null;size:100"`
	Floor             int        `json:"floor" gorm:"not null"`
	Capacity          int        `json:"capacity" gorm:"not null"`
	BedType           string     `json:"bed_type" gorm:"size:100"`
	Size              float64    `json:"size" gorm:"type:decimal(10,2)"`
	Description       string     `json:"description" gorm:"type:text"`
	IsActive          bool       `json:"is_active"`
	CreatedAt         time.Time  `json:"created_at" gorm:"autoCreateTime"`
	UpdatedAt         time.Time  `json:"updated_at" gorm:"autoUpdateTime"`
	DeletedAt         *time.Time `json:"deleted_at,omitempty" gorm:"index"`

	// Relationships
	Amenities      []RoomAmenity      `json:"amenities,omitempty" gorm:"foreignKey:RoomID;constraint:OnDelete:CASCADE"`
	Images         []RoomImage        `json:"images,omitempty" gorm:"foreignKey:RoomID;constraint:OnDelete:CASCADE"`
	Availabilities []RoomAvailability `json:"availabilities,omitempty" gorm:"foreignKey:RoomID;constraint:OnDelete:CASCADE"`
}

// TableName specifies the table name for Room model
func (Room) TableName() string {
	return "rooms"
}

// RoomAmenity represents amenities available in a room
type RoomAmenity struct {
	ID          int64     `json:"id" gorm:"primaryKey;autoIncrement"`
	RoomID      int64     `json:"room_id" gorm:"not null;index"`
	AmenityType string    `json:"amenity_type" gorm:"not null;size:100"`
	Name        string    `json:"name" gorm:"not null;size:200"`
	Description string    `json:"description" gorm:"type:text"`
	IconURL     string    `json:"icon_url" gorm:"size:500"`
	CreatedAt   time.Time `json:"created_at" gorm:"autoCreateTime"`
}

// TableName specifies the table name for RoomAmenity model
func (RoomAmenity) TableName() string {
	return "room_amenities"
}

// RoomImage represents images of a room
type RoomImage struct {
	ID          int64     `json:"id" gorm:"primaryKey;autoIncrement"`
	RoomID      int64     `json:"room_id" gorm:"not null;index"`
	URL         string    `json:"url" gorm:"not null;size:1000"`
	Title       string    `json:"title" gorm:"size:200"`
	Description string    `json:"description" gorm:"type:text"`
	IsPrimary   bool      `json:"is_primary" gorm:"default:false"`
	SortOrder   int       `json:"sort_order" gorm:"default:0"`
	CreatedAt   time.Time `json:"created_at" gorm:"autoCreateTime"`
}

// TableName specifies the table name for RoomImage model
func (RoomImage) TableName() string {
	return "room_images"
}

// RoomAvailability represents room availability and reservations
type RoomAvailability struct {
	ID               int64      `json:"id" gorm:"primaryKey;autoIncrement"`
	RoomID           int64      `json:"room_id" gorm:"not null;index:idx_room_dates"`
	CheckInDate      time.Time  `json:"check_in_date" gorm:"not null;index:idx_room_dates"`
	CheckOutDate     time.Time  `json:"check_out_date" gorm:"not null;index:idx_room_dates"`
	Status           string     `json:"status" gorm:"not null;size:50;default:'available'"` // available, reserved, blocked, occupied
	BookingID        *int64     `json:"booking_id,omitempty" gorm:"index"`
	BookingReference *string    `json:"booking_reference,omitempty" gorm:"size:64;index"`
	ReservedUntil    *time.Time `json:"reserved_until,omitempty"` // Nil after confirmation
	CreatedAt        time.Time  `json:"created_at" gorm:"autoCreateTime"`
	UpdatedAt        time.Time  `json:"updated_at" gorm:"autoUpdateTime"`
}

// TableName specifies the table name for RoomAvailability model
func (RoomAvailability) TableName() string {
	return "room_availabilities"
}

// IsExpired checks if the reservation hold has expired
func (ra *RoomAvailability) IsExpired() bool {
	if ra.ReservedUntil == nil {
		return false
	}
	return time.Now().After(*ra.ReservedUntil)
}

// Availability status constants
const (
	AvailabilityStatusAvailable = "available"
	AvailabilityStatusReserved  = "reserved"
	AvailabilityStatusBlocked   = "blocked"
	AvailabilityStatusOccupied  = "occupied"
)

// Room type constants
const (
	RoomTypeSingle    = "single"
	RoomTypeDouble    = "double"
	RoomTypeTwin      = "twin"
	RoomTypeSuite     = "suite"
	RoomTypeDeluxe    = "deluxe"
	RoomTypePenthouse = "penthouse"
)

// Amenity type constants
const (
	AmenityTypeBasic         = "basic"
	AmenityTypeEntertainment = "entertainment"
	AmenityTypeBathroom      = "bathroom"
	AmenityTypeKitchen       = "kitchen"
	AmenityTypeView          = "view"
	AmenityTypeAccessibility = "accessibility"
)

type RateUnit struct {
	ID       int64  `json:"id"`
	RoomType string `json:"roomType"`
}
