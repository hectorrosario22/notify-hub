# Notify Hub

A backend microservice for sending and managing notifications across four channels: **Push (real-time via SignalR)**, **Email**, **SMS**, and **WhatsApp**. Other services call its HTTP API; it does not manage users and accepts a `recipientUserId` (UUID) as an external reference.

The Email, SMS, and WhatsApp providers in this repository are **fake senders** that log to the worker console and simulate latency. No provider credentials are required. See [Delivery providers](#delivery-providers-simulated) for the interfaces and the deterministic failure simulation.

## Table of Contents

- [Screenshots](#screenshots)
- [Try It Locally](#try-it-locally)
- [Overview](#overview)
- [Architecture](#architecture)
- [Database Schema](#database-schema)
- [API Reference](#api-reference)
- [Real-Time (SignalR)](#real-time-signalr)
- [Delivery Providers (simulated)](#delivery-providers-simulated)
- [Tech Stack](#tech-stack)
- [Development](#development)
- [Tests](#tests)
- [Architecture Decision Records](./docs/adr/)
- [Contributing](./CONTRIBUTING.md)

---

## Screenshots

The demo UI shows every delivery attempt as it happens. These captures come from the app running locally with Compose.

![Demo UI: a compose form with four channels next to the delivery progress, where every channel succeeded on the first attempt](docs/images/overview.png)

**Fails once:** Email, SMS and WhatsApp each fail the first attempt and are delivered on the second.

![Delivery progress: Email, SMS and WhatsApp show a failed first attempt and a delivered second attempt](docs/images/automatic-retry.png)

**Fails every time:** after three attempts the message moves to the channel's error queue. Push is still sent, so the notification ends as Partial.

![Delivery progress: Email, SMS and WhatsApp show three failed attempts and the name of their error queue; Push is sent](docs/images/error-queue.png)

## Try It Locally

You need Git and either Docker with Compose or Podman with `podman-compose`. Nothing else: no .NET, Node.js, provider accounts or `.env` file. Ports 5000, 5173, 5432, 5672 and 15672 must be free.

1. Clone the repository:

   ```bash
   git clone https://github.com/hectorrosario22/notify-hub.git
   cd notify-hub
   ```

2. Start PostgreSQL, RabbitMQ, the API, the three workers and the demo. The first build takes a few minutes.

   ```bash
   docker compose up --build -d
   # or, with Podman
   podman-compose up --build -d
   ```

3. Open the demo at <http://localhost:5173> and press **Send notification**. The form already has sample values.

4. Change **Simulated provider response** and send again:

   | Option | What happens to Email, SMS and WhatsApp |
   |---|---|
   | Delivers | Sent on the first attempt |
   | Fails once | First attempt fails, second one is sent |
   | Fails every time | Three failed attempts, then the message goes to the channel's error queue |

   Push has no queue: it reaches the inbox directly through SignalR.

5. To see the messages in the error queues, open RabbitMQ at <http://localhost:15672> (user and password `notifyhub`) and look for the queues that end in `-error`.

6. Stop everything and delete the local data:

   ```bash
   docker compose down -v
   # or
   podman-compose down -v
   ```

You can also call the API directly at `http://localhost:5000`:

```bash
curl -X POST http://localhost:5000/notifications \
  -H 'Content-Type: application/json' \
  -d '{
    "recipientUserId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    "title": "Hello",
    "body": "Sent with curl",
    "channels": { "email": "transient-fail-1@example.test" }
  }'
```

## Overview

- **Push notifications** are delivered synchronously via SignalR during the `POST /notifications` request.
- **Email, SMS, and WhatsApp** are queued to RabbitMQ and processed by one Worker Service per channel.
- Each channel delivery is tracked separately in PostgreSQL (`pending`, `sent`, `failed`), with a retry count and the last error message.
- Failed provider attempts are recorded and rethrown so Rebus retries the message. After 3 attempts the delivery is marked `failed` and the message is moved to the channel's error queue.
- The aggregate notification status is recalculated from its deliveries. Concurrent worker updates use an optimistic concurrency token (`version`) and are retried so the final aggregate status is not lost.

NotifyHub is a local demo, so high availability and production infrastructure are non-goals. Also deliberately out of scope for v1 are user management, authentication and authorization, notification templates, scheduled notifications, notification preferences (per-channel opt-in and opt-out), delivery webhooks and multi-tenancy.

## Architecture

```mermaid
graph TD
    Client["Client (Browser)"]
    API["Notifications API (ASP.NET Core)"]
    SignalRHub["SignalR Hub"]
    RabbitMQ["RabbitMQ"]
    EmailQueue["Queue: email-notifications"]
    SmsQueue["Queue: sms-notifications"]
    WhatsAppQueue["Queue: whatsapp-notifications"]
    EmailWorker["Email Worker"]
    SmsWorker["SMS Worker"]
    WhatsAppWorker["WhatsApp Worker"]
    EmailSender["IEmailSender -> FakeEmailSender"]
    SmsSender["ISmsSender -> FakeSmsSender"]
    WhatsAppSender["IWhatsAppSender -> FakeWhatsAppSender"]
    DB[("PostgreSQL")]
    OtherModules["Other Modules"]

    OtherModules -->|"POST /notifications"| API
    Client <-->|"WebSocket /hubs/notifications"| SignalRHub
    API --> SignalRHub
    API --> RabbitMQ
    API --> DB
    RabbitMQ --> EmailQueue
    RabbitMQ --> SmsQueue
    RabbitMQ --> WhatsAppQueue
    EmailQueue --> EmailWorker
    SmsQueue --> SmsWorker
    WhatsAppQueue --> WhatsAppWorker
    EmailWorker --> EmailSender
    SmsWorker --> SmsSender
    WhatsAppWorker --> WhatsAppSender
    EmailWorker --> DB
    SmsWorker --> DB
    WhatsAppWorker --> DB
    EmailWorker -.->|"after 3 attempts"| EmailError["email-notifications-error"]
    SmsWorker -.->|"after 3 attempts"| SmsError["sms-notifications-error"]
    WhatsAppWorker -.->|"after 3 attempts"| WhatsAppError["whatsapp-notifications-error"]
```

Key design decisions:

- Push is delivered synchronously via SignalR; its delivery is persisted as `sent` with the initial insert.
- Email, SMS, and WhatsApp go through RabbitMQ queues so provider latency and failures do not block the API.
- Each channel has its own Worker Service, queue, and error queue.
- `POST /notifications` returns `201 Created` with the persisted notification. Async channels start as `pending`.
- Rebus manages retries (`maxDeliveryAttempts: 3`) and second-level failure handling (`IFailed<T>`) for each channel worker.
- All infrastructure runs locally via Docker/Podman Compose.

## Database Schema

```mermaid
erDiagram
    Notifications {
        uuid id PK
        uuid recipient_user_id
        varchar title
        varchar body
        varchar status "pending | partial | delivered | failed"
        boolean is_read
        timestamp read_at
        timestamp created_at
        timestamp updated_at
        uuid version "optimistic concurrency token"
    }

    NotificationDeliveries {
        uuid id PK
        uuid notification_id FK
        varchar channel "push | email | sms | whatsapp"
        varchar status "pending | sent | failed"
        varchar recipient "email address / phone number / user id"
        int retry_count
        varchar error_message
        timestamp sent_at
        timestamp created_at
    }

    Notifications ||--o{ NotificationDeliveries : "has"
```

Notes:

- `notifications.status` is the aggregate across all deliveries: `pending` while any delivery is pending, `delivered` when all are sent, `failed` when all failed, and `partial` for a mix of sent and failed.
- `notification_deliveries.retry_count` is incremented for each failed attempt. `error_message` stores the last error and is cleared when a later attempt succeeds. `sent_at` is set only on success.
- `is_read` / `read_at` only apply to notifications with a push delivery.
- There is no JSON metadata column. The tables contain the columns shown above.
- Adding a new channel with the existing fields (recipient, status, retry count, error message, timestamps) needs no schema change; storing additional channel-specific fields would need one.

## API Reference

### `POST /notifications`

Used by other modules to trigger a notification. The `channels` field maps each channel name to its recipient address.

| Channel | Recipient value |
|---|---|
| `push` | `recipientUserId` (UUID as string) |
| `email` | email address |
| `sms` | phone number (E.164) |
| `whatsapp` | phone number (E.164) |

Request:

```json
{
  "recipientUserId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "title": "Your request was approved",
  "body": "Request #1234 has been approved by the compliance team.",
  "channels": {
    "push": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    "email": "user@example.com"
  }
}
```

Response `201 Created`:

```json
{
  "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "recipientUserId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "title": "Your request was approved",
  "body": "Request #1234 has been approved by the compliance team.",
  "status": "pending",
  "isRead": false,
  "readAt": null,
  "createdAt": "2025-01-15T10:30:00Z",
  "updatedAt": "2025-01-15T10:30:00Z",
  "deliveries": [
    {
      "id": "a1b2c3d4-0000-0000-0000-000000000000",
      "channel": "push",
      "status": "sent",
      "recipient": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
      "retryCount": 0,
      "errorMessage": null,
      "sentAt": "2025-01-15T10:30:00Z",
      "createdAt": "2025-01-15T10:30:00Z"
    },
    {
      "id": "e5f6g7h8-0000-0000-0000-000000000000",
      "channel": "email",
      "status": "pending",
      "recipient": "user@example.com",
      "retryCount": 0,
      "errorMessage": null,
      "sentAt": null,
      "createdAt": "2025-01-15T10:30:00Z"
    }
  ]
}
```

Push delivery is processed synchronously and is already `sent` in the response. Async channels (email, sms, whatsapp) show `pending` until their worker processes them.

### `GET /notifications/{id}`

Returns the full details of a notification including all deliveries.

- `200 OK`: same shape as the `POST` response.
- `404 Not Found`: the notification does not exist.

### `GET /notifications`

Returns a paginated list of notifications for a user.

Query params:

| Param | Type | Required | Default |
|---|---|---|---|
| `userId` | `guid` | yes | — |
| `page` | `int` | yes | — |
| `pageSize` | `int` | yes | — |
| `unreadOnly` | `bool` | yes | — |

Response `200 OK`:

```json
{
  "items": [
    {
      "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
      "recipientUserId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
      "title": "Your request was approved",
      "body": "Request #1234 has been approved.",
      "status": "delivered",
      "isRead": false,
      "readAt": null,
      "createdAt": "2025-01-15T10:30:00Z",
      "updatedAt": "2025-01-15T10:30:01Z",
      "deliveries": []
    }
  ],
  "totalCount": 48,
  "page": 1,
  "pageSize": 20
}
```

### `GET /notifications/unread-count`

Returns the unread push notification count for a user.

Query params: `userId` (guid, required)

Response `200 OK`: `{ "count": 5 }`

### `PATCH /notifications/{id}/read`

Marks a single notification as read and emits an `UnreadCountUpdated` SignalR event.

- `204 No Content`
- `404 Not Found` if the notification does not exist
- `422 Unprocessable Entity` if the notification has no push delivery

### `PATCH /notifications/read-all`

Marks all unread notifications as read for a user and emits an `UnreadCountUpdated` SignalR event with `count: 0`.

Query params: `userId` (guid, required)

Response `204 No Content`.

## Real-Time (SignalR)

Hub: `NotificationsHub` at `/hubs/notifications`. Clients join a group keyed by `userId` via `JoinUserGroup`; events are targeted at that group.

| Event | Triggered when | Payload |
|---|---|---|
| `NewNotification` | A push notification is created for the user | The full `NotificationResponse` object returned by `POST /notifications` |
| `UnreadCountUpdated` | A push notification is created or marked as read | `{ "count": 5 }` |

## Delivery Providers (simulated)

Each worker defines an interface for its channel and injects a fake sender:

| Channel | Interface | Current implementation | Where to plug in a real provider |
|---|---|---|---|
| Email | `src/NotifyHub.Worker.Email/Services/IEmailSender.cs` | `FakeEmailSender` | Register another `IEmailSender` in `WorkerHost.cs` |
| SMS | `src/NotifyHub.Worker.Sms/Services/ISmsSender.cs` | `FakeSmsSender` | Register another `ISmsSender` in `WorkerHost.cs` |
| WhatsApp | `src/NotifyHub.Worker.WhatsApp/Services/IWhatsAppSender.cs` | `FakeWhatsAppSender` | Register another `IWhatsAppSender` in `WorkerHost.cs` |

The fake senders log `[FAKE]` messages and wait 100–500 ms to simulate provider latency. They also implement deterministic failure simulation for manual and automated testing:

- A recipient containing `transient-fail` (case-insensitive) fails its first provider attempt and succeeds on the next retry. The counter resets after a successful send for that recipient.
- A recipient containing `permanent-fail` (case-insensitive) fails every attempt. After 3 attempts the delivery is marked `failed` and the message is in the channel's error queue (`email-notifications-error`, `sms-notifications-error`, or `whatsapp-notifications-error`).

Examples: `transient-fail-1@example.test`, `permanent-fail-1@example.test`, `+1555-transient-fail`. This behavior exists only in the fake senders; real provider implementations replace it.

Retry and failure flow:

1. The worker calls the sender. On an exception it records a failed attempt (`retry_count` + last error) in PostgreSQL and rethrows.
2. Rebus retries the message up to 3 total delivery attempts.
3. A later successful attempt marks the delivery `sent`, sets `sent_at`, and clears `error_message`.
4. If the third attempt fails, Rebus calls the `IFailed<T>` handler. The handler marks the delivery `failed`, refreshes the aggregate status, and rethrows so Rebus moves the message to the channel's error queue.
5. If a delivery that is already `sent` is delivered again, the worker skips the provider call.

## Tech Stack

| Layer | Technology |
|---|---|
| API | ASP.NET Core (.NET 10) |
| Real-time | SignalR |
| Async messaging | Rebus 8 + RabbitMQ |
| Workers | .NET Worker Services |
| ORM | Entity Framework Core 10 (Npgsql) |
| Validation | FluentValidation 12 |
| Email / SMS / WhatsApp | Simulated fake senders behind `IEmailSender` / `ISmsSender` / `IWhatsAppSender` |
| Database | PostgreSQL 17 |
| Infrastructure | Docker Compose (or Podman Compose) |
| Tests | xUnit, NSubstitute; integration tests use PostgreSQL + RabbitMQ from compose |
| Demo UI | Vite app in `demo/` |

## Development

To run the API locally outside Compose:

```bash
docker compose up postgres rabbitmq -d
cd src/NotifyHub.Api
dotnet run
```

The demo UI source is in `demo/` (Vite + vanilla JavaScript and the SignalR client). Run it with `cd demo && npm ci && npm run dev`; build it with `cd demo && npm run build`.

## Tests

```bash
# Unit tests (no infrastructure required)
dotnet test tests/NotifyHub.Tests.Unit

# Integration tests (requires PostgreSQL and RabbitMQ from compose on localhost)
docker compose up postgres rabbitmq -d
dotnet test tests/NotifyHub.Tests.Integration

# Demo build
cd demo && npm ci && npm run build
```

Integration tests start the API and all three workers in-process and talk to real PostgreSQL and RabbitMQ. Stop the compose workers first if the full stack is running: they read from the same queues. They cover transient retry -> sent, permanent failure -> 3 attempts -> failed + error queue message, and concurrent channel completion -> correct aggregate status.
