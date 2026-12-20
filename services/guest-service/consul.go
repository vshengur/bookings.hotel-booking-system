package main

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"io"
	"log"
	"net"
	"net/http"
	"os"
	"time"
)

// Use the pod IP for both discovery and the health check. A Service VIP
// could send a failing pod's probe to another, healthy replica.
type registration struct {
	ID, Name, Address string
	Port              int
	Check             struct {
		HTTP, Interval, Timeout, DeregisterCriticalServiceAfter string
	}
}

func newRegistration(host, ip string) registration {
	r := registration{ID: "guest-service-" + host, Name: "guest-service", Address: ip, Port: 8080}
	r.Check.HTTP = "http://" + net.JoinHostPort(ip, "8080") + "/health"
	r.Check.Interval = "10s"
	r.Check.Timeout = "3s"
	r.Check.DeregisterCriticalServiceAfter = "2m"
	return r
}

func (r registration) watch(ctx context.Context, endpoint string, interval time.Duration) {
	client := &http.Client{Timeout: 3 * time.Second, CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse }}
	payload, err := json.Marshal(r)
	if err != nil {
		log.Print("unable to encode Consul registration")
		return
	}
	call := func(ctx context.Context, method, path string, data []byte) int {
		req, err := http.NewRequestWithContext(ctx, method, endpoint+"/v1/agent/service/"+path, bytes.NewReader(data))
		if err != nil {
			return 0
		}
		if data != nil {
			req.Header.Set("Content-Type", "application/json")
		}
		resp, err := client.Do(req)
		if err != nil {
			return 0
		}
		defer resp.Body.Close()
		_, _ = io.Copy(io.Discard, io.LimitReader(resp.Body, 65536))
		return resp.StatusCode
	}
	tick := time.NewTicker(interval)
	defer tick.Stop()
	registered := false
	for {
		// Consul dev agents lose the catalog on restart. Don't reset a live check.
		if registered {
			registered = call(ctx, http.MethodGet, r.ID, nil) != http.StatusNotFound
		}
		if !registered && ctx.Err() == nil {
			registered = call(ctx, http.MethodPut, "register", payload) == http.StatusOK
			if !registered {
				log.Print("Consul registration failed, will retry")
			}
		}
		select {
		case <-tick.C:
		case <-ctx.Done():
			if call(context.Background(), http.MethodPut, "deregister/"+r.ID, nil) != http.StatusOK {
				log.Print("Consul deregistration failed, waiting for critical check cleanup")
			}
			return
		}
	}
}

func discoverPod() (registration, error) {
	host, err := os.Hostname()
	if err != nil {
		return registration{}, err
	}
	ips, err := net.LookupIP(host)
	if err != nil {
		return registration{}, err
	}
	for _, ip := range ips {
		if ip.IsGlobalUnicast() {
			return newRegistration(host, ip.String()), nil
		}
	}
	return registration{}, fmt.Errorf("pod address unavailable")
}
