package repository

import (
	"errors"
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
	for _, file := range []string{"006_remove_pricing_fields.sql", "009_add_hotels_and_accommodations.sql", "010_exclusive_entire_accommodation.sql", "011_hotel_images.sql", "012_property_types_and_catalogue.sql", "013_property_managers.sql"} {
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

func TestAmenityEditsAndStays(t *testing.T) {
	repo, db := testRepository(t)
	read := func() *models.Room {
		t.Helper()
		room, err := repo.GetByID(1)
		if err != nil {
			t.Fatal(err)
		}
		return room
	}
	room := read()
	room.Amenities = []models.RoomAmenity{{Name: "WiFi", AmenityType: "basic", Description: "Fast"}}
	if err := repo.EditUnit(room); err != nil {
		t.Fatal(err)
	}
	room = read()
	if len(room.Amenities) != 1 {
		t.Fatal("missing amenity")
	}
	wifi := room.Amenities[0]
	room.Amenities = nil
	if err := repo.EditUnit(room); err != nil {
		t.Fatal(err)
	}
	room = read()
	if len(room.Amenities) != 1 || room.Amenities[0].ID != wifi.ID {
		t.Fatal("omitted amenities lost")
	}
	start, end := period()
	if _, err := repo.ReserveRoom(1, start, end, "protected", time.Now().Add(time.Hour)); err != nil {
		t.Fatal(err)
	}
	room.Amenities = append(room.Amenities, models.RoomAmenity{Name: "TV", AmenityType: "entertainment"})
	if err := repo.EditUnit(room); err != nil {
		t.Fatal(err)
	}
	for _, confirmed := range []bool{false, true} {
		if confirmed {
			if err := repo.ConfirmRoom(1, "protected"); err != nil {
				t.Fatal(err)
			}
		}
		room = read()
		room.Amenities = []models.RoomAmenity{}
		if !errors.Is(repo.EditUnit(room), models.ErrBookedListing) || !errors.Is(repo.Update(room), models.ErrBookedListing) {
			t.Fatal("removed promised amenities")
		}
		room = read()
		room.Amenities[0].Description = "Changed"
		if !errors.Is(repo.EditUnit(room), models.ErrBookedListing) {
			t.Fatal("changed promised amenity")
		}
	}
	if err := repo.ReleaseRoom(1, "protected"); err != nil {
		t.Fatal(err)
	}
	if err := db.Exec("ALTER TABLE room_amenities ADD CONSTRAINT test_failure CHECK(name <> 'Bad')").Error; err != nil {
		t.Fatal(err)
	}
	room = read()
	room.Amenities = []models.RoomAmenity{{Name: "Bad", AmenityType: "basic"}}
	if repo.EditUnit(room) == nil || len(read().Amenities) != 2 {
		t.Fatal("partial amenity write")
	}
	room = read()
	room.Amenities = []models.RoomAmenity{}
	if err := repo.EditUnit(room); err != nil || len(read().Amenities) != 0 {
		t.Fatalf("clear failed: %v", err)
	}
}

func TestCatalogueEditsPreserveStaysAndCheckVersions(t *testing.T) {
	repo, db := testRepository(t)
	must := func(err error) {
		t.Helper()
		if err != nil {
			t.Fatal(err)
		}
	}
	read := func() models.Room { t.Helper(); r, err := repo.GetByID(1); must(err); return *r }
	before := read()
	h := before.Hotel
	h.Name = "Meadow House"
	h.Images = []models.HotelImage{{HotelID: h.ID, URL: "https://example.org/cover", IsPrimary: true}}
	must(repo.EditProperty(&h))
	old := before.Hotel
	if !errors.Is(repo.EditProperty(&old), models.ErrStaleListing) {
		t.Fatal("stale property accepted")
	}
	next := read()
	if next.Hotel.Name != h.Name || len(next.Hotel.Images) != 1 {
		t.Fatal("property edit lost")
	}
	next.Floor = 0
	next.Images = []models.RoomImage{{RoomID: 1, URL: "https://example.org/b", SortOrder: 1}, {RoomID: 1, URL: "https://example.org/a", IsPrimary: true}}
	must(repo.EditUnit(&next))
	if !errors.Is(repo.EditUnit(&before), models.ErrStaleListing) {
		t.Fatal("stale unit accepted")
	}
	changed := read()
	if changed.Floor != 0 || !changed.IsActive || len(changed.Images) != 2 || changed.Images[0].URL != "https://example.org/a" {
		t.Fatal("zero floor, publication or gallery lost")
	}
	bad := changed.Hotel
	bad.Name = "Should roll back"
	bad.Images = []models.HotelImage{{HotelID: h.ID, IsPrimary: true}, {HotelID: h.ID, IsPrimary: true}}
	if repo.EditProperty(&bad) == nil || read().Hotel.Name != h.Name || len(read().Hotel.Images) != 1 {
		t.Fatal("partial gallery write")
	}
	start := time.Now().UTC().AddDate(0, 0, 7).Truncate(24 * time.Hour)
	end := start.AddDate(0, 0, 3)
	_, err := repo.ReserveRoom(1, start, end, "protected", time.Now().Add(time.Minute))
	must(err)
	for _, confirmed := range []bool{false, true} {
		if confirmed {
			must(repo.ConfirmRoom(1, "protected"))
		}
		r := read()
		r.Capacity++
		if !errors.Is(repo.EditUnit(&r), models.ErrBookedListing) || !errors.Is(repo.Update(&r), models.ErrBookedListing) {
			t.Fatal("active stay did not block capacity change")
		}
		p := r.Hotel
		p.City = "Elsewhere"
		if !errors.Is(repo.EditProperty(&p), models.ErrBookedListing) {
			t.Fatal("active stay allowed relocation")
		}
		r = read()
		r.Description = "Garden view"
		r.Images = nil
		must(repo.EditUnit(&r))
		if got := read(); got.Description != r.Description || len(got.Images) != 0 || got.Capacity != before.Capacity {
			t.Fatal("description or gallery mismatch")
		}
		var count int64
		must(db.Model(&models.RoomAvailability{}).Where("room_id=1 AND booking_reference='protected'").Count(&count).Error)
		if count != 1 {
			t.Fatal("stay lost")
		}
	}
	must(repo.ReleaseRoom(1, "protected"))
	last := read()
	last.Capacity++
	must(repo.EditUnit(&last))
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

func TestManagerScopeAndRevocation(t *testing.T) {
	admin, db := testRepository(t)
	var unit models.Room
	if err := db.First(&unit, 1).Error; err != nil {
		t.Fatal(err)
	}
	const subject = "11111111-1111-4111-8111-111111111111"
	unavailable := errors.New("auth unavailable")
	if err := admin.SetManager(unit.HotelID, subject, true, func() error {
		var locked bool
		if err := db.Raw("SELECT pg_try_advisory_xact_lock(hashtextextended((?::uuid)::text, 1))", subject).Scan(&locked).Error; err != nil || locked {
			t.Errorf("assignment lock missing during validation: %v", err)
		}
		return unavailable
	}); !errors.Is(err, unavailable) {
		t.Fatal("accepted unverified manager")
	}
	if ids, err := admin.AssignedProperties(subject); err != nil || len(ids) != 0 {
		t.Fatalf("assignment retained after error: %v", err)
	}
	scoped := admin.ForManager(subject)
	for _, grant := range []bool{false, true, true, false} {
		if err := admin.SetManager(unit.HotelID, subject, grant, func() error { return nil }); err != nil {
			t.Fatal(err)
		}
		ids, err := admin.AssignedProperties(subject)
		if err != nil || (grant && (len(ids) != 1 || ids[0] != unit.HotelID)) || (!grant && len(ids) != 0) {
			t.Fatalf("bad assignment list %v %v", ids, err)
		}
		view, err := scoped.Catalogue()
		if err != nil {
			t.Fatal(err)
		}
		if grant {
			if len(view.Hotels) != 1 || view.Hotels[0].ID != unit.HotelID || len(view.Rooms) != 1 || view.Rooms[0].ID != unit.ID {
				t.Fatal("wrong manager scope")
			}
			if err := scoped.AllowRate(unit.ID); err != nil {
				t.Fatal(err)
			}
		} else {
			if len(view.Hotels) != 0 || len(view.Rooms) != 0 {
				t.Fatal("unexpected property access")
			}
			for _, err := range []error{scoped.AllowRate(1), scoped.Publish(1), scoped.EditUnit(&unit), scoped.EditProperty(&models.Hotel{ID: unit.HotelID}), scoped.ReopenDates(1, 1), scoped.CreateDraft(nil, &models.Room{HotelID: unit.HotelID})} {
				if !errors.Is(err, gorm.ErrRecordNotFound) {
					t.Fatalf("unexpected error %v", err)
				}
			}
		}
		if err := scoped.SetManager(unit.HotelID, subject, true, nil); !errors.Is(err, gorm.ErrRecordNotFound) {
			t.Fatal("manager granted access")
		}
	}
}
