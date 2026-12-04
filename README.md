# Book Look

My family loves borrowing books, games, DVDs, and more from the **Kitchener Public Library (`kpl.org`)** and **Waterloo Public Library (`wpl.ca`)** systems. I created this application so that we can easily keep tabs on what is due and when—along with holds ready for pickup, one-tap renewals, and our family's reading history and ratings—all in one easy-to-use interface.

Built with modern **C# 15 / .NET 11**, **ASP.NET Core 11 Minimal APIs**, **EF Core 11 + PostgreSQL**, **Redis**, and an iPhone-friendly **Progressive Web App (PWA)** frontend, designed to run in production at **`https://globalaudience.ca/book-look`**.

---

## Features

- **Unified Multi-Member Monitoring (KPL & WPL):**
  - Register library cards for every member of the household across **Kitchener Public Library** (`kpl-kitch.ca.iiivega.com/portal`) and **Waterloo Public Library** (`wpl-kitch.ca.iiivega.com/portal`).
  - Authenticates automatically through KPL & WPL's shared **Keycloak OIDC + PKCE → Innovative Interfaces CAS** login (`books.kpl.org/iii/cas/login`) using **First and Last Name**, **Library card number (no spaces)**, and **PIN**.
- **Due Soon Dashboard with Per-Library Filtering:**
  - Filter the entire **Due Soon** tab by **All Libraries**, **Kitchener (KPL)**, or **Waterloo (WPL)** so you can immediately see exactly what needs to be returned or picked up before a trip to either library.
  - Highlights **Holds Ready for Pickup** (pickup branch and hold-until deadline), **Past Due**, **Almost Due** (configurable threshold, default 3 days), **Checked Out & On Time**, and **Other Active Holds** (`In Transit` / queue position).
- **Account Summaries & Quick Portal Links:**
  - Displays each card's **Home Library**, **Card Expiration Date**, **Fines/Fees**, checkout count, hold count, ready-for-pickup badge, and a direct **Account Portal ↗** button to `kpl-kitch.ca.iiivega.com/portal` or `wpl-kitch.ca.iiivega.com/portal`.
- **Smart Renewals & Hold Protection:**
  - Renew individual eligible items or batch-renew all eligible almost-due items in one tap (respecting the active KPL/WPL filter on the Due Soon tab).
  - Optional per-card **Auto-Renew Almost-Due** during scheduled background syncs.
  - Enforces circulation rules cleanly: **past-due items** and items **with holds from other patrons** cannot be renewed and are clearly flagged as **"Must Return"**.
- **Persistent Family Catalogue, Date Ranges & Ratings (PostgreSQL):**
  - Every book, audiobook, DVD, Blu-ray, board game, or other media item synced from KPL or WPL is stored permanently in PostgreSQL (`catalog_items`, `checkout_records`, `hold_records`), even after items are returned.
  - Automatically tracks the **full date range** from `FirstCheckedOutOn` through `ReturnedOn` when an item is returned.
  - Records **"Was it read / used?" (`Yes` / `No` / `Not yet`)**, **"Rating out of 5"** (strictly `1–5` when read/used, or **`N/A`** when not read/used), and optional family notes.
- **Encryption in Transit & at Rest (Zero PII in Git):**
  - **First and Last Name**, **Library card number**, and **PIN** are all encrypted at rest with **AES-256-GCM** using per-value random 96-bit nonces and HKDF-SHA256 derived subkeys (`v1:<nonce>:<tag>:<ciphertext>`).
  - Duplicate card detection uses a keyed **HMAC-SHA256** hash so plaintext card numbers are never queried or stored unencrypted.
  - API responses only return masked card numbers (`••••5678`) and never expose encrypted full names or PINs.
  - Optional **Household Passphrase** cookie gate protects the web UI and API in production, with cookie signing keys persisted on a Docker volume so iPhone sessions stay signed in across container updates.
  - `.gitignore` excludes `.env`, local settings, SQLite dev files, certificates, and scratch notes so no personal information enters Git.
