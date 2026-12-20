package handlers

import (
	"errors"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"

	"github.com/gin-gonic/gin"
	"github.com/vshengur/bookings.room-service/internal/models"
	"gorm.io/gorm"
)

func TestReservationErrorStatus(t *testing.T) {
	gin.SetMode(gin.TestMode)
	for _, tc := range []struct {
		err  error
		want int
	}{
		{models.ErrInvalidReservation, http.StatusBadRequest}, {models.ErrReservationConflict, http.StatusConflict},
		{gorm.ErrRecordNotFound, http.StatusNotFound}, {errors.New("database secret"), http.StatusInternalServerError},
	} {
		response := httptest.NewRecorder()
		ctx, _ := gin.CreateTestContext(response)
		writeReservationError(ctx, tc.err)
		if response.Code != tc.want {
			t.Errorf("%v: got %d want %d", tc.err, response.Code, tc.want)
		}
		if tc.want == http.StatusInternalServerError && strings.Contains(response.Body.String(), "database secret") {
			t.Fatal("internal error leaked")
		}
	}
}
