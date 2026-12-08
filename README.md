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
- **Multi-Tenant Family Accounts, Email Login & TOTP MFA (SaaS Branch):**
  - Each family creates its own isolated workspace (`Family`) with email + strong password accounts (PBKDF2-HMAC-SHA512, 210,000 iterations, per-account lockout after 5 failed attempts, and IP rate limiting).
  - Built-in **RFC 6238 TOTP Two-Factor Authentication (MFA)** with offline server-generated SVG QR codes (compatible with Apple Passwords, 1Password, Bitwarden, and Google Authenticator), replay protection, and 8 single-use hashed recovery codes.
  - Family **Owner / Member** roles with email invitations so spouses/household members share one library card dashboard under separate logins.
  - **Defense-in-Depth Isolation:** EF Core Global Query Filters on every family-owned table, per-family HKDF-derived AES-256-GCM AEAD encryption keys (`v2:`), tenant-scoped card HMAC hashes, and tenant-namespaced Redis dashboard cache keys (`dashboard:v2:{familyId}:{date}`).
  - **Privacy & Auditability:** Immutable security audit log, JSON family data export (never exposes PINs/passwords), and self-serve account/family deletion.
- **Encryption in Transit & at Rest (Zero PII in Git):**
  - **First and Last Name**, **Library card number**, **PIN**, and **TOTP MFA secrets** are encrypted at rest with **AES-256-GCM** using per-family/per-user HKDF-SHA256 derived subkeys, AEAD Associated Data, and random 96-bit nonces (`v2:<nonce>:<tag>:<ciphertext>`).
  - Duplicate card detection uses a family-scoped keyed **HMAC-SHA256** hash so plaintext card numbers are never stored or correlated across families.
  - API responses only return masked card numbers (`••••5678`) and never expose encrypted full names, PINs, or TOTP secrets, and set `Cache-Control: no-store`.
  - Session cookies enforce `HttpOnly`, `SameSite=Lax`, `Secure=Always` in production, Security Stamp validation (immediate cross-device revocation on password change or MFA toggle), and CSRF origin guards.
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

- **Encryption at Rest (`AesGcmCredentialProtector`):** Master key (`BOOKLOOK_ENCRYPTION_KEY`, 32 random bytes Base64-encoded) derives per-tenant and per-field 256-bit subkeys via **HKDF-SHA256** and binds each ciphertext to its tenant/field context via AES-256-GCM AEAD Associated Data (`v2:<nonce>:<tag>:<ciphertext>`). Each encryption uses a fresh 96-bit CSPRNG nonce and 128-bit GCM auth tag. Production startup **fails fast** if `BOOKLOOK_ENCRYPTION_KEY` is missing or invalid.
- **Multi-Tenant Isolation:** EF Core Global Query Filters enforce `FamilyId` scoping across `household_members`, `checkout_records`, `hold_records`, `family_invitations`, and `security_audit_events`. Shared `catalog_items` queries strictly project and aggregate only the authenticated family's checkouts and ratings.
- **Authentication, MFA & Encryption in Transit:** Passwords use **PBKDF2-HMAC-SHA512** (210,000 iterations, 128-bit random salt, constant-time compare). MFA uses **RFC 6238 TOTP** with an isolated 5-minute `booklook.mfa` challenge cookie, replay tracking, and 8 single-use HMAC-hashed recovery codes. Changing a password or toggling MFA rotates the user's `SecurityStamp`, revoking all other active cookies immediately.
- **Redis Caching (`RedisDashboardCache`):** Caches each family's `DashboardResponse` under a tenant- and date-scoped key (`booklook:dashboard:v2:{familyId}:{YYYY-MM-DD}`, default TTL: 24 hours) via `IDistributedCache` so cached data never crosses family boundaries. Every member, sync, renewal, settings, or feedback write immediately invalidates that family's cache. Responses include `X-Cache: HIT / MISS` and `Cache-Control: no-store`.

