package models

import "errors"

var (
	ErrInvalidReservation  = errors.New("invalid reservation")
	ErrReservationConflict = errors.New("reservation conflict")
)
