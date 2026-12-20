package services

import (
	"context"
	"encoding/json"
	"io"
	"log"
	"net/http"
	"time"

	"github.com/vshengur/bookings.auth-service/models"
	"github.com/vshengur/bookings.auth-service/repository"
)

type Erasure struct {
	Accounts repository.Accounts
	Client   *http.Client
	Sign     func(*models.User, string) (string, error)
}

const bookingURL = "http://bookings-service/internal/guests/me"

func (e Erasure) request(ctx context.Context, method, url, bearer string, body any) int {
	req, err := http.NewRequestWithContext(ctx, method, url, nil)
	if err != nil {
		return 0
	}
	req.Header.Set("Authorization", bearer)
	if method == http.MethodDelete {
		req.Header.Set("X-Confirm-Erasure", "DELETE")
	}
	res, err := e.Client.Do(req)
	if err != nil {
		return 0
	}
	defer res.Body.Close()
	if body != nil && (res.StatusCode == 409 || res.StatusCode == 200) {
		data, err := io.ReadAll(io.LimitReader(res.Body, 513))
		if err != nil || len(data) > 512 || json.Unmarshal(data, body) != nil {
			return 0
		}
	}
	return res.StatusCode
}

// Only the interactive request may initiate closure. A crash leaves a durable
// verify job. A known rejection clears it in the same transaction.
func (e Erasure) Start(ctx context.Context, sub, email, role, bearer string) (int, string) {
	job, err := e.Accounts.Begin(ctx, sub, email, role)
	if err != nil {
		return 503, ""
	}
	code := ""
	accepted := false
	found, err := e.Accounts.Advance(ctx, job, func(u *models.User) repository.Outcome {
		if u.ErasurePhase != repository.Verify {
			return repository.Retry
		}
		var denial struct{ Code string }
		switch e.request(ctx, http.MethodDelete, bookingURL, bearer, &denial) {
		case 204:
			accepted = true
			return repository.Closed
		case 409:
			if denial.Code == "active_booking" || denial.Code == "unsettled_payment" {
				code = denial.Code
				return repository.Open
			}
		}
		return repository.Retry
	})
	if err != nil || !found {
		return 503, ""
	}
	if code != "" {
		return 409, code
	}
	if !accepted {
		return 503, ""
	}
	// The accepted state has committed, even if the caller disconnects now.
	done := false
	_, err = e.Accounts.Advance(ctx, job, func(u *models.User) repository.Outcome {
		result := e.resume(ctx, u)
		done = result == repository.Removed
		return result
	})
	if err == nil && done {
		return 204, ""
	}
	return 202, ""
}

func (e Erasure) resume(ctx context.Context, u *models.User) repository.Outcome {
	switch u.ErasurePhase {
	case repository.Verify:
		token, err := e.Sign(u, "closure")
		if err != nil {
			return repository.Retry
		}
		var result struct{ Closed *bool }
		if e.request(ctx, http.MethodGet, bookingURL+"/closure", "Bearer "+token, &result) != 200 || result.Closed == nil {
			return repository.Retry
		}
		if !*result.Closed {
			return repository.Open
		}
		return repository.Closed
	case repository.Cleanup:
		for _, op := range []struct{ scope, host string }{{"notification", "notification-service:8080"}, {"profile", "guest-service:8080"}} {
			token, err := e.Sign(u, op.scope)
			if err != nil || e.request(ctx, http.MethodDelete, "http://"+op.host+"/internal/guests/me", "Bearer "+token, nil) != 204 {
				return repository.Retry
			}
		}
		return repository.Removed
	}
	return repository.Retry
}

func (e Erasure) ResumeNext(parent context.Context) (bool, error) {
	ctx, cancel := context.WithTimeout(parent, 16*time.Second)
	defer cancel()
	return e.Accounts.Advance(ctx, "", func(u *models.User) repository.Outcome {
		outcome := e.resume(ctx, u)
		if outcome == repository.Retry {
			log.Printf("erasure deferred phase=%s attempt=%d", u.ErasurePhase, u.Attempts+1)
		}
		return outcome
	})
}

func (e Erasure) Run(ctx context.Context) {
	ticker := time.NewTicker(2 * time.Second)
	defer ticker.Stop()
	for ctx.Err() == nil {
		found, err := e.ResumeNext(ctx)
		if err != nil {
			log.Print("erasure queue unavailable")
		} else if found {
			continue
		}
		select {
		case <-ctx.Done():
			return
		case <-ticker.C:
		}
	}
}
