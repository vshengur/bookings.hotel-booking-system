package routes

import (
	"github.com/gin-gonic/gin"
	"github.com/vshengur/bookings.auth-service/config"
	"github.com/vshengur/bookings.auth-service/handlers"
	"github.com/vshengur/bookings.auth-service/repository"
	"github.com/vshengur/bookings.auth-service/services"
	"github.com/vshengur/bookings.auth-service/utils"
	"strings"

	"gorm.io/gorm"
)

func SetupRoutes(r *gin.Engine, db *gorm.DB) {
	userRepo := repository.NewUserRepository(db)

	authHandler := handlers.AuthHandler{
		AuthService: services.NewAuthService(
			config.AppConfig.GoogleClientID,
			config.AppConfig.GoogleSecret,
			config.AppConfig.GoogleRedirectURL,
		),
		UserRepo: userRepo,
	}

	userHandler := handlers.UserHandler{
		UserRepo: userRepo,
	}

	healthHandler := handlers.HealthHandler{
		DB: db,
	}

	// Обработчик проверки токена
	tokenHandler := &handlers.TokenHandler{}

	// Health check
	r.GET("/health", healthHandler.HealthCheck)

	// Новый маршрут для авторизации
	r.GET("/login", authHandler.Login)
	// Callback после авторизации
	r.GET("/callback", authHandler.GoogleCallback)

	admin := r.Group("", func(c *gin.Context) {
		header := c.GetHeader("Authorization")
		claims, err := utils.ValidateJWT(strings.TrimPrefix(header, "Bearer "))
		if !strings.HasPrefix(header, "Bearer ") || err != nil {
			c.AbortWithStatus(401)
			return
		}
		if claims["role"] != "admin" {
			c.AbortWithStatus(403)
			return
		}
	})
	admin.GET("/validate-admin", func(c *gin.Context) { c.Status(204) })
	admin.GET("/users", userHandler.GetAllUsers)
	admin.GET("/users/:id", userHandler.GetUserByID)
	admin.POST("/users", userHandler.CreateUser)
	admin.PUT("/users/:id", userHandler.UpdateUser)
	admin.DELETE("/users/:id", userHandler.DeleteUser)

	r.GET("/validate-token", tokenHandler.ValidateToken)
}