- **iPhone "App" Experience (PWA) & Subdirectory Hosting (`/book-look`):**
  - Mobile-first UI with iOS safe-area bottom navigation, automatic light/dark mode, custom Apple Touch Icons (`180×180`, `192×192`, `512×512`), dynamic `manifest.webmanifest`, and an offline-capable Service Worker (`sw.js`).
  - Full `UsePathBase` + `UseForwardedHeaders` support so every API endpoint, static asset, manifest, and Service Worker works identically at `/` locally and at `https://globalaudience.ca/book-look` in production.

---

## Architecture & Design Decisions

### Project Structure

```text
book-look/
├── global.json                        # Pins .NET 11.0.100 SDK
├── Directory.Build.props              # Shared net11.0, Nullable, TreatWarningsAsErrors, AnalysisLevel 11.0, NuGetAudit
├── Directory.Packages.props           # NuGet Central Package Management
├── BookLook.slnx                      # Modern .NET XML solution file
├── Dockerfile                         # Multi-stage .NET 11 build + non-root runtime image + built-in TCP healthcheck
├── docker-compose.yml                 # Production stack: Book Look + PostgreSQL 17 + Redis 7 + DataProtection volume
├── docker-compose.dev.yml             # Local dev stack: PostgreSQL 17 + Redis 7
├── deploy/
│   └── nginx-globalaudience.conf      # Reverse proxy snippet for https://globalaudience.ca/book-look (port 8086)
├── src/
│   ├── BookLook.Domain/               # Entities (HouseholdMember, CatalogItem, CheckoutRecord, HoldRecord), C# 15 unions & closed hierarchies
│   ├── BookLook.Application/          # Plain use-case services, manual mappers, DTOs, ASP.NET Core 11 async validators
│   ├── BookLook.Infrastructure/       # EF Core 11 + Npgsql, AES-256-GCM crypto, Redis cache, VegaCasCatalogClient, Demo client, background sync
│   └── BookLook.Web/                  # ASP.NET Core 11 Minimal APIs, OpenAPI 3.2, native OTel, cookie auth, PathBase-aware PWA shell
└── tests/
    ├── BookLook.UnitTests/            # 29 unit tests: domain rules, C# 15 unions, AES-GCM crypto, CAS/Vega parsers, sync reconciliation
    └── BookLook.IntegrationTests/     # 5 integration tests: full HTTP WebApplicationFactory suite + optional Testcontainers Postgres test
```

### Modern C# 15 & .NET 11 Showcase

| Feature | Where Used | Why |
|---|---|---|
| **C# 15 `union` types** | `RenewalOutcome`, `FeedbackUpdateOutcome`, `SyncMemberOutcome`, `CreateMemberOutcome`, `LibraryFetchResult`, `LibraryRenewResult` | Replaces exception-driven flow and third-party `OneOf`/`ErrorOr` packages with compiler-enforced exhaustive `switch` expressions in Minimal API endpoints. |
| **C# 15 `closed` hierarchies** | `CheckoutUrgency` (`Overdue`, `AlmostDue`, `OnTime`, `Returned`) | Models mutually exclusive due-date states with per-case data (`DaysOverdue`, `DaysRemaining`, `TotalDaysHeld`) and exhaustive pattern matching without `_ =>` fallbacks. |
| **C# 15 Extension Indexers** | `CheckoutExtensions` (`checkouts["ext-id"]`), `DashboardExtensions` (`dashboard["Jordan"]`) | Concise domain lookup syntax without polluting entity classes. |
| **C# 15 Collection Expression `with(...)`** | Pre-sized `List<T>` (`[with(capacity: ...)]`) & case-insensitive `HashSet<string>` (`[with(StringComparer.OrdinalIgnoreCase)]`) | Allocation-conscious, idiomatic collection construction. |
| **ASP.NET Core 11 Async Validation** | `CreateMemberRequest` & `UpdateFeedbackRequest` (`IAsyncValidatableObject` + `AddValidation()`) | Asynchronously checks duplicate library cards against PostgreSQL and enforces read/rating invariants before handlers execute. |
| **ASP.NET Core 11 OpenAPI 3.2, `[ShortCircuit]`, Zstandard, Native OTel** | `Program.cs` | Generates OpenAPI 3.2 at `/openapi/v1.json`, short-circuits `/health/live`, compresses responses with `zstd`, and emits native `Microsoft.AspNetCore` traces without legacy instrumentation packages. |
| **EF Core 11 Complex Types & Indexing** | `CheckoutRecord.Feedback` (`ReadingFeedback`) | Maps `WasReadOrUsed`, `Rating`, `Notes`, and `UpdatedAt` as a complex type with a direct index on `Feedback.WasReadOrUsed`. |
| **No MediatR / No AutoMapper** | Plain scoped services + `CheckoutMapper` | Avoids commercial licensing dependencies and unnecessary indirection while keeping handlers small, explicit, and easy to test. |