### REST API Overview

Full OpenAPI 3.2 specification is served at `/openapi/v1.json` (or `/book-look/openapi/v1.json` in production).

| Method & Route | Description |
|---|---|
| `GET /health/live`, `GET /health/ready` | `[ShortCircuit]` liveness probe and DB readiness check |
| `GET /api/auth/status`, `POST /api/auth/register`, `POST /api/auth/login`, `POST /api/auth/logout` | Email + password registration, login, and session management |
| `POST /api/auth/verify-email`, `POST /api/auth/change-password`, `POST /api/auth/forgot-password`, `POST /api/auth/reset-password` | Email verification, password rotation, and single-use email password resets |
| `POST /api/auth/mfa/setup`, `POST /api/auth/mfa/confirm`, `POST /api/auth/mfa/verify`, `POST /api/auth/mfa/disable`, `POST /api/auth/mfa/recovery-codes/regenerate` | TOTP MFA enrollment (with offline SVG QR code), 2nd-factor verification, and single-use recovery codes |
| `GET /api/account`, `PUT /api/account/family`, `POST/DELETE /api/account/invitations`, `GET /api/account/export`, `POST /api/account/delete` | Family workspace settings, member invitations, security audit log, JSON export, and account/family erasure |
| `GET /api/dashboard` | Aggregated family dashboard (`?refresh=true` bypasses Redis cache) |
| `GET/POST /api/members`, `PUT/DELETE /api/members/{id}` | Manage family KPL/WPL library cards (encrypted at rest per family) |
| `POST /api/members/{id}/sync`, `POST /api/members/sync-all` | Trigger on-demand sync for one card or all active family cards |
| `GET /api/checkouts` | Filterable active & historical checkouts (`status`, `library`, `memberId`, `wasReadOrUsed`, `search`) |
| `POST /api/checkouts/{id}/renew` | Renew a single eligible item (`409 Conflict` if held by others, past due, or at renewal limit) |
| `POST /api/checkouts/renew-almost-due` | Batch-renew eligible almost-due items (optional `?library=Kpl\|Wpl`) |
| `PUT /api/checkouts/{id}/feedback` | Record `wasReadOrUsed` (`true`/`false`/`null`), `rating` (`1–5` or `null`/N/A), and `notes` |
| `GET /api/holds` | Active patron holds (optional `?library=Kpl\|Wpl&readyOnly=true`) |
| `GET /api/catalog` | Persisted KPL & WPL catalog items borrowed/held by your family with family-only checkout counts and ratings |

---

## Running Locally

### Prerequisites

- **.NET 11 SDK (`11.0.100`)** — verify with `dotnet --info`
- Optional: **Docker Desktop / Docker Engine** (for local PostgreSQL 17 + Redis 7)

### Option A: Zero-Dependency Quick Start (SQLite + Demo KPL/WPL Providers)

`launchSettings.json` sets `ASPNETCORE_ENVIRONMENT=Development`, which loads `appsettings.Development.json` (local SQLite `booklook-saas-dev.db` + synthetic Demo KPL/WPL data so you can test multi-family accounts, TOTP MFA, invitations, and renewals without real library cards or an SMTP server):

```bash
dotnet run --project src/BookLook.Web
```

Open **`http://localhost:5085`** in your browser:
1. Click **Create Family**, register your family workspace with an email and 12+ character password, and click **Verify Email Now** in the local dev banner.
2. Go to **Cards → + Add Card** and add KPL/WPL cards to explore demo checkouts, holds ready for pickup, renewals, and 5-star/N/A ratings.
3. Open **Account** (bottom tab) → **Enable Authenticator App (MFA)** and scan the offline QR code with Apple Passwords, 1Password, or Google Authenticator, confirm the 6-digit code, save your 8 recovery codes, then sign out and sign back in to test MFA.
4. Invite a partner under **Account → Invite a Family Member** and open the generated local dev invite link in an Incognito window to join the same family workspace — or register a second family in another Incognito window to confirm complete tenant isolation!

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

