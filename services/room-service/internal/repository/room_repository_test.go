package repository

import (
	"fmt"
	"os"
	"strings"
	"sync"
	"sync/atomic"
	"testing"
	"time"

	"github.com/vshengur/bookings.room-service/internal/models"
	"gorm.io/driver/postgres"
	"gorm.io/gorm"
	"gorm.io/gorm/logger"
)

// These tests deliberately use PostgreSQL: an in-memory substitute cannot verify row locks.
func testRepository(t *testing.T) (RoomRepository, *gorm.DB) {
	t.Helper()
	dsn := os.Getenv("ROOM_TEST_DATABASE_DSN")
	if dsn == "" {
		t.Skip("set ROOM_TEST_DATABASE_DSN to run PostgreSQL integration tests")
	}
	config := &gorm.Config{Logger: logger.Default.LogMode(logger.Silent)}
	admin, err := gorm.Open(postgres.Open(dsn), config)
	if err != nil {
		t.Fatal(err)
	}
	schema := fmt.Sprintf("reservation_test_%d", time.Now().UnixNano())
	if err := admin.Exec("CREATE SCHEMA " + schema).Error; err != nil {
		t.Fatal(err)
	}
	db, err := gorm.Open(postgres.Open(dsn+" search_path="+schema), config)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() {
		pool, _ := db.DB()
		pool.Close()
		admin.Exec("DROP SCHEMA " + schema + " CASCADE")
		pool, _ = admin.DB()
		pool.Close()
	})
	// Use the production availability migrations, without unrelated seed data.
	for _, file := range []string{"001_create_rooms_table.sql", "002_create_room_amenities_table.sql", "003_create_room_images_table.sql", "004_create_room_availabilities_table.sql", "007_add_booking_reference_to_room_availabilities.sql"} {
		sql, err := os.ReadFile("../../migrations/" + file)
		if err != nil {
			t.Fatal(err)
		}
		if err := db.Exec(string(sql)).Error; err != nil {
			t.Fatal(err)
		}
	}
	if err := db.Exec("INSERT INTO rooms (id, room_number, room_type, floor, capacity, base_price) VALUES (1, '101', 'double', 1, 2, 100)").Error; err != nil {
		t.Fatal(err)
	}
	if err := db.Exec("SELECT setval(pg_get_serial_sequence('rooms', 'id'), 1)").Error; err != nil {
		t.Fatal(err)
	}
	for _, file := range []string{"006_remove_pricing_fields.sql", "009_add_hotels_and_accommodations.sql", "010_exclusive_entire_accommodation.sql", "011_hotel_images.sql", "012_property_types_and_catalogue.sql"} {
		sql, err := os.ReadFile("../../migrations/" + file)
		if err != nil {
			t.Fatal(err)
		}
		if err := db.Exec(string(sql)).Error; err != nil {
			t.Fatal(err)
		}
	}
	return NewRoomRepository(db), db
}

func TestHotelAndRoomImagesAreSeparate(t *testing.T) {
	repo, db := testRepository(t)
	if err := db.Exec("INSERT INTO room_images (room_id, url, title, is_primary) VALUES (1, 'https://example.com/room.jpg', 'Room', true)").Error; err != nil {
		t.Fatal(err)
	}
	room, err := repo.GetByID(1)
	if err != nil {
		t.Fatal(err)
	}
	if len(room.Hotel.Images) == 0 || len(room.Images) != 1 || room.Images[0].URL != "https://example.com/room.jpg" {
		t.Fatalf("expected separate hotel and room photos, got %+v / %+v", room.Hotel.Images, room.Images)
	}
	rooms, _, err := repo.Search(&models.SearchRoomsRequest{HotelID: room.HotelID})
	if err != nil || len(rooms) != 1 || len(rooms[0].Hotel.Images) == 0 {
		t.Fatalf("search must include hotel photos: %v", err)
	}
}

func TestCatalogueDraft(t *testing.T) {
	repo, _ := testRepository(t)
	hotel := &models.Hotel{Name: "Example", PropertyType: "hotel", City: "Bath", Country: "UK", Address: "Spring 1", Images: []models.HotelImage{{URL: "https://example.org/cover.jpg"}}}
	room := &models.Room{RoomNumber: "101", RoomType: "double", AccommodationType: "room", Capacity: 2, Size: 25}
	if err := repo.CreateDraft(hotel, room); err != nil {
		t.Fatal(err)
	}
	if room.IsActive || room.HotelID != hotel.ID {
		t.Fatal("invalid draft")
	}
	duplicate := *hotel
	if err := repo.CreateDraft(&duplicate, &models.Room{}); err == nil {
		t.Fatal("duplicate property")
	}
	start, end := period()
	if _, err := repo.ReserveRoom(room.ID, start, end, "before", time.Now().Add(time.Minute)); err == nil {
		t.Fatal("draft reserved")
	}
	for _, active := range []bool{false, true} {
		if active {
			if err := repo.Publish(room.ID); err != nil {
				t.Fatal(err)
			}
		}
		hotels, err := repo.GetHotels()
		if err != nil {
			t.Fatal(err)
		}
		found := false
		for _, h := range hotels {
			if h.ID == hotel.ID {
				found = len(h.Images) == 1
			}
		}
		rooms, _, err := repo.Search(&models.SearchRoomsRequest{HotelID: hotel.ID})
		if err != nil || found != active || (len(rooms) == 1) != active {
			t.Fatal("wrong public visibility", active, err)
		}
	}
	if _, err := repo.ReserveRoom(room.ID, start, end, "after", time.Now().Add(time.Minute)); err != nil {
		t.Fatal(err)
	}
}

