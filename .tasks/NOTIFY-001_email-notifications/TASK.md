# NOTIFY-001: Создать Notification Service с email-уведомлениями

## Статус: In Progress

Основной PoC в Minikube использует [notification-service](../../services/notification-service/README.md), единый контракт BookingStatusChangedV1 и Mailpit. Для промышленной доставки остаются реальная адресация через Guest Service и выбор провайдера. Реализованы health check, Dockerfile и метрики Prometheus. В Minikube используется DNS Kubernetes, регистрация в Consul остаётся открытой.

## Описание
Сервис принимает события через MassTransit. В PoC он доставляет персональные уведомления в приложение и тестовые письма о создании, оплате, подтверждении, отмене, отказе и истечении брони в локальный Mailpit.

## Acceptance Criteria
- [x] AC-1: Сервис notification-service запускается, подписан на RabbitMQ events через MassTransit
- [x] AC-2: Consumer `BookingCreated` → отправляет email "Ваше бронирование создано, ожидается оплата"
- [x] AC-3: Consumer `PaymentAuthorized` → отправляет email "Оплата получена"
- [x] AC-4: Consumer `BookingConfirmed` (PmsConfirmed) → отправляет email "Бронирование подтверждено" с номером подтверждения
- [x] AC-5: Consumer `BookingCancelled` → отправляет email "Бронирование отменено"
- [x] AC-6: Consumer `BookingExpired` → отправляет email "Время оплаты истекло"
- [x] AC-7: Все отправленные уведомления логируются в БД (NotificationLog)
- [ ] AC-8: Email provider конфигурируемый (для MVP — SMTP или SendGrid API)
- [x] AC-9: HTML email templates для каждого типа уведомления
- [ ] AC-10: Сервис зарегистрирован в Consul, health check, Prometheus metrics, Dockerfile

## Функциональные требования
- FR-1: Технология: Go или C# — на усмотрение (рекомендую C# для consistency с MassTransit consumers в booking/payment)
- FR-2: MassTransit consumers для событий бронирования
- FR-3: Email template engine (Razor для C#, html/template для Go)
- FR-4: Database: NotificationLog (Id, Type, RecipientEmail, Subject, SentAt, Status, Error)
- FR-5: Retry при ошибке отправки (3 попытки с backoff)
- FR-6: Получение email гостя: через gRPC вызов к guest-service (или из payload события, если добавить)

## Нефункциональные требования
- NFR-1: Email отправляется в течение 30 секунд после события
- NFR-2: Failed notifications не блокируют pipeline (async, fire-and-forget с retry)

## Edge Cases / Corner Cases
- EC-1: Guest-service недоступен (нет email гостя) → залогировать, retry через 1 мин
- EC-2: SMTP server недоступен → retry с backoff, после 3 попыток — пометить Failed в NotificationLog
- EC-3: Дублирование events (MassTransit retry) → idempotency по eventId + bookingId + type
- EC-4: Email bounced → залогировать (для MVP не обрабатываем delivery status)

## Out of Scope
- SMS уведомления
- Push notifications
- Notification preferences (вкл/выкл по типам)
- Scheduled notifications (reminder за 24ч до check-in)
- REST API для notification history

## Dependencies
- MassTransit events от booking-service и payment-service
- Guest Service (GUEST-001) — для получения email
- SMTP сервер или SendGrid account

## Priority: P1

## Assignee: Кодер

## Связь с Roadmap
- IMPLEMENTATION_ROADMAP.md: секция 6.1–6.4