### Option C: Full Local Stack with PostgreSQL 17, Redis 7 & Mailpit

Start PostgreSQL, Redis, and **Mailpit** (local catch-all inbox at **`http://localhost:8025`**) via Docker Compose:

```bash
docker compose -f docker-compose.dev.yml up -d
```

Run Book Look against local PostgreSQL, Redis, and Mailpit:

```bash
ConnectionStrings__Postgres="Host=localhost;Port=5432;Database=booklook;Username=booklook;Password=booklook_dev_password" \
ConnectionStrings__Redis="localhost:6379,abortConnect=false" \
SMTP_HOST="localhost" \
SMTP_PORT="1025" \
BOOKLOOK_USE_DEMO_PROVIDERS=true \
dotnet run --project src/BookLook.Web
```

Open **`http://localhost:8025`** in another tab to inspect real HTML verification, family-invitation, and password-reset emails sent by Book Look!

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

Runs **52 automated tests**:
- **`BookLook.UnitTests` (43 tests):** C# 15 `CheckoutUrgency` closed hierarchy, renewal eligibility & hold/past-due rules, read/used & 1–5/N/A rating invariants, PBKDF2-HMAC-SHA512 password hashing, RFC 6238 TOTP test vectors & clock-skew tolerance, ISO/IEC 18004 SVG QR code generation, v2 per-family AES-256-GCM AEAD encryption & tamper detection, Resend email payload & HTML template escaping, III CAS form parsing, Vega JSON parsing, and checkout return/auto-renew sync reconciliation.
- **`BookLook.IntegrationTests` (9 tests):** Full ASP.NET Core 11 `WebApplicationFactory<Program>` tests verifying OpenAPI 3.2, `[ShortCircuit]` health checks, per-family `v2:` AEAD encryption at rest, strict multi-tenant data & cache isolation across two families, full TOTP MFA + anti-replay + single-use recovery code lifecycle, account lockout & `SecurityStamp` cross-device session revocation, forgot/reset password flow (anti-enumeration & token reuse rejection), family invitations + JSON data export + family erasure, KPL/WPL sync & renewals, and `/book-look` subdirectory PWA/API hosting.

### Real PostgreSQL 17 Integration Tests (Testcontainers)

When Docker is running, enable the Testcontainers PostgreSQL suite:

```bash
BOOKLOOK_RUN_POSTGRES_TESTS=true dotnet test tests/BookLook.IntegrationTests
```

---

## Production Deployment (`https://globalaudience.ca/book-look`)

### 1. Check Out the SaaS Branch on Your Server

If you are upgrading an existing single-household deployment from `main`, back up your current PostgreSQL database first:

```bash
docker compose exec postgres pg_dump -U booklook booklook > booklook-main-backup-$(date +%F).sql
```

Fetch and switch to the SaaS branch:

```bash
git fetch origin
git checkout feat/saas-multi-tenant-auth
git pull
```

### 2. Configure `.env` with Resend & Secrets (Never Committed to Git)

On a fresh server, copy `.env.example` first (`cp .env.example .env && chmod 600 .env`) and generate an AES-256-GCM master key with `openssl rand -base64 32`.

On an existing server, update `.env`:
- **Remove** `BOOKLOOK_HOUSEHOLD_PASSPHRASE` (replaced by per-family email + password + optional TOTP MFA).
- **Keep** your existing `POSTGRES_PASSWORD`, `REDIS_PASSWORD`, `BOOKLOOK_ENCRYPTION_KEY`, `BOOKLOOK_PATH_BASE=/book-look`, `BOOKLOOK_USE_DEMO_PROVIDERS=false`, and `BOOKLOOK_HOST_PORT=8086`.
- **Add** the Resend & public URL settings (requires your domain, e.g. `globalaudience.ca`, to show **Verified** in the Resend dashboard—no paid mailbox needed):

