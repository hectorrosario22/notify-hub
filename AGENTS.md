# AGENTS.md

Rules for AI agents working in this repository. It holds only what is not obvious from the code.

## Commands

Run these from the repository root.

- Build: `dotnet build NotifyHub.slnx`
- Unit tests, which need no infrastructure: `dotnet test tests/NotifyHub.Tests.Unit`
- One test class: `dotnet test tests/NotifyHub.Tests.Unit --filter "FullyQualifiedName~NotificationDeliveryProcessorTests"`
- Integration tests: start PostgreSQL and RabbitMQ with `docker compose up -d postgres rabbitmq` (or `podman-compose up -d postgres rabbitmq`), then run `dotnet test tests/NotifyHub.Tests.Integration`. Stop the compose workers first if the full stack is running, because they consume the same queues as the tests.

`dotnet test` without a project runs both suites, so it needs that infrastructure as well. Details are in [Running Tests](CONTRIBUTING.md#running-tests).

## Delivery rules

- The aggregate status is computed only inside `Notification`. A delivery changed on an entity that was loaded from the database does not trigger that recalculation, because the delivery's callback is a no-op there. A repository method that changes a delivery must therefore call `Notification.RefreshStatus()`, as the existing ones do.
- When a provider call fails, `NotificationDeliveryProcessor` records the attempt with `RecordFailedAttempt()`, which leaves the delivery `pending`, and rethrows the exception so that Rebus retries the message. Do not swallow the exception.
- `MarkAsFailed()` is called only from the `IFailed<T>` handler, through `NotificationDeliveryProcessor.HandlePermanentFailureAsync`, after Rebus has used up its retries. That method rethrows as well, so that Rebus moves the message to the channel's error queue.
- `Notification.Version` is the optimistic concurrency token. Change a saved notification through the methods of `INotificationRepository`, not by saving a loaded entity elsewhere. They reload the aggregate and reapply the change when another writer got there first.

## On purpose

- Push is delivered synchronously in `POST /notifications`. Only Email, SMS and WhatsApp go through RabbitMQ. This is a decision, not an oversight: [ADR 003](docs/adr/003-push-sync-others-async.md).
- The Email, SMS and WhatsApp senders are fake, so that the project runs without provider credentials. Recipients containing `transient-fail` fail once and recipients containing `permanent-fail` fail every time (`FakeProviderFailure` in `NotifyHub.Worker.Common`). The demo and the integration tests rely on this.

## Git

- Never commit directly to `main`. Work on a branch named `<type>/<short-description>`, with a type such as `feat`, `fix`, `refactor`, `docs`, `test` or `chore`.
- Use Conventional Commits, one logical change per commit, for example `fix(api): return 404 when notification not found`.
- Write the failing test first, then the code that makes it pass.
- Before you push, `dotnet test` must pass, integration tests included. Open the pull request against `main` with `gh pr create`.

The full process is in [Pull Request Process](CONTRIBUTING.md#pull-request-process).

## Boundaries

- Ask before changing a decision recorded in [docs/adr/](docs/adr/), for example by sending push through RabbitMQ.
- Ask before adding a feature that [README.md](README.md#overview) lists as out of scope.

## Documents

- [README.md](README.md) describes the service, its API, its database schema and the simulated providers.
- [CONTRIBUTING.md](CONTRIBUTING.md) holds the setup, test and pull request steps, the code conventions and the checklist for adding a channel.
- `docs/solution-structure.md` is the original plan and does not match the code: it names a `NotifyHub.sln` file and a controller-based API that do not exist. Follow the code and `CONTRIBUTING.md` instead.
