package main

import (
	"context"
	"encoding/json"
	"fmt"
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
		if token != "" {
			req.Header.Set("Authorization", "Bearer "+token)
		}
		req.Header.Set("X-Role", "admin")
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
