package main

import (
	"context"
	"crypto/aes"
	"crypto/cipher"
	"encoding/hex"
	"encoding/json"
	"errors"
	"time"

	"github.com/google/uuid"
	"gorm.io/gorm"
	"gorm.io/gorm/clause"
)

type store struct {
	db  *gorm.DB
	box cipher.AEAD
}

type storedGuest struct {
	ID        uuid.UUID `gorm:"type:uuid;primaryKey"`
	Payload   []byte
	CreatedAt time.Time
	UpdatedAt time.Time
}

func (storedGuest) TableName() string { return "guests" }

var conflict = errors.New("profile already exists")

func profileCipher(encoded string) (cipher.AEAD, error) {
	key, err := hex.DecodeString(encoded)
	if err != nil || len(key) != 32 {
		return nil, errors.New("GUEST_PROFILE_KEY must encode 32 bytes in hexadecimal")
	}
	block, err := aes.NewCipher(key)
	if err != nil {
		return nil, err
	}
	return cipher.NewGCMWithRandomNonce(block)
}

type privateFields struct {
	Email string `json:"email"`
	Profile
}

func (s store) encode(g Guest) (storedGuest, error) {
	plain, err := json.Marshal(privateFields{g.Email, g.Profile})
	if err != nil {
		return storedGuest{}, err
	}
	// The standard library generates and prepends the nonce. Bind the row to
	// the authenticated owner so payloads cannot be moved between guests.
	payload := s.box.Seal(nil, nil, plain, g.ID[:])
	return storedGuest{g.ID, payload, g.CreatedAt, g.UpdatedAt}, nil
}

func (s store) decode(row storedGuest) (Guest, error) {
	plain, err := s.box.Open(nil, nil, row.Payload, row.ID[:])
	if err != nil {
		return Guest{}, err
	}
	var fields privateFields
	if err := json.Unmarshal(plain, &fields); err != nil {
		return Guest{}, err
	}
	return Guest{ID: row.ID, Email: fields.Email, Profile: fields.Profile,
		CreatedAt: row.CreatedAt, UpdatedAt: row.UpdatedAt}, nil
}

func (s store) get(ctx context.Context, id uuid.UUID) (Guest, error) {
	var row storedGuest
	if err := s.db.WithContext(ctx).First(&row, "id = ?", id).Error; err != nil {
		return Guest{}, err
	}
	return s.decode(row)
}

func (s store) create(ctx context.Context, g *Guest) error {
	row, err := s.encode(*g)
	if err != nil {
		return err
	}
	result := s.db.WithContext(ctx).Clauses(clause.OnConflict{DoNothing: true}, clause.Returning{}).Create(&row)
	if result.Error != nil {
		return result.Error
	}
	if result.RowsAffected == 0 {
		return conflict
	}
	g.CreatedAt, g.UpdatedAt = row.CreatedAt, row.UpdatedAt
	return nil
}

func (s store) update(ctx context.Context, g *Guest) error {
	return s.db.WithContext(ctx).Transaction(func(tx *gorm.DB) error {
		var row storedGuest
		if err := tx.Clauses(clause.Locking{Strength: "UPDATE"}).First(&row, "id = ?", g.ID).Error; err != nil {
			return err
		}
		current, err := s.decode(row)
		if err != nil {
			return err
		}
		// PUT replaces the editable fields only. Keep the original identity and email.
		if g.Preferences == nil {
			// Clients predating preferences must not erase them when editing contact details.
			g.Preferences = current.Preferences
		}
		current.Profile = g.Profile
		row, err = s.encode(current)
		if err != nil {
			return err
		}
		if err := tx.Model(&row).Clauses(clause.Returning{}).Select("payload", "updated_at").Updates(&row).Error; err != nil {
			return err
		}
		*g, err = s.decode(row)
		return err
	})
}