func period() (time.Time, time.Time) {
	start := time.Date(2030, 1, 1, 0, 0, 0, 0, time.UTC)
	return start, start.AddDate(0, 0, 3)
}

func TestConcurrentReservationsHaveOneWinner(t *testing.T) {
	repo, _ := testRepository(t)
	checkIn, checkOut := period()
	start := make(chan struct{})
	var wg sync.WaitGroup
	var successes atomic.Int32
	for i := 0; i < 20; i++ {
		wg.Add(1)
		go func(i int) {
			defer wg.Done()
			<-start
			_, err := repo.ReserveRoom(1, checkIn, checkOut, fmt.Sprintf("booking-%d", i), time.Now().Add(time.Hour))
			if err == nil {
				successes.Add(1)
			} else if !strings.Contains(err.Error(), "not available") {
				t.Errorf("unexpected reservation error: %v", err)
			}
		}(i)
	}
	close(start)
	wg.Wait()
	if successes.Load() != 1 {
		t.Fatalf("got %d successful bookings, want 1", successes.Load())
	}
}

func TestConfirmationSurvivesCleanupAndReleaseIsScoped(t *testing.T) {
	repo, db := testRepository(t)
	checkIn, checkOut := period()
	hold, err := repo.ReserveRoom(1, checkIn, checkOut, "owner", time.Now().Add(time.Hour))
	if err != nil {
		t.Fatal(err)
	}
	retry, err := repo.ReserveRoom(1, checkIn, checkOut, "owner", time.Now().Add(2*time.Hour))
	if err != nil || retry.ID != hold.ID || !retry.ReservedUntil.Equal(*hold.ReservedUntil) {
		t.Fatalf("retry must preserve original hold: %v", err)
	}
	for i := 0; i < 2; i++ {
		if err := repo.ConfirmRoom(1, "owner"); err != nil {
			t.Fatal(err)
		}
	}
	var confirmed models.RoomAvailability
	db.First(&confirmed, hold.ID)
	if confirmed.ReservedUntil != nil {
		t.Fatal("confirmed reservation still has expiry")
	}
	if err := repo.CleanupExpiredReservations(); err != nil {
		t.Fatal(err)
	}
	if err := repo.ReleaseRoom(1, "other-booking"); err != nil {
		t.Fatal(err)
	}
	if available, err := repo.CheckAvailability(1, checkIn, checkOut); err != nil || available {
		t.Fatalf("confirmed room must stay unavailable: %v", err)
	}
	for i := 0; i < 2; i++ {
		if err := repo.ReleaseRoom(1, "owner"); err != nil {
			t.Fatal(err)
		}
	}
	if err := repo.ConfirmRoom(1, "owner"); err == nil {
		t.Fatal("released reservation was revived")
	}
	if available, err := repo.CheckAvailability(1, checkIn, checkOut); err != nil || !available {
		t.Fatalf("released room must be available: %v", err)
	}
}

func TestExpiredHoldDoesNotBlockAndCannotBeConfirmed(t *testing.T) {
	repo, db := testRepository(t)
	checkIn, checkOut := period()
	hold, err := repo.ReserveRoom(1, checkIn, checkOut, "expired", time.Now().Add(time.Hour))
	if err != nil {
		t.Fatal(err)
	}
	if err := db.Model(hold).Update("reserved_until", time.Now().UTC().Add(-time.Minute)).Error; err != nil {
		t.Fatal(err)
	}
	if err := repo.ConfirmRoom(1, "expired"); err == nil {
		t.Fatal("expired hold was confirmed")
	}
	if available, err := repo.CheckAvailability(1, checkIn, checkOut); err != nil || !available {
		t.Fatalf("expiry must take effect before cleanup: %v", err)
	}
	var room models.Room
	if err := db.First(&room, 1).Error; err != nil {
		t.Fatal(err)
	}
	rooms, _, err := repo.Search(&models.SearchRoomsRequest{HotelID: room.HotelID, CheckIn: &checkIn, CheckOut: &checkOut})
	if err != nil || len(rooms) != 1 || rooms[0].ID != room.ID {
		t.Fatalf("search must include the expired room before cleanup: %v", err)
	}
	if _, err := repo.ReserveRoom(1, checkIn, checkOut, "new-owner", time.Now().Add(time.Hour)); err != nil {
		t.Fatal(err)
	}
	if err := repo.ReleaseRoom(1, "expired"); err != nil {
		t.Fatal(err)
	}
	if available, err := repo.CheckAvailability(1, checkIn, checkOut); err != nil || available {
		t.Fatalf("old release affected new owner: %v", err)
	}
}

func TestOverlapsRejectedButAdjacentDatesAllowed(t *testing.T) {
	repo, _ := testRepository(t)
	checkIn, checkOut := period()
	if _, err := repo.ReserveRoom(1, checkIn, checkOut, "first", time.Now().Add(time.Hour)); err != nil {
		t.Fatal(err)
	}
	if _, err := repo.ReserveRoom(1, checkOut.AddDate(0, 0, -1), checkOut.AddDate(0, 0, 2), "overlap", time.Now().Add(time.Hour)); err == nil {
		t.Fatal("partially overlapping dates accepted")
	}
	if _, err := repo.ReserveRoom(1, checkOut, checkOut.AddDate(0, 0, 2), "adjacent", time.Now().Add(time.Hour)); err != nil {
		t.Fatalf("adjacent dates should be available: %v", err)
	}
}
