package routes

import (
	"github.com/gin-gonic/gin"
	"github.com/vshengur/bookings.auth-service/config"
	"github.com/vshengur/bookings.auth-service/handlers"
	"github.com/vshengur/bookings.auth-service/repository"
	"github.com/vshengur/bookings.auth-service/services"
	"github.com/vshengur/bookings.auth-service/utils"
	"net/http"
	"time"

	"gorm.io/gorm"
)

func SetupRoutes(r *gin.Engine, db *gorm.DB) services.Erasure {
	return setup(r, db, repository.Accounts{DB: db}, &http.Client{Timeout: 6 * time.Second, CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse }})
}

func setup(r *gin.Engine, db *gorm.DB, accounts handlers.AccountStore, client *http.Client) services.Erasure {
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
	tokenHandler := handlers.TokenHandler{Accounts: accounts}

	// Health check
	r.GET("/health", healthHandler.HealthCheck)

	// Новый маршрут для авторизации
	r.GET("/login", authHandler.Login)
	staff := handlers.StaffHandler{Login: services.NewStaffLogin(userRepo)}
	r.POST("/staff/login", staff.SignIn)
	// Callback после авторизации
	r.GET("/callback", authHandler.GoogleCallback)

	private := r.Group("", tokenHandler.Authenticate)
	private.GET("/validate-token", tokenHandler.ValidateToken)
	private.GET("/validate-catalogue", func(c *gin.Context) {
		claims := c.MustGet("claims").(map[string]any)
		if claims["role"] != "manager" && claims["role"] != "admin" {
			c.AbortWithStatus(403)
			return
		}
		c.JSON(200, gin.H{"sub": claims["sub"], "role": claims["role"]})
	})
	erasure := services.Erasure{Accounts: repository.Accounts{DB: db}, Client: client, Sign: utils.ErasureJWT}
	account := handlers.AccountHandler{Erasure: erasure}
	private.DELETE("/me", account.Erase)
	admin := private.Group("", func(c *gin.Context) {
		claims := c.MustGet("claims").(map[string]any)
		if claims["role"] != "admin" {
			c.AbortWithStatus(403)
			return
		}
	})
	admin.GET("/validate-admin", func(c *gin.Context) { c.Status(204) })
	roles := handlers.RoleHandler{Accounts: repository.Accounts{DB: db}, Client: client}
	admin.GET("/property-roles", roles.List)
	admin.PUT("/property-roles/:subject", roles.Change)
	admin.GET("/managers", userHandler.Managers)
	admin.GET("/managers/:id", userHandler.ValidateManager)
	admin.GET("/users", userHandler.GetAllUsers)
	admin.GET("/users/:id", userHandler.GetUserByID)
	admin.POST("/users", userHandler.CreateUser)
	admin.PUT("/users/:id", userHandler.UpdateUser)
	admin.DELETE("/users/:id", userHandler.DeleteUser)
	return erasure
}
