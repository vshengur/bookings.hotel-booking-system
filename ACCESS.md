# Доступ в PoC

Пути указаны относительно gateway. Гости входят через Google. Для сотрудников предусмотрен также отдельный вход по почте и паролю. auth-service выдаёт JWT на 24 часа. При каждой проверке сверяются sub, email, роль и её версия с действующей записью users. После удаления старый токен отклоняется, даже если тот же адрес зарегистрирован заново. До запуска проверить ранее созданные записи admin, поскольку раньше CRUD не требовал входа. Для немедленного отзыва старых JWT сменить JWT_SECRET.

| Метод и путь | Политика и рекомендации |
|---|---|
| GET /, /healthz, OPTIONS API | Публичные ответы gateway и CORS |
| POST /api/auth/staff/login | Публичный вход только для локальных admin и manager. JSON email и password. Ответ 200 с JWT, 401 без уточнения причины, 429 при превышении 20 попыток в минуту или двух параллельных проверок на экземпляр Auth |
| GET /api/auth/login, /api/auth/callback | Публичные, callback требует cookie state и код Google |
| GET /api/auth/validate-token, /api/auth/validate-admin | Валидный Bearer, для второго только admin |
| GET /api/auth/validate-catalogue | admin или manager. Auth возвращает проверенные sub и role |
| GET /api/auth/property-roles | Только admin. Имя, почта, UUID, роль и версия действующих гостей и управляющих. Локальные сотрудники и аккаунты в процессе удаления исключены |
| PUT /api/auth/property-roles/{sub} | Только admin. Переход guest ↔ manager с текущей версией. Нельзя менять себя и администраторов. Оставшиеся назначения и устаревшая версия дают 409, недоступность Room даёт 503 |
| GET /api/auth/managers, /api/auth/managers/{sub} | Только admin. Список активных управляющих или проверка конкретного назначения по UUID (204 либо 404) |
| DELETE /api/auth/me | Только гость с ролью `guest` или пустой ролью Google. Подтверждение в JSON, владелец из сессии. Для admin и manager ответ 403. При 202 сессия отозвана и обработка продолжится в фоне, при 204 удаление завершено. [Правила](services/guest-service/README.md#удаление-аккаунта) |
| GET /internal/guests/me/closure | Только внутри сети в Booking. Проверяет маркер закрытия для sub, не запускает удаление |
| DELETE /internal/guests/me | Только внутри сети в Booking, Notification и Guest. Каждый сервис проверяет Bearer и заголовок подтверждения. Фоновый JWT ограничен операцией, заданием и фазой. Заголовок сам по себе не удостоверяет вызывающий сервис |
| GET /api/auth/health | Публичный в PoC, перед публикацией закрыть |
| POST /api/guests, GET и PUT /api/guests/me | В Compose и начиная с чарта 0.4.0 только владелец. ID и email определяет auth-service. В теле запроса эти поля запрещены |
| GET /api/guests/me/export | Только текущий пользователь, включая admin. Параметры запроса запрещены. Ответ JSON с no-store |
| GET, PUT /api/guests/me/consents/room-order | Только своё решение по проверенному sub, включая admin. Параметры запроса запрещены. PUT требует версию цели и текущую ревизию. При конфликте 409 |
| GET /internal/guests/me/bookings, GET /internal/guests/me/notifications | Только внутри сети, каждый сервис проверяет Bearer и берёт владельца из sub |
| POST /internal/payments/export | Из Booking с X-Service-Key, до 500 ID собственных броней за раз. Через Gateway не публикуется |
| GET /api/guests/{id} | В Compose и начиная с чарта 0.4.0 только admin. Гость обращается через /me |
| guest.v1.GuestService/GetGuestEmail | Внутренний gRPC на 9090 с отдельным x-service-key для Booking, Payment и Notification. Gateway не публикует этот порт, /health и /metrics Guest Service |
| GET, POST /api/auth/users и GET, PUT, DELETE /api/auth/users/{id} | admin |
| GET /api/hotels, /api/rooms, /api/rooms/search, /api/rooms/{id}, /api/rooms/{id}/availability | Публичный каталог. В search повторите параметр `amenities` для каждого обязательного удобства. Совпасть должны все названия в одном номере |
| GET /api/rooms/catalogue | admin видит весь каталог, manager видит только назначенные объекты, их номера и черновики |
| GET /api/rooms/catalogue/managers/:sub/properties | Только admin. Идентификаторы всех объектов управляющего, включая неопубликованные |
| GET /api/rooms/catalogue/properties/:id/managers | Только admin. Список назначенных UUID |
| PUT, DELETE /api/rooms/catalogue/properties/:id/managers/:sub | Только admin. Назначить действующего manager или снять назначение. Повторный запрос безопасен |
| GET /internal/units/:id/rate-access | Внутренний маршрут Room для Pricing. Проверяет Bearer и доступ к номеру. Через Gateway не публикуется |
| POST /api/rooms/catalogue | Новый объект создаёт только admin. Добавить номер может также назначенный manager |
| PUT /api/rooms/catalogue/properties/:id | admin или назначенный manager. Данные и галерея объекта. При действующих резервах и бронях защищены тип и адрес |
| PUT /api/rooms/catalogue/units/:id | admin или назначенный manager. Данные, галерея и удобства варианта. При действующих резервах и бронях разрешены описание, фотографии и добавление удобств. Изменение или удаление существующих удобств возвращает 409 |
| GET /api/rooms/catalogue/properties/:id/occupancy?start=YYYY-MM-DD&end=YYYY-MM-DD | admin или назначенный manager. Опубликованные номера объекта и пересекающиеся периоды без идентификаторов гостей, броней и блокировок. От 1 до 31 ночи, с сегодняшней даты UTC или позднее, end не включается. 400 при неверном периоде, 403 без роли, 404 при чужом объекте |
| GET /api/rooms/catalogue/units/:id/calendar | admin или назначенный manager. Текущие и будущие периоды занятости без идентификаторов гостей и броней |
| POST /api/rooms/catalogue/units/:id/blocks | admin или назначенный manager. Закрыть свободные ночи для новых бронирований. При пересечении возвращается 409 |
| DELETE /api/rooms/catalogue/units/:id/blocks/:block | admin или назначенный manager. Открыть весь период одной ручной блокировки. Для резерва, брони или другого номера возвращается 404 |
| POST /api/rooms/{id}/publish | admin или назначенный manager. Room проверяет активный тариф в Pricing |
| POST /api/rooms и PUT, DELETE /api/rooms/{id} | admin |
| POST /api/rooms/{id}/reserve, /confirm, /release | Только bookings с X-Service-Key, gateway удаляет ключ |
| GET /api/pricing/active, /api/pricing/room/{roomId} и POST /api/pricing/calculate | Публичные |
| POST /api/pricing/room-price/batch | admin или manager всех указанных объектов. От 1 до 100 разных номеров, одна цена в EUR для `roomIds` через `basePrice` либо массив `rates` с парами `roomId` и `basePrice` в EUR. Совмещать форматы нельзя. 404 при недоступном номере, 409 при существующем тарифе. Сохранение одной транзакцией |
| POST /internal/units/rate-access | Внутри сети Room проверяет Bearer исходного admin или manager и возвращает типы номеров, только если доступен весь список |
| POST /api/pricing/room-price и PUT /api/pricing/room-price/{id} | admin или назначенный manager. Изменение номера в запросе не меняет владельца тарифа |
| DELETE /api/pricing/room-price/{id} и деактивация через PUT | Только admin |
| PUT /api/pricing/room-price/{id}/calendar | admin или назначенный manager. Pricing проверяет роль и версию тарифа. Периоды и расчёт по ночам доступны публично через существующие GET и POST /api/pricing/calculate |
| GET /api/pricingrules/{id}, /active, /type/{ruleType}, POST /api/pricingrules, PUT, DELETE /api/pricingrules/{id} | admin |
| POST /api/booking, GET /api/bookings?guestId=… | guestId совпадает с sub или admin |
| GET /api/bookings/properties/{propertyId}/stays?start=YYYY-MM-DD&end=YYYY-MM-DD&page=1 | admin или назначенный manager. От 1 до 31 дня, end не включается, страница 25 записей. Заезды, проживания и выезды без профилей гостей. Поступления за весь период по дате заезда |
| POST /api/bookings/properties/{propertyId}/stays/{id}/check-in, /check-out | Те же права, проверка через Room на каждый запрос. Только брони целиком в этом отеле. 404 при чужом объекте или брони, 409 при неверной дате, статусе или повторе |
| GET /api/bookings/history?guestId=…&page=1&pageSize=20 | Владелец или admin. Сводка, расходы и страница броней только указанного гостя |
| POST /internal/payments/totals | Внутренний запрос Booking к Payment с X-Service-Key. Публичного маршрута нет. До 500 ID за запрос |
| GET /api/booking/{id}, POST /api/booking/{id}/cancel | Владелец или admin, чужая бронь возвращает 404. GET с includeContact=true запрашивает статус контакта после проверки доступа |
| POST /api/booking/{id}/confirm | admin |
| GET /api/notifications/history, GET /api/booking/notifications | Только собственные последние 30 уведомлений по JWT sub, включая роль admin. Параметр guestId не используется |
| GET, PUT /api/notifications/preferences | Только владелец. JSON с обязательным логическим полем `emailEnabled`. В PoC только Mailpit |
| GET /api/notifications/metrics | Только `admin` из проверенного auth-service JWT. Агрегаты SMTP в формате Prometheus, без адресов и идентификаторов. Без сессии 401, для гостя 403 |
| POST /api/notifications/{id}/read, POST /api/booking/notifications/{id}/read | Только получатель. Повтор возвращает 204 с сохранением первой даты прочтения. Для чужого или отсутствующего ID возвращается 404 |
| POST /hubs/booking/negotiate, GET, POST, DELETE /hubs/booking | Требуется JWT. На 5174 nginx для WebSocket переносит access_token в Authorization до передачи запроса gateway. Long Polling отправляет заголовок напрямую. Клиентских методов рассылки нет |
| POST /payment/intent | Владелец или admin может получить существующее намерение. При includeContact=true поиск идёт по владельцу из Booking. Внутреннее создание только из bookings, без поиска контакта |
| POST /payment/refund/{bookingId} | Только bookings с внутренним ключом |
| GET /poc-check | Страница UI для авторизованного гостя только на http://localhost:5174 при пустом VITE_GATEWAY_URL. Сервисы проверяют доступ независимо от UI |
| POST /payment/simulate/{bookingId} | Владелец или admin, только Development при включённой симуляции. Новый результат принимается до дедлайна в AwaitingPayment |
| POST /payment/webhook | Без JWT, требуется X-Signature и проверка события в payment. Для неизвестного или ещё не готового intent возвращается 503 для повтора. Идентичный повтор принимается, конфликт результата возвращает 409 |
| /_auth | Внутренний подзапрос Nginx |

В UI открыты /, /rooms/:id и /hotels/:id. Вход требуется на /booking, /payment/:bookingId, /confirmation/:bookingId, /my-bookings и /profile. Раздел /manage доступен admin и manager. Room и Pricing проверяют роль через Auth. Для изменения цены управляющим Pricing сверяет номер через Room, используя исходный Bearer. Отсутствие роли даёт 403 на защищённых маршрутах Room и Pricing, чужой объект для управляющего возвращает 404. Назначение manager разрешает работу через журнал отеля и сводку поступлений. Гостевые маршруты чтения и отмены чужих броней, профили и платёжные операции остаются закрытыми. У системного admin отдельные права на операции Booking и Payment по таблице выше.

С релиза 26 за историю, настройки и хаб отвечает notification-service. Gateway и сервис проверяют JWT через auth-service. Маршрутов к Mailpit и базе уведомлений на Gateway нет. В старых версиях с чартом 0.2.0 доступны только прежние адреса истории и хаба через bookings-service.

Событие SignalR `BookingInboxChanged` направляется только соединениям владельца по проверенному `sub`. Оно не содержит данных о брони. Клиент повторно запрашивает историю по JWT. При истечении JWT сервер закрывает соединение. После повторного подключения, при возврате фокуса и раз в минуту UI сверяет историю с API.

Внутри сети оставить health, metrics, Hangfire, Swagger, OpenAPI и gRPC pricing (CalculatePrice, GetRoomPrice, GetAllActivePrices, reflection). Не публиковать порты приложений напрямую. Запросы записи каталога и управления пользователями проверяются самими сервисами. При недоступности auth-service защищённые операции не выполняются.
