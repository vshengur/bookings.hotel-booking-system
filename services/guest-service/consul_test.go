package main

import (
	"context"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"sync/atomic"
	"testing"
	"time"
)

func TestConsulLifecycle(t *testing.T) {
	pod := newRegistration("test-1", "10.1.2.3")
	var attempts, checks atomic.Int32
	var deregistered atomic.Bool
	ctx, cancel := context.WithTimeout(context.Background(), 3*time.Second)
	defer cancel()
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		switch r.Method + " " + r.URL.Path {
		case "PUT /v1/agent/service/register":
			var got registration
			if json.NewDecoder(r.Body).Decode(&got) != nil || got != pod || got.Name != "guest-service" ||
				got.Address != "10.1.2.3" || got.Port != 8080 || got.Check.HTTP != "http://10.1.2.3:8080/health" ||
				got.Check.Interval == "" || got.Check.DeregisterCriticalServiceAfter == "" {
				t.Error("bad registration")
			}
			if attempts.Add(1) == 1 {
				w.WriteHeader(503)
			}
		case "GET /v1/agent/service/guest-service-test-1":
			switch checks.Add(1) {
			case 2:
				w.WriteHeader(404) // agent restarted
			case 3:
				cancel()
			}
		case "PUT /v1/agent/service/deregister/guest-service-test-1":
			deregistered.Store(true)
		default:
			t.Errorf("unexpected path %s", r.URL.Path)
			w.WriteHeader(400)
		}
	}))
	defer server.Close()
	pod.watch(ctx, server.URL, 10*time.Millisecond)
	if attempts.Load() != 3 || checks.Load() != 3 || !deregistered.Load() {
		t.Fatalf("registrations=%d checks=%d deregistered=%t", attempts.Load(), checks.Load(), deregistered.Load())
	}
}
