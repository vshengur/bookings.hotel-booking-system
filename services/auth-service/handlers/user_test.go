package handlers

import (
	"errors"
	"net/http"
	"net/http/httptest"
	"testing"

	"github.com/gin-gonic/gin"
	"github.com/vshengur/bookings.auth-service/models"
	"gorm.io/gorm"
)

type failingUsers struct{ err error }

func (r failingUsers) FindByEmail(string) (*models.User, error)            { return nil, r.err }
func (r failingUsers) FindOrCreate(*models.User) (*models.User, error)     { return nil, r.err }
func (r failingUsers) Managers(string) ([]models.User, error)              { return nil, r.err }
func (r failingUsers) GetAllUsers() ([]models.User, error)                 { return nil, r.err }
func (r failingUsers) GetUserByID(uint) (*models.User, error)              { return nil, r.err }
func (r failingUsers) CreateUser(*models.User) (*models.User, error)       { return nil, r.err }
func (r failingUsers) UpdateUser(uint, *models.User) (*models.User, error) { return nil, r.err }
func (r failingUsers) DeleteUser(uint) error                               { return r.err }

func TestUserErrorsDistinguishMissingFromStorageFailure(t *testing.T) {
	gin.SetMode(gin.TestMode)
	for _, tc := range []struct {
		err    error
		status int
	}{{gorm.ErrRecordNotFound, 404}, {errors.New("database down"), 500}} {
		h := UserHandler{UserRepo: failingUsers{tc.err}}
		router := gin.New()
		router.GET("/users/:id", h.GetUserByID)
		router.DELETE("/users/:id", h.DeleteUser)
		for _, method := range []string{http.MethodGet, http.MethodDelete} {
			result := httptest.NewRecorder()
			router.ServeHTTP(result, httptest.NewRequest(method, "/users/1", nil))
			if result.Code != tc.status {
				t.Errorf("%s %v: got %d want %d", method, tc.err, result.Code, tc.status)
			}
		}
	}
}
