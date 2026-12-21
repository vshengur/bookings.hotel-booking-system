package repository

import (
	"errors"
	"testing"
	"time"

	"github.com/vshengur/bookings.room-service/internal/models"
	"gorm.io/gorm"
)

func TestClosuresAffectEveryAvailabilityPath(t *testing.T) {
	repo, db := testRepository(t)
	room, err := repo.GetByID(1)
	if err != nil {
		t.Fatal(err)
	}
	start, end := period()
	expires := time.Now().UTC().Add(time.Hour)
	hold, err := repo.ReserveRoom(1, start, end, "guest", expires)
	if err != nil {
		t.Fatal(err)
	}
	if err := repo.BlockDates(1, start, end); !errors.Is(err, models.ErrReservationConflict) {
		t.Fatalf("live hold: %v", err)
	}
	if err := repo.ReopenDates(1, hold.ID); !errors.Is(err, gorm.ErrRecordNotFound) {
		t.Fatalf("allowed reopening a guest hold: %v", err)
	}
	if err := repo.ConfirmRoom(1, "guest"); err != nil {
		t.Fatal(err)
	}
	if err := repo.BlockDates(1, start, end); !errors.Is(err, models.ErrReservationConflict) {
		t.Fatalf("confirmed stay: %v", err)
	}
	if err := repo.ReopenDates(1, hold.ID); !errors.Is(err, gorm.ErrRecordNotFound) {
		t.Fatalf("allowed reopening a booking: %v", err)
	}
	if err := repo.ReleaseRoom(1, "guest"); err != nil {
		t.Fatal(err)
	}
	hold, err = repo.ReserveRoom(1, start, end, "expired", expires)
	if err != nil {
		t.Fatal(err)
	}
	if err := db.Model(hold).Update("reserved_until", time.Now().UTC().Add(-time.Minute)).Error; err != nil {
		t.Fatal(err)
	}
	if err := repo.BlockDates(1, start, end); err != nil {
		t.Fatal(err)
	}
	before, after := start.AddDate(0, 0, -1), end.AddDate(0, 0, 1)
	check := func(in, out time.Time, expect bool) {
		t.Helper()
		available, err := repo.CheckAvailability(1, in, out)
		if err != nil || available != expect {
			t.Fatalf("available=%t, expected %t: %v", available, expect, err)
		}
		rooms, n, err := repo.Search(&models.SearchRoomsRequest{HotelID: room.HotelID, CheckIn: &in, CheckOut: &out})
		if err != nil || (len(rooms) == 1) != expect || n != int64(len(rooms)) {
			t.Fatalf("search mismatch: %d, %v", n, err)
		}
	}
	check(before, start, true)
	check(end, after, true)
	check(before, after, false)
	check(start, end, false)
	if _, err := repo.ReserveRoom(1, start, end, "late", expires); !errors.Is(err, models.ErrReservationConflict) {
		t.Fatalf("closed dates booked: %v", err)
	}
	if err := repo.BlockDates(1, before, end); !errors.Is(err, models.ErrReservationConflict) {
		t.Fatalf("overlap: %v", err)
	}
	periods, err := repo.Calendar(1, before)
	if err != nil || len(periods) != 1 || periods[0].Status != models.AvailabilityStatusBlocked {
		t.Fatalf("calendar: %+v %v", periods, err)
	}
	id := periods[0].ID
	if err := repo.ReopenDates(2, id); !errors.Is(err, gorm.ErrRecordNotFound) {
		t.Fatalf("another unit: %v", err)
	}
	if err := repo.ReopenDates(1, id); err != nil {
		t.Fatal(err)
	}
	check(start, end, true)
	if _, err := repo.ReserveRoom(1, start, end, "after", expires); err != nil {
		t.Fatal(err)
	}
	if err := repo.ReopenDates(1, id); !errors.Is(err, gorm.ErrRecordNotFound) {
		t.Fatalf("stale reopening: %v", err)
	}
	check(start, end, false)
}

func TestReservationRacingClosure(t *testing.T) {
	repo, _ := testRepository(t)
	in, out := period()
	start := make(chan struct{})
	result := make(chan error, 2)
	go func() { <-start; result <- repo.BlockDates(1, in, out) }()
	go func() {
		<-start
		_, err := repo.ReserveRoom(1, in, out, "concurrent", time.Now().Add(time.Hour))
		result <- err
	}()
	close(start)
	a, b := <-result, <-result
	if a != nil {
		a, b = b, a
	}
	if a != nil || !errors.Is(b, models.ErrReservationConflict) {
		t.Fatalf("expected one winner, got %v / %v", a, b)
	}
}
