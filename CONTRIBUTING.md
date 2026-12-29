# Contributing to NotifyHub

Thanks for taking the time to look at this project. This document covers how to get started, how to run the tests, the conventions used throughout the codebase, and what to keep in mind before opening a PR. The [README](README.md) describes what NotifyHub does: the API, the database schema, the simulated providers and the architecture.

---

## Table of Contents

- [Getting Started](#getting-started)
- [Running Tests](#running-tests)
- [Code Conventions](#code-conventions)
- [Adding a New Notification Channel](#adding-a-new-notification-channel)
- [Pull Request Process](#pull-request-process)

---

## Getting Started

**Prerequisites:** .NET 10 SDK, Node.js 22 (for the demo), and Docker with Compose or Podman with `podman-compose`. No provider credentials are needed; the channel senders are simulated.

```bash
git clone https://github.com/YOUR_USERNAME/notify-hub.git
cd notify-hub
```

To run the whole system (API, workers, PostgreSQL, RabbitMQ and demo UI), follow [Try It Locally](README.md#try-it-locally) in the README.

To work on the API outside Docker, start only the infrastructure and run the API from its project folder:

```bash
docker compose up -d postgres rabbitmq
# or, with Podman: podman-compose up -d postgres rabbitmq

cd src/NotifyHub.Api
dotnet run
```

The API then uses the settings in `appsettings.Development.json`, which point at `localhost`, and listens on `http://localhost:5248` (`Properties/launchSettings.json`). Port 5000 is used only by the Compose setup.

---

## Running Tests

```bash
# Unit tests: no infrastructure needed
dotnet test tests/NotifyHub.Tests.Unit

# Integration tests: needs PostgreSQL and RabbitMQ from compose
docker compose up -d postgres rabbitmq
# or, with Podman: podman-compose up -d postgres rabbitmq
dotnet test tests/NotifyHub.Tests.Integration

# Unit and integration tests together
dotnet test
```

`dotnet test` without a project runs both suites, so it needs the infrastructure too.

The integration tests do not use Testcontainers. They connect to the compose-managed PostgreSQL (`localhost:5432`) and RabbitMQ (`localhost:5672`, management API `localhost:15672`), and they host the API and all three workers in-process. Stop the compose workers first if the full stack is running, because they read from the same queues as the tests.

New functionality is written test-first: write the failing test, then the code that makes it pass.

---

## Code Conventions

**Project structure:** The API uses vertical slices. Each endpoint lives in its own file under `src/NotifyHub.Api/Endpoints/` and implements `IEndpoint`. New endpoints are registered automatically at startup, so they need no manual registration. See [ADR 002](docs/adr/002-vertical-slice-architecture.md).

**Naming:**
- Files and classes: `PascalCase`
- Private fields: `_camelCase`
- Endpoints: named after the operation, e.g. `CreateNotificationEndpoint`, `GetNotificationEndpoint`

**Database:** Use the EF Core Fluent API for all configuration (`IEntityTypeConfiguration<T>` classes in `src/NotifyHub.Infrastructure/Persistence/EntityConfigurations/`). Do not use Data Annotations. New columns or tables require a migration, created with the `dotnet ef` tool:

```bash
cd src/NotifyHub.Infrastructure
dotnet ef migrations add <MigrationName> --startup-project ../NotifyHub.Api
```

**Workers:** Each worker handler implements `IHandleMessages<T>` and `IHandleMessages<IFailed<T>>` (Rebus) and delegates to the shared `NotificationDeliveryProcessor` in `NotifyHub.Worker.Common`. Each worker's `WorkerHost.cs` configures Rebus with `maxDeliveryAttempts: 3` and second-level retries enabled. Do not add dependencies between workers.

**Delivery updates:** Delivery updates go through the repository (`MarkDeliverySentAsync`, `RecordDeliveryAttemptFailureAsync`, `MarkDeliveryFailedAsync`). These methods refresh the aggregate status and retry when another writer changed the same notification in the meantime; `Notification.Version` is the optimistic concurrency token.

**Error handling:** When the provider call fails, the handler records the failed attempt and lets the exception propagate, so that Rebus retries the message. The `IFailed<T>` handler marks the delivery `failed` and rethrows, so that Rebus moves the message to the channel's error queue. Keep both behaviors when you change a handler: a swallowed exception ends the retries. Deliveries that are already `sent` are skipped when their message is delivered again. The README shows the resulting flow, including the recipients that simulate failures, under [Delivery Providers (simulated)](README.md#delivery-providers-simulated).

---

## Adding a New Notification Channel

A new channel (for example, Telegram) needs no database schema change as long as the existing `notification_deliveries` columns are enough: recipient, status, retry count, last error and timestamps.

1. Add the channel to the `Channel` enum in `src/NotifyHub.Core/Enums/Channel.cs`.
2. Define a message type in `src/NotifyHub.Contracts/Messages/`, following `SendEmailMessage`.
3. Publish the message from `CreateNotificationEndpoint.cs`, and map the message type to its queue in the Rebus routing in `src/NotifyHub.Api/Program.cs`.
4. Create a worker project under `src/` that follows the pattern of `NotifyHub.Worker.Email`:
   - Add a sender interface and a fake sender implementation.
   - Add a handler that implements `IHandleMessages<SendTelegramMessage>` and `IHandleMessages<IFailed<SendTelegramMessage>>` and delegates to `NotificationDeliveryProcessor`.
   - Configure Rebus in `WorkerHost.cs` with the queue name (for example, `telegram-notifications`) and its error queue (`telegram-notifications-error`), with `maxDeliveryAttempts: 3` and `secondLevelRetriesEnabled: true`.
5. Add the worker to `compose.yml` and `NotifyHub.slnx`, copy `NotifyHub.Worker.Common` in its Dockerfile as the other worker Dockerfiles do, and add a project reference to it from the test projects that use it.
6. Add tests for the handler in `tests/`.

There is no JSON metadata column for channel-specific fields. A channel that needs to store more than the existing columns needs a migration (see [Code Conventions](#code-conventions)).

---

## Pull Request Process

- Branch off `main` and name the branch `<type>/<short-description>`, for example `feat/telegram-channel` or `fix/unread-count-query`. Never commit directly to `main`.
- Use [Conventional Commits](https://www.conventionalcommits.org/), for example `feat(api): add notification API endpoints`, and keep each commit to one logical change.
- Run `dotnet test` before pushing. CI runs the unit tests, the integration tests and the demo build, and a pull request needs all of them to pass.
- Open the pull request against `main`. Describe in its body what changed and why.
- For a significant change, reference or update the relevant section of [PRD.md](./PRD.md) or the [ADRs](./docs/adr/).
- Pull requests are merged with a squash or a merge commit, never with a rebase merge.
