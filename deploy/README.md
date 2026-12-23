# Local Kubernetes PoC

This separate deployment uses Minikube, Helm and optionally Argo CD. It does not import or modify the existing Compose databases. PostgreSQL, MongoDB and RabbitMQ use PVCs; Consul dev mode and Seq are ephemeral. Local development configuration uses simulated payments and JWT verification via auth-service. Do not expose this setup publicly.

## Ежедневный запуск настроенного контура

Откройте Docker Desktop и PowerShell 7.4+ в корне репозитория. Для уже установленного профиля достаточно одной команды.

```powershell
./deploy/scripts/start-local.ps1
```

Скрипт запускает остановленный профиль `hotel-booking`, ждёт готовности Deployment и статуса Argo CD `Synced Healthy`, выполняет `release-local.ps1 -CheckOnly` и открывает локальные порты в фоне. [Сайт](http://localhost:5174/) использует этот же адрес для Google OAuth. [Argo CD](https://localhost:8444/) работает с локальным сертификатом. Ключ `-SkipArgoUI` оставляет только проброс сайта. Повторите команду после перезапуска ПК или смены пода интерфейса. Уже занятые порты проверяются без завершения чужих процессов.

Для ручного запуска выполните `minikube start -p hotel-booking`, затем команды port-forward из раздела ниже в отдельных окнах. Состояние можно посмотреть через `kubectl --context hotel-booking -n hotel-booking-local get pods,pvc`. Завершить работу с сохранением профиля можно через `minikube stop -p hotel-booking`.

### Как применить изменения

1. Исправьте код и запустите тесты изменённых сервисов. Для UI выполните `npm --prefix frontend/booking-frontend test`, `npm --prefix frontend/booking-frontend run lint` и `npm --prefix frontend/booking-frontend run build`.
2. При изменении API сначала выпустите обратно совместимый сервер. Если меняется только UI, пропустите первую команду.

```powershell
./deploy/scripts/release-local.ps1 -Services room-service
./deploy/scripts/release-local.ps1 -Services booking-frontend
./deploy/scripts/start-local.ps1
./deploy/scripts/check-access.ps1 -CheckCatalogue -CheckGuest -CheckWebhookSignature
```

3. Скрипт релиза собирает образы в Docker самого Minikube с новым тегом, обновляет параметры Helm в Application, запрашивает синхронизацию и проверяет образы, тома и HTTP. Для совместного выпуска используйте `-Services room-service,booking-frontend`. Для заранее собранных в Minikube образов укажите `-UseExisting -Tag <тег>`. Самостоятельный `helm upgrade` поверх существующего приложения не требуется.
4. Сверьте параметры `kubectl --context hotel-booking -n argocd get application hotel-booking-local -o yaml` с [манифестом](argocd/application.yaml) и перенесите туда новые теги. После проверки UI зафиксируйте код и манифест в рабочей ветке. Пуш запускает GitHub Actions. Argo CD использует локальный репозиторий Helm и ручную синхронизацию, поэтому сам пуш сервисы не обновляет. Для изменения чарта и отката см. разделы ниже.

## Prerequisites

Windows PowerShell 7, Docker Desktop, Minikube, kubectl and Helm 3. Allow enough memory for seven PostgreSQL instances, MongoDB, RabbitMQ and the services (8 GB or more recommended). The commands below target the existing `hotel-booking` profile and a dedicated namespace. The Kubernetes UI uses port 5174, independently of Compose on ports 5173 and 8080.

For a **new, unmanaged** installation only, run the following from the repository root. For the existing Argo CD application, use the local release procedure below.

```powershell
minikube start -p hotel-booking
kubectl config use-context hotel-booking
./deploy/scripts/build-images.ps1 -Profile hotel-booking
./deploy/scripts/create-local-secret.ps1 -Context hotel-booking
./deploy/scripts/create-guest-secret.ps1
helm upgrade --install hotel-booking ./deploy/local --namespace hotel-booking-local --wait --timeout 10m
kubectl -n hotel-booking-local get pods,pvc
```

The image script builds directly in the Minikube Docker daemon and restores the calling process's Docker settings afterward. This requires a running profile with the Docker driver and avoids Minikube's Windows `wmic` image-loading dependency. The secret script creates random local secrets only if the secret does not already exist. Never commit those credentials. For Google sign-in, provision your own Google settings separately. Run create-local-secret.ps1 to create booking-internal-access separately.

Open a PowerShell terminal for the UI forward:

```powershell
kubectl --context hotel-booking -n hotel-booking-local port-forward service/booking-frontend 5174:80
```

Open http://localhost:5174. API and payment requests are proxied from the frontend container to the Kubernetes gateway on the same origin. The SPA payment page remains a frontend route. Register http://localhost:5174/api/auth/callback with Google and run ./deploy/scripts/create-google-secret.ps1 once before the Helm upgrade. It reads Google credentials from Compose and creates booking-google-oauth for auth-service only.

## Argo CD

Install Argo CD in the cluster. The local Application uses a versioned Helm repository served inside Minikube. Build or load all referenced images and create the local secrets before the first sync. Stage the chart before applying the Application.

```powershell
./deploy/scripts/stage-local-chart.ps1
kubectl --context hotel-booking apply -f deploy/argocd/application.yaml
kubectl -n argocd get applications
```

Sync is manual by default. Inspect the diff in Argo CD before synchronizing chart changes. The local chart uses `imagePullPolicy: Never`. For a multi-node cluster or remote sync use a registry and immutable tags.

## Local image releases with Argo CD

Use PowerShell 7.4+ with Docker Desktop on the host and the running single-node Docker profile `hotel-booking`. The script targets only `hotel-booking-local` and requires the pinned chart and manual sync. Run one of these commands from the repository root.

```powershell
# Rebuild the frontend, roll out, verify, restore the original tag and verify again.
./deploy/scripts/release-local.ps1 -Services booking-frontend -Rehearse

# Build all eight images from the working tree and keep the new release.
./deploy/scripts/release-local.ps1

# Deploy selected images already present in Minikube.
./deploy/scripts/release-local.ps1 -UseExisting -Services bookings-service -Tag lifecycle-1219-04

# Check the live application, images, volumes and HTTP routes without a sync.
./deploy/scripts/release-local.ps1 -CheckOnly

# Review history before choosing an ID. This example restores the previous entry.
$app = kubectl --context hotel-booking -n argocd get application hotel-booking-local -o json | ConvertFrom-Json
$app.status.history | Select-Object id, revision, @{Name='tags'; Expression={$_.source.helm.parameters | ConvertTo-Json -Compress}}
# Validate the source, image availability and Kubernetes patch without syncing.
./deploy/scripts/release-local.ps1 -RollbackId $app.status.history[-2].id -PreviewRollback
# Apply only when a rollback is intended.
./deploy/scripts/release-local.ps1 -RollbackId $app.status.history[-2].id
```

The default tag includes a UTC timestamp. Chart 0.2.0 supports `imageTags.<service>`. With `-Services`, only selected images receive a new tag. A full release sets `imageTag` for all applications and clears overrides. Keep previous tags for rollback. Retry partial builds with a fresh tag.

### Property managers

Chart 0.9.0 ships the Room migration for property assignments. New volumes apply it at initialization. For an existing 0.8.0 installation, preserve the database volumes and apply the additive migration once before deploying Room. The migration creates an empty assignment table and index. No accounts or roles change.

```powershell
./deploy/scripts/stage-local-chart.ps1
./deploy/scripts/release-local.ps1 -ChartRevision 0.9.0
Get-Content -Raw services/room-service/migrations/013_property_managers.sql |
  kubectl --context hotel-booking -n hotel-booking-local exec -i deploy/room-db -- psql -X -1 -v ON_ERROR_STOP=1 -U postgres -d room_service_db
```

Deploy Auth, Room, Pricing and the frontend in that order. Keep Auth compatible with both services during rollbacks. Existing Compose volumes also need the same SQL migration in `room_service_db`. See [manager access](../POC_RUNBOOK.md#управляющие-объектами).

### Notification retention

Chart 0.8.0 adds `notificationRetentionDays`. The default is 0 (disabled). Stage the chart with `./deploy/scripts/stage-local-chart.ps1`, select it with `./deploy/scripts/release-local.ps1 -ChartRevision 0.9.0` and deploy the compatible notification-service before enabling the policy. [Preview eligible rows and configure retention](../DATA_RETENTION.md). Switching the setting off does not recover deleted notices.

### Booking hold duration

Chart 0.7.0 and later accept `bookingHoldMinutes` from 1 to 1440. When upgrading from 0.6.0, stage the chart, select it with `-ChartRevision 0.9.0`, then deploy the compatible room-service before bookings-service. The booking migration preserves 15 minutes for older rows. Change the duration after both services are ready.

```powershell
./deploy/scripts/release-local.ps1 -HoldMinutes 2
# After the test, restore the chart default
./deploy/scripts/release-local.ps1 -HoldMinutes 15
```

Only new bookings use the new duration. The command updates the live Helm parameters through Argo CD. For a persistent non-default setting also add `bookingHoldMinutes` as a string parameter to the Application manifest. Restore 15 before rolling back to an older chart or image.

The script updates the live Application and requests a manual sync without prune. Encrypted guest profiles require the internal chart 0.5.0 or later and a guest image labelled `org.hotel-booking.guest-storage=2`. Use `-RollbackId` only for compatible history entries. Reapplying `deploy/argocd/application.yaml` bypasses the script's compatibility checks. Keep the file in sync with the intended release.

Run `./deploy/scripts/test-chart.ps1` before changing revisions. The CI workflow checks chart rendering and invalid tags, frontend lint, audit and build, service tests and eight Docker builds. It does not publish images or deploy to Minikube.

Each verification compares running image IDs against Docker, checks the existing PVC UIDs including notification-db-data after migration and probes the UI, hotels, pricing, bookings, SignalR negotiation, payment intent and an unsigned webhook through frontend nginx. These anonymous checks require no session. They do not create bookings or test a signed webhook. A rehearsal restores the previous tag after a healthy rollout even if probes fail. On sync failure, timeout or concurrent changes inspect Argo CD and use the previous history ID printed by the script once the application is idle. Image rollback does not undo database migrations. Restart local port forwards after pods change.

## Migrations and data

`room-db-init` contains versioned SQL migrations 001–012. PostgreSQL runs them in filename order **only when the room database PVC is first initialized**. ConfigMap changes do not migrate an existing database. Apply subsequent migrations with a reviewed, versioned migration process; do not rerun 009/010/012 blindly. The chart copies the source SQL and nginx configuration into `deploy/local/files` because Helm and Argo CD cannot access files outside the chart. After changing them, update the copies and run `./deploy/scripts/check-assets.ps1`.

Each PostgreSQL database, MongoDB and RabbitMQ has its own PVC. Deleting a release does not migrate Compose data. Before deleting PVCs or the Minikube profile, back up any data that matters. This is a local PoC, not a production-ready HA or secrets setup.

## Booking tests

From the repository root, run `./deploy/scripts/test-bookings.ps1` with PowerShell 7.4, Docker and the .NET SDK. Add `-NoRestore` if both solutions already have restored packages. The script supplies loopback endpoints for three disposable services and restores previous environment variables on exit. The RabbitMQ test injects a timeout into the real state machine with an in-memory saga repository, PostgreSQL persistence and mock inventory and payment adapters. It checks the resulting status, notification and calls to release inventory and close payment. Use the [browser walkthrough](../POC_RUNBOOK.md#ui-kubernetes) to exercise actual scheduling and HTTP services.

## Inventory recovery test

Run from the repository root in PowerShell 7.4 with Docker. The current daemon must have the two service images plus `postgres:16-alpine`, `mongo:6` and `rabbitmq:4.1-management`. To build the service pair locally, run

```powershell
docker pull axllent/mailpit:v1.27.8
docker build -f services/notification-service/Dockerfile -t hotel-booking/notification-service:recovery-test .
docker build -f services/bookings-service/Dockerfile -t hotel-booking/bookings-service:recovery-test .
docker build -t hotel-booking/room-service:recovery-test services/room-service
docker build -t hotel-booking/guest-service:recovery-test services/guest-service
./deploy/scripts/test-inventory-recovery.ps1 -BookingsTag recovery-test -RoomTag recovery-test
```

The script creates an internal Docker network and eight disposable containers. It seeds bookings, temporary holds and pending operations. A trigger delays the status update until the script observes the change in room-service. It stops only the disposable bookings container, checks the original status, pending operation and absence of a premature notification, then restarts it. Each of four transitions must recover with exactly one queued event. The consumer starts before Guest Service. After checking that the retry was scheduled without an SMTP attempt, the test advances the retry time in its isolated database. Guest Service first migrates a legacy profile to encrypted storage. Two events resolve that profile via gRPC. Two have no profile. After an SMTP failure the test starts Mailpit and checks all four emails for synthetic recipients and no disclosure of the seeded address. The script removes the containers, anonymous volumes and network in `finally`. Google, payment processing, the PMS and the real 15-minute timer are outside this test.

Before rolling back to an image without the recovery worker, stop new test traffic and run `./deploy/scripts/audit-reservations.ps1 -Details`. Wait for zero pending operations and completion of simulated PMS jobs in Hangfire. The migration leaves the journal in place on image rollback.

## Local release on 20 December 2026

The Application manages 21 deployments, 21 services, two ConfigMaps and nine PVCs. The Helm repository runs separately in the argocd namespace. Use `./deploy/scripts/release-local.ps1 -CheckOnly` to verify the eight application images, volumes and HTTP routes. Argo CD chart 10.20.9 is installed in argocd. Start a separate terminal for each forward.

```powershell
kubectl --context hotel-booking -n hotel-booking-local port-forward service/booking-frontend 5174:80
kubectl --context hotel-booking -n argocd port-forward service/argocd-server 8444:443
```

Release 28 used [Git chart 0.3.0](https://github.com/vshengur/bookings.hotel-booking-system/commit/e6d93651c27bb71508227de2eacc6d220cef04bf). Release 29 switched to the internal Helm chart. Release 33 migrated guest data. Entries through 32 are incompatible with the new storage format. Avoid direct Argo CD history restores or Helm upgrades against this installation.

Hangfire dashboards are available on loopback only through separate forwards, without additional credentials.

```powershell
kubectl --context hotel-booking -n hotel-booking-local port-forward service/bookings-service 5181:80
kubectl --context hotel-booking -n hotel-booking-local port-forward service/payment-service 5182:80
```

Open http://localhost:5181/hangfire/ or http://localhost:5182/hangfire/.

With the frontend forwarded to 5174, run `./deploy/scripts/check-access.ps1` to verify Google login configuration, state rejection and anonymous SignalR and payment checks. Add `-CheckWebhookSignature` to use the local Kubernetes PSP key in memory. A signed empty JSON object must reach payment validation and return 400 without creating an event. No Google account or booking is used by this check.

## Guest Service

Chart 0.4.0 introduced authenticated profiles. Chart 0.5.0 uses Recreate for guest-service to prevent overlapping versions during migration. Allow brief profile downtime. Run `./deploy/scripts/create-guest-secret.ps1` before installation or upgrade. Only guest-service receives the immutable guest-profile-storage Secret. Back up the original key separately from the guest-db volume. Losing it makes encrypted profiles unreadable. The script does not regenerate a missing key for an encrypted database.

For an upgrade from 0.3.0, build the guest image with a new tag. The staging script creates the secret if missing and creates just the five new resources. It checks the image ID and does not replace existing deployments. The gateway test creates a temporary pod and ConfigMap without changing the live Gateway.

```powershell
./deploy/scripts/build-images.ps1 -Services guest-service -Tag $tag
./deploy/scripts/stage-guest.ps1 -Tag $tag
./deploy/scripts/test-guest-gateway.ps1
```

Stage the chart with `./deploy/scripts/stage-local-chart.ps1`. The script checks the archive, creates an immutable ConfigMap, a ClusterIP server and a credential-free Argo CD repository declaration. It accepts identical input on a repeat run. Changed files require a new version and a corresponding update to the allowed source in the release script. Use `-CheckOnly` to verify the package without cluster access. Keep the repository available for reconciliation and rollback.

For the first upgrade from 0.3.0, after staging guest-service, build booking-frontend and notification-service with a shared new tag and run `./deploy/scripts/release-local.ps1 -ChartRevision 0.9.0 -GuestTag $tag -ProfileTag $profileTag`.

For an existing 0.4.0 installation, stop test traffic, verify recovery of the database backup and use fresh image tags. The migration verifies each row and the final count in one transaction. See [guest storage and recovery](../services/guest-service/README.md) for the separate offline downgrade procedure and its limitations.

```powershell
./deploy/scripts/create-guest-secret.ps1
./deploy/scripts/build-images.ps1 -Services guest-service -Tag $tag
./deploy/scripts/stage-local-chart.ps1
./deploy/scripts/release-local.ps1 -ChartRevision 0.9.0 -GuestTag $tag
./deploy/scripts/release-local.ps1 -Services booking-frontend
```

To upgrade 0.5.0, stage the new chart and sync it with existing images before deploying the clients. Chart 0.7.0 also supplies the guest lookup credential to bookings-service and payment-service. The encryption key stays with guest-service. The chart alone does not migrate the booking database. The new Booking image adds the hold duration on startup.

```powershell
./deploy/scripts/stage-local-chart.ps1
./deploy/scripts/release-local.ps1 -ChartRevision 0.9.0
./deploy/scripts/release-local.ps1 -Services bookings-service,payment-service,notification-service,booking-frontend
```

Restore the port forward on 5174 after a frontend rollout. Use `-Services` for subsequent image updates.

Run `./deploy/scripts/check-access.ps1 -CheckGuest -CheckWebhookSignature` and `./deploy/scripts/check-guest-consul.ps1`. Open the profile, then use **Check profile latency** and **Quick payment check** on /poc-check. Add `-RequireGuestProfile` to the Mailpit check to validate the gRPC lookup for every email.

## Notification Service

Chart 0.3.0 adds notification-db, notification-service and Mailpit. The existing local cluster has already migrated. For another installation on 0.2.0, stop test traffic and wait for the inventory journal and booking outbox to drain. Build the booking and notification images with one fresh tag. Stage only the seven new objects from the rendered chart before the first sync. Leave the old gateway in place until the import succeeds.

```powershell
./deploy/scripts/stage-notifications.ps1 -Tag $tag
# Use the published chart SHA and the tag shared by both prepared images.
./deploy/scripts/release-local.ps1 -ChartRevision $revision -InboxTag $tag
./deploy/scripts/check-access.ps1 -CheckWebhookSignature
./deploy/scripts/audit-reservations.ps1
kubectl --context hotel-booking -n hotel-booking-local port-forward service/mailpit 8025:8025
```

The release script repeats the idempotent import before and after the first sync. It preserves IDs, dates, owners and read receipts. Keep the old table for rollback. If an older release is restored, its inbox does not include events created only in the new service. Re-import after returning to 0.3.0. For an existing Compose database run `./deploy/scripts/import-booking-inbox.ps1 -Compose` after startup with the same environment as Compose.

Open [Mailpit](http://127.0.0.1:8025) on loopback only. It contains test messages for all local guests. The mailbox is ephemeral. Delivery status and inbox data persist in PostgreSQL.

For an isolated run with email enabled, record `$since = [DateTimeOffset]::UtcNow` immediately before the UI test. After the full 16-minute scenario, run the following with the Mailpit port forward active.

```powershell
./deploy/scripts/test-mailpit.ps1 -Since $since -FullLifecycle
./deploy/scripts/audit-reservations.ps1
```

The mail check matches Message-ID, recipient, subject, HTML heading, booking ID and dates against both databases. It rejects duplicate deliveries and measures the 30-second target from notification creation to receipt in Mailpit. The full run checks the expected messages for each booking, nine in total across four bookings. For Quick payment check, take a fresh start time and omit `-FullLifecycle`. Run one scenario at a time.

## Authenticated tests on 5174

For two Google sessions without copying tokens, follow the [browser walkthrough](../POC_RUNBOOK.md#ui-kubernetes).

Use fresh Google sessions from this Kubernetes installation. Keep access tokens in process environment variables only. These tests create bookings and use simulated payments. Do not restart pods or port forwards during the run.

```powershell
# One guest in POC_ACCESS_TOKEN. Both runs release the room.
./deploy/scripts/smoke-k8s.ps1 -CancellationOnly
./deploy/scripts/smoke-k8s.ps1 -FailureOnly

# Two different guests in POC_ACCESS_TOKEN and POC_SECOND_TOKEN.
node scripts/lifecycle-check.cjs --k8s --quick
node scripts/lifecycle-check.cjs --k8s
```

The one-guest smoke test also checks SignalR negotiation, notifications and read receipts. Without either switch it leaves one confirmed booking. The quick two-guest run checks price tampering, failed payment, concurrent requests, cancellation and access to private notifications. The full run also checks guest isolation for the booking and payment APIs and the real hold deadline. It takes about one minute longer than the configured hold (16 minutes by default) and leaves a confirmed test booking. Omitting `--k8s` selects Compose on 8080.
