package utils

import (
	"errors"
	"github.com/google/uuid"
	"time"

	"github.com/dgrijalva/jwt-go"
	"github.com/vshengur/bookings.auth-service/config"
	"github.com/vshengur/bookings.auth-service/models"
)

func GenerateJWT(user *models.User) (string, error) {
	if config.AppConfig.JWTSecret == "" {
		return "", errors.New("JWT secret missing")
	}
	claims := jwt.MapClaims{
		"sub":          user.UserID, // stable UUID — used as guestId in bookings-service
		"email":        user.Email,
		"name":         user.FullName,
		"role":         user.Role,
		"role_version": user.RoleVersion,
		"exp":          time.Now().Add(24 * time.Hour).Unix(),
	}
	token := jwt.NewWithClaims(jwt.SigningMethodHS256, claims)
	return token.SignedString([]byte(config.AppConfig.JWTSecret))
}

// Generate a short-lived credential for one job and one internal operation.
// The user's original bearer is never stored or refreshed.
func ErasureJWT(user *models.User, scope string) (string, error) {
	if config.AppConfig.JWTSecret == "" || user.ErasureID == "" || (user.Role != "" && user.Role != "guest") {
		return "", errors.New("invalid erasure identity")
	}
	claims := jwt.MapClaims{
		"sub": user.UserID, "email": user.Email, "role": user.Role,
		"role_version": user.RoleVersion,
		"erasure":      user.ErasureID, "scope": scope, "exp": time.Now().Add(30 * time.Second).Unix(),
	}
	return jwt.NewWithClaims(jwt.SigningMethodHS256, claims).SignedString([]byte(config.AppConfig.JWTSecret))
}

// validateJWT проверяет JWT токен
func ValidateJWT(tokenString string) (jwt.MapClaims, error) {
	// Используем секрет из конфигурации
	secret := []byte(config.AppConfig.JWTSecret)

	// Разбор токена
	token, err := jwt.Parse(tokenString, func(token *jwt.Token) (interface{}, error) {
		// Проверка метода подписи
		if len(secret) == 0 || token.Method != jwt.SigningMethodHS256 {
			return nil, jwt.NewValidationError("Unexpected signing method", jwt.ValidationErrorSignatureInvalid)
		}
		return secret, nil
	})

	if err != nil {
		return nil, err
	}

	// Извлечение claims (данных из токена)
	claims, ok := token.Claims.(jwt.MapClaims)
	if !ok || !token.Valid {
		return nil, jwt.NewValidationError("Invalid token claims", jwt.ValidationErrorClaimsInvalid)
	}

	// Дополнительные проверки:
	// 1. Проверка истечения срока действия
	if !validateTokenExpiry(claims) {
		return nil, jwt.NewValidationError("Token has expired", jwt.ValidationErrorClaimsInvalid)
	}

	sub, _ := claims["sub"].(string)
	id, err := uuid.Parse(sub)
	if err != nil || id == uuid.Nil {
		return nil, errors.New("invalid subject")
	}
	return claims, nil
}

// validateTokenExpiry проверяет срок действия токена
func validateTokenExpiry(claims jwt.MapClaims) bool {
	exp, ok := claims["exp"].(float64) // exp хранится в виде Unix timestamp
	if !ok {
		return false
	}
	return time.Now().Unix() < int64(exp)
}
