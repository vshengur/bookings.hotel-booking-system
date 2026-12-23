package main

import (
	"context"
	"encoding/json"
	"github.com/vshengur/bookings.auth-service/repository"
	"github.com/vshengur/bookings.auth-service/services"
	"io"
	"log"
	"os"

	"github.com/gin-gonic/gin"
	"github.com/vshengur/bookings.auth-service/config"
	"github.com/vshengur/bookings.auth-service/database"
	"github.com/vshengur/bookings.auth-service/routes"
)

func main() {
	// Загрузка конфигурации
	config.LoadConfig()

	// Использование конфигурации
	if config.AppConfig.JWTSecret == "" {
		log.Fatal("JWT Secret is required but not found!")
	}

	// Подключение к базе данных
	db := database.ConnectDB()
	sqlDB, err := db.DB() // Получение *sql.DB из GORM
	if err != nil {
		log.Fatalf("Failed to get database instance: %v", err)
	}

	defer func() {
		if err := sqlDB.Close(); err != nil {
			log.Fatalf("Failed to close database connection: %v", err)
		}
	}()

	// Учетные данные принимаем только через stdin, без аргументов и переменных окружения.
	if len(os.Args) > 1 && os.Args[1] == "provision-staff" {
		var input struct {
			Email, Role, Name, Password string
			Rotate                      bool
		}
		d := json.NewDecoder(io.LimitReader(os.Stdin, 4096))
		d.DisallowUnknownFields()
		if d.Decode(&input) != nil || d.Decode(new(any)) != io.EOF || services.ProvisionStaff(repository.Accounts{DB: db}, input.Email, input.Role, input.Name, input.Password, input.Rotate) != nil {
			log.Fatal("Staff provisioning rejected")
		}
		return
	}

	// Настройка роутера
	r := gin.Default()
	erasure := routes.SetupRoutes(r, db)
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	go erasure.Run(ctx)

	// Запуск сервера
	log.Println("Starting server on port 8080")
	if err := r.Run(":8080"); err != nil {
		log.Fatalf("Failed to run server: %v", err)
	}
}
