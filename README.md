# TicketForge

A real-time event ticketing and seat reservation platform built with **.NET 10**, **Blazor**, **ASP.NET Core** and **EF Core**.

People browse events, pick seats on a live seat map, hold them for a limited time and check out. The seat map updates
straight away when someone else takes a seat. The same features are available through a versioned REST API.

The hard problem is the classic one: **many people want the same seats at the same moment**. TicketForge makes sure
a seat is never sold twice, that holds run out on time, and that retrying a checkout never charges twice.

## Contents

- [Features](#features)
- [Architecture](#architecture)
- [Getting started](#getting-started)
- [Running with Docker](#running-with-docker)
- [Running the tests](#running-the-tests)
- [Using the API](#using-the-api)
- [Accessibility (WCAG 2.2 AA)](#accessibility-wcag-22-aa)
- [Design decisions](#design-decisions)
- [Configuration](#configuration)
- [Project layout](#project-layout)

## Features

- **Live seat map.** Seats are colour-coded *and* labelled, so colour is never the only cue. Changes arrive over
  SignalR without a page reload.
- **Seat holds.** Selected seats are held for 10 minutes, with a visible countdown. A hold can be extended up to
  10 times or released, and a background worker frees holds that run out.
- **Best available.** Ask for *n* seats, optionally in one price tier, and get the best seats together in one row:
  nearest the stage first, then nearest the centre.
- **Safe checkout.** Checkout is idempotent through an `Idempotency-Key` header, so a retried or doubled request
  returns the same order instead of a second one.
- **Tickets.** Each seat gets a ticket with a unique, easy-to-read code such as `TF-7K2M-Q9XD-4H`.
- **Accounts and roles.** Cookie sign-in for the website, JWT bearer tokens for the API, account lockout, rate
  limits on the auth endpoints, and an admin role that can create events.
- **REST API.** Versioned under `/api/v1`, documented with OpenAPI and an interactive [Scalar](https://scalar.com)
  reference. Errors use RFC 9457 *Problem Details*.
- **Production basics.** Health checks, security headers with a strict Content Security Policy, structured
  logging, database migrations and seed data.

## Architecture

The solution follows **Clean Architecture**: dependencies point inwards, and the domain has no framework
dependencies at all.

```mermaid
flowchart LR
    subgraph Web["TicketForge.Web (ASP.NET Core host)"]
        UI["Blazor pages<br/>(static SSR + interactive seat picker)"]
        API["REST API /api/v1<br/>(minimal APIs, JWT)"]
        Hub["SignalR hub /hubs/seats"]
    end
    subgraph App["TicketForge.Application"]
        Svc["Use-case services<br/>Catalog · Reservations · Checkout · Orders"]
    end
    subgraph Domain["TicketForge.Domain"]
        Model["Event · Seat · Hold · Order · Money<br/>business rules, Result/Error"]
    end
    subgraph Infra["TicketForge.Infrastructure"]
        Db["EF Core + SQLite"]
        Id["ASP.NET Identity, JWT"]
        Worker["Hold expiry worker"]
    end
    UI --> Svc
    API --> Svc
    Svc --> Model
    Svc -. "IAppDbContext, ISeatUpdateNotifier" .-> Infra
    Worker --> Svc
    Svc -- "seat changes" --> Hub
    Hub -- "live updates" --> UI
```

| Project | Responsibility |
| --- | --- |
| `TicketForge.Domain` | Entities and rules: seat states, hold lifetime and extensions, order placement, money in minor units, the best-available algorithm. Rules return `Result`/`Error` values instead of throwing. |
| `TicketForge.Application` | Use cases that load aggregates, apply domain rules and save. Depends only on abstractions (`IAppDbContext`, `ISeatUpdateNotifier`, `TimeProvider`). |
| `TicketForge.Infrastructure` | EF Core persistence (configurations, migrations, error translation), Identity, JWT issuing, the hold expiry worker and seeding. |
| `TicketForge.Web` | Composition root: Blazor UI, REST endpoints, SignalR hub, auth, rate limiting, ProblemDetails, OpenAPI, health checks and security headers. |

## Getting started

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (10.0.100 or later)
- Optional, for the browser tests: [Node.js 20+](https://nodejs.org)

### Run it

```bash
git clone <this repository>
cd TicketForge
dotnet run --project src/TicketForge.Web
```

Then open **http://localhost:5254**.

The first run creates a SQLite database (`src/TicketForge.Web/ticketforge.db`), applies migrations and seeds three
sample events. The default launch profile uses the `Development` environment, which supplies a development JWT
signing key and these demo accounts:

| Role | Email | Password |
| --- | --- | --- |
| Customer | `demo@ticketforge.local` | `Demo123!` |
| Admin (can create events) | `admin@ticketforge.local` | `Admin123!` |

Other useful URLs:

| URL | What it is |
| --- | --- |
| http://localhost:5254/scalar | Interactive API reference (Development only) |
| http://localhost:5254/openapi/v1.json | OpenAPI document |
| http://localhost:5254/health | Health check (includes the database) |

To start again with a clean database, stop the app and delete `src/TicketForge.Web/ticketforge.db*`.

## Running with Docker

The image is a multi-stage build that runs as a non-root user. Docker Compose adds the demo data and keeps the
database and sign-in keys in named volumes, so they survive restarts.

```bash
echo "JWT_SIGNING_KEY=$(openssl rand -base64 48)" > .env   # once; .env is git-ignored
docker compose up --build
```

Then open **http://localhost:8080** and sign in with the demo accounts above. To stop it, run
`docker compose down`. Add `-v` to also delete the data.

To run the image without Compose, you must supply a signing key; the container refuses to start without one:

```bash
docker build -t ticketforge .
docker run -p 8080:8080 -e Jwt__SigningKey="$(openssl rand -base64 48)" ticketforge
```

## Running the tests

```bash
dotnet test
```

This runs **278 tests** in three projects:

| Project | Tests | What they cover |
| --- | --- | --- |
| `TicketForge.Domain.Tests` | 111 | Business rules: hold expiry and extensions, seat state changes, order placement, money, best-available seats. |
| `TicketForge.Application.Tests` | 71 | Use cases against a real SQLite database (one per test): concurrent holds on the same seat, concurrent idempotent checkouts, the expiry sweep, search and paging, database constraints. Time is controlled with `FakeTimeProvider`. |
| `TicketForge.Web.Tests` | 96 | The HTTP API end to end with `WebApplicationFactory` (auth, validation, ProblemDetails, rate limits, idempotency), Blazor pages and forms with antiforgery, SignalR, security headers, and bUnit tests of the seat map, countdown and error summary. |

### Browser and accessibility tests

`tests/e2e` holds **17 Playwright tests** that drive the real app in Chromium. They scan every page with
[axe-core](https://github.com/dequelabs/axe-core) against WCAG 2.0, 2.1 and 2.2 A/AA rules, and test the main
journeys using only the keyboard.

```bash
cd tests/e2e
npm ci
npx playwright install chromium   # add --with-deps on a fresh Linux machine
npm test
```

The test run builds and starts the app itself on port 5299, with a fresh database. To test an app that's
already running instead, e.g. the Docker container, set `E2E_BASE_URL=http://localhost:8080`. It should have a
fresh database.

## Using the API

The API lives under `/api/v1`. Reading events needs no sign-in. Holds and orders need a bearer token, and creating
events needs the admin role. The examples use `curl` and `jq`.

```bash
BASE=http://localhost:5254/api/v1

# 1. Get a token
TOKEN=$(curl -s $BASE/auth/token -H 'Content-Type: application/json' \
  -d '{"email":"demo@ticketforge.local","password":"Demo123!"}' | jq -r .accessToken)

# 2. Find an event (supports ?search=, ?page=, ?pageSize=)
EVENT=$(curl -s "$BASE/events?search=jazz" | jq -r '.items[0].id')

# 3. Hold the best two seats
HOLD=$(curl -s $BASE/events/$EVENT/holds/best-available \
  -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -d '{"quantity":2}' | jq -r .id)

# 4. Check out. Sending the same request again returns the same order with "Idempotent-Replayed: true".
curl -i -X POST $BASE/holds/$HOLD/checkout \
  -H "Authorization: Bearer $TOKEN" -H 'Idempotency-Key: 6f1c2a9e-checkout-1'
```

| Method and path | Auth | Purpose |
| --- | --- | --- |
| `POST /auth/register` | – | Create an account |
| `POST /auth/token` | – | Get a JWT access token |
| `GET /auth/me` | user | The current user and roles |
| `GET /events` | – | Upcoming events (search and paging) |
| `GET /events/{id}` | – | An event with its seat map |
| `POST /events` | admin | Create an event with price tiers |
| `POST /events/{id}/holds` | user | Hold specific seats: `{"seatIds":[...]}` |
| `POST /events/{id}/holds/best-available` | user | Hold the best seats: `{"quantity":2,"tier":"Premium"}` |
| `GET /events/{id}/holds/active` | user | Your active hold for an event |
| `GET /holds/{id}` | user | A hold |
| `POST /holds/{id}/extend` | user | Restart the hold clock |
| `DELETE /holds/{id}` | user | Release a hold (safe to repeat) |
| `POST /holds/{id}/checkout` | user | Buy the held seats. Requires an `Idempotency-Key` header (1–64 characters from letters, digits and `- _ . :`). |
| `GET /orders`, `GET /orders/{id}` | user | Your orders and tickets |

Errors are `application/problem+json` with a stable `code` you can branch on, for example:

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.10",
  "title": "Conflict",
  "status": 409,
  "detail": "Seat A8 is no longer available.",
  "code": "hold.seats_unavailable",
  "traceId": "00-..."
}
```

| Status | When |
| --- | --- |
| 400 | The request is invalid. The response has an `errors` object keyed by field. |
| 401 / 403 | You are not signed in, or you lack the role. |
| 404 | The event, hold or order doesn't exist, or isn't yours. |
| 409 | A seat is taken, you already hold seats for this event, the hold has no extensions left, sales have closed, or a concurrent update happened. |
| 410 | The hold has expired. |
| 422 | An idempotency key was reused for a different hold. |
| 429 | Too many auth attempts. Honour `Retry-After`. |

## Accessibility (WCAG 2.2 AA)

Accessibility was designed in from the start, and it is tested automatically with axe-core and keyboard-only
Playwright journeys.

- **Structure:** a skip link, landmarks (`header`, `nav`, `main`, `footer`), one `h1` per page, a sensible
  heading order, `lang="en"` and a unique title per page.
- **Seat map:** every seat is a native `<button>` with `aria-pressed` and a full name such as "Row B, seat 7,
  Premium, R850.00, unavailable". Rows are labelled groups. State is never shown by colour alone: unavailable
  seats also get a striped pattern, the accessible name states it, and a legend explains it (1.4.1 Use of Colour).
- **Keyboard:** everything works without a mouse, with a clearly visible focus outline (2.4.7 and 2.4.11).
  Focus moves to the new heading after navigation, to the hold panel after holding seats, and to the error
  summary when a form has errors (2.4.3).
- **Time limits:** the hold countdown warns at 2 minutes, 1 minute and 30 seconds through a live region, and
  the hold can be extended (2.2.1 Timing Adjustable). The ticking clock itself is not announced every second.
- **Live updates:** selection totals, hold results and errors are announced with `role="status"` or
  `role="alert"` (4.1.3 Status Messages).
- **Forms:** visible labels, `autocomplete` hints, an error summary, and messages linked to each field with
  `aria-describedby` and `aria-invalid` (3.3.1, 3.3.2, 3.3.3).
- **Visuals:** text and controls meet 4.5:1 and 3:1 contrast. Layouts reflow at 320 px without horizontal
  scrolling (1.4.10), and seats are 32 × 32 px targets (2.5.8 asks for at least 24 × 24). Animation respects
  `prefers-reduced-motion`.
- **Resilience:** the reconnect dialog and error banner are accessible, and pages still render and read
  correctly before the interactive circuit connects.

## Design decisions

**Never selling a seat twice.** Each `Seat` and `Hold` has a concurrency token. If two requests race for a seat,
EF Core detects the conflicting update and the loser gets a `409`. As a further guard, the database has unique
indexes: one ticket per seat, one order per hold, and a *filtered* unique index allowing only one active hold
per user per event.

**Holds that expire, without a race.** A lapsed hold counts as available the moment it lapses, because a seat's
status is worked out from "now" (`StatusAt(now)`). The background `HoldExpiryWorker` then tidies up in batches
and broadcasts the freed seats. Correctness never depends on how often the worker runs.

**Idempotent checkout.** An order is unique per `(user, Idempotency-Key)`. A retry with the same key returns the
original order (`200` with `Idempotent-Replayed: true`). The same key used for a different hold is rejected. If
two identical requests arrive at once, one wins, and the other detects the conflict and replays the winner's
result. The tests hammer this concurrently.

**Errors as values.** Domain and application code return `Result<T>` with a typed `Error`: Validation, NotFound,
Conflict, Gone, Forbidden or Unprocessable. The web layer maps each type to one HTTP status in one place.
Exceptions are kept for truly unexpected failures.

**Money.** Amounts are stored as whole minor units (`long` cents) with a currency code, so rounding errors are
impossible. They are formatted for display only, e.g. `R1,250.00`.

**Time.** All times are stored in UTC, enforced with EF value converters, and every component takes a
`TimeProvider`, so tests can move the clock. The UI shows times in one configured zone (South African Standard
Time by default) and labels them.

**One DI scope per UI action.** Interactive Blazor components live for the whole circuit, so sharing one
`DbContext` would go stale and is not thread-safe. Each action in the seat picker gets its own scope
(`ScopedServiceRunner`).

**Two auth schemes.** The website uses Identity cookies with antiforgery protection, and the API uses JWT bearer
tokens only, so cookies can't be used to call it (no CSRF exposure). Tokens are rejected once the user is
deleted or locked out.

## Configuration

Settings come from `appsettings.json`. Any of them can be overridden with environment variables, using `__` as
the separator (e.g. `Reservations__HoldMinutes=5`).

| Setting | Default | Notes |
| --- | --- | --- |
| `ConnectionStrings__DefaultConnection` | `Data Source=ticketforge.db` | SQLite connection string |
| `Jwt__SigningKey` | *(empty)* | **Required outside Development**: at least 32 characters. The app refuses to start without it. |
| `Jwt__Issuer`, `Jwt__Audience`, `Jwt__LifetimeMinutes` | see file | Token settings |
| `Reservations__HoldMinutes` / `MaxSeatsPerHold` / `MaxExtensions` | `10` / `8` / `10` | Hold policy |
| `HoldExpiry__Enabled` / `IntervalSeconds` / `BatchSize` | `true` / `15` / `200` | Background sweep |
| `RateLimiting__AuthPermitLimit` / `AuthWindowSeconds` | `10` / `60` | Per-IP limit on auth endpoints |
| `Display__TimeZoneId` / `TimeZoneLabel` | `Africa/Johannesburg` / `SAST` | Time zone used to display times |
| `Database__MigrateOnStartup` | `true` | Apply EF migrations at startup |
| `Seed__Enabled` | `false` (`true` in Development) | Seed demo users and events |
| `Hosting__HttpsRedirection` | `false` | Turn on when not behind a TLS-terminating proxy |

Running outside Development, for example:

```bash
export ASPNETCORE_ENVIRONMENT=Production
export Jwt__SigningKey="$(openssl rand -base64 48)"
dotnet run --project src/TicketForge.Web --no-launch-profile
```

**Database migrations.** Migrations live in `src/TicketForge.Infrastructure/Persistence/Migrations`. To add one,
use the local `dotnet-ef` tool:

```bash
dotnet tool restore
dotnet ef migrations add <Name> --project src/TicketForge.Infrastructure --startup-project src/TicketForge.Web --output-dir Persistence/Migrations
```

## Project layout

```text
src/
  TicketForge.Domain/          entities, rules, Result/Error, Money
  TicketForge.Application/     use-case services, DTOs, abstractions
  TicketForge.Infrastructure/  EF Core, Identity, JWT, worker, seeding, migrations
  TicketForge.Web/             Blazor UI, REST API, SignalR hub, hosting
tests/
  TicketForge.Domain.Tests/
  TicketForge.Application.Tests/
  TicketForge.Web.Tests/
  e2e/                         Playwright + axe-core browser tests
```

Quality gates are built in: nullable reference types, warnings treated as errors, the latest recommended .NET
analyzers with code style enforced at build time, central package management with transitive pinning, and
packages checked against known vulnerabilities.
