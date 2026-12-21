package main

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"os"
	"strings"
	"testing"
	"time"

	"github.com/gin-gonic/gin"
	"github.com/google/uuid"
	guestv1 "github.com/vshengur/bookings.guest-service/gen/guest/v1"
	"google.golang.org/grpc"
	"google.golang.org/grpc/codes"
	"google.golang.org/grpc/credentials/insecure"
	"google.golang.org/grpc/metadata"
	"google.golang.org/grpc/status"
	"google.golang.org/grpc/test/bufconn"
)

type exportTransport func(*http.Request) (*http.Response, error)

func (f exportTransport) RoundTrip(r *http.Request) (*http.Response, error) { return f(r) }

func TestValidation(t *testing.T) {
	for _, bad := range []Profile{
		{FirstName: " ", LastName: "Smith"}, {FirstName: "Joe", LastName: strings.Repeat("Ж", 201)},
		{FirstName: "Joe", LastName: "Smith", Phone: "123"}, {FirstName: "Joe", LastName: "Smith", Phone: "+00000"},
		{FirstName: "Joe", LastName: "Smith", DateOfBirth: ptr("2100-01-01")},
		{FirstName: "Joe", LastName: "Smith", DateOfBirth: ptr("2024-02-30")},
	} {
		if bad.validate(time.Now()) {
			t.Fatal("invalid profile accepted")
		}
	}
}

func ptr(s BirthDate) *BirthDate { return &s }

