package handlers

import (
	"errors"
	"gorm.io/gorm"
	"net/http"
	"strconv"

	"github.com/gin-gonic/gin"
	"github.com/vshengur/bookings.auth-service/models"
	"github.com/vshengur/bookings.auth-service/repository"
)

type userRequest struct {
	Email    string `json:"email" binding:"required,email"`
	FullName string `json:"fullName" binding:"required,max=200"`
	Role     string `json:"role" binding:"omitempty,oneof=guest manager admin"`
}

type UserHandler struct {
	UserRepo repository.UserRepository
}

// Получение списка пользователей
func (h *UserHandler) GetAllUsers(c *gin.Context) {
	users, err := h.UserRepo.GetAllUsers()
	if err != nil {
		userRepositoryError(c, err)
		return
	}
	c.JSON(http.StatusOK, users)
}

// Получение пользователя по ID
func (h *UserHandler) GetUserByID(c *gin.Context) {
	id, err := strconv.Atoi(c.Param("id"))
	if err != nil || id <= 0 {
		c.JSON(http.StatusBadRequest, gin.H{"error": "Invalid user ID"})
		return
	}

	user, err := h.UserRepo.GetUserByID(uint(id))
	if err != nil {
		userRepositoryError(c, err)
		return
	}

	c.JSON(http.StatusOK, user)
}

// Создание пользователя
func (h *UserHandler) CreateUser(c *gin.Context) {
	var req userRequest
	if err := c.ShouldBindJSON(&req); err != nil {
		c.JSON(http.StatusBadRequest, gin.H{"error": err.Error()})
		return
	}

	user := models.User{Email: req.Email, FullName: req.FullName, Role: req.Role}
	created, err := h.UserRepo.CreateUser(&user)
	if err != nil {
		userRepositoryError(c, err)
		return
	}
	c.JSON(http.StatusCreated, created)
}

// Обновление пользователя
func (h *UserHandler) UpdateUser(c *gin.Context) {
	id, err := strconv.Atoi(c.Param("id"))
	if err != nil || id <= 0 {
		c.JSON(http.StatusBadRequest, gin.H{"error": "Invalid user ID"})
		return
	}

	var req userRequest
	if err := c.ShouldBindJSON(&req); err != nil {
		c.JSON(http.StatusBadRequest, gin.H{"error": err.Error()})
		return
	}

	user, err := h.UserRepo.UpdateUser(uint(id), &models.User{Email: req.Email, FullName: req.FullName, Role: req.Role})
	if err != nil {
		userRepositoryError(c, err)
		return
	}

	c.JSON(http.StatusOK, user)
}

// Удаление пользователя
func (h *UserHandler) DeleteUser(c *gin.Context) {
	id, err := strconv.Atoi(c.Param("id"))
	if err != nil || id <= 0 {
		c.JSON(http.StatusBadRequest, gin.H{"error": "Invalid user ID"})
		return
	}

	if err := h.UserRepo.DeleteUser(uint(id)); err != nil {
		userRepositoryError(c, err)
		return
	}

	c.JSON(http.StatusNoContent, nil)
}

func userRepositoryError(c *gin.Context, err error) {
	if errors.Is(err, repository.ErrStaffAccount) {
		c.Status(409)
		return
	}
	if errors.Is(err, repository.ErrAccountChanged) {
		c.JSON(409, gin.H{"error": "Use property roles to change manager access"})
		return
	}
	if errors.Is(err, repository.ErrPending) {
		c.JSON(http.StatusConflict, gin.H{"error": "Account deletion in progress"})
		return
	}
	if errors.Is(err, gorm.ErrRecordNotFound) {
		c.JSON(http.StatusNotFound, gin.H{"error": "User not found"})
		return
	}
	c.JSON(http.StatusInternalServerError, gin.H{"error": "User storage unavailable"})
}
func (h *UserHandler) Managers(c *gin.Context) {
	users, err := h.UserRepo.Managers("")
	if err != nil {
		userRepositoryError(c, err)
		return
	}
	out := make([]gin.H, 0, len(users))
	for _, u := range users {
		out = append(out, gin.H{"id": u.UserID, "name": u.FullName, "email": u.Email})
	}
	c.JSON(200, out)
}

func (h *UserHandler) ValidateManager(c *gin.Context) {
	users, err := h.UserRepo.Managers(c.Param("id"))
	if err != nil {
		userRepositoryError(c, err)
		return
	}
	if len(users) != 1 {
		c.Status(404)
		return
	}
	c.Status(204)
}
