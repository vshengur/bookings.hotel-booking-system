package models

import "errors"

var (
	ErrStaleListing        = errors.New("listing changed")
	ErrBookedListing       = errors.New("listing has a current or upcoming stay")
	ErrInvalidReservation  = errors.New("invalid reservation")
	ErrReservationConflict = errors.New("reservation conflict")
)
