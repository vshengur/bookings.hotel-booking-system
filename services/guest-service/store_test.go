package main

import (
	"bytes"
	"context"
	"os"
	"reflect"
	"strings"
	"testing"

	"github.com/google/uuid"
	"gorm.io/driver/postgres"
	"gorm.io/gorm"
	"gorm.io/gorm/logger"
)

var testDataKey = strings.Repeat("ab", 32)

// The script restores the synthetic profile created by TestProfile into a
// second database. Check the original key and identity in a fresh process.
func TestRestoredProfiles(t *testing.T) {
	dsn := os.Getenv("GUEST_TEST_DATABASE_URL")
	if !strings.HasSuffix(dsn, "/guest_restored?sslmode=disable") {
		t.Skip("use deploy/scripts/test-guest.ps1")
	}
	if _, err := openProfiles(dsn, testDataKey, false); err == nil {
		t.Fatal("service accepted staging database")
	}
	db, err := gorm.Open(postgres.Open(dsn), &gorm.Config{Logger: logger.Default.LogMode(logger.Silent)})
	if err != nil {
		t.Fatal(err)
	}
	pool, err := db.DB()
	if err != nil {
		t.Fatal(err)
	}
	defer pool.Close()
	wrong, err := profileCipher(strings.Repeat("cd", 32))
	if err != nil || (store{db, wrong}).checkKey(db) == nil {
		t.Fatal("restored database accepted a different key")
	}
	box, err := profileCipher(testDataKey)
	if err != nil {
		t.Fatal(err)
	}
	s := store{db, box}
	if err := s.checkKey(db); err != nil {
		t.Fatal(err)
	}
	var rows []storedGuest
	if err := s.db.Select("id").Find(&rows).Error; err != nil || len(rows) != 1 {
		t.Fatal("expected one restored profile")
	}
	g, err := s.get(context.Background(), rows[0].ID)
	if err != nil || g.Email != "owner@guest.test" || g.FirstName != "A" || g.LastName != "Guest" {
		t.Fatal("restored profile mismatch")
	}
	history, err := s.decisions(s.db, g.ID, false)
	if err != nil || len(history) != 2 || currentDecision(history).Granted {
		t.Fatal("restored choice mismatch")
	}
	t.Run("reconcile", func(t *testing.T) { testReconciliation(t, dsn, s, g) })
}

func TestPrivateFields(t *testing.T) {
	for _, bad := range []string{"", "zz", strings.Repeat("12", 16)} {
		if _, err := profileCipher(bad); err == nil {
			t.Fatal("invalid key accepted")
		}
	}
	box, err := profileCipher(testDataKey)
	if err != nil {
		t.Fatal(err)
	}
	s := store{box: box}
	g := Guest{ID: uuid.New(), Email: "private@example.invalid", Profile: Profile{FirstName: "Иван", LastName: "Guest", DateOfBirth: ptr("2000-02-29")}}
	row, err := s.encode(g)
	if err != nil {
		t.Fatal(err)
	}
	second, err := s.encode(g)
	if err != nil || bytes.Equal(row.Payload, second.Payload) || bytes.Contains(row.Payload, []byte(g.Email)) {
		t.Fatal("unexpected stored payload")
	}
	decoded, err := s.decode(row)
	if err != nil || !reflect.DeepEqual(g, decoded) {
		t.Fatal("round trip failed")
	}
	second.ID = uuid.New()
	if _, err := s.decode(second); err == nil {
		t.Fatal("owner mismatch accepted")
	}
	row.Payload[len(row.Payload)-1] ^= 1
	if _, err := s.decode(row); err == nil {
		t.Fatal("damaged data accepted")
	}
}

func TestProfileMigration(t *testing.T) {
	dsn := os.Getenv("GUEST_TEST_DATABASE_URL")
	if dsn == "" {
		t.Skip("use deploy/scripts/test-guest.ps1")
	}
	if !strings.HasSuffix(dsn, "/guest_test?sslmode=disable") {
		t.Fatal("guest_test required")
	}
	db, err := gorm.Open(postgres.Open(dsn), &gorm.Config{Logger: logger.Default.LogMode(logger.Silent)})
	must := func(err error) {
		t.Helper()
		if err != nil {
			t.Fatal(err)
		}
	}
	must(err)
	pool, err := db.DB()
	must(err)
	defer pool.Close()
	pool.SetMaxOpenConns(1)
	// A private schema keeps these migrations independent from API tests.
	name := "test_" + strings.ReplaceAll(uuid.NewString(), "-", "")
	must(db.Exec("CREATE SCHEMA " + name).Error)
	defer db.Exec("DROP SCHEMA " + name + " CASCADE")
	must(db.Exec("SET search_path TO " + name).Error)
	must(db.Exec(legacySchema).Error)
	must(db.Exec(`INSERT INTO guests(id,first_name,last_name,email,phone,date_of_birth,city,created_at,updated_at)
		SELECT gen_random_uuid(),'Тест','Guest','private@example.invalid','+123456789','2000-02-29','Lyon',now(),now()
		FROM generate_series(1,105)`).Error)
	var before, after []Guest
	must(db.Order("id").Find(&before).Error)
	box, err := profileCipher(testDataKey)
	must(err)
	s := store{db, box}
	must(db.Exec("ALTER TABLE guests ADD COLUMN unexpected text").Error)
	if s.migrate() == nil {
		t.Fatal("unexpected field silently lost")
	}
	must(db.Exec("ALTER TABLE guests DROP COLUMN unexpected").Error)
	must(s.migrate())
	must(s.migrate())
	var columns string
	must(db.Raw("SELECT string_agg(column_name, ',' ORDER BY column_name) FROM information_schema.columns WHERE table_schema=current_schema() AND table_name='guests'").Scan(&columns).Error)
	if columns != "created_at,id,payload,updated_at" {
		t.Fatal(columns)
	}
	other, err := profileCipher(strings.Repeat("cd", 32))
	must(err)
	wrong := store{db, other}
	if wrong.migrate() == nil || wrong.restoreLegacy() == nil {
		t.Fatal("wrong key accepted")
	}
	ctx := context.Background()
	for _, original := range before {
		got, err := s.get(ctx, original.ID)
		must(err)
		if !reflect.DeepEqual(got, original) {
			t.Fatal("migrated profile changed")
		}
	}
	must(s.restoreLegacy())
	must(db.Order("id").Find(&after).Error)
	if !reflect.DeepEqual(before, after) {
		t.Fatal("rollback lost data")
	}
	must(s.migrate())
	guest := before[0]
	must(db.Exec("UPDATE guests SET payload=decode(repeat('00',45),'hex') WHERE id=?", guest.ID).Error)
	if s.update(ctx, &guest) == nil || s.restoreLegacy() == nil {
		t.Fatal("corrupt record accepted")
	}
	must(s.checkKey(db))
}
