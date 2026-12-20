package main

import (
	"context"
	"errors"
	"strings"
	"testing"

	"github.com/google/uuid"
	"gorm.io/driver/postgres"
	"gorm.io/gorm"
	"gorm.io/gorm/logger"
)

// Only called by TestRestoredProfiles inside the disposable Postgres fixture.
func testReconciliation(t *testing.T, target string, s store, survivor Guest) {
	ctx := context.Background()
	must := func(err error) {
		t.Helper()
		if err != nil {
			t.Fatal(err)
		}
	}
	source := strings.Replace(target, "/guest_restored?", "/booking_recovery_test?", 1)
	db, err := gorm.Open(postgres.Open(source), &gorm.Config{Logger: logger.Default.LogMode(logger.Silent)})
	must(err)
	pool, err := db.DB()
	must(err)
	defer pool.Close()
	must(db.Exec("CREATE TABLE bookings (id uuid PRIMARY KEY)").Error)
	must(db.Exec("CREATE TABLE closed_guests (subject_hash bytea PRIMARY KEY)").Error)
	gone := Guest{ID: uuid.New(), Email: "erased@guest.test"}
	must(s.create(ctx, &gone))
	allowed := true
	zero := int64(0)
	grant := choice{Version: roomOrderVersion, Revision: &zero, Granted: &allowed}
	_, err = s.decide(ctx, gone.ID, grant)
	must(err)
	// Include grants without profiles and force a second page of decisions.
	owners := make([]uuid.UUID, 101)
	for i := range owners {
		owners[i] = uuid.New()
		_, err = s.decide(ctx, owners[i], grant)
		must(err)
	}
	reject := func(name, dest, key, src string) {
		t.Helper()
		if _, err := reconcileRestore(ctx, dest, key, src); err == nil {
			t.Fatalf("%s accepted", name)
		}
		if _, err := s.get(ctx, gone.ID); err != nil {
			t.Fatalf("%s changed target", name)
		}
	}
	reject("live target", strings.Replace(target, "/guest_restored?", "/guest_test?", 1), testDataKey, source)
	reject("wrong key", target, strings.Repeat("cd", 32), source)
	reject("missing source", target, testDataKey, "")
	reject("wrong service", target, testDataKey, strings.Replace(target, "/guest_restored?", "/guest_test?", 1))
	reject("stale source", target, testDataKey, source)
	var existing [][]byte
	must(s.db.Table("closed_guests").Pluck("subject_hash", &existing).Error)
	if len(existing) != 1 {
		t.Fatal("expected one existing closure")
	}
	must(db.Exec("INSERT INTO closed_guests SELECT ?::bytea UNION ALL SELECT sha256(uuid_send(?::uuid))", existing[0], gone.ID).Error)
	must(db.Exec("INSERT INTO closed_guests SELECT sha256(uuid_send(gen_random_uuid())) FROM generate_series(1,500)").Error)
	must(db.Exec("INSERT INTO closed_guests VALUES ('bad')").Error)
	reject("invalid closure", target, testDataKey, source)
	must(db.Exec("DELETE FROM closed_guests WHERE octet_length(subject_hash)<>32").Error)
	// A failure after the DELETEs must roll back the entire reconciliation.
	corrupt := uuid.New()
	must(s.db.Exec("INSERT INTO room_order_decisions VALUES (?,1,'corrupt')", corrupt).Error)
	reject("damaged decision", target, testDataKey, source)
	must(s.db.Exec("DELETE FROM room_order_decisions WHERE owner=?", corrupt).Error)
	report, err := reconcileRestore(ctx, target, testDataKey, source)
	must(err)
	if report != (recoveryReport{closures: 502, profiles: 1, decisions: 1, disabled: 101}) {
		t.Fatalf("unexpected recovery totals %+v", report)
	}
	report, err = reconcileRestore(ctx, target, testDataKey, source)
	must(err)
	if report != (recoveryReport{closures: 502}) {
		t.Fatalf("second run changed data %+v", report)
	}
	if _, err := s.get(ctx, gone.ID); !errors.Is(err, gorm.ErrRecordNotFound) {
		t.Fatal("profile restored")
	}
	if err := s.create(ctx, &gone); !errors.Is(err, closed) {
		t.Fatal("late profile accepted")
	}
	if _, err := s.decide(ctx, gone.ID, grant); !errors.Is(err, closed) {
		t.Fatal("late grant accepted")
	}
	history, err := s.decisions(s.db, gone.ID, false)
	must(err)
	if len(history) != 0 {
		t.Fatal("closed history survived")
	}
	g, err := s.get(ctx, survivor.ID)
	must(err)
	history, err = s.decisions(s.db, survivor.ID, false)
	must(err)
	if g.Email != survivor.Email || len(history) != 2 || currentDecision(history).Granted {
		t.Fatal("unrelated guest changed")
	}
	history, err = s.decisions(s.db, owners[0], false)
	must(err)
	if len(history) != 2 || !history[0].Granted || history[1].Granted || history[1].Reason != "restore" {
		t.Fatal("restored consent not reset")
	}
	grant.Revision = &history[1].Revision
	result, err := s.decide(ctx, owners[0], grant)
	must(err)
	if !result.Granted || result.Reason != "" {
		t.Fatal("fresh choice failed")
	}
}
