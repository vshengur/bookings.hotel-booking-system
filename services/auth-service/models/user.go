package models

import (
	"time"

	"gorm.io/gorm"
)

type User struct {
	gorm.Model
	UserID       string `gorm:"uniqueIndex;not null"` // stable UUID used as guestId across services
	Email        string `gorm:"uniqueIndex;not null"`
	FullName     string
	Role         string
	PasswordHash string     `json:"-" gorm:"not null;default:''"`
	RoleVersion  string     `json:"-" gorm:"not null;default:''"`
	ErasureID    string     `json:"-" gorm:"not null;default:''"`
	ErasurePhase string     `json:"-" gorm:"not null;default:''"`
	RetryAt      *time.Time `json:"-" gorm:"index:idx_due_erasure,where:retry_at IS NOT NULL"`
	Attempts     int        `json:"-" gorm:"not null;default:0"`
}