### How Live KPL & WPL Authentication Works (`VegaCasCatalogClient`)

Both Kitchener Public Library (`kpl-kitch.ca.iiivega.com`) and Waterloo Public Library (`wpl-kitch.ca.iiivega.com`) run on **Innovative Interfaces Vega Discover** backed by a shared **Keycloak realm (`kitch`)** and **III CAS login screen (`books.kpl.org/iii/cas/login`)**:

1. **Keycloak OIDC + PKCE Initiation:** Starts an Authorization Code + PKCE (`S256`) flow against `https://auth.ca.iiivega.com/auth/realms/kitch/protocol/openid-connect/auth` (`client_id=convergence`, `kc_idp_hint=cas`), using an isolated per-sync `CookieContainer`.
2. **Dynamic III CAS Form Submission:** Follows the redirect to `https://books.kpl.org/iii/cas/login?service=...`, parses hidden Spring Web Flow anti-CSRF tokens (`lt`, `_eventId=submit`) via AngleSharp, and submits `name` (First and Last Name), `code` (card number with spaces stripped), and `pin`—never logging any credential values.
3. **Token Exchange:** Captures the OAuth2 authorization `code` from the redirect to `{portalBaseUrl}/portal` and exchanges it at `/protocol/openid-connect/token` for a Bearer JWT access token.
4. **Vega Discover Patron API (`https://ca.iiivega.com`):** Sends `Authorization: Bearer <token>`, `api-version` (`2` for `/patrons/me`, `1` for checkouts/holds/fines/renewals), `iii-customer-domain`, `iii-host-domain`, and `iii-user-home-library-code` to:
   - `GET /api/search-result/patrons/me` (home library, card expiration, patron info)
   - `GET /api/search-result/patrons/me/checkouts` (active checkouts, due dates, renewals, hold blocks)
   - `GET /api/search-result/patrons/me/holds` (holds ready for pickup, pickup branch, hold-until dates, queue position)
   - `GET /api/search-result/gates/patrons/me/fines` (fines/fees balance)
   - `POST /api/search-result/patrons/me/checkouts/{id}/renew` (item renewals)

### Security & Caching Decisions

- **Encryption at Rest (`AesGcmCredentialProtector`):** Master key (`BOOKLOOK_ENCRYPTION_KEY`, 32 random bytes Base64-encoded) is split via **HKDF-SHA256** into two domain-separated 256-bit keys (AES-256-GCM encryption + HMAC-SHA256 card hashing). Each encryption uses a fresh 96-bit CSPRNG nonce and 128-bit GCM auth tag. Production startup **fails fast** if `BOOKLOOK_ENCRYPTION_KEY` is missing or invalid.
- **Encryption in Transit:** Nginx terminates TLS for `https://globalaudience.ca/book-look`, forwards `X-Forwarded-Proto: https`, and proxies only to loopback `127.0.0.1:8086`. Production auth cookies enforce `HttpOnly`, `SameSite=Lax`, and `Secure=Always`, alongside HSTS and standard security headers.
- **Redis Caching (`RedisDashboardCache`):** Caches the aggregated `DashboardResponse` under a date-scoped key (`booklook:dashboard:v1:YYYY-MM-DD`, default TTL: 24 hours) via `IDistributedCache` so relative due-date labels roll over automatically at midnight while keeping reads fast all day. Every member, sync, renewal, or feedback write immediately invalidates the cache (and tapping **Sync All** rebuilds it on demand). Responses include an `X-Cache: HIT / MISS` header. If Redis is unavailable or omitted in lightweight dev/test setups, Book Look logs a warning and falls back gracefully without failing requests.

