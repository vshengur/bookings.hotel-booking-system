package main

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"time"

	"github.com/gin-gonic/gin"
	"github.com/google/uuid"
	"gorm.io/gorm"
)

const roomOrderVersion = 1

type decision struct {
	Purpose   string     `json:"purpose"`
	Version   int        `json:"version"`
	Revision  int64      `json:"revision"`
	Granted   bool       `json:"granted"`
	ChangedAt *time.Time `json:"changedAt"`
	Reason    string     `json:"reason,omitempty"`
}

type choice struct {
	Version  int    `json:"version"`
	Revision *int64 `json:"revision"`
	Granted  *bool  `json:"granted"`
}

func decisionKey(owner uuid.UUID, revision int64) []byte {
	return []byte(fmt.Sprintf("room-order/%s/%d", owner, revision))
}

func currentDecision(history []decision) decision {
	current := decision{Purpose: "room-order", Version: roomOrderVersion}
	if len(history) != 0 {
		last := history[len(history)-1]
		if last.Version == roomOrderVersion {
			return last
		}
		// A change in purpose text requires a new affirmative choice.
		current.Revision = last.Revision
	}
	return current
}

func (s store) decisions(db *gorm.DB, owner uuid.UUID, latest bool) ([]decision, error) {
	q := db.Table("room_order_decisions").Where("owner = ?", owner).Order("revision DESC")
	if latest {
		q = q.Limit(1)
	}
	var rows []struct {
		Revision int64
		Payload  []byte
	}
	if err := q.Find(&rows).Error; err != nil {
		return nil, err
	}
	history := make([]decision, len(rows))
	for i, row := range rows {
		data, err := s.box.Open(nil, nil, row.Payload, decisionKey(owner, row.Revision))
		if err != nil {
			return nil, err
		}
		var d decision
		if err = json.Unmarshal(data, &d); err != nil {
			return nil, err
		}
		history[len(rows)-1-i] = d
	}
	return history, nil
}

var staleChoice = errors.New("consent changed")

func (s store) decide(ctx context.Context, owner uuid.UUID, input choice) (decision, error) {
	var result decision
	err := s.db.WithContext(ctx).Transaction(func(tx *gorm.DB) error {
		if err := lockSubject(tx, owner); err != nil {
			return err
		}
		var erased bool
		if err := tx.Raw("SELECT EXISTS (SELECT FROM closed_guests WHERE subject_hash=sha256(uuid_send(?::uuid)))", owner).Scan(&erased).Error; err != nil {
			return err
		}
		if erased {
			return closed
		}
		history, err := s.decisions(tx, owner, true)
		if err != nil {
			return err
		}
		result = currentDecision(history)
		if input.Version != roomOrderVersion || *input.Revision != result.Revision {
			return staleChoice
		}
		if result.Granted == *input.Granted {
			return nil
		}
		result, err = s.appendDecision(tx, owner, result, *input.Granted, "")
		return err
	})
	return result, err
}

func (s store) appendDecision(tx *gorm.DB, owner uuid.UUID, previous decision, granted bool, reason string) (decision, error) {
	now := time.Now().UTC()
	next := decision{Purpose: "room-order", Version: roomOrderVersion, Revision: previous.Revision + 1,
		Granted: granted, ChangedAt: &now, Reason: reason}
	data, err := json.Marshal(next)
	if err != nil {
		return decision{}, err
	}
	payload := s.box.Seal(nil, nil, data, decisionKey(owner, next.Revision))
	return next, tx.Exec("INSERT INTO room_order_decisions(owner,revision,payload) VALUES (?,?,?)", owner, next.Revision, payload).Error
}

// Reject duplicate or differently cased fields so one request cannot express conflicting choices.
func readChoice(r io.Reader, input *choice) bool {
	decoder := json.NewDecoder(r)
	if start, err := decoder.Token(); err != nil || start != json.Delim('{') {
		return false
	}
	fields := map[string]any{"version": &input.Version, "revision": &input.Revision, "granted": &input.Granted}
	for decoder.More() {
		key, err := decoder.Token()
		name, ok := key.(string)
		if err != nil || !ok || fields[name] == nil || decoder.Decode(fields[name]) != nil {
			return false
		}
		delete(fields, name)
	}
	end, err := decoder.Token()
	return err == nil && end == json.Delim('}') && decoder.Decode(new(any)) == io.EOF &&
		input.Granted != nil && input.Revision != nil && *input.Revision >= 0 && input.Version >= 1
}

func (a *api) roomOrder(c *gin.Context) {
	if c.Request.URL.RawQuery != "" {
		c.Status(400)
		return
	}
	owner := c.MustGet("owner").(uuid.UUID)
	ctx := c.Request.Context()
	if c.Request.Method == http.MethodGet {
		history, err := a.profiles.decisions(a.profiles.db.WithContext(ctx), owner, true)
		if err != nil {
			c.Status(503)
			return
		}
		c.JSON(200, currentDecision(history))
		return
	}
	var input choice
	if c.ContentType() != "application/json" || !readChoice(http.MaxBytesReader(c.Writer, c.Request.Body, 512), &input) {
		c.Status(400)
		return
	}
	result, err := a.profiles.decide(ctx, owner, input)
	switch {
	case errors.Is(err, staleChoice):
		c.Status(409)
	case errors.Is(err, closed):
		c.Status(410)
	case err != nil:
		c.Status(503)
	default:
		c.JSON(200, result)
	}
}