func TestProfile(t *testing.T) {
	dsn := os.Getenv("GUEST_TEST_DATABASE_URL")
	if dsn == "" {
		t.Skip("use deploy/scripts/test-guest.ps1")
	}
	if !strings.HasSuffix(dsn, "/guest_test?sslmode=disable") {
		t.Fatal("guest_test required")
	}
	s, err := openProfiles(dsn, testDataKey, false)
	if err != nil {
		t.Fatal(err)
	}
	db, err := s.db.DB()
	if err != nil {
		t.Fatal(err)
	}
	defer db.Close()
	if err := s.migrate(); err != nil {
		t.Fatal(err)
	}
	owner, other := uuid.New(), uuid.New()
	auth := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path != "/validate-token" {
			w.WriteHeader(404)
			return
		}
		claims := identity{Subject: owner.String(), Email: "owner@guest.test", Role: "guest", Expires: time.Now().Unix() + 120}
		switch r.Header.Get("Authorization") {
		case "Bearer owner":
		case "Bearer expired":
			claims.Expires = 1
		case "Bearer admin":
			claims.Role = "admin"
			claims.Subject = other.String()
		case "Bearer other":
			claims.Subject = other.String()
			claims.Email = "other@guest.test"
		case "Bearer missing":
			claims.Subject = ""
		case "Bearer unavailable":
			w.WriteHeader(500)
			return
		default:
			w.WriteHeader(401)
			return
		}
		json.NewEncoder(w).Encode(map[string]any{"claims": claims})
	}))
	defer auth.Close()
	gin.SetMode(gin.TestMode)
	a := &api{profiles: s, authURL: auth.URL + "/validate-token", client: auth.Client(), serviceKey: uuid.NewString()}
	router := a.router()
	request := func(method, path, token, body string) *httptest.ResponseRecorder {
		req := httptest.NewRequest(method, path, strings.NewReader(body))
		req.Header.Set("Content-Type", "application/json")
		if token != "" {
			req.Header.Set("Authorization", "Bearer "+token)
		}
		req.Header.Set("X-Role", "admin")
		if method == "DELETE" && body == "" {
			req.Header.Set("X-Confirm-Erasure", "DELETE")
		}
		req.Header.Set("X-Service-Key", a.serviceKey)
		w := httptest.NewRecorder()
		router.ServeHTTP(w, req)
		return w
	}
	check := func(code int, method, path, token, body string) string {
		t.Helper()
		w := request(method, path, token, body)
		if w.Code != code {
			t.Fatalf("%s %s: got %d, want %d", method, path, w.Code, code)
		}
		return w.Body.String()
	}
	const base = "/api/guests"
	const me = base + "/me"
	const body = `{"firstName":" Alice ","lastName":"Guest","phone":"+12125550123","dateOfBirth":"2000-02-29","address":{"city":"Paris"}}`
	const edit = `{"firstName":"A","lastName":"Guest"}`
	check(200, "GET", "/health", "", "")
	for _, token := range []string{"", "invalid", "expired", "missing"} {
		check(401, "GET", me, token, "")
		check(401, "GET", me+"/export", token, "")
	}
	check(503, "GET", me, "unavailable", "")
	check(404, "GET", me, "owner", "")
	check(404, "PUT", me, "owner", edit)
	for _, extra := range []string{`,"id":"spoof"}`, `,"email":"other@guest.test"}`, `,"role":"admin"}`, `} {}`} {
		check(400, "POST", base, "owner", strings.TrimSuffix(body, "}")+extra)
	}
	results := make(chan int, 5)
	for i := 0; i < 5; i++ {
		go func() { results <- request("POST", base, "owner", body).Code }()
	}
	counts := map[int]int{}
	for i := 0; i < 5; i++ {
		counts[<-results]++
	}
	if counts[201] != 1 || counts[409] != 4 {
		t.Fatal(counts)
	}
	profile := check(200, "GET", me+"?guestId="+other.String(), "owner", "")
	var saved Guest
	if err = json.Unmarshal([]byte(profile), &saved); err != nil || saved.ID != owner || saved.FirstName != "Alice" ||
		saved.Email != "owner@guest.test" || saved.Address.City != "Paris" || saved.DateOfBirth == nil || *saved.DateOfBirth != "2000-02-29" {
		t.Fatalf("wrong saved profile %s: %v", profile, err)
	}
	const consent = me + "/consents/room-order"
	const allow = `{"version":1,"revision":0,"granted":true}`
	const withdraw = `{"version":1,"revision":1,"granted":false}`
	t.Run("consent", func(t *testing.T) {
		for _, method := range []string{"GET", "PUT"} {
			check(401, method, consent, "", allow)
			check(400, method, consent+"?guestId="+owner.String(), "admin", allow)
		}
		initial := check(200, "GET", consent, "owner", "")
		if !strings.Contains(initial, `"granted":false`) || !strings.Contains(initial, `"changedAt":null`) {
			t.Fatal(initial)
		}
		for _, bad := range []string{`{}`, allow + allow, `{"version":1,"revision":0}`, `{"version":1,"granted":true}`,
			`{"version":1,"revision":0,"granted":false,"granted":true}`, `{"version":1,"revision":0,"Granted":true}`,
			strings.TrimSuffix(allow, "}") + `,"guestId":"other"}`, strings.Repeat(" ", 520) + allow} {
			check(400, "PUT", consent, "owner", bad)
		}
		check(409, "PUT", consent, "owner", strings.Replace(allow, "1", "2", 1))
		results := make(chan int, 2)
		for i := 0; i < 2; i++ {
			go func() { results <- request("PUT", consent, "owner", allow).Code }()
		}
		first, second := <-results, <-results
		if !(first == 200 && second == 409 || first == 409 && second == 200) {
			t.Fatal(first, second)
		}
		if check(200, "GET", consent, "admin", "") != initial {
			t.Fatal("cross-account consent")
		}
		again := check(200, "PUT", consent, "owner", `{"version":1,"revision":1,"granted":true}`)
		if !strings.Contains(again, `"revision":1`) {
			t.Fatal(again)
		}
		check(200, "PUT", consent, "owner", withdraw)
		check(409, "PUT", consent, "owner", allow)
		history, err := s.decisions(s.db, owner, false)
		if err != nil || len(history) != 2 || !history[0].Granted || history[1].Granted || history[1].ChangedAt == nil {
			t.Fatal(history, err)
		}
		if currentDecision([]decision{{Version: 2, Granted: true}}).Granted {
			t.Fatal("reused another version")
		}
		var raw []byte
		if err := s.db.Raw("SELECT payload FROM room_order_decisions WHERE owner=? AND revision=1", owner).Row().Scan(&raw); err != nil {
			t.Fatal(err)
		}
		if bytes.Contains(raw, []byte("granted")) {
			t.Fatal("plaintext consent")
		}
		if _, err := s.box.Open(nil, nil, raw, decisionKey(other, 1)); err == nil {
			t.Fatal("decision owner mismatch accepted")
		}
		if _, err := s.box.Open(nil, nil, raw, decisionKey(owner, 2)); err == nil {
			t.Fatal("decision revision mismatch accepted")
		}
	})
	t.Run("export", func(t *testing.T) {
		realClient := a.client
		defer func() { a.client = realClient }()
		const path = me + "/export"
		check(400, "GET", path+"?guestId="+owner.String(), "admin", "")
		bookingID := uuid.New()
		mode := "ok"
		a.client = &http.Client{Transport: exportTransport(func(r *http.Request) (*http.Response, error) {
			if r.URL.Host == strings.TrimPrefix(auth.URL, "http://") {
				return http.DefaultTransport.RoundTrip(r)
			}
			if r.Header.Get("Authorization") != "Bearer owner" || r.Method != "GET" {
				return nil, fmt.Errorf("bad session")
			}
			data := map[string]any{"owner": owner, "private": "DO_NOT_EXPORT"}
			switch r.URL.Host + r.URL.Path {
			case "bookings-service/internal/guests/me/bookings":
				data["bookings"] = []any{map[string]any{"id": bookingID, "internal": "DO_NOT_EXPORT", "items": []any{map[string]any{"nightlyAmount": 19.95, "nightlyAmounts": []float64{19.95, 20.12}, "subtotalAmount": 40.07}}}}
				data["payments"] = []any{map[string]any{"bookingId": bookingID, "amountMinor": 1995, "providerRef": "DO_NOT_EXPORT"}}
			case "notification-service:8080/internal/guests/me/notifications":
				data["notifications"] = []any{}
				data["emailEnabled"] = false
				if mode == "wrong" {
					data["owner"] = other
				}
				if mode == "missing" {
					delete(data, "notifications")
				}
				if mode == "down" {
					return nil, fmt.Errorf("service down")
				}
			default:
				return nil, fmt.Errorf("unexpected URL")
			}
			b, _ := json.Marshal(data)
			return &http.Response{StatusCode: 200, Body: io.NopCloser(bytes.NewReader(b))}, nil
		})}
		w := request("GET", path, "owner", "")
		if w.Code != 200 || w.Header().Get("Cache-Control") != "no-store" || !strings.HasPrefix(w.Header().Get("Content-Disposition"), "attachment;") ||
			strings.Contains(w.Body.String(), "DO_NOT_EXPORT") || strings.Contains(w.Body.String(), "Bearer") || !strings.Contains(w.Body.String(), "19.95") {
			t.Fatal("invalid export or unexpected fields")
		}
		var file struct {
			Profile          Guest
			Bookings         []stay
			Payments         []payment
			EmailEnabled     *bool
			RoomOrderConsent decision
			ConsentHistory   []decision
		}
		if json.Unmarshal(w.Body.Bytes(), &file) != nil || file.Profile.ID != owner || file.Profile.Address.City != "Paris" ||
			len(file.ConsentHistory) != 2 || file.RoomOrderConsent.Revision != 2 || file.RoomOrderConsent.Granted ||
			len(file.Bookings) != 1 || file.Bookings[0].ID != bookingID || len(file.Payments) != 1 || file.Payments[0].AmountMinor != 1995 || file.EmailEnabled == nil || *file.EmailEnabled {
			t.Fatal("incomplete export")
		}
		item := file.Bookings[0].Items[0]
		if len(item.NightlyAmounts) != 2 || item.NightlyAmounts[1] != "20.12" || item.SubtotalAmount != "40.07" {
			t.Fatal("missing price breakdown")
		}
		for _, mode = range []string{"down", "wrong", "missing"} {
			bad := request("GET", path, "owner", "")
			if bad.Code != 503 || bad.Body.Len() != 0 || bad.Header().Get("Content-Disposition") != "" {
				t.Fatal("partial export")
			}
		}
	})
	check(404, "GET", me, "other", "")
	check(403, "GET", base+"/"+owner.String(), "other", "")
	check(400, "GET", base+"/invalid", "admin", "")
	if check(200, "GET", base+"/"+owner.String(), "admin", "") != profile {
		t.Fatal("admin lookup mismatch")
	}
	check(400, "PUT", me, "owner", `{"firstName":"","lastName":"Guest"}`)
	for _, bad := range []string{`{"floor":"roof"}`, `{"roomType":"other"}`, `{"owner":"fake"}`} {
		check(400, "PUT", me, "owner", strings.TrimSuffix(edit, "}")+`,"preferences":`+bad+"}")
	}
	const preferences = `"preferences":{"roomType":"twin","floor":"high"}`
	check(200, "PUT", me, "owner", strings.TrimSuffix(edit, "}")+","+preferences+"}")
	changed := check(200, "PUT", me, "owner", edit)
	if !strings.Contains(changed, preferences) || !strings.Contains(changed, `"dateOfBirth":null`) || !strings.Contains(changed, `"city":""`) ||
		changed != check(200, "GET", me, "owner", "") {
		t.Fatalf("incorrect replacement %s", changed)
	}
	if s.restoreLegacy() == nil {
		t.Fatal("rollback would have lost preferences")
	}
	check(200, "PUT", me, "owner", strings.TrimSuffix(edit, "}")+`,"preferences":{}}`)
	if strings.Contains(check(200, "GET", me, "owner", ""), "twin") {
		t.Fatal("preferences not cleared")
	}
	t.Run("erasure", func(t *testing.T) {
		const path = "/internal/guests/me"
		check(200, "PUT", consent, "other", allow)
		check(201, "POST", base, "other", body)
		check(401, "DELETE", path, "", "")
		check(400, "DELETE", path, "other", "no-confirmation")
		check(403, "DELETE", path, "admin", "")
		check(400, "DELETE", path+"?guestId="+owner.String(), "other", "")
		check(200, "GET", me, "other", "")
		check(204, "DELETE", path, "other", "")
		check(204, "DELETE", path, "other", "")
		check(404, "GET", me, "other", "")
		check(410, "POST", base, "other", body)
		check(410, "PUT", consent, "other", allow)
		if history, err := s.decisions(s.db, other, false); err != nil || len(history) != 0 {
			t.Fatal("history survived erasure")
		}
		check(404, "PUT", me, "other", edit)
		check(200, "GET", me, "owner", "")
	})
	metrics := check(200, "GET", "/metrics", "", "")
	if !strings.Contains(metrics, "guest_http_requests_total") || strings.Contains(metrics, owner.String()) {
		t.Fatal("metrics leaked id or missing")
	}

	l := bufconn.Listen(1024 * 1024)
	server := grpc.NewServer()
	guestv1.RegisterGuestServiceServer(server, a)
	go server.Serve(l)
	defer server.Stop()
	conn, err := grpc.NewClient("passthrough:///guest", grpc.WithTransportCredentials(insecure.NewCredentials()),
		grpc.WithContextDialer(func(ctx context.Context, _ string) (net.Conn, error) { return l.DialContext(ctx) }))
	if err != nil {
		t.Fatal(err)
	}
	defer conn.Close()
	client := guestv1.NewGuestServiceClient(conn)
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	for _, tc := range []struct {
		key, id string
		want    codes.Code
	}{
		{"bad", owner.String(), codes.Unauthenticated}, {a.serviceKey, "bad", codes.InvalidArgument},
		{a.serviceKey, other.String(), codes.NotFound}, {a.serviceKey, owner.String(), codes.OK},
	} {
		call := metadata.AppendToOutgoingContext(ctx, "x-service-key", tc.key)
		result, err := client.GetGuestEmail(call, &guestv1.GetGuestEmailRequest{GuestId: tc.id})
		if status.Code(err) != tc.want || (err == nil && result.Email != "owner@guest.test") {
			t.Fatal(fmt.Sprint("unexpected RPC: ", err))
		}
	}
}