### REST API Overview

Full OpenAPI 3.2 specification is served at `/openapi/v1.json` (or `/book-look/openapi/v1.json` in production).

| Method & Route | Description |
|---|---|
| `GET /health/live`, `GET /health/ready` | `[ShortCircuit]` liveness probe and DB readiness check |
| `GET /api/auth/status`, `POST /api/auth/login`, `POST /api/auth/logout` | Household passphrase cookie authentication |
| `GET /api/dashboard` | Aggregated family dashboard (`?refresh=true` bypasses Redis cache) |
| `GET/POST /api/members`, `PUT/DELETE /api/members/{id}` | Manage household KPL/WPL library cards (encrypted at rest) |
| `POST /api/members/{id}/sync`, `POST /api/members/sync-all` | Trigger on-demand sync for one card or all active cards |
| `GET /api/checkouts` | Filterable active & historical checkouts (`status`, `library`, `memberId`, `wasReadOrUsed`, `search`) |
| `POST /api/checkouts/{id}/renew` | Renew a single eligible item (`409 Conflict` if held by others, past due, or at renewal limit) |
| `POST /api/checkouts/renew-almost-due` | Batch-renew eligible almost-due items (optional `?library=Kpl\|Wpl`) |
| `PUT /api/checkouts/{id}/feedback` | Record `wasReadOrUsed` (`true`/`false`/`null`), `rating` (`1–5` or `null`/N/A), and `notes` |
| `GET /api/holds` | Active patron holds (optional `?library=Kpl\|Wpl&readyOnly=true`) |
| `GET /api/catalog` | All persisted KPL & WPL catalog items with checkout counts and average household ratings |

---

## Running Locally

### Prerequisites

- **.NET 11 SDK (`11.0.100`)** — verify with `dotnet --info`
- Optional: **Docker Desktop / Docker Engine** (for local PostgreSQL 17 + Redis 7)

### Option A: Zero-Dependency Quick Start (SQLite + Demo KPL/WPL Providers)

`launchSettings.json` sets `ASPNETCORE_ENVIRONMENT=Development`, which loads `appsettings.Development.json` (local SQLite `booklook-dev.db` + synthetic Demo KPL/WPL data so anyone evaluating the project can try it without real library cards):

```bash
dotnet run --project src/BookLook.Web
```

Open **`http://localhost:5085`** in your browser, go to **Cards → + Add Card**, and add a KPL and WPL card to explore demo checkouts, holds ready for pickup, renewals, hold blocks, and 5-star/N/A ratings.

### Option B: Test Locally Against the Live KPL & WPL Catalogues

**Windows PowerShell:**
```powershell
Remove-Item .\src\BookLook.Web\booklook-dev.db -ErrorAction SilentlyContinue
$env:BOOKLOOK_USE_DEMO_PROVIDERS = "false"
dotnet run --project .\src\BookLook.Web
```

**Linux / WSL / macOS:**
```bash
rm -f src/BookLook.Web/booklook-dev.db
BOOKLOOK_USE_DEMO_PROVIDERS=false dotnet run --project src/BookLook.Web
```

### Option C: Full Local Stack with PostgreSQL 17 & Redis 7

Start PostgreSQL and Redis via Docker Compose:

```bash
docker compose -f docker-compose.dev.yml up -d
```

Run Book Look against local PostgreSQL and Redis:

```bash
ConnectionStrings__Postgres="Host=localhost;Port=5432;Database=booklook;Username=booklook;Password=booklook_dev_password" \
ConnectionStrings__Redis="localhost:6379,abortConnect=false" \
BOOKLOOK_USE_DEMO_PROVIDERS=false \
dotnet run --project src/BookLook.Web
```

