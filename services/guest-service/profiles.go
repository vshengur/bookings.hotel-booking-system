package main

import (
	"errors"
	"net/mail"
	"regexp"
	"slices"
	"strings"
	"time"
	"unicode"
	"unicode/utf8"

	"github.com/google/uuid"
)

type Address struct {
	Street     string `json:"street"`
	City       string `json:"city"`
	Country    string `json:"country"`
	PostalCode string `json:"postalCode"`
}

// PostgreSQL returns DATE as time.Time. Keep the calendar date without a time zone in the API.
type BirthDate string

func (d *BirthDate) Scan(value any) error {
	day, ok := value.(time.Time)
	if !ok {
		return errors.New("invalid date column")
	}
	*d = BirthDate(day.Format(time.DateOnly))
	return nil
}

type Preferences struct {
	RoomType string `json:"roomType"`
	Floor    string `json:"floor"`
}

type Profile struct {
	FirstName   string       `json:"firstName"`
	LastName    string       `json:"lastName"`
	Phone       string       `json:"phone"`
	DateOfBirth *BirthDate   `json:"dateOfBirth" gorm:"type:date"`
	Address     Address      `json:"address" gorm:"embedded"`
	Preferences *Preferences `json:"preferences,omitempty" gorm:"-"`
}

// The primary key is the auth-service subject already used by bookings.
type Guest struct {
	ID        uuid.UUID `json:"id" gorm:"type:uuid;primaryKey"`
	Email     string    `json:"email"`
	Profile   `gorm:"embedded"`
	CreatedAt time.Time `json:"createdAt"`
	UpdatedAt time.Time `json:"updatedAt"`
}

var phoneFormat = regexp.MustCompile(`^\+[1-9][0-9]{1,14}$`)

func validEmail(value string) bool {
	address, err := mail.ParseAddress(value)
	return err == nil && address.Address == value && len(value) <= 254
}

func (p *Profile) validate(now time.Time) bool {
	if prefs := p.Preferences; prefs != nil {
		if !slices.Contains([]string{"", "single", "double", "twin", "suite", "deluxe", "penthouse"}, prefs.RoomType) ||
			!slices.Contains([]string{"", "low", "high"}, prefs.Floor) {
			return false
		}
	}
	for _, field := range []struct {
		text *string
		max  int
	}{
		{&p.FirstName, 200}, {&p.LastName, 200}, {&p.Address.Street, 200},
		{&p.Address.City, 100}, {&p.Address.Country, 100}, {&p.Address.PostalCode, 24},
	} {
		s := strings.TrimSpace(*field.text)
		if utf8.RuneCountInString(s) > field.max || strings.IndexFunc(s, unicode.IsControl) >= 0 {
			return false
		}
		*field.text = s
	}
	if p.FirstName == "" || p.LastName == "" || (p.Phone != "" && !phoneFormat.MatchString(p.Phone)) {
		return false
	}
	if p.DateOfBirth != nil {
		day, err := time.Parse(time.DateOnly, string(*p.DateOfBirth))
		if err != nil || day.Year() < 1 || day.After(now) {
			return false
		}
	}
	return true
}
