# Hotel Booking System - Implementation Roadmap

## Приоритеты продукта

- **P0 выполнено 23 декабря** — [шахматка отеля](POC_RUNBOOK.md#шахматка-отеля) за 14 ночей, переход к выбранной дате в календаре номера, сводка загрузки и контроль доступа после отзыва назначения.
- **P1 выполнено 23 декабря** — [журнал проживания](POC_RUNBOOK.md#журнал-проживания), регистрация заезда и выезда через Booking с проверкой назначения, сводка фактических платежей и полных возвратов по плановой дате заезда.
- **P1 кабинет отельера** — досрочный выезд. Согласовать правила перерасчёта, показать сумму к возврату до подтверждения, поддержать частичный возврат и освобождение неиспользованных ночей без повторного списания или возврата. Для броней нескольких отелей отдельно определить разделение прав и платежей.

- **P0** — управление объектами, вариантами размещения и ценами, понятная стоимость до бронирования, удобство на телефоне.
- **P0 выполнено 23 декабря** — [вход сотрудников](POC_RUNBOOK.md#вход-сотрудников-в-minikube) по почте и паролю в /manage, для гостей сохранён Google. Minikube, ревизия 81, Auth и UI `staff-1223-02`. Через Gateway проверены 21 объект у admin, только Grand Central Hotel у manager и запрет списка управляющих (403). В изолированном контуре проверены отзыв назначения и смена пароля.
- **P1 выполнено 23 декабря** — [выгрузка и импорт тарифов CSV](POC_RUNBOOK.md#импорт-тарифов-из-csv) для номеров без базовой цены с проверкой ошибок и предпросмотром.
- **P1 далее** — согласовать реальные цены, заполнить пропуски и отдельно пересмотреть существующие тестовые тарифы. Импорт не перезаписывает цены.
- **P2** — Privacy Policy. Вернуться к тексту перед публичным запуском.

## Этапы PoC от 13 декабря 2026

1. Google Sign in и собственный auth-service. [Маршруты и проверки](ACCESS.md). JWT, SignalR и изоляция броней проверены. Google OAuth callback успешно вернул пользователя в UI, список броней загружен.
2. Затем сквозные UI и API проверки текущего каталога с тестовыми PSP и PMS. Два пользователя, конкурирующие даты, подтверждение, отмена, ошибка оплаты, 15 минут без оплаты через Hangfire, сохранение оплаченной брони после дедлайна.
3. Локальный Minikube с Helm и Argo CD работает. Проверены обновление и откат образов на закреплённом коммите чарта, сохранность PVC и базовый доступ. [Запуск и откат](deploy/README.md#local-image-releases-with-argo-cd).
4. В Minikube проверены два Google-аккаунта, реальный 15-минутный таймаут, сборка шести образов и откат Git-ревизии. [Сценарии UI](POC_RUNBOOK.md#ui-kubernetes).
5. Проверены одновременная оплата и отмена, SignalR WebSocket, старые платежи и очередь ошибок. Закрыт пункт 3.7. [Восстановление после остановки bookings-service](deploy/README.md#inventory-recovery-test) проверено для подтверждения и отмены.
6. Релиз 36 в Minikube использует локальный Helm-чарт 0.6.0. Argo CD управляет 21 развёртыванием и девятью PVC. [Guest Service](services/guest-service/README.md) обслуживает профили через основной Gateway. [Notification Service](services/notification-service/README.md) получает адрес по gRPC и отправляет тестовые письма в Mailpit.
7. После каждого завершённого этапа проверяем изменения, делаем тематические коммиты, отправляем их в рабочую ветку и сверяем SHA на GitHub. Для `poc-roadmap-sync` настроен [CI](.github/workflows/ci.yml). Девять старых тестовых платежей остаются без изменений до решения о корректировке.
8. [Срок резерва](deploy/README.md#booking-hold-duration) настраивается от 1 до 1440 минут. По умолчанию 15 минут. Изменения действуют только на новые брони.


## Дата создания: 2026-01-18

---

## User Case: Основной флоу бронирования номера

### Описание сценария использования

**Актор:** Гость отеля (пользователь системы)

**Цель:** Забронировать номер в отеле с оплатой онлайн

**Предусловия:**
- Пользователь имеет доступ к системе
- В системе есть доступные номера

### Основной сценарий (Happy Path)

1. **Аутентификация**
   - Пользователь заходит в систему
   - Система аутентифицирует пользователя через Google OAuth
   - Пользователь получает JWT токен

2. **Поиск номеров**
   - Пользователь указывает даты заезда и выезда
   - Пользователь указывает количество гостей
   - Система показывает список доступных номеров
   - Пользователь фильтрует по цене, удобствам, вместимости

3. **Просмотр деталей номера**
   - Пользователь выбирает интересующий номер
   - Система показывает детальную информацию: фото, описание, удобства, цену
   - Система подтверждает доступность на выбранные даты

4. **Создание бронирования**
   - Пользователь нажимает "Забронировать"
   - Пользователь вводит данные гостей (имя, email, телефон)
   - Пользователь может ввести промокод
   - Система рассчитывает итоговую стоимость
   - Система создает предварительное бронирование (статус: Created)
   - Система резервирует номер на 15 минут

5. **Оплата**
   - Система перенаправляет на страницу оплаты
   - Пользователь вводит данные карты
   - Payment Provider (Stripe) обрабатывает платеж
   - При успехе: статус меняется на AwaitingPayment → Reserved
   - Система получает webhook подтверждение

6. **Подтверждение в PMS**
   - Система отправляет данные бронирования в PMS (Property Management System)
   - PMS подтверждает бронирование и выдает confirmation number
   - Статус меняется на Confirmed

7. **Уведомление**
   - В PoC владелец получает уведомление в приложении и может перейти к брони.
   - Планируется письмо с номером бронирования, деталями номера, датами, суммой и инструкциями для заезда.

8. **Результат**
   - Пользователь получает подтвержденное бронирование
   - Номер зарезервирован на указанные даты
   - Платеж проведен

### Альтернативные сценарии

**A1. Платеж не прошел**
- После шага 5: Payment Provider отклоняет платеж
- Система отправляет PaymentFailed event
- Статус бронирования: Failed
- Резервирование номера отменяется
- Пользователь получает уведомление об ошибке
- Пользователь может попробовать снова

**A2. Timeout оплаты**
- После шага 4: прошло 15 минут без оплаты
- Saga переводит бронирование в статус Expired
- Резервирование номера отменяется
- Пользователь получает уведомление

**A3. PMS не подтвердила**
- После шага 6: PMS не отвечает или отклоняет
- Saga обрабатывает ошибку
- Необходим manual review или автоматический refund
- Пользователь получает уведомление

**A4. Отмена бронирования**
- Пользователь отменяет бронирование
- Система обрабатывает возврат средств (по политике отмены)
- Резервирование номера отменяется
- Статус: Cancelled

---

## Текущий статус реализации

### Легенда
- ✅ **РЕАЛИЗОВАНО** - компонент полностью работает
- ⚠️ **ЧАСТИЧНО** - компонент существует, но неполный/с заглушками
- ❌ **ОТСУТСТВУЕТ** - компонент не реализован
- 🔧 **В РАБОТЕ** - компонент в процессе разработки

---

## Компоненты системы

### 1. Аутентификация (Authentication)
**Статус:** ✅ **РЕАЛИЗОВАНО**

**Сервис:** `services/auth-service` (Go)

**Реализовано:**
- ✅ Google OAuth 2.0 integration
- ✅ JWT token generation и validation
- ✅ Endpoints:
  - `GET /login` - инициация OAuth flow
  - `GET /callback` - OAuth callback
  - `POST /validate-token` - валидация токена
  - CRUD для пользователей: GET, POST, PUT, DELETE `/users`
- ✅ PostgreSQL database для хранения пользователей
- ✅ Service registration в Consul
- ✅ Health checks

**Файлы:**
- [main.go](services/auth-service/cmd/main.go)
- [handlers/auth.go](services/auth-service/handlers/auth.go)
- [services/auth_service.go](services/auth-service/services/auth_service.go)
- [local.env](services/auth-service/local.env)

**Нет задач для этого компонента**

---

### 2. Поиск и каталог номеров (Room Search & Catalog)
**Статус:** ✅ **РЕАЛИЗОВАНО**

**Сервис:** `services/room-service` (Go)

**Реализовано:**
- ✅ Room Service (Go, Gin, GORM)
- ✅ PostgreSQL, миграции, модели: Room, RoomAmenity, RoomImage, RoomAvailability
- ✅ CRUD API: `GET/POST /api/rooms`, `GET/PUT/DELETE /api/rooms/:id`
- ✅ [Создание объектов и номеров](POC_RUNBOOK.md#объекты-и-тарифы) в /manage, черновики, публикация с проверкой тарифа и просмотр со стороны гостя
- ✅ Редактирование объекта и номера, отдельные галереи с выбором обложки, проверка версии и ограничение изменений при действующем резерве или брони
- ✅ [Календарь доступности](POC_RUNBOOK.md#календарь-доступности) для каждого варианта, ручное закрытие и открытие ночей, защита от пересечений с резервами и подтверждёнными бронями
- ✅ [Тарифы по датам](POC_RUNBOOK.md#тарифы-по-датам), разбивка стоимости по ночам и проверка цены в Booking перед резервированием
- ✅ [Кабинет управляющего](POC_RUNBOOK.md#управляющие-объектами), назначения на объекты и проверка доступа в Auth, Room и Pricing
- ✅ Search API: `GET /api/rooms/search` (checkIn, checkOut, adults, children, roomType, amenities, pagination, sortBy capacity)
- ✅ Смена роли с проверкой назначений и отзывом старых сессий, [массовое назначение недостающих цен](POC_RUNBOOK.md#номера-без-базовой-цены) с предпросмотром
- ✅ [Удобства номера](POC_RUNBOOK.md#удобства-номера) в формах создания и редактирования. Поиск по нескольким удобствам в одном номере с учётом бюджета
- ✅ [Поиск по бюджету](POC_RUNBOOK.md#поиск-по-бюджету) и сортировка в UI по итоговой цене на выбранные даты с учётом календаря Pricing. Сравнение выполняется до пагинации объектов.
- ✅ Availability API: `GET /api/rooms/:id/availability`, `POST /api/rooms/:id/reserve`, `POST /api/rooms/:id/release`
- ✅ gRPC (proto/room.proto), Consul, health checks, Prometheus metrics
- ✅ Seed data (migrations/005_seed_data.sql)

**Файлы:**
- [main.go](services/room-service/cmd/server/main.go)
- [room_handler.go](services/room-service/internal/handlers/room_handler.go)
- [room_service.go](services/room-service/internal/services/room_service.go)
- [README.md](services/room-service/README.md)

#### Оставшиеся задачи:

- [x] **2.8. Интеграция с API Gateway**
  - [x] Маршрутизация `/api/rooms/**` → Room Service
  - [x] JWT authentication для admin endpoints (POST/PUT/DELETE rooms)
  - [x] Общее ограничение nginx по IP, 10 запросов в секунду с burst 20

---

### 2.5. Сервис цен (Pricing Service)
**Статус:** ✅ **РЕАЛИЗОВАНО**

**Сервис:** `services/pricing-service` (C#/.NET)

**Реализовано:**
- ✅ REST API: расчёт цен `POST /api/pricing/calculate`, CRUD для room prices и pricing rules
- ✅ gRPC: CalculatePrice, GetRoomPrice, GetAllActivePrices
- ✅ Календарь цен с контролем версии и возвратом к базовому тарифу. Расчёт по опубликованным ценам по умолчанию, отдельная симуляция стратегий через `simulateStrategies`
- ✅ PostgreSQL, EF Core, Consul, Prometheus, Docker
- ✅ Controller-level error handling перенесён в middleware

**Файлы:**
- [PricingController.cs](services/pricing-service/PricingService/Controllers/PricingController.cs)
- [PricingService.cs](services/pricing-service/PricingService.Application/Services/PricingService.cs)
- [README.md](services/pricing-service/README.md)

**Интеграция:** Room Service и Payment Service могут получать цены через gRPC/REST.

---

### 3. Управление бронированиями (Booking Management)
**Статус:** ⚠️ **ЧАСТИЧНО**

**Сервис:** `services/bookings-service` (C#/.NET)

**Реализовано:**
- ✅ `POST /api/booking` - создание бронирования
- ✅ `GET /api/booking/{id}` - получение бронирования
- ✅ `POST /api/booking/{id}/confirm` - больше не заглушка
- ✅ `POST /api/booking/{id}/cancel` - больше не заглушка
- ✅ Database: Booking, BookingLineItem entities
- ✅ MassTransit integration
- ✅ BookingStateMachine (Saga pattern)
  - States: Created, AwaitingPayment, Reserved, Confirmed, Cancelled, Expired, Failed
- ✅ Message publishing: CreateBooking, BookingCreated
- ✅ Message consuming: PaymentAuthorized, PaymentFailed, PmsConfirmed
- ✅ Базовые unit-тесты для confirm/cancel handlers
- ✅ Начата optimistic concurrency защита для booking updates
- ✅ Controller-level error handling перенесён в middleware
- ✅ `roomId` в bookings-service нормализован под `long`
- ✅ Реальный room-service-backed inventory gateway подключён в DI

**Файлы:**
- [BookingController.cs](services/bookings-service/src/Api/Controllers/BookingController.cs)
- [CreateBookingCommandHandler.cs](services/bookings-service/src/Application/Handlers/CreateBookingCommandHandler.cs)
- [BookingStateMachine.cs](services/bookings-service/src/Infrastructure/Messaging/MassTransit/BookingStateMachine.cs)
- [Booking.cs](services/bookings-service/src/Domain/Aggregates/Booking/Booking.cs)

#### Задачи:

- [ ] **3.1. Завершить Booking API endpoints**
  - [x] Добавить `GET /api/bookings` - список бронирований пользователя
  - [ ] Добавить `PUT /api/booking/{id}` - редактирование (до подтверждения)
  - [x] Пагинация списка по guestId
  - [ ] Дополнительные фильтры списка

- [ ] **3.2. Интеграция с Room Service**
  - [x] Нормализовать тип идентификатора комнаты между сервисами (`Guid` vs `int64`)
  - [x] Заменить симулированный gateway на реальную реализацию (Room Service уже есть)
  - [x] Перевести reserve/release на `booking_reference`, чтобы не терять Guid booking id
  - [ ] gRPC клиент для Room Service (proto/room.proto)
  - [x] Метод `ReserveAsync()` - вызов `POST /api/rooms/{id}/reserve`
  - [x] Метод `ReleaseAsync()` - вызов `POST /api/rooms/{id}/release`
  - [x] Проверка доступности перед созданием бронирования

- [ ] **3.3. Валидация при создании**
  - [x] Проверка валидности дат (checkIn < checkOut, checkIn >= today)
  - [x] Проверка что бронирование содержит хотя бы один номер
  - [x] Проверка положительной стоимости за ночь
  - [x] Базовая проверка что номера доступны на указанные даты через room-service pre-check
  - [ ] Проверка что гость существует
  - [ ] Валидация промокода

- [ ] **3.4. PromoCode обработка**
  - [ ] Создать таблицу PromoCodes
  - [ ] Валидация промокода (существует, активен, не истек)
  - [ ] Применение скидки к итоговой сумме
  - [ ] Логирование использования промокодов

- [ ] **3.5. Расчет стоимости**
  - [ ] Получение цен за ночь из Payment Service
  - [ ] Расчет налогов и сборов
  - [ ] Применение скидок и промокодов
  - [ ] Сохранение breakdown в booking

- [x] **3.6. Booking timeout handling**
  - [x] Hangfire планирует автоматическое истечение через 15 минут
  - [x] Освобождение резерва при истечении
  - [x] Личное уведомление об истечении резерва внутри приложения

- [x] **3.7. Concurrency hardening**
  - [x] Проверить оба порядка подтверждения и отмены с блокировкой строки PostgreSQL и повторным чтением статуса
  - [x] Проверить одновременную оплату и отмену в UI, запоздалые события саги в тестах
  - [x] Проверить единственный возврат тестового PSP при повторе, отсутствие подтверждения после отмены
  - [x] Проверить восстановление после остановки процесса между вызовом room-service и фиксацией транзакции bookings
  - [x] Защитить резерв от повторной заявки с тем же BookingId до и после фиксации первой заявки
  - [x] Сохранять запуск саги в EF Outbox вместе с бронью, обрабатывать повторную доставку и планировать ответ тестового PMS через Hangfire

---

### 4. Обработка платежей (Payment Processing)
**Статус:** ⚠️ **ЧАСТИЧНО** (прогресс: 4.1 завершена)

**Сервисы:**
- `services/payment-service` (C#/.NET)
- `services/payment-service-go` (Go)

**Реализовано:**
- ✅ `POST /payment/intent` - создание payment intent (Stripe) — **обновлён в PAY-001**
- ✅ `POST /payment/refund/{bookingId}` - возврат средств
- ✅ `POST /payment/webhook` - тестовый подписанный webhook
- ✅ Database: PriceListItem, PaymentIntent (+ EF Core миграция: Amount bigint, ProviderRef, CreatedAt, unique index на BookingId)
- ✅ gRPC service для inter-service communication
- ✅ MassTransit publishing: PaymentAuthorized, PaymentFailed, **PaymentIntentCreated** (typed messages)
- ✅ Конфигурация через IOptions<T>: PaymentSettings, PspSettings, RabbitMqSettings (PAY-001)
- ✅ FluentValidation для входных данных (PAY-001)
- ✅ Placeholder-first idempotency по BookingId (PAY-001)
- ✅ PSP error handling → 503 с retry hint (PAY-001)
- ✅ Controller-level error handling перенесён в middleware; create-intent orchestration вынесена в service
- ✅ Unit-тесты: 24 (validator, builder, parser) (PAY-001)
- ✅ Integration-тесты: 5 (WebApplicationFactory) — написаны, ожидают прогона в CI (PAY-001)

**Файлы:**
- [PaymentController.cs](services/payment-service/src/PaymentService.API/Controllers/PaymentController.cs)
- [PaymentGatewayHttp.cs](services/bookings-service/src/Infrastructure/Adapters/PaymentGatewayHttp.cs)
- [main.go](services/payment-service-go/main.go)
- [PaymentSettings.cs](services/payment-service/src/PaymentService.Application/Configuration/PaymentSettings.cs) (PAY-001)
- [PspSettings.cs](services/payment-service/src/PaymentService.Application/Configuration/PspSettings.cs) (PAY-001)
- [CreatePaymentIntentRequest.cs](services/payment-service/src/PaymentService.Application/DTOs/CreatePaymentIntentRequest.cs) (PAY-001)
- [PspResponseParser.cs](services/payment-service/src/PaymentService.Application/Helpers/PspResponseParser.cs) (PAY-001)

#### Задачи:

- [x] **4.1. Завершить Payment Intent** ✅ *(PAY-001, 2026-02-22)*
  - [x] Убрать hardcoded amount (250 EUR) из `/payment/intent`
  - [x] Получать actual booking amount из запроса (DTO: `{ bookingId, amount, currency }`)
  - [x] Добавить параметр `bookingId` в PaymentIntent (+ unique constraint)
  - [x] Сохранять booking details в PaymentIntent (Amount long/cents, Currency, ProviderRef, CreatedAt)
  - [x] Правильная обработка return URL и cancel URL (из IOptions<PaymentSettings>)
  - [x] PSP API key из конфигурации (не hardcoded "demo-key")
  - [x] RabbitMQ credentials из конфигурации (не hardcoded "guest"/"guest")
  - [x] Idempotency: placeholder-first flow (pending → PSP → created/failed)
  - [x] Валидация: FluentValidation (amount > 0, ISO 4217 currency, valid GUID)
  - [x] PSP errors → 503 с retry hint
  - [x] Typed MassTransit messages (PaymentIntentCreated, PaymentStatusChanged)
  - **Техдолг из PAY-001:** PAY-003 (Status string→enum), ARCH-001 (дальше довести orchestration из API service в полноценный Application Service)

- [ ] **4.2. Webhook Security (КРИТИЧНО)**
  - [x] HMAC-SHA256 тестового webhook
  - [ ] Проверить подпись и срок действия по протоколу выбранного PSP
  - [x] Добавить idempotency для повторных webhook calls
  - [x] Хранение принятых событий в таблице WebhookEvents
  - [ ] Rate limiting для webhook endpoint

- [ ] **4.3. Улучшить Quote API**
  - [x] Проверять реальный email через [общий клиент](common/GuestDirectory/GuestDirectory.cs). В тестовый PSP и ответы API брони и платежа адрес не передаётся
  - [ ] Уточнить конфигурацию валют для quote. Текущий HTTP-адаптер берёт валюту из брони
  - [ ] Добавить breakdown: subtotal, taxes, fees, discounts
  - [ ] Кеширование price list

- [ ] **4.4. Refund Processing**
  - [ ] Добавить параметр `amount` для частичного возврата в IPaymentGateway
  - [ ] Поддержка partial refunds
  - [ ] Cancellation policy (полный/частичный возврат в зависимости от даты)
  - [ ] Расчет комиссий при возврате
  - [ ] Асинхронная обработка возвратов

- [ ] **4.5. Retry Logic**
  - [ ] Retry для failed payments
  - [ ] Exponential backoff
  - [ ] Dead letter queue для permanently failed payments

- [ ] **4.6. Price List Management**
  - [x] Admin API и UI для назначения и изменения базовой цены за ночь, расчёт суммы за выбранные даты
  - [ ] Publish PriceListUpdated event через MassTransit (TODO в NightlyTariffJob.cs:34)
  - [x] Ручные сезонные тарифы на выбранный диапазон ночей, контроль версии, фиксация суммы в брони и платеже
  - [ ] Автоматическое повторение сезонных периодов
  - [ ] Dynamic pricing на основе occupancy

- [ ] **4.7. Multiple Payment Methods**
  - [ ] Credit/Debit cards (уже есть через Stripe)
  - [ ] Bank transfer
  - [ ] PayPal
  - [ ] Apple Pay / Google Pay

---

### 5. Интеграция с PMS (Property Management System)
**Статус:** ⚠️ **ЧАСТИЧНО** (только заглушка)

**Реализовано:**
- ✅ Interface `IPmsGateway`
- ✅ Симулированная реализация `PmsGatewaySimulated`
- ✅ Saga обработка: RequestPmsConfirmation → PmsConfirmed

**Файлы:**
- [IPmsGateway.cs](services/bookings-service/src/Domain/Interfaces/IPmsGateway.cs)
- [PmsGatewaySimulated.cs](services/bookings-service/src/Infrastructure/Gateways/PmsGatewaySimulated.cs)

#### Задачи:

- [ ] **5.1. Определить PMS систему**
  - [ ] Выбрать PMS (Opera, Mews, CloudBeds, custom)
  - [ ] Изучить API документацию
  - [ ] Получить API credentials

- [ ] **5.2. Создать PMS Gateway реализацию**
  - [ ] HTTP client для PMS API
  - [ ] Отправка booking details
  - [ ] Получение confirmation number
  - [ ] Синхронизация room status
  - [ ] Error handling и retry logic

- [ ] **5.3. Альтернатива: собственный PMS Service**
  - [ ] Создать `services/pms-service`
  - [ ] gRPC API для booking confirmation
  - [ ] Database для хранения PMS records
  - [ ] Интеграция с Booking Service

- [ ] **5.4. PMS Sync**
  - [ ] Синхронизация inventory
  - [ ] Синхронизация bookings
  - [ ] Обработка конфликтов
  - [ ] Scheduled sync jobs

- [ ] **5.5. Timeout handling**
  - [ ] Добавить timeout для PMS confirmation (аналогично payment)
  - [ ] Fallback при недоступности PMS
  - [ ] Manual review queue

---

### 6. Уведомления (Notifications)
**Статус** — сервис, БД, хаб и тестовая почта работают в основном контуре. [Миграция и проверка Mailpit](deploy/README.md#notification-service).

#### Задачи:

- [x] **Уведомления в приложении**
  - [x] Записывать событие в EF outbox вместе со сменой статуса. В БД уведомлений обеспечить уникальность по паре booking_id и status.
  - [x] После фиксации транзакции обновлять историю владельца через SignalR. При разрыве связи повторно получать данные через API.
  - [x] Показывать последние 30 событий, число непрочитанных в этом списке, даты поездки и ссылку на бронь. Запоминать отметку о прочтении.
  - [x] Проверить изоляцию владельца, истечение сессии и восстановление после принудительной остановки сервиса.

- [ ] **6.1. Notification Service на C#**
  - [x] Инициализировать проект
  - [x] Настроить database (PostgreSQL)
  - [x] Шаблоны в коде, журнал email_outbox и notification_preferences
  - [ ] Service registration в Consul
  - [x] Health checks

- [ ] **6.2. Email Integration**
  - [ ] Выбрать email provider (SendGrid, AWS SES, Mailgun)
  - [x] Локальный SMTP только через Mailpit, синтетические адреса guest.test
  - [x] HTML email templates
  - [ ] Templating engine (Handlebars, Liquid и т.д.)

- [ ] **6.3. Email Templates**
  - [x] Booking Confirmation с номером PMS, включая восстановление после сбоя
  - [x] Уведомления о создании, поступлении оплаты, ошибке и таймауте
  - [ ] Фискальный чек
  - [x] Booking Cancellation
  - [ ] Check-in Reminder (за 24 часа)
  - [ ] Invoice/Receipt
  - [ ] Password Reset
  - [ ] Welcome Email

- [x] **6.4. MassTransit**
  - [x] Один контракт BookingStatusChangedV1 и постоянная очередь booking-status-notifications-v1.
  - [x] Created и Reserved после PaymentAuthorized формируют только тестовые письма.
  - [x] Confirmed, Cancelled, Failed и Expired создают личное уведомление и задание для Mailpit с учётом настроек.
  - [x] Получить ранее отправленные события после первого запуска потребителя, исключить дубли и проверить повторную доставку SMTP.

- [ ] **6.5. API Endpoints**
  - [ ] `POST /api/notifications/subscribe` - подписка на уведомления
  - [x] `GET /api/notifications/preferences` - настройки пользователя
  - [x] `PUT /api/notifications/preferences` - обновление настроек
  - [x] `GET /api/notifications/history` - история уведомлений

- [ ] **6.6. Notification Preferences**
  - [x] Email notifications on/off
  - [ ] SMS notifications on/off (опционально)
  - [ ] Push notifications on/off (опционально)
  - [ ] Preferred language

- [ ] **6.7. SMS Integration (опционально)**
  - [ ] Twilio / AWS SNS integration
  - [ ] SMS templates
  - [ ] Phone number validation

- [ ] **6.8. Push Notifications (опционально)**
  - [ ] Firebase Cloud Messaging
  - [ ] Device token management
  - [ ] Push templates

- [ ] **6.9. Scheduled Notifications**
  - [ ] Check-in reminders (за 24 часа)
  - [ ] Review request (после checkout)
  - [ ] Special offers для returning customers
  - [ ] Cron jobs или scheduled tasks

- [ ] **6.10. Logging и Monitoring**
  - [x] Хранить результаты отправок локальной почты в email_outbox
  - [ ] Статус доставки (sent, delivered, failed, bounced)
  - [x] До трёх попыток SMTP с задержками 5 и 10 секунд
  - [x] [Метрики SMTP](services/notification-service/README.md#метрики-почты) для администратора. Попытки, приём сервером, ошибки, исчерпанные повторы, пропущенные и ожидающие задания

---

### 7. Управление гостями (Guest Management)
**Статус** — [базовый сервис](services/guest-service/README.md) на Go подключён к Gateway, UI, Booking, Payment и Notification. История и расходы доступны в профиле и разделе My bookings. В профиле доступны экспорт и удаление аккаунта гостя. Для уведомлений настроена политика хранения. Использование предпочтений для сортировки номеров требует отдельного согласия.

#### Задачи:

- [x] **7.1. Создать Guest Service (Go)**
  - [x] Инициализировать проект
  - [x] Настроить database (PostgreSQL)
  - [x] Модели Guest, Profile, Address и Preferences. Контактные данные входят в Guest и Profile
  - [x] Регистрация в Consul, проверка /health и восстановление регистрации
  - [x] Health checks

- [x] **7.2. Guest Profile API** — [контракт](contracts/openapi/guest-service.yaml)
  - [x] `GET /api/guests/me` - профиль текущего пользователя
  - [x] `PUT /api/guests/me` - обновление профиля
  - [x] `POST /api/guests` - создание профиля гостя
  - [x] `GET /api/guests/{id}` - получение профиля (admin)

- [ ] **7.3. Guest Data**
  - [x] First Name, Last Name
  - [x] Email, Phone
  - [x] Date of Birth
  - [x] Address (street, city, country, postal code)
  - [ ] Passport/ID information
  - [x] Предпочтения по типу номера и этажу, сохранение и сброс через API и UI
  - [x] Шифровать email, контакты, адрес, дату рождения и предпочтения до записи в PostgreSQL

- [ ] **7.4. GDPR Compliance**
  - [x] [Скачать свои данные](services/guest-service/README.md#скачать-свои-данные) в JSON через API и профиль
  - [x] [Удаление аккаунта гостя и отвязка завершённых броней](services/guest-service/README.md#удаление-аккаунта) с блокировкой активных операций
  - [x] [Автоматически возобновлять незавершённое удаление](services/guest-service/README.md#удаление-аккаунта) после сбоя между сервисами
  - [x] [Правила хранения в PoC](DATA_RETENTION.md), настройка и автоматическая очистка уведомлений и завершённых почтовых заданий
  - [x] [Сверять копию Guest с действующим Booking](services/guest-service/README.md#восстановление-после-удаления-аккаунта), повторять удаление и отключать восстановленные согласия до нового выбора
  - [ ] Утвердить сроки для остальных категорий, проверить очистку старых копий и восстановление при потере реестра Booking
  - [x] [Согласие на сортировку номеров](services/guest-service/README.md#согласие-на-сортировку) в PoC, отзыв, экспорт истории и удаление

- [x] **7.5. Integration**
  - [x] gRPC метод [GetGuestEmail](contracts/proto/guest/v1/guest.proto) с отдельным ключом
  - [x] Подключить чарт 0.4.0 к Argo CD и проверить Gateway с действующей Google-сессией
  - [x] Повторить изоляцию профиля, брони, оплаты и уведомлений со вторым Google-аккаунтом
  - [x] Создание при первом входе и редактирование в UI. Если в Google нет фамилии, гость дополняет профиль вручную
  - [x] gRPC клиент в Booking Service для просмотра контакта владельца брони
  - [x] gRPC клиент в Payment Service для просмотра контакта по существующему платежу
  - [x] Notification Service получает email через gRPC. В Mailpit используется только синтетический адрес

- [x] **7.6. Guest History** — [API и правила расчёта](services/guest-service/README.md#история-гостя)
  - [x] Все брони гостя с постраничной навигацией в профиле и My bookings
  - [x] Прошедшие проживания по плановой дате выезда UTC, стоимость подтверждённых броней и успешные платежи без возвратов по валютам
  - [ ] Loyalty points (опционально, отложено до определения правил начисления)

---

### 8. API Gateway
**Статус:** ⚠️ **ЧАСТИЧНО**

**Сервисы:**
- `services/api-gateway` (C# + YARP)
- `services/api-gateway-golang` (Go)

**Реализовано:**
- ✅ Reverse proxy (YARP в C#, custom в Go)
- ✅ Service discovery через Consul
- ✅ JWT authentication middleware
- ✅ Rate limiting
- ✅ Logging и metrics
- ✅ Health checks

**Файлы:**
- [Program.cs](services/api-gateway/Program.cs)
- [appsettings.json](services/api-gateway/appsettings.json)
- [main.go](services/api-gateway-golang/main.go)

#### Задачи:

- [ ] **8.1. Добавить routing для новых сервисов**
  - [x] PoC Nginx — [маршруты каталога, бронирования и оплаты](ACCESS.md)
  - [ ] Проверить паритет маршрутов остальных gateway
  - [ ] `/api/search` → Room Service (search)
  - [ ] `/api/bookings/**` → Booking Service (полный CRUD)
  - [x] `/api/notifications/**`, `/api/booking/notifications` и `/hubs/booking` → Notification Service в чарте 0.3.0
  - [x] `/api/guests/**` → Guest Service
  - [ ] `/api/invoices/**` → Invoice Service (когда появится)
  - [ ] `/api/reviews/**` → Review Service (когда появится)

- [ ] **8.2. Rate Limiting per User**
  - [ ] Сейчас rate limiting по клиенту
  - [ ] Добавить rate limiting по userId из JWT
  - [ ] Разные лимиты для authenticated/anonymous

- [ ] **8.3. CORS Configuration**
  - [ ] Настроить allowed origins
  - [ ] Allowed methods и headers
  - [ ] Credentials support

- [ ] **8.4. Request/Response Transformation**
  - [ ] Добавление correlation ID
  - [ ] Request tracing
  - [ ] Response standardization

- [ ] **8.5. Circuit Breaker**
  - [ ] Polly integration (C#)
  - [ ] Fallback responses при недоступности сервисов

- [ ] **8.6. API Documentation**
  - [ ] Swagger/OpenAPI endpoint
  - [ ] Агрегация документации всех сервисов

---

### 9. Frontend Applications
**Статус** — [гостевой интерфейс PoC](frontend/booking-frontend) работает в Compose и Minikube.

#### Задачи:

- [x] **9.1. Выбрать технологию**
  - [x] React, TypeScript, Vite, CSS и React Context

- [x] **9.2. Создать Booking Frontend**
  - [x] React Router, fetch, вход через Google и JWT от auth-service

- [x] **9.3. Страницы/Компоненты**
  - [x] Поиск и результаты, отель и номер, форма бронирования, тестовая оплата, подтверждение, мои брони и профиль

- [ ] **9.4. Payment Frontend Integration**
  - [ ] Stripe Elements integration
  - [ ] Payment form
  - [ ] 3D Secure handling
  - [x] Обработка успеха и отказа тестового PSP

- [ ] **9.5. Responsive Design**
  - [x] Адаптировать поиск, карточки отелей, профиль и историю для телефона
  - [x] Проверить расположение элементов поиска на планшете и большом экране
  - [ ] Проверить весь путь от выбора номера до оплаты и отмены на телефоне и планшете

- [ ] **9.6. Accessibility (a11y)**
  - [x] Управление подсказками поиска и галереей с клавиатуры, поддержка `prefers-reduced-motion`
  - [ ] ARIA labels
  - [ ] Keyboard navigation
  - [ ] Screen reader support
  - [ ] Color contrast

- [ ] **9.7. Internationalization (i18n)**
  - [ ] Multi-language support
  - [ ] Date/currency formatting
  - [ ] Translation files

- [ ] **9.8. Admin Frontend (опционально)**
  - [ ] Room management UI
  - [ ] Booking management UI
  - [ ] Price management UI
  - [ ] User management UI
  - [ ] Analytics dashboard

---

### 10. Testing
**Статус** — локальные тесты сервисов и сквозные проверки PoC. Нагрузочные испытания остаются в плане.

#### Задачи:

- [ ] **10.1. Unit Tests**
  - [ ] Booking Service: commands, queries, handlers
  - [x] Payment Service: validator (8), builder (4), parser (11) — 24 теста (PAY-001)
  - [ ] Room Service: search, availability
  - [ ] Auth Service: token validation
  - [ ] Target coverage: минимум 70%

- [ ] **10.2. Integration Tests**
  - [ ] Booking flow end-to-end
  - [x] Payment processing — 22 интеграционных теста, включая идемпотентность, webhook, отказ, возврат и повторную публикацию
  - [ ] Saga state transitions
  - [ ] Database operations
  - [ ] Message bus publishing/consuming

- [ ] **10.3. E2E Tests**
  - [x] Поиск → бронирование → тестовая оплата → подтверждение
  - [x] Отказ тестовой оплаты
  - [x] Реальный таймаут бронирования
  - [x] Отмена до оплаты и возврат после подтверждения
  - [ ] Tools: Playwright, Cypress, Selenium

- [ ] **10.4. Load Testing**
  - [ ] Concurrent bookings
  - [ ] Search performance
  - [ ] Payment processing under load
  - [ ] Tools: k6, JMeter, Gatling
  - [ ] Target: 100 req/sec minimum

- [ ] **10.5. Contract Testing**
  - [ ] gRPC contract tests
  - [ ] Message contract tests (MassTransit)
  - [ ] API contract tests
  - [ ] Tools: Pact, Spring Cloud Contract

---

### 11. Security & Compliance
**Статус:** ⚠️ **ЧАСТИЧНО**

#### Задачи:

- [ ] **11.1. HTTPS/TLS**
  - [ ] SSL certificates для всех сервисов
  - [ ] Force HTTPS redirect
  - [ ] HSTS headers

- [ ] **11.2. Authentication & Authorization**
  - [ ] JWT validation на всех endpoints
  - [ ] Role-based access control (User, Admin)
  - [ ] Refresh token mechanism
  - [ ] Token expiration handling

- [ ] **11.3. Input Validation**
  - [ ] Request validation на всех endpoints
  - [ ] SQL injection prevention (EF Core - OK)
  - [ ] XSS prevention
  - [ ] CSRF protection

- [ ] **11.4. PCI DSS Compliance**
  - [ ] НЕ хранить credit card data
  - [ ] Использовать Stripe tokenization (уже OK)
  - [ ] Secure transmission
  - [ ] Audit logging для payment operations

- [ ] **11.5. GDPR Compliance**
  - [ ] Data encryption at rest
  - [ ] Data encryption in transit
  - [x] Экспорт гостя из оперативных сервисов через профиль
  - [x] Удаление учётной записи, профиля и уведомлений гостя через Auth
  - [x] Проверить изолированное восстановление копии Guest до удаления аккаунта при сохранности реестра закрытий Booking
  - [ ] Проверить удаление данных в архивах, журналах, очередях и после восстановления остальных сервисов
  - [ ] Data retention policy
  - [x] [Согласие на сортировку номеров](services/guest-service/README.md#согласие-на-сортировку) в PoC, отзыв, экспорт истории и удаление
  - [ ] Privacy Policy — P2, низкий приоритет

- [ ] **11.6. Audit Logging**
  - [ ] Логирование всех критических операций
  - [ ] Who did what when
  - [ ] Immutable audit trail
  - [ ] Log retention policy

- [ ] **11.7. Secret Management**
  - [ ] Использовать Vault / Azure Key Vault / AWS Secrets Manager
  - [ ] Ротация secrets
  - [ ] НЕ хранить secrets в коде/конфигах

- [ ] **11.8. Security Scanning**
  - [ ] SAST (Static Application Security Testing)
  - [ ] DAST (Dynamic Application Security Testing)
  - [ ] Dependency scanning (vulnerabilities)
  - [ ] Container scanning

- [ ] **11.9. Rate Limiting**
  - [ ] Per-user rate limiting (уже есть per-client)
  - [ ] DDoS protection
  - [ ] Brute force protection (login attempts)

---

### 12. Infrastructure & DevOps
**Статус:** ⚠️ **ЧАСТИЧНО**

**Реализовано:**
- ✅ Docker Compose setup
- ✅ RabbitMQ
- ✅ PostgreSQL, MongoDB
- ✅ Elasticsearch + Kibana
- ✅ Consul (service discovery) + модуль `services/consul`: docker-compose, k8s, QUICKSTART, SECRETS_MANAGEMENT.md
- ✅ Prometheus + Grafana
- ✅ Seq (structured logging)
- ✅ Инфраструктура в `infra/`: helm (booking-infra), k8s, prometheus, Makefile

**Файлы:**
- [docker-compose.yml](docker-compose.yml)
- [services/consul/README.md](services/consul/README.md)
- [services/consul/SECRETS_MANAGEMENT.md](services/consul/SECRETS_MANAGEMENT.md)
- [Minikube, Helm и Argo CD](deploy/README.md), [локальный чарт](deploy/local), [манифест Argo CD](deploy/argocd/application.yaml)

#### Задачи:

- [ ] **12.1. Kubernetes Deployment**
  - [x] Helm для шести приложений PoC, gateway и инфраструктуры Minikube
  - [x] ConfigMaps для конфигурации
  - [x] Secrets для локальных ключей и Google OAuth
  - [x] Services и проброс локальных портов
  - [x] Ручная синхронизация, выборочные обновления и откат через Argo CD
  - [ ] Ingress для общего окружения
  - [ ] Horizontal Pod Autoscaling

- [ ] **12.2. CI/CD Pipeline**
  - [x] Подготовлен [workflow GitHub Actions](.github/workflows/ci.yml) со сборкой и тестами
  - [ ] Проверить выполнение всех заданий на GitHub
  - [ ] Security scan stage
  - [x] Сборка шести Docker-образов в Minikube
  - [ ] Публикация образов в реестр для общего окружения
  - [ ] Deploy to staging
  - [ ] Deploy to production (manual approval)

- [ ] **12.3. Monitoring & Alerting**
  - [ ] Prometheus metrics для всех сервисов
  - [ ] Grafana dashboards
  - [ ] Alerting rules (high error rate, high latency и т.д.)
  - [ ] PagerDuty / OpsGenie integration

- [ ] **12.4. Logging**
  - [ ] Structured logging во всех сервисах
  - [ ] Centralized logging (ELK уже есть, настроить)
  - [ ] Log correlation IDs
  - [ ] Log retention policy

- [ ] **12.5. Distributed Tracing**
  - [ ] Jaeger / Zipkin setup
  - [ ] Instrumentation во всех сервисах
  - [ ] Trace visualization

- [ ] **12.6. Backup & Disaster Recovery**
  - [ ] Database backups (automated)
  - [ ] Backup retention policy
  - [ ] Disaster recovery plan
  - [ ] RTO/RPO targets

- [ ] **12.7. Environment Management**
  - [ ] Development environment
  - [ ] Staging environment (копия production)
  - [ ] Production environment
  - [ ] Environment parity

---

### 13. Дополнительные сервисы (Nice to Have)

#### 13.1. Invoice Service
**Статус:** ❌ **ОТСУТСТВУЕТ**

- [ ] Создать Invoice Service
- [ ] Generate PDF invoices
- [ ] Email invoices автоматически
- [ ] Invoice storage
- [ ] Tax calculation
- [ ] Integration с accounting systems

#### 13.2. Review Service
**Статус:** ❌ **ОТСУТСТВУЕТ**

- [ ] Создать Review Service
- [ ] Guest reviews API
- [ ] Rating system (1-5 stars)
- [ ] Review moderation
- [ ] Response from management
- [ ] Average rating calculation

#### 13.3. Loyalty Program
**Статус:** ❌ **ОТСУТСТВУЕТ**

- [ ] Points system
- [ ] Reward tiers
- [ ] Points redemption
- [ ] Special offers для loyalty members

#### 13.4. Analytics Service
**Статус:** ❌ **ОТСУТСТВУЕТ**

- [ ] Booking analytics
- [ ] Revenue reports
- [ ] Occupancy reports
- [ ] Customer insights
- [ ] Forecasting

#### 13.5. Chat/Support Service
**Статус:** ❌ **ОТСУТСТВУЕТ**

- [ ] Live chat
- [ ] Chatbot integration
- [ ] Support ticket system
- [ ] FAQ management

---

## Приоритизация задач

### Фаза 1: MVP (Minimum Viable Product)
**Цель:** Базовый working flow от поиска до подтверждения

1. ✅ Authentication Service (ГОТОВО)
2. ✅ Room Service (ГОТОВО: CRUD, search, availability, gRPC, Consul)
3. ✅ Pricing Service (ГОТОВО: расчёт цен, стратегии, gRPC)
4. ✅ Бронирование, список, валидация, интеграция с Room и проверка владельца в PoC
5. ⚠️ Завершить Payment Service — **PAY-001 done**, middleware refactor сделан; осталось: PAY-002 (проверка протокола реального PSP), PAY-003 (status enum), дальнейшее выравнивание application-layer orchestration
6. ✅ Отдельный Notification Service и тестовая почта переключены через Argo CD, чарт 0.3.0.
7. 🔧 Guest Service (базовый профиль)
8. ✅ Frontend PoC с Google Sign in, поиском, бронированием, тестовой оплатой и профилем
9. ✅ Локально прошли 24 модульных и 22 интеграционных теста payment. В [прогоне bookings](deploy/scripts/test-bookings.ps1) прошли все 88 тестов и 3 архитектурные проверки. Событие таймаута отправлено в изолированный RabbitMQ.

**ETA:** 3-5 недель (с учётом готовых Room/Pricing)

### Фаза 2: Production Ready
**Цель:** Security, compliance, stability

1. 🔧 PMS Integration (реальная или собственная)
2. 🔧 Security hardening (HTTPS, validation, audit logs)
3. 🔧 GDPR compliance
4. 🔧 Comprehensive testing (unit, integration, E2E)
5. 🔧 Monitoring и alerting
6. 🔧 CI/CD pipeline
7. 🔧 Kubernetes deployment
8. 🔧 Load testing и optimization

**ETA:** 3-4 недели

### Фаза 3: Enhancements
**Цель:** Дополнительные features

1. 🔧 Invoice Service
2. 🔧 Review Service
3. 🔧 SMS notifications
4. 🔧 Multiple payment methods
5. 🔧 Loyalty program
6. 🔧 Analytics
7. 🔧 Admin frontend
8. 🔧 Mobile apps

**ETA:** Ongoing

---

## Метрики успеха

### Technical Metrics
- [ ] Test coverage > 70%
- [ ] API response time < 200ms (p95)
- [ ] Payment processing time < 3s
- [ ] Search results < 1s
- [ ] Uptime > 99.9%
- [ ] Zero data breaches
- [ ] Zero PCI DSS violations

### Business Metrics
- [ ] Успешный booking completion rate > 80%
- [ ] Payment success rate > 95%
- [ ] Customer satisfaction > 4.5/5
- [ ] Average booking time < 5 minutes

---

## Команда и роли

### Backend Development
- Go services: auth, room, notification (опционально)
- C# services: booking, payment
- API Gateway: оба варианта

### Frontend Development
- React/Vue/Angular
- Responsive design
- UX optimization

### DevOps
- Kubernetes
- CI/CD
- Monitoring

### QA
- Test automation
- Security testing
- Load testing

---

## Следующие шаги

Текущий порядок работ указан в разделе «Этапы PoC». Остальные разделы описывают долгосрочные задачи, включая альтернативные gateway и production-интеграции.

### Проверки 13 декабря 2026

- [x] Реальный Compose, два тестовых JWT. Проверены чужой список и отдельная бронь, запрет отмены и чтения платёжного намерения. SignalR проверен через negotiate и WebSocket.
- [x] [Сценарий API](scripts/lifecycle-check.cjs) — два одновременных запроса на номер, один 202 и один 409, отмена, отказ оплаты, подтверждение. После отказа обнаружена ошибка компенсации. После исправления повторный прогон в Compose подтвердил снятие заданий Hangfire при отмене и отказе оплаты. Проверены публичный поиск в UI и раскрытие вариантов. Поиск и форма используют активные тарифы pricing, для отсутствующих тарифов показаны тестовые ставки. Сервер сверяет базовый тариф и валюту до создания hold.
- [x] Hangfire в Compose — через 15 минут номер доступен, на следующем опросе через 3 с статус Expired. Через 16 минут оплаченная бронь Confirmed и номер занят. При перезапуске шлюза опрос возобновлён с исходными ID.
- [x] Запоздалые таймауты отменённых и неуспешных броней покрыты тестами.
- [x] Google Sign in через UI, callback и загрузка My bookings.
- [x] Через UI подтверждена тестовая бронь P01 на 17–19 марта 2027, 200 EUR.
### 14 декабря 2026

- [x] Подмена цены на 0,01 EUR отклонена с 409, номер остался свободен. Динамические правила и расчёт по датам остаются отдельной задачей.
- [x] Разобраны 15 сообщений booking-state_error. Пять CreateBooking с неверным статусом, пять PaymentAuthorized до создания саги и одно после подтверждения, одна отмена без причины, один сбой возврата и два старых таймаута. Сообщения сохранены, массовый повтор не выполнялся.
- [x] Ранние PaymentAuthorized и PaymentFailed повторно доставляются через Hangfire с задержками 1, 3, 10 и 30 секунд, затем направляются в очередь ошибок. Оба сценария проверены тестами.
- [ ] Сверить старые события Compose с состоянием броней и платежей перед выборочным повтором. Очереди Compose и Minikube независимы.
- [x] Minikube hotel-booking, Helm revision 3, образы dec14, 7 PVC Bound. На 5174 UI, отели и тарифы 200, брони без JWT 401. Argo CD установлен, UI на 8444.
- [x] Helm revision 4 — подключён booking-google-oauth только к auth-service. Проверены client_id и callback на 5174, вход в Argo CD и обе панели Hangfire.
- [x] Пользователь подтвердил успешный вход Google в Kubernetes.
- [x] Chart подготовлен в отдельной локальной ветке codex/local-gitops, коммит 2201986. С тегом dec14 совпадает с Helm revision 4 и живым кластером.
- [x] Argo CD — опубликована ветка codex/local-gitops, ревизия 2201986. Первая ручная синхронизация без prune прошла успешно. Synced, Healthy, 41 ресурс, 7 PVC Bound.

### 19 декабря 2026

- [x] [Локальный релиз](deploy/scripts/release-local.ps1) собирает образы в Minikube и запускает ручную синхронизацию Argo CD без prune. Проверены выборочная сборка frontend, повторное использование готового набора и возврат по ID истории.
- [x] Проверен автоматический откат между версиями образов на одном коммите чарта 2201986. Запись 9 — poc-20261219-120700, запись 10 — dec14, Synced и Healthy. Совпали исходные ID шести образов и UID семи PVC. UI, отели и тарифы вернули 200. Без JWT брони, SignalR negotiate и payment intent вернули 401.
- [x] [Проверки доступа](deploy/scripts/check-access.ps1) на 5174. Проверены client_id, callback и cookie state, отклонён неверный state. Без JWT неподписанный webhook вернул 401, подписанный пустой объект дошёл до проверки полей и вернул 400. Платёж не создавался.
- [x] Обновлены [smoke-k8s.ps1](deploy/scripts/smoke-k8s.ps1) и [lifecycle-check.cjs](scripts/lifecycle-check.cjs) для 5174, JWT и тарифов. Формирование запроса для активного и резервного тарифа проверено на тестовых данных.
- [x] Два гостя в Kubernetes. Второй профиль подтвердил отказы для чужих списка, брони, платежа и отмены (403, 404, 403, 404). Обе сессии прошли SignalR negotiate. Анонимный запрос получил 401.
- [x] Полный прогон до обновления payment и bookings. Две заявки на одни даты дали один успех и один 409. Отказ и отмена освободили номера. UI зафиксировал Expired и свободный номер через 901 секунду. На 16-й минуте оплаченная бронь осталась Confirmed без срока освобождения. Проверено также через PostgreSQL и API.
- [x] После обновления payment, bookings и UI прошёл Quick payment check. Одинаковые результаты принимаются повторно, конфликтующие отклоняются, отмена до оплаты закрывает тестовый intent, после подтверждения выполняется тестовый возврат. Все три номера освобождены. В Argo CD запись 19 Synced и Healthy. С Google-сессией проверено полное соединение SignalR через Long Polling. WebSocket не проверялся.
- [x] [Сверка трёх БД](deploy/scripts/audit-reservations.ps1) после двух новых прогонов охватила 23 брони. У 14 статусы совпадают. У 9 старых тестовых payment_intents остался created. По данным резерва и журнала ожидаются 4 succeeded, 2 failed и 3 cancelled. Данные оставлены без изменений.
- [x] Три сообщения booking-state_error от 17 ноября относятся к двум броням. Для Cancelled задержался таймаут. Для Failed задержался таймаут и произошла ошибка возврата при несостоявшейся оплате. Обе брони без резерва и успешной оплаты. Сообщения сохранены, повтор не требуется.
- [x] В Minikube на записях Argo CD 21 и 22 выполнен Quick payment check. В обоих случаях одновременная оплата и отмена дали Cancelled, refunded и свободный номер. Проверены SignalR Long Polling и WebSocket с Google-сессией, отсутствие и неверный JWT при WebSocket Upgrade дали 401. Итоговое состояние Synced, Healthy, готовы 16 из 16 развёртываний, сохранены семь PVC.
- [x] PostgreSQL и MongoDB для локальных тестов изолированы. Локально прошли сборка, vet, тесты и архитектурные проверки Go, пять архитектурных тестов .NET, сборка pricing, frontend lint и аудит, Helm, actionlint, Buf lint и build. Для сохранения имени ответа v1 GetOccupancyReply оставлено исключение правила RPC_RESPONSE_STANDARD_NAME на одном методе.
- [x] Собраны все шесть образов в Minikube. В Argo CD проверены смена ревизии чарта, откат и восстановление (4168568 → 2201986 → 4168568, записи 13–15). Семь PVC сохранили UID. С чартом 0.2.0 отдельно обновлён pricing-service, остальные поды остались прежними.
- [x] После обновления React Router, Vite и ESLint npm audit показал 0 замечаний вместо 26. Проверены lint и сборка. В pricing-service обновлён Microsoft.OpenApi до 2.13.1, аудит с транзитивными зависимостями прошёл.
- [x] В локальном файле CI добавлены проверки frontend, Helm, тестовая MongoDB и сборка шести образов без публикации. Проверены actionlint и test-chart.ps1.
- [x] В изолированном Docker-контуре с PostgreSQL, MongoDB, RabbitMQ и room-service проверен [SIGKILL после HTTP-вызова](deploy/scripts/test-inventory-recovery.ps1). Исходную бронь и запись журнала создаёт тест. После перезапуска получены Confirmed с одним постоянным резервом и Cancelled без резерва. Отдельные тесты с двумя номерами проверили обрыв сессии PostgreSQL, включая Failed, Expired и отмену при потере одного из резервов.
- [x] На релизах Argo CD 23 и 24 пройден Quick payment check с Google и SignalR. В обоих случаях гонка оплаты и отмены завершилась возвратом и освобождением номера. Итоговый bookings-service `recover-1219-12`, готовы 16 из 16 развёртываний, сохранены семь PVC. Все восемь новых броней согласованы. Всего 22 OK и 9 Legacy. В журнале восстановления, outbox и booking-state по нулю записей. В booking-state_error по-прежнему три старых сообщения. Реальный таймаут на этих двух релизах повторно не измерялся.
- [x] В локальный workflow добавлены тесты с одноразовыми PostgreSQL, MongoDB и RabbitMQ. После сборки образов предусмотрен отдельный прогон четырёх аварийных остановок с проверкой одного уведомления на каждый переход. Оба скрипта выполнены локально.
- [x] Релиз Argo CD 25, образы bookings-service и booking-frontend `inbox-1219-13`. Проверены история, переход из уведомления к брони и сохранение отметки после перезагрузки. В Minikube для неоплаченной брони статус Expired и уведомление записаны через 900,97 с. Платёж закрыт, номер освобождён. Для восьми новых броней создано девять уведомлений, включая подтверждение и последующую отмену одной брони. При сверке нет пропусков и неверных получателей. 30 броней согласованы, девять прежних тестовых платежей оставлены без изменений.
- [x] Полный UI-прогон релиза 25 с Google завершился успешно в 21:22:03. SignalR и история уведомлений подтверждены для Confirmed, Failed, Cancelled и Expired. UI увидел освобождение номера через 904 с. Через 16 минут оплаченная тестовая бронь на 25–27 июля 2027 года осталась Confirmed, номер недоступен. В room-service сохранился только её постоянный резерв из двух контрольных броней.
- [ ] Запустить обновлённый CI на GitHub после публикации workflow и исходников. В публичную ветку отправлены только изменения чарта.

### 19 декабря 2026 — выделение notification-service

- [x] Удалены старые контроллер истории, хаб и обработчик LISTEN из исходников bookings-service. Прежняя таблица сохранена как источник импорта и для отката.
- [x] 12 тестов уведомлений, 83 теста бронирований и 3 архитектурных теста прошли без пропусков. В Docker проверены четыре аварийные остановки при выключенном потребителе и четыре доставки после восстановления SMTP.
- [x] Оба образа `notify-1219-03` загружены в Minikube. Отдельно запущены notification-service, notification-db и Mailpit. Импорт повторён, совпали все девять уведомлений, три отметки прочтения. Почтовых заданий по старым броням нет.
- [x] Новый Gateway проверен на отдельном временном развёртывании. Анонимные запросы к истории, настройкам и SignalR отклонены. Готовы 19 развёртываний, восемь PVC Bound. Основной релиз Argo CD 25 пока управляет исходными 16 развёртываниями.
- [x] В ветке codex/local-gitops опубликованы только семь файлов [чарта 0.3.0](https://github.com/vshengur/bookings.hotel-booking-system/commit/e6d93651c27bb71508227de2eacc6d220cef04bf). Релиз 26 Argo CD Synced и Healthy. В [application.yaml](deploy/argocd/application.yaml) закреплены тот же SHA и теги двух сервисов notify-1219-03. Проверены семь образов и неизменность восьми PVC, все 19 развёртываний под управлением Argo CD.
- [x] Дважды сверены девять прежних уведомлений и три отметки прочтения без ретроспективных писем. Основной Gateway закрыл анонимный доступ к истории, настройкам и SignalR. Подписанный webhook без JWT дошёл до проверки данных.
- [x] [HTTP-тесты](services/notification-service/tests/NotificationHttpTests.cs) с тестовыми ответами auth-service проверяют совместимость маршрутов, настройки, истечение сессии, изоляцию уведомлений и доставку через два WebSocket-соединения с реальной PostgreSQL.
- [x] [Полный прогон релиза 26](.tasks/NOTIFY-001_email-notifications/test-report.md) завершился в 22:52:23. Прошли 106 тестов, UI и API с действующей Google-сессией, оба транспорта SignalR. Уведомление Expired записано через 902 с, UI подтвердил освобождение через 906 с. Через 16 минут после подтверждения оплаченная бронь на 1–3 марта 2027 года сохранила постоянный резерв.
- [x] Сверены обе БД и Mailpit. Девять уникальных писем по четырём броням доставлены за время до 4,44 с. В истории 13 уведомлений без пропусков. Аудит показал 34 OK и девять прежних Legacy.
- [ ] Повторить Check isolation во втором Google-профиле на релизе 26. Проверить запрет операций с чужой бронью и отсутствие чужого уведомления в истории. Автотест с двумя WebSocket-клиентами прошёл.

### 20 декабря 2026 — подтверждение PMS и профиль гостя

- [x] Релизы 27 и 28 через Argo CD. Сначала обновлён обработчик уведомлений, затем bookings-service. Оба образа `notify-1220-01`. Сохранены восемь PVC. После четырёх принудительных остановок в Docker все письма доставлены после восстановления SMTP. Исходный номер PMS есть только в подтверждении.
- [x] 110 тестов .NET без пропусков. Короткий сценарий с активной Google-сессией и SignalR на 21–23 мая 2027 года прошёл. Гонка оплаты и отмены завершилась возвратом. Все четыре номера освобождены. Получено 10 уникальных писем за время до 5,2 с. В истории 18 уведомлений без пропусков, 38 согласованных броней и 9 прежних Legacy. Таймаут измерялся в релизе 26.
- [x] [Проверен Guest Service](.tasks/GUEST-001_basic-guest-service/test-report.md) и временный Gateway в Minikube. Девятый PVC принадлежит guest-db. Основной Gateway остаётся на чарте 0.3.0.

### 20 декабря 2026 — профиль в UI и проверка адреса по gRPC

- [x] На изолированном стенде с двумя тестовыми сессиями и PostgreSQL проверены автоматическое создание профиля, ручное заполнение фамилии, сохранение, отмена изменений и повторный вход. В шапке и при оформлении брони используется сохранённое имя.
- [x] В Docker проверена связь .NET и Go по gRPC после недоступности Guest Service. Два задания нашли профиль, два получили NotFound. При повторе SMTP все четыре письма дошли до Mailpit. Email из профиля в письмах отсутствует.
- [x] В Minikube загружены образы booking-frontend и notification-service с тегом `profile-1220-02`. Для перехода на чарт 0.4.0 подготовлен [скрипт обновления](deploy/README.md#guest-service). Релиз 28 остаётся на чарте 0.3.0.
- [x] Релиз 29 перешёл на [внутренний Helm-репозиторий](deploy/scripts/stage-local-chart.ps1) без публикации в GitHub. Все девять PVC сохранили UID. Релиз 30 добавил регистрацию Guest Service в Consul. Проверка адреса и состояния пода прошла.
- [x] Релиз 31 Synced и Healthy. Через Google-сессию проверены 100 последовательных чтений собственного профиля, p95 составил 9,8 мс. Оба коротких UI-прогона на релизах 29 и 31 завершились возвратом и освобождением номеров. Для каждого прогона подтверждены 10 уникальных писем и поиск профиля по gRPC. Всего 46 согласованных броней, девять Legacy, 28 уведомлений без пропусков. [Отчёт](.tasks/GUEST-001_basic-guest-service/test-report.md).
- [x] Пользователь подтвердил **Check isolation** во второй Google-сессии на релизе 31. Проверены чужой профиль (403), список броней (403), чтение (404), оплата (403), отмена (404) и отсутствие чужого уведомления в истории.
- [x] Полный прогон релиза 31 на 31 мая – 2 июня 2027 года. Дедлайн номера 13 через 900,003 с, событие Expired через 901,047 с, UI зафиксировал освобождение через 903 с. Через 16 минут у номера 28 остался постоянный резерв. Все девять писем проверены с поиском профиля. [Сверка баз](deploy/scripts/test-lifecycle-state.ps1) выполнена до и после таймаута. Для времени подтверждения использовано событие из истории, так как старый сервис не заполнял confirmed_at_utc.
- [x] Релиз 32 Synced и Healthy. В bookings-service `confirm-1220-05` исправлена запись времени подтверждения. 110 тестов .NET, два полных прогона восстановления после четырёх аварийных остановок и короткий UI-прогон прошли. У подтверждённой и отменённой брони сохранены обе даты. Проверены десять писем с максимальной задержкой 3,43 с. Всего 54 согласованные брони, 9 Legacy, 37 уведомлений без пропусков, 58 писем, нет ожидающих переходов и писем. Исторические даты не заполнялись. Для возврата к релизам 28 и 29 проверен серверный dry-run без переключения.
- [x] Релиз 33 перевёл два профиля на зашифрованное хранение. Все девять PVC сохранили UID. Подтверждены отказ отката к релизу 32 и успешная предварительная проверка возврата с 34 на 33.
- [x] Релиз 34 добавил выбор типа номера и этажа. В Google-сессии p95 для 100 чтений составил 8,1 мс. В коротком UI-прогоне освобождены все четыре номера. Проверены SignalR, gRPC и 10 писем. Аудит показал 58 согласованных броней, 9 Legacy, 42 уведомления без пропусков, 68 писем и ноль ожидающих операций. [Отчёт](.tasks/GUEST-001_basic-guest-service/test-report.md).
- [x] Восстановить дамп временной БД профилей и проверить открытие только с исходным ключом.
- [x] Релизы 35–36. На чарте 0.6.0 все три сервиса используют общий клиент Guest Service. В Google-сессии проверены оба статуса контакта, SignalR и конкурентные брони. Сверены 10 писем. Аудит показал 62 согласованные брони, 9 Legacy, 47 уведомлений без пропусков и 78 отправленных писем. [Отчёт](.tasks/GUEST-001_basic-guest-service/test-report.md).
- [x] Релизы 37–41. На чарте 0.7.0 брони на 14–16 июля 2027 года получили 120 секунд на оплату. Во время прогона настройку вернули на 15 минут. До и после перезапуска Booking срок в Room составил ровно 120 секунд. Уведомление Expired появилось через 121,485 с, UI увидел свободный номер через 125 с. Через три минуты после подтверждения оплаченный номер оставался недоступен. Сверены четыре брони, платежи, девять писем и доставка через SignalR.
- [x] Релизы 42–43. В профиле и My bookings доступна история. На релизе 43 в Google-сессии проверены 78 уникальных броней на четырёх страницах. Тестовый возврат не увеличил расходы. Сверены 10 писем, 61 уведомление, 74 согласованных брони и 9 старых расхождений. [Результаты](.tasks/GUEST-001_basic-guest-service/test-report.md#история-и-расходы).
- [x] Релиз 44. Check export через Gateway с действующей Google-сессией сверил 78 броней, 78 платежей и 116 уведомлений в памяти браузера. Без авторизации получен 401. Тесты проверяют отказ при несовпадении владельца и недоступности источника.
- [x] Релизы 45–46. Обновлены поиск, карточки, галерея и навигация. В браузере проверены ширины 320, 390, 768 и 1320 px, выбор города и гостей, возврат к выдаче и управление галереей с клавиатуры. На 320 px у поиска, истории и профиля нет горизонтальной прокрутки. На релизе 46 повторно пройден Check export.
- [x] Релизы 47–48. На чарте 0.7.0 обновлены Booking, Guest и Notification, затем Auth и UI. В отдельной сети Docker [проверены](deploy/scripts/test-account-erasure.ps1) два отказа 409, остановка Notification, повтор после 503, удаление 204, отказ старому JWT и итоговые записи пяти БД. На временном стенде шириной 360 px проверены подтверждение, отмена, отказ и выход. В Minikube без удаления реального аккаунта проверены анонимный 401, экспорт 78/78/116 и 100 чтений профиля с p95 8,4 мс.
- [x] Релизы 49–50. На чарте 0.7.0 развёрнуты образы `resume-1220-16`. В [изолированном тесте](deploy/scripts/test-account-erasure.ps1) сбой Booking не привёл к отложенной отвязке. При остановке Notification получены 202 и 401 для старого токена. После перезапуска Auth и возврата Notification очистка завершилась без повторного DELETE. Проверены пять БД, выход из UI на тестовом ответе 202, отсутствие заданий у двух пользователей Minikube и недоступность внутреннего маршрута через Gateway.
- [x] Релизы 51–54. Чарт 0.8.0 и Notification `retention-1220-17`. После запуска прежнего профиля Minikube проверены 21 компонент и PVC. На сроке 90 дней удалено 0 из 116 уведомлений. Настройка возвращена на 0. В изолированной сети проверена автоматическая очистка при старте и сохранение счётчиков доставки.
- [x] Релизы 55–56. Guest и UI `consent-1220-18` на чарте 0.8.0. В двух вкладках тестового профиля проверены включение, сохранение и отзыв согласия. В изолированной сети проверены экспорт и удаление истории после сбоя и перезапуска Auth. В Minikube проверены оба отказа 401 для анонимных запросов, исходные два профиля без записей согласия и отсутствие незавершённых переходов резерва.
- [x] Релиз 57. Guest `restore-1221-01` на чарте 0.8.0. [Сквозной тест](deploy/scripts/test-account-erasure.ps1) восстановил старую копию отдельно после удаления аккаунта. Первый запуск сверки удалил профиль и согласие, второй сохранил только запись о закрытии. В Minikube обновлён только образ Guest. Проверены настройки Argo CD, маршруты и аудит резерва.
- [x] Релизы 58–59. Room, Pricing и UI `catalogue-1221-02`. На изолированных сервисах проверены создание объекта с двумя номерами, изменение цены, отказ в публикации без тарифа и цены в гостевом интерфейсе. Рабочий каталог Minikube сохранён. [Сценарий проверки](deploy/scripts/test-catalogue.ps1).
- [x] Релизы 60–61. Room и UI `editor-1221-03`. На изолированном стенде проверены редактирование карточек, обложка, мобильный интерфейс и результат для гостя. Проверены отказ гостю (403), конфликт версий (412), сохранение цены, откат при ошибке записи фото и защита параметров при резерве и подтверждении. В Minikube роли Google-аккаунтов не менялись.
- [x] Релизы 62–63. Room и UI `calendar-1221-04`. Проверены конкуренция блокировки с бронированием на PostgreSQL, поиск и доступность через API, закрытие ночей на стыке двух лет, сохранение после обновления страницы и повторное открытие через мобильный интерфейс на изолированном стенде. Снятие ручной блокировки не затрагивает брони.
- [x] Релизы 64–67. Pricing, Booking, Guest и UI `rates-1221-05`. На изолированном стенде проверены редактирование и сброс цены, стоимость в поиске и на оформлении, отказ при устаревшей цене до резерва, сохранение 415,51 EUR в брони и 41 551 цента в Payment. В Minikube проверены состояние Argo CD, отсутствие незавершённых переходов и отказ анонимной записи тарифа.
- [x] Релиз 68. UI `checkout-1221-06` показывает сумму из Payment при прямом открытии оплаты. После сброса тарифа на изолированном стенде через API и браузер проверены готовность платежа, успешная симуляция и ответ тестовой PMS `Confirmed` на 415,51 EUR. Скрипты PoC запрашивают цены на фактические даты.
- [x] Релизы 69–73. Helm 0.9.0, миграция Room 013, Auth, Room, Pricing и UI `manager-1221-07`. На одноразовом стенде проверены два управляющих с разными объектами, черновики, календарь, цены, отзыв и повторная выдача прав, отказ после смены роли. В Minikube действующие аккаунты и назначения не менялись.
- [x] Релизы 74–77. Room, Auth, Pricing и UI `studio-1221-08`. Проверены отзыв назначения, смена и возврат роли, отказ старой сессии, изоляция управляющих, конфликт цены и сохранение суммы брони до подтверждения PMS. В браузере на ширине 375 пикселей проверены два черновика по 125,55 EUR за ночь и итог 753,30 EUR за три ночи. Цены сохранены только на одноразовом стенде. В Minikube оба аккаунта остались гостевыми, манифест совпадает с Argo CD, незавершённых переходов резерва нет.
- [x] Релиз 78. UI `budget-1221-09`. В изолированном браузере на три ночи бюджет до 300 EUR сократил выдачу с 23 до 12 объектов. Проверены границы, пустая выдача, сортировка, возврат к результатам, показ остальных номеров и мобильный вид. Добавлены тесты с разными валютами и ценой по датам.
### 23 декабря 2026 — запуск и удобства номера

- [x] [Повторный запуск настроенного профиля](deploy/README.md#ежедневный-запуск-настроенного-контура) и проверка портов сайта и Argo CD через `./deploy/scripts/start-local.ps1`.
- [x] Релизы 79–80. Room и UI `amenities-1223-01`. На временном стенде проверены добавление и снятие удобств, отказ при резерве и брони, изоляция управляющих и оплата до подтверждения PMS. В мобильном интерфейсе проверены собственное удобство, сочетание фильтров с бюджетом и возврат к выдаче. В Minikube проверен поиск по WiFi и TV через Gateway. Данные действующего каталога не изменялись.
- [x] Релиз 81. Auth и UI `staff-1223-02`. Отдельный вход для администратора и управляющего. Повторный запуск восстанавливает проброс порта, когда предыдущий pod завершился.
- [x] Релиз 82. Pricing и UI `import-1223-03`. В изолированном браузере проверены выгрузка, предпросмотр 240,37 EUR и отдельные цены 92,37 и 148 EUR у двух черновиков. Через API проверены права, запрет перезаписи, отклонение всей партии и привязка цены к ID. Цены Minikube не менялись.
- [x] Релиз 83. Room и UI `board-1223-04`. В Minikube управляющий видит шесть номеров Grand Central Hotel, другой объект возвращает 404 и открывается администратору. В одноразовом стенде проверены три ночи резерва на стыке года, переход из шахматки к дате выезда, ручное закрытие и пересчёт доступных ночей. Сценарий API проверяет также подтверждение, отзыв назначения, исключение черновиков и отсутствие персональных данных.
- [x] Релизы 84–85. Booking `stays-1223-05`, UI `stays-1223-06`. В Minikube проверены ноябрьская бронь Grand Central Hotel у обеих ролей и отказ управляющему по чужому отелю. На одноразовом стенде через UI зарегистрированы выезд и следующий заезд в A2. Через API проверены отзыв назначения, повторный заезд, запрет отмены после заселения и раннего выезда, полный возврат 415,51 EUR. Смешанные брони исключены из журнала и итогов.
- [ ] Повторить Check isolation для нового маршрута истории с двумя Google-сессиями. Отказ 403 уже проверен тестом контроллера.
- [ ] Проверить защиту диска Docker, исторических копий и WAL, а также отдельное резервирование ключа Minikube. Проверка BitLocker требует административных прав.

Открытые задачи после PoC включают выбор PSP, quote/refund и внешнюю почту.