```dotenv
BOOKLOOK_PUBLIC_BASE_URL=https://globalaudience.ca/book-look
RESEND_API_KEY=re_your_resend_api_key
BOOKLOOK_EMAIL_FROM=Book Look <noreply@globalaudience.ca>
BOOKLOOK_EMAIL_REPLY_TO=your-personal-email@example.com
BOOKLOOK_REQUIRE_EMAIL_VERIFICATION=true
```

> **Note:** Book Look calls the Resend HTTPS API (`POST https://api.resend.com/emails`) over port 443, so outbound SMTP ports do not need to be open. If you ever want a private local/SSH-tunnelled catch-all inbox instead, leave `RESEND_API_KEY` blank, set `SMTP_HOST=mailpit` + `SMTP_PORT=1025`, and launch with `docker compose --profile mailpit up -d` (`ssh -L 8025:127.0.0.1:8025 user@globalaudience.ca`).

### 3. Rebuild Containers (and Reset Schema if Upgrading from `main`)

Because `feat/saas-multi-tenant-auth` introduces the multi-tenant schema (`families`, `users`, `mfa_recovery_codes`, `family_invitations`, `security_audit_events`, and `FamilyId` foreign keys) using `EnsureCreatedAsync()`, recreate the database volume when upgrading from the single-household `main` branch:

```bash
# Upgrading from single-household 'main' (wipes old schema & cache so fresh SaaS tables are created):
docker compose down -v

# Build and start PostgreSQL 17, Redis 7, and Book Look Web:
docker compose up -d --build
```

*(For routine future updates on the SaaS branch, use `docker compose up -d --build` without `-v` so your database and sessions are preserved.)*

Verify container health (`postgres`, `redis`, and `web` with its built-in `/health/live` check):

```bash
docker compose ps
curl -s http://127.0.0.1:8086/book-look/health/ready
```

### 4. Reverse Proxy (Apache or Nginx)

No proxy changes are needed if you already host `https://globalaudience.ca/book-look`:
- **Apache:** Include [`deploy/apache-globalaudience.conf`](deploy/apache-globalaudience.conf) inside your HTTPS `<VirtualHost *:443>` block (`ProxyPreserveHost On`, `X-Forwarded-Proto "https"`, proxying `/book-look/` to `http://127.0.0.1:8086/book-look/`).
- **Nginx:** Include [`deploy/nginx-globalaudience.conf`](deploy/nginx-globalaudience.conf) inside your HTTPS `server { ... }` block and run `sudo nginx -t && sudo systemctl reload nginx`.

### 5. First-Time Family Setup & Verification

1. Open `https://globalaudience.ca/book-look/` and hard-refresh once so the Service Worker updates to `booklook-shell-v4`.
2. Click **Create Family**, enter your family name, name, email, and a 12+ character password.
3. Click the verification link sent by Resend to your email inbox (`noreply@globalaudience.ca`).
4. Sign in, go to **Account → Enable Authenticator App (MFA)** (optional, recommended) to scan the offline QR code and save your 8 recovery codes.
5. Go to **Cards → + Add Card** to add your family's KPL and WPL library cards, then tap **Sync All**.
6. Optionally invite other family members under **Account → Invite a Family Member**—Resend will email them a one-click join link.

### 6. Install on iPhone

1. Open Safari on iPhone and navigate to `https://globalaudience.ca/book-look/`.
2. Sign in with your family email, password, and MFA code if enabled (sessions persist for 14 days via the `booklook_dataprotection` volume).
3. Tap **Share → Add to Home Screen → Add**.
4. Launch **Book Look** directly from the iPhone Home Screen!

### 7. Database Backups

Back up PostgreSQL regularly (all families' accounts, encrypted library cards, checkout date ranges, and ratings live in the `booklook_pgdata` volume):

```bash
docker compose exec postgres pg_dump -U booklook booklook > booklook-backup-$(date +%F).sql
```
