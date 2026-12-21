package repository

import (
	"github.com/vshengur/bookings.room-service/internal/models"
	"gorm.io/gorm"
	"gorm.io/gorm/clause"
)

type propertyManager struct {
	HotelID   int64
	ManagerID string
}

// Отдельная область доступа на каждый запрос. Общий репозиторий остаётся неизменным.
func (r *roomRepository) ForManager(subject string) RoomRepository {
	if subject == "" {
		panic("missing manager subject")
	}
	return &roomRepository{db: r.db, manager: subject}
}

func (r *roomRepository) Managers(hotelID int64) ([]string, error) {
	if r.manager != "" {
		return nil, gorm.ErrRecordNotFound
	}
	if err := r.db.Select("id").First(&models.Hotel{}, hotelID).Error; err != nil {
		return nil, err
	}
	ids := []string{}
	err := r.db.Model(&propertyManager{}).Where("hotel_id=?", hotelID).Order("manager_id").Pluck("manager_id", &ids).Error
	return ids, err
}

func (r *roomRepository) RateUnits(ids []int64) ([]models.RateUnit, error) {
	var units []models.RateUnit
	err := r.hotels(r.db, "hotel_id").Model(&models.Room{}).Select("id", "room_type").Where("id IN ?", ids).Find(&units).Error
	if err == nil && len(units) != len(ids) {
		return nil, gorm.ErrRecordNotFound
	}
	return units, err
}

func (r *roomRepository) SetManager(hotelID int64, subject string, grant bool, check func() error) error {
	if r.manager != "" {
		return gorm.ErrRecordNotFound
	}
	return r.db.Transaction(func(tx *gorm.DB) error {
		if err := lockAssignments(tx, subject); err != nil {
			return err
		}
		if err := tx.Select("id").Clauses(clause.Locking{Strength: "UPDATE"}).First(&models.Hotel{}, hotelID).Error; err != nil {
			return err
		}
		entry := propertyManager{HotelID: hotelID, ManagerID: subject}
		if grant {
			if check == nil {
				return gorm.ErrRecordNotFound
			}
			if err := check(); err != nil {
				return err
			}
			return tx.Clauses(clause.OnConflict{DoNothing: true}).Create(&entry).Error
		}
		return tx.Where(&entry).Delete(&propertyManager{}).Error
	})
}

func (r *roomRepository) hotels(db *gorm.DB, field string) *gorm.DB {
	if r.manager == "" {
		return db
	}
	return db.Where(field+" IN (?)", db.Session(&gorm.Session{NewDB: true}).Model(&propertyManager{}).Select("hotel_id").Where("manager_id=?", r.manager))
}

// Блокируем назначение до конца транзакции. Отзыв доступа ждёт уже начатую запись.
func (r *roomRepository) lockProperty(tx *gorm.DB, id int64) error {
	if r.manager == "" {
		return nil
	}
	return tx.Clauses(clause.Locking{Strength: "SHARE"}).Where("manager_id=? AND hotel_id=?", r.manager, id).Take(&propertyManager{}).Error
}

func (r *roomRepository) lockUnit(tx *gorm.DB, id int64) error {
	if r.manager == "" {
		return nil
	}
	var room models.Room
	if err := r.hotels(tx, "hotel_id").Select("id", "hotel_id").Clauses(clause.Locking{Strength: "UPDATE"}).First(&room, id).Error; err != nil {
		return err
	}
	return r.lockProperty(tx, room.HotelID)
}

func (r *roomRepository) AllowRate(id int64) error {
	return r.hotels(r.db, "hotel_id").Select("id").First(&models.Room{}, id).Error
}

// Сериализуем выдачу прав с проверкой всех назначений одного управляющего.
func lockAssignments(tx *gorm.DB, subject string) error {
	return tx.Exec("SELECT pg_advisory_xact_lock(hashtextextended((?::uuid)::text, 1))", subject).Error
}

func (r *roomRepository) AssignedProperties(subject string) ([]int64, error) {
	if r.manager != "" {
		return nil, gorm.ErrRecordNotFound
	}
	ids := []int64{}
	err := r.db.Transaction(func(tx *gorm.DB) error {
		if err := lockAssignments(tx, subject); err != nil {
			return err
		}
		return tx.Model(&propertyManager{}).Where("manager_id=?", subject).Order("hotel_id").Pluck("hotel_id", &ids).Error
	})
	return ids, err
}
