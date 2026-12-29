# AGENTS.md

This file provides guidance to AI agents when working with code in this repository.

## Project Status

**Phase: Core Complete (M1–M4)**

| Layer | Status |
|---|---|
| Domain entities (Core) | ✅ Complete — `Notification`, `NotificationDelivery`, enums, `RefreshStatus` |
| Data contracts | ✅ Complete — request/response DTOs, `INotificationRepository` |
| Infrastructure (EF Core / PostgreSQL) | ✅ Complete — DbContext, entity configs, repository, `MarkAllAsReadAsync` |
| DB migrations | ✅ Complete — InitialCreate (notifications + notification_deliveries), AddNotificationConcurrencyVersion (`version`) |
| docker compose / infrastructure files | ✅ Complete — `compose.yml` with PostgreSQL, RabbitMQ, API, 3 workers |
| API endpoints (ASP.NET Core) | ✅ Complete — 6 endpoints with FluentValidation |
| SignalR Hub | ✅ Complete — `NotificationsHub` with group management |
| RabbitMQ / Rebus integration | ✅ Complete — one-way publishing from API, handlers in workers with retries and error queues |
| Worker Services (Email, SMS, WhatsApp) | ✅ Complete — simulated fake senders with Rebus handlers |
| Unit tests | ✅ 105 tests passing |
| Integration tests | ✅ 12 tests passing (compose-managed PostgreSQL + RabbitMQ, API + workers hosted in-process) |
| Dockerfiles | ✅ Complete — multi-stage for API (aspnet) and workers (runtime) |
| Demo UI (M5) | ✅ Complete — Vite app in `demo/` |

## What This Is

**NotifyHub** is a backend microservice for sending and managing notifications across four channels: Push (real-time), Email, SMS, and WhatsApp. It is designed to be consumed by other services via a centralized API — it does not manage users, accepting only an external `recipientUserId` (UUID).

## Tech Stack

| Layer | Technology |
|---|---|
| Framework | .NET 10.0 / C# 13 |
| API | ASP.NET Core Minimal APIs (vertical slice `IEndpoint` pattern) |
| Real-time | SignalR (`NotificationsHub`) |
| Async messaging | RabbitMQ via Rebus 8.9 |
| Workers | .NET Worker Services (one per async channel), shared `NotifyHub.Worker.Common` processing helper |
| ORM | Entity Framework Core 10 (Npgsql provider) |
| Database | PostgreSQL 17 |
| Validation | FluentValidation 12 |
| Infrastructure | docker compose |
| Email | Simulated `FakeEmailSender` behind `IEmailSender` — swap implementation in `WorkerHost.cs` |
| SMS | Simulated `FakeSmsSender` behind `ISmsSender` — swap implementation in `WorkerHost.cs` |
| WhatsApp | Simulated `FakeWhatsAppSender` behind `IWhatsAppSender` — swap implementation in `WorkerHost.cs` |
| Testing | xUnit 2.9, NSubstitute 5.3, coverlet; integration tests use compose services |

## Architecture

The API handles Push synchronously (SignalR, low latency, no queue) and queues Email/SMS/WhatsApp to RabbitMQ, returning `201 Created` immediately. Three independent Worker Services consume their respective queues and call external providers.

```
Other Modules → POST /notifications → API → SignalR (push, sync)
                                          → RabbitMQ → email queue → Email Worker → Email Provider
                                                     → sms queue   → SMS Worker   → SMS Provider
                                                     → whatsapp queue → WhatsApp Worker → WhatsApp Provider
All workers → PostgreSQL (update delivery status)
```

## Project Structure

```
src/
  NotifyHub.Core/           ← Domain entities, enums, interfaces
  NotifyHub.Contracts/      ← Request/response DTOs, Rebus message contracts
  NotifyHub.Infrastructure/ ← EF Core DbContext, repository implementations
  NotifyHub.Api/            ← ASP.NET Core endpoints, SignalR hub, middleware
  NotifyHub.Worker.Common/  ← Shared delivery attempt processor and fake-provider failure simulation
  NotifyHub.Worker.Email/   ← Rebus handler → IEmailSender → FakeEmailSender
  NotifyHub.Worker.Sms/     ← Rebus handler → ISmsSender → FakeSmsSender
  NotifyHub.Worker.WhatsApp/← Rebus handler → IWhatsAppSender → FakeWhatsAppSender
tests/
  NotifyHub.Tests.Unit/     ← Pure domain, endpoint handler, worker handler tests (105 tests)
  NotifyHub.Tests.Integration/ ← Real PostgreSQL + RabbitMQ via compose, API + workers (12 tests)
demo/
  Vite app (index.html, src/app.js, src/app.css) for manual SignalR testing
```

## Database Schema

Two tables:

- **notifications** — canonical record per notification (`id`, `recipient_user_id`, `title`, `body`, `status` [pending/partial/delivered/failed], `is_read`, `read_at`, `created_at`, `updated_at`, `version` optimistic concurrency token)
- **notification_deliveries** — one row per channel per notification (`id`, `notification_id` FK, `channel` [push/email/sms/whatsapp], `status` [pending/sent/failed], `recipient`, `retry_count`, `error_message`, `sent_at`, `created_at`)

`status` on notifications is the aggregate across all deliveries (partial if some are sent and some failed). `is_read`/`read_at` apply only to push. There are no JSON metadata columns. `version` is a concurrency token updated with every aggregate change; repository delivery updates retry on conflict so concurrent workers do not lose the final aggregate status.