To test subdirectory hosting locally just like production (`https://globalaudience.ca/book-look`):

```bash
BOOKLOOK_PATH_BASE=/book-look dotnet run --project src/BookLook.Web
# Visit http://localhost:5085/book-look/
```

---

## Running Tests

### Unit & HTTP Integration Tests (No Docker Required)

```bash
dotnet test BookLook.slnx
```

Runs **34 automated tests**:
- **`BookLook.UnitTests` (29 tests):** C# 15 `CheckoutUrgency` closed hierarchy, renewal eligibility & hold/past-due rules, read/used & 1–5/N/A rating invariants, AES-256-GCM encryption & tamper detection, III CAS form parsing, Vega checkouts/holds/profile/renewal JSON parsing, and checkout return/auto-renew sync reconciliation.
- **`BookLook.IntegrationTests` (5 tests):** Full ASP.NET Core 11 `WebApplicationFactory<Program>` tests verifying OpenAPI 3.2, `[ShortCircuit]` health checks, AES-256-GCM encryption of full name/card/PIN at rest in the database, async duplicate-card & feedback validation, KPL/WPL sync, holds ready for pickup (`/api/holds`), single & batch renewals (`200 OK` vs `409 Conflict` for holds and past-due), `/book-look` subdirectory PWA/API hosting, and household passphrase cookie authentication.

### Real PostgreSQL 17 Integration Tests (Testcontainers)

When Docker is running, enable the Testcontainers PostgreSQL suite:

```bash
BOOKLOOK_RUN_POSTGRES_TESTS=true dotnet test tests/BookLook.IntegrationTests
```

---

## Production Deployment (`https://globalaudience.ca/book-look`)

### 1. Prepare Environment Secrets (Never Committed to Git)

On your production server, clone the repository and create `.env` from `.env.example`:

```bash
cp .env.example .env
chmod 600 .env
```

Generate a strong 256-bit AES-GCM encryption key:

```bash
openssl rand -base64 32
```

Set these values in `.env`:
- `POSTGRES_PASSWORD`: strong random database password
- `REDIS_PASSWORD`: strong random Redis password
- `BOOKLOOK_ENCRYPTION_KEY`: 32-byte Base64 output from `openssl rand -base64 32` (**back this up in a password manager**—losing it makes stored encrypted library cards unreadable)
- `BOOKLOOK_HOUSEHOLD_PASSPHRASE`: family passphrase to unlock the web app
- `BOOKLOOK_PATH_BASE=/book-look`
- `BOOKLOOK_USE_DEMO_PROVIDERS=false`
- `BOOKLOOK_HOST_PORT=8086` (bound only to `127.0.0.1` so Nginx handles TLS termination without conflicting with other apps on the same host)

### 2. Launch with Docker Compose

```bash
docker compose up -d --build
```

Verify container health (`postgres`, `redis`, and `web` with its built-in `/health/live` check):

```bash
docker compose ps
curl -s http://127.0.0.1:8086/book-look/health/ready
```

### 3. Configure Nginx Reverse Proxy

Include [`deploy/nginx-globalaudience.conf`](deploy/nginx-globalaudience.conf) inside the HTTPS `server { ... }` block for `globalaudience.ca` and reload Nginx:

```bash
sudo nginx -t && sudo systemctl reload nginx
```

### 4. Install on iPhone

1. Open Safari on iPhone and navigate to `https://globalaudience.ca/book-look/`.
2. Unlock once with your household passphrase (sessions persist for 30 days via the `booklook_dataprotection` volume).
3. Tap **Share → Add to Home Screen → Add**.
4. Launch **Book Look** directly from the iPhone Home Screen!

### 5. Database Backups

Back up PostgreSQL regularly (your family's catalog history, checkout date ranges, and ratings live in the `booklook_pgdata` volume):

```bash
docker compose exec postgres pg_dump -U booklook booklook > booklook-backup-$(date +%F).sql
```
