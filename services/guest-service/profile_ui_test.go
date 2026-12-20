package main

import (
	"context"
	"encoding/base64"
	"encoding/json"
	"net"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/gin-gonic/gin"
	"github.com/google/uuid"
)

// Explicitly opt in with test-guest.ps1 -Preview. This fixture is excluded from the service image.
func TestProfilePreview(t *testing.T) {
	marker := os.Getenv("GUEST_UI_PREVIEW")
	if marker == "" {
		t.Skip("manual profile preview only")
	}
	dsn := os.Getenv("GUEST_TEST_DATABASE_URL")
	if !strings.HasSuffix(dsn, "/guest_test?sslmode=disable") {
		t.Fatal("guest_test required")
	}
	profiles, err := openProfiles(dsn, testDataKey, false)
	if err != nil {
		t.Fatal(err)
	}
	db, err := profiles.db.DB()
	if err != nil {
		t.Fatal(err)
	}
	defer db.Close()
	type session struct {
		identity
		Name string `json:"name"`
	}
	accounts := map[string]session{}
	tokens := map[string]string{}
	for path, name := range map[string]string{"/first": "Ada Example", "/second": "Sam", "/pending": "Terry Example", "/order": "Alex Example"} {
		account := session{identity{Subject: uuid.NewString(), Email: path[1:] + "@guest.test", Expires: time.Now().Unix() + 900, Role: "guest"}, name}
		data, _ := json.Marshal(account)
		token := "fixture." + base64.RawURLEncoding.EncodeToString(data) + ".local"
		accounts["Bearer "+token] = account
		tokens[path] = token
		if path == "/order" {
			err := profiles.create(context.Background(), &Guest{ID: uuid.MustParse(account.Subject), Email: account.Email,
				Profile: Profile{FirstName: "Alex", LastName: "Example", Preferences: &Preferences{RoomType: "twin", Floor: "high"}}})
			if err != nil {
				t.Fatal(err)
			}
		}
	}
	auth := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		account, ok := accounts[r.Header.Get("Authorization")]
		if !ok {
			w.WriteHeader(401)
			return
		}
		json.NewEncoder(w).Encode(map[string]any{"claims": account})
	}))
	defer auth.Close()
	gin.SetMode(gin.TestMode)
	a := &api{profiles: profiles, authURL: auth.URL + "/validate-token", client: auth.Client()}
	root := filepath.Join("..", "..", "frontend", "booking-frontend", "dist")
	if _, err := os.Stat(filepath.Join(root, "index.html")); err != nil {
		t.Fatal("Build the same-origin frontend first")
	}
	mux := http.NewServeMux()
	mux.HandleFunc("DELETE /api/auth/me", func(w http.ResponseWriter, r *http.Request) {
		account, ok := accounts[r.Header.Get("Authorization")]
		var body struct{ Confirm string }
		if !ok || json.NewDecoder(r.Body).Decode(&body) != nil || body.Confirm != "DELETE" {
			w.WriteHeader(400)
			return
		}
		if account.Name == "Ada Example" {
			w.WriteHeader(409)
			w.Write([]byte(`{"code":"active_booking"}`))
			return
		}
		if account.Name == "Terry Example" {
			w.WriteHeader(202)
			return
		}
		if err := profiles.erase(r.Context(), uuid.MustParse(account.Subject)); err != nil {
			w.WriteHeader(503)
			return
		}
		w.WriteHeader(204)
	})
	mux.HandleFunc("GET /api/bookings/history", func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Content-Type", "application/json")
		w.Write([]byte(`{"bookings":[],"page":1,"pageSize":20,"summary":{"totalBookings":0,"confirmedBookings":0,"pastStays":0,"confirmedTotals":[],"totalSpent":[]}}`))
	})
	mux.Handle("/api/guests", a.router())
	mux.Handle("/api/guests/", a.router())
	mux.HandleFunc("GET /api/rooms/search", func(w http.ResponseWriter, r *http.Request) {
		rooms := []map[string]any{}
		for index, floor := range []int{1, 2, 3} {
			rooms = append(rooms, map[string]any{"id": floor, "hotel_id": 1, "room_number": floor*100 + 1, "floor": floor,
				"room_type": []string{"single", "twin", "twin"}[index], "capacity": 2, "bed_type": "Single", "size": 20,
				"accommodation_type": "room", "hotel": map[string]any{"id": 1, "name": "Test Hotel", "city": "Bath", "country": "UK"}})
		}
		json.NewEncoder(w).Encode(map[string]any{"total_pages": 1, "rooms": rooms})
	})
	mux.HandleFunc("/hotels/1", func(w http.ResponseWriter, r *http.Request) { http.ServeFile(w, r, filepath.Join(root, "index.html")) })
	mux.HandleFunc("/api/", func(w http.ResponseWriter, _ *http.Request) { w.Write([]byte("[]")) })
	mux.HandleFunc("/profile", func(w http.ResponseWriter, r *http.Request) { http.ServeFile(w, r, filepath.Join(root, "index.html")) })
	mux.Handle("/assets/", http.FileServer(http.Dir(root)))
	mux.Handle("/mark.svg", http.FileServer(http.Dir(root)))
	mux.HandleFunc("/", func(w http.ResponseWriter, r *http.Request) {
		token, ok := tokens[r.URL.Path]
		if !ok {
			http.NotFound(w, r)
			return
		}
		http.Redirect(w, r, "/profile?token="+token, http.StatusFound)
	})
	listener, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	preview := httptest.NewUnstartedServer(mux)
	preview.Listener.Close()
	preview.Listener = listener
	preview.Start()
	defer preview.Close()
	t.Logf("Room order: %s/order and %s/hotels/1", preview.URL, preview.URL)
	t.Logf("Open %s/first, %s/second and %s/pending. Preview stops after ten minutes.", preview.URL, preview.URL, preview.URL)
	deadline := time.Now().Add(10 * time.Minute)
	for time.Now().Before(deadline) {
		if _, err := os.Stat(marker); err != nil {
			return
		}
		time.Sleep(500 * time.Millisecond)
	}
}