## API Surface

| Method | Path | Purpose |
|---|---|---|
| `POST` | `/notifications` | Create notification (one or more channels) |
| `GET` | `/notifications/{id}` | Full status + per-delivery detail |
| `GET` | `/notifications` | Paginated list for a user (`userId`, `page`, `pageSize`, `unreadOnly`) |
| `GET` | `/notifications/unread-count` | Badge count only (`userId`) |
| `PATCH` | `/notifications/{id}/read` | Mark single push notification read |
| `PATCH` | `/notifications/read-all` | Mark all as read for a user (`userId`) |

## SignalR Events

Hub: `NotificationsHub` at `/hubs/notifications`. Clients join a group keyed by `userId` via `JoinUserGroup`.

| Event | When | Payload |
|---|---|---|
| `NewNotification` | Push notification created | Full `NotificationResponse` (same shape as `POST /notifications`) |
| `UnreadCountUpdated` | Notification created or marked read | `{ count: N }` |

## Git Workflow

**All changes must be made on a feature branch. Never commit directly to `main`.**

### Branch Naming

Use the format `<type>/<short-description>`:

```
feat/notification-api-endpoints
fix/delivery-status-aggregation
chore/add-compose
docs/update-agents
```

Types mirror Conventional Commits: `feat`, `fix`, `refactor`, `chore`, `docs`, `test`.

### Incremental Commits

Commit each logical step independently as soon as it is verified. Do not batch unrelated changes into a single commit. Examples of appropriate commit boundaries: adding packages, creating a DbContext, implementing a repository, adding a migration, updating a configuration file.

### Commit Messages

Follow [Conventional Commits](https://www.conventionalcommits.org/):

```
feat(core): add MarkAsRead validation for non-push channels
fix(api): return 404 when notification not found
test(unit): add edge cases for partial delivery status
chore: add docker compose configuration
```

### Opening a Pull Request

Use the GitHub CLI (`gh`). Once all tests pass on the feature branch:

```bash
gh pr create --title "feat: add notification API endpoints" \
  --body "## Summary
- Add POST /notifications endpoint
- Add GET /notifications/{id} endpoint

## Test plan
- [ ] dotnet test passes
- [ ] Manual test via demo UI" \
  --base main
```

PRs must have passing tests before merging. Use squash merge or merge commit — no rebase merges to `main`.

## Development Practices

### Test-Driven Development (TDD)

**All new functionality must follow the Red → Green → Refactor cycle.** This is not optional.

1. **Red** — Write a failing test that describes the expected behavior
2. **Green** — Write the minimal code to make it pass
3. **Refactor** — Clean up without breaking tests

Run tests at any time:

```bash
dotnet test
```

Test organization:
- `NotifyHub.Tests.Unit` — pure domain logic and endpoint handler tests; NSubstitute for mocks
- `NotifyHub.Tests.Integration` — real infrastructure via compose-managed PostgreSQL and RabbitMQ

### Running Integration Tests

Integration tests require PostgreSQL and RabbitMQ running via compose (or `podman-compose`). They do not use Testcontainers:

```bash
docker compose up postgres rabbitmq -d
dotnet test tests/NotifyHub.Tests.Integration
```

### Domain-Driven Design (DDD)

The domain layer (`NotifyHub.Core`) follows strict DDD patterns already established in the codebase — follow them:

- **Private constructors + static `Create()` factory methods** with full argument validation
- **No anemic models** — behavior lives on entities, not in services or handlers
- **`Notification` is the aggregate root**; `NotificationDelivery` is owned by it and cannot exist independently
- **Status aggregation** (`RecalculateStatus`) is computed inside the aggregate when delivery statuses change — do not calculate it outside
- **`RefreshStatus()`** is called by the repository when updating a delivery on a DB-loaded entity (delivery callback is no-op when loaded from DB)
- Failed attempts are recorded with `RecordFailedAttempt()` (increments `retry_count`, keeps the delivery pending); `MarkAsFailed()` is only called by the second-level `IFailed<T>` handler after Rebus exhausts retries. `MarkAsSent()` clears any previous error message.

### Code Style

Enforced via `.editorconfig` at the repo root. Key rules:

- Private fields: `_camelCase` (underscore prefix, e.g. `_repository`)
- No `this.` qualifier
- System `using` directives go first
- Nullable reference types enabled on all projects (`<Nullable>enable</Nullable>`)
- Implicit usings enabled (`<ImplicitUsings>enable</ImplicitUsings>`)

### Extensibility Convention

Adding a new channel (e.g. Telegram) requires a new message contract, RabbitMQ queue, Worker Service, handler (including `IFailed<T>` handling through `NotificationDeliveryProcessor`), and routing in `CreateNotificationEndpoint`. No schema change is needed if the existing delivery fields are sufficient; there is no generic JSON metadata column.

## Infrastructure

All infrastructure runs via docker compose:

```bash
cp .env.example .env     # optional: compose.yml already defines the same local PostgreSQL/RabbitMQ defaults
docker compose up -d --build  # starts PostgreSQL, RabbitMQ, API (port 5000), 3 workers, demo (port 5173)
```

No provider credentials are needed; the channel senders are fake. Reserved recipient substrings `transient-fail` and `permanent-fail` simulate transient and permanent failures in the fake senders.

- API: `http://localhost:5000`
- RabbitMQ Management: `http://localhost:15672` (notifyhub/notifyhub)
- SignalR Hub: `ws://localhost:5000/hubs/notifications`
