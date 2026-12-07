# Scopewell — Initiative Scoping & Cost Tracking

ASP.NET Core 8 MVC application for scoping engineering initiatives, pricing them against BU/seniority/location/vendor rate cards, and tracking forecast vs. actuals (Planview at launch, Jira fast-follow).

## Solution layout

```
src/
  InitiativeScoping.Domain          entities, enums, pure domain rules (RateResolver, ForecastCalculator)
  InitiativeScoping.Application     use-case abstractions (IActualsSource, ICurrentUser), roles/policies
  InitiativeScoping.Infrastructure  EF Core AppDbContext, migrations (PostgreSQL), seeding, connectors
  InitiativeScoping.Web             MVC controllers/views, API controllers, auth wiring
tests/
  InitiativeScoping.Domain.Tests        xUnit unit tests for domain rules
  InitiativeScoping.Integration.Tests   WebApplicationFactory tests (SQLite, dev auth)
e2e/                                    Playwright end-to-end tests (real browser, see e2e/README.md)
```

## Development Pods

Admins manage separate **Platforms**, **Applications**, and **Development Pods** catalogs. Platforms have an optional description and list their applications; each application optionally has one parent platform. Pods can share platforms and applications. A pod's searchable application picker offers active apps on its selected platforms plus standalone apps; the server enforces the same rule. Removing a pod platform or moving an application to another platform removes invalid pod-app links, audits each removal, and lists them in the success message. Catalog names cannot contain `;` or `:` (People CSV separators).

The main-nav **Pods** directory is read-only for all signed-in roles, with a name/BU filter, membership percentages, and applications grouped under platforms. Only admins see Edit links. People CSV export/template include derived, distinct `Platforms` and `Applications` names across each person's active pods; import ignores those two columns and never changes ownership from them. Legacy delimiter-containing catalog names block export until renamed.

The directory and linked **Condensed report** both offer **Download PDF**, preserving the submitted name/BU filter (case-insensitive; apply with **Filter** or Enter). The condensed report counts active people only, grouped by their current roster resource type and resourcing class; counts are headcounts, not percentage-weighted. Directory membership lists retain all assigned people. PDFs use PDFsharp/MigraDoc (MIT license) with embedded Noto Sans (SIL Open Font License 1.1, included under `Services/Fonts/OFL.txt`); no system fonts or native PDF tools are needed at runtime.

The condensed report also offers **Download CSV** with the same submitted filter and active-member counts. Columns include Pod, Business unit, Active members, sorted `Type: <name>` and `Class: <name>` columns present in the result (zero-filled per pod), Platforms, and Applications (`App (Platform)` or standalone `App`). Lists use `;`; rows and names use ordinal sorting for reproducible output. CSV uses UTF-8 without a BOM, matching People exports, and the same reversible apostrophe escaping for spreadsheet formula-like cells.

On an initiative, use **Assign pod / Application tags** beside Add allocation to tag platforms and applications independently. Suggested active pods match either tag set and show the matching names; scenario clone/promotion carries both sets. Each priced active member becomes an individually editable seat, owned by the pod's business unit even on a different-BU initiative. Unpriced members are reported and skipped. Individual allocation entry is unchanged.

The PostgreSQL catalog-split migration replaces the old combined catalog and its ownership/tag links with empty catalogs and links (no production catalog data exists). Pods, memberships, allocations and pod-write snapshots are retained. Back up before migrating; rollback cannot recover discarded catalog data. SQLite uses the new model on a fresh database; recreate disposable development databases after pulling this schema change.

Members have a **membership %** (1–100, default 100), editable on the pod's admin page or inline in the person's Create/Edit pod picker. The person picker accepts up to two decimal places, shows a live total, preserves existing inactive memberships, and retains selections, percentages and filters on validation errors. A warning highlights totals over 100% across pods without blocking saves. Membership edits are audited and do not change existing allocations; use **Re-sync** to update seats. Assignment previews each member's effective allocation: chosen pod % × membership % (50% × 40% = 20%). Hours use that effective percentage and the phase's working calendar.

Effective allocation is rounded to two decimal places before calculating hours, matching its stored precision (33.33% × 50% becomes 16.67%). Pod-write snapshots use the same precision as the allocation values.

The Costs tab includes a **By pod** rollup and a link to group the allocation list by pod. **Re-sync** previews new-member seats, former/inactive-member removals, and membership percentage updates. Percentage updates have per-allocation checkboxes: hand-edited seats are unchecked by default and only checked updates are applied. Scope changes use the same Draft/approved re-baseline lifecycle gates as manual allocations. SQLite development databases use schema-from-model (no separate SQLite migrations); recreate an old disposable development database after pulling schema changes.

Pod writes record the chosen pod %, membership %, effective %, and hours; scenario clone/promotion preserves them. A changed effective % or hours marks a seat hand-edited. Pre-migration seats have unknown write history and are conservatively treated as hand-edited when a membership update is proposed (their prior membership is inferred as 100%; chosen pod % comes from the oldest phase seat's % or hours equivalent). Joiners use the oldest phase seat's recorded chosen pod %, even if its current values were edited. Multi-person allocations with different remaining membership percentages must be split into individual allocations before percentage re-sync; removals still work normally.

## Catalog merges

Admins can use **Merge** on Seniorities, Resource Types, Resourcing Classes, Business Units,
Vendors, Disciplines, Platforms and Applications. Choose one or more sources and an active
target, review the preview, then confirm. Source records become inactive, not deleted.
The seeded Internal/Vendor resourcing classes are target-only because imports and form
defaults depend on their IDs; vendor-backed and non-vendor classes cannot be mixed.

The preview counts live references, lists automatic duplicate collapses, and requires a
rate selection for every collision on the same rate card's full dimension key. The target's
rate is selected by default, or the lowest entry ID when no target entry exists. Duplicate
links and template lines keep the target row's data (otherwise the lowest primary key);
template percentages are not summed, so review template totals afterwards. Application
parent platforms are repointed, and affected pod/application links without the resulting
parent platform are removed and listed.
Vendor merges also replace matching live cost-catalog supplier labels by trimmed,
case-insensitive vendor name; they do not change costs or historical descriptions.

**Admin → Locations** lists trimmed, case-insensitive distinct values with live and frozen
usage counts. Its merge accepts an existing or new target spelling (up to 100 characters).
Matching live rate-card, person and allocation values, including target case/space variants,
are normalized to that spelling. Historical-only values remain listed but cannot be sources.
Actual entries reference people rather than carrying separate catalog dimensions/location.

Confirmation revalidates a protected preview fingerprint inside a serializable transaction;
stale previews must be reviewed and confirmed again. All repoints, removals, source
deactivations and the single merge audit entry commit together. Baseline IDs/names,
stored actual costs, frozen snapshots and historical request payloads are never rewritten.
For reproducible PostgreSQL integration checks, set **CATALOG_MERGE_POSTGRES** to an isolated
PostgreSQL administrator connection and run **dotnet test --filter FullyQualifiedName~CatalogMergeTests**.
These tests create, migrate, seed and drop a fresh **merge_test_&lt;guid&gt;** database per test;
never point this setting at a shared/production server.

## Local development

Two ways to run Scopewell locally; both sign every request in as `Dev User` (`Admin`) via the development auth scheme (`appsettings.Development.json` → `Auth:Dev`), so no Entra ID setup is needed.

### Option A — Docker only (recommended; Windows, macOS, Linux)

Prerequisites: [Docker Desktop](https://www.docker.com/products/docker-desktop/) (Docker Engine + Compose v2 on Linux). No .NET SDK or Node needed on the host.

```bash
docker compose --profile dev up            # first start pulls the SDK image and restores packages (a few minutes)
```

Open http://localhost:15086. The `dev` service runs `dotnet watch` inside the official .NET 8 SDK image with the repository mounted at `/src`, against the `postgres` service (migrated + seeded on start, same engine as dev/prod): edit any `.cs` / `.cshtml` / `wwwroot` file on the host and the app hot-reloads (or restarts for edits hot reload can't apply). `bin/`, `obj/` and the NuGet cache live in named volumes, so the container never collides with a host-side IDE build.

Host ports default to 15086 (`dev`), 18080 (`web`) and 15432 (`postgres`) to avoid clashing with other local apps. Override them with `DEV_HOST_PORT`, `WEB_HOST_PORT` and `POSTGRES_HOST_PORT` in a `.env` file next to `docker-compose.yml`. Containers still listen on 5086, 8080 and 5432 internally.

Everyday commands (all from the repo root):

```bash
docker compose --profile dev up -d                      # run in the background; `docker compose logs -f dev` to tail
docker compose run --rm tools dotnet test               # unit + integration tests in the container
docker compose run --rm tools dotnet build              # compile only
docker compose --profile dev down                       # stop; add `-v` to also drop the database and build caches
```

Add a migration from the container (`tools` is the same SDK image and volumes as `dev`, minus the app settings; it writes into the mounted source tree):

```bash
docker compose run --rm tools sh -c "dotnet tool install -g dotnet-ef && ~/.dotnet/tools/dotnet-ef migrations add <Name> -p src/InitiativeScoping.Infrastructure -s src/InitiativeScoping.Web -o Persistence/Migrations -- --Database:Provider=PostgreSql"
```

Reset the database: `docker compose --profile dev down -v` then `up` again (migrations and seed data are reapplied).

> The GCP environments are decommissioned (see [`ENVIRONMENTS.md`](ENVIRONMENTS.md)), so `pull-dev-db` has nothing to pull from; restore a saved snapshot with `restore-db` instead (steps 3–5 below).

Copy the GCP **dev** database into your local `postgres` (real initiatives, rate cards, people instead of the seed data). Needs the host `gcloud` logged in (`gcloud auth login`) with `roles/cloudsql.client` + `roles/secretmanager.secretAccessor` on `initiative-scoping-dev`; everything else (Cloud SQL Auth Proxy, `pg_dump`/`pg_restore`) runs in a container:

```bash
docker compose run --rm pull-dev-db          # Windows: set GCLOUD_CONFIG_DIR=%APPDATA%\gcloud first (default is ~/.config/gcloud)
```

It replaces the local `public` schema with a fresh dump, skips the Data Protection keys (KMS-wrapped for dev, recreated locally), and the app applies any newer migrations on next start. You still browse as `Dev User` (Admin); `GCP_PROJECT=initiative-scoping-prod` would pull prod if you have access. Script: `deploy/local/pull-dev-db.sh`.

To run the app exactly as it ships (published image, no hot reload): `docker compose up --build` → http://localhost:18080.

#### Back up and move data between machines

These commands run from the repository root in PowerShell, Command Prompt, or a macOS/Linux terminal; only Docker with Compose v2 is needed. They back up the **Docker PostgreSQL** database, not the SQLite database used by host-side .NET development. Dumps contain real application data and potentially sensitive Data Protection keys. `backups/` is git-ignored: store and transfer dumps securely, never commit them, and only restore trusted dumps.

1. On the source machine, create a `backups/` folder in the repository root using your file manager before the first backup, so it belongs to your host user rather than Docker's root user. Make sure local Postgres is running and healthy (`docker compose ps postgres`; start it with `docker compose up -d postgres` if needed). Create a consistent custom-format snapshot:

   ```text
   docker compose run --build --rm backup-db
   ```

   This writes `backups/local-<UTC timestamp>.dump` using `pg_dump -Fc --no-owner --no-privileges`. No GCP login is needed. The service does not start Postgres implicitly: it fails clearly if the database is unavailable or the app has not applied its migrations yet. Saved dumps stay private (0600 on Unix), and ownership is set to the owner of `backups/` where supported. If the mount does not support changing ownership, the backup still completes with private permissions; use your container runtime's file-copy facilities if your host user cannot read it. Optional custom filename (existing files are never overwritten):

   ```text
   docker compose run --rm backup-db team-transfer.dump
   ```

2. Copy the `.dump` file into the other machine's clone's `backups/` folder (create the folder if needed), using your normal secure file-transfer tool or file manager. Use the same or newer application revision on the destination; restoring does not downgrade a database schema.
3. On the destination, stop the application before replacing the database. For the published service:

   ```text
   docker compose stop web
   ```

   If using hot reload, stop it with `docker compose --profile dev stop dev` instead; stop any host-side app connected to this Postgres too.
4. Restore the chosen file. This **replaces the destination public schema and its data**; back up any destination data first. Restore checks that the archive contains required app tables before changing the destination, rejecting empty or incomplete schema dumps. Postgres starts automatically if needed:

   ```text
   docker compose run --build --rm restore-db backups/team-transfer.dump
   ```

   Substitute the actual copied filename. With no filename, `docker compose run --rm restore-db` selects the newest `backups/*.dump` by modification time, including both `local-*.dump` and saved dev snapshots; an explicit filename is safest when several files exist. Restore clears `DataProtectionKeys` intentionally: source-machine auth, antiforgery and TempData cookies should not remain valid on the destination, and GCP-wrapped keys may not be decryptable there. New keys are generated on app startup/use; sign in again and refresh any open forms. All other application data is retained.
5. Start the application; pending migrations run automatically:

   ```text
   docker compose up -d --build web
   ```

   Or resume hot reload with `docker compose --profile dev up -d dev`. The destination uses its own `.env` connection/password settings, not source database roles or grants. Do **not** use `docker compose down -v` for this workflow: it deletes the local database volume.

#### Demo from a dev snapshot

Save a copy of the GCP dev database to a file once, then restore it into Docker whenever you need a demo (no GCP access needed after step 2). Snapshots go to `./backups/` (git-ignored; they hold real dev data, so don't share them outside the team).

1. Log in to GCP on the host (same role requirements as above): `gcloud auth login` (Windows: `set GCLOUD_CONFIG_DIR=%APPDATA%\gcloud` in the same terminal before step 2).
2. Save a snapshot — writes `backups/dev-<UTC timestamp>.dump`, leaves the local database untouched:

   ```bash
   docker compose run --rm pull-dev-db --save
   ```

3. Restore it (stop the app first if it is running: `docker compose stop web`). With no argument the newest file in `backups/` is used; pass a path to pick one, e.g. `backups/dev-20261027-150000.dump`:

   ```bash
   docker compose run --rm restore-db
   ```

   It prints `<n> initiatives, <n> users` when done.
4. Start the demo: `docker compose up --build web` → http://localhost:18080 (signed in as `Dev User`, Admin; pending migrations run on startup).
5. Reset after a demo: repeat steps 3–4. To move the demo to another machine, copy the `.dump` file into that clone's `backups/` folder and start at step 3.

### Option B — .NET SDK on the host

Prerequisites: .NET 8 SDK on `PATH` (`dotnet --version` → 8.x); Node 20+ only for the Playwright suite below.

```bash
dotnet build
dotnet test
dotnet run --project src/InitiativeScoping.Web        # http://localhost:15086, SQLite
```

The `Development` environment uses SQLite (`initiative-scoping.dev.db`, created and seeded on startup). The SQLite schema is created with `EnsureCreated` and is **not** migrated; after pulling model changes stop the app, delete `src/InitiativeScoping.Web/initiative-scoping.dev.db` (and any `.db-shm` / `.db-wal` siblings), and restart to rebuild and reseed it.

To use PostgreSQL instead of SQLite with a host-side SDK, start only the database in Docker and use the `LocalPostgres` launch profile (`src/InitiativeScoping.Web/Properties/launchSettings.json`, which sets `ASPNETCORE_ENVIRONMENT=Staging`, the compose connection string, migrate/seed on startup and dev auth — no shell-specific `export` / `$env:` lines):

```bash
docker compose up -d postgres
dotnet run --project src/InitiativeScoping.Web --launch-profile LocalPostgres
```

CI enforces **≥ 80 % line coverage** (EF migrations excluded). Reproduce locally with:

```bash
dotnet test --collect:"XPlat Code Coverage" --settings tests/coverage.runsettings --results-directory TestResults
python3 tests/coverage-check.py TestResults 80   # `python` on Windows
```

### End-to-end tests (Playwright)

`e2e/` drives the real app in Chromium (create → phase → size → forecast → activate, rate-card CSV import/export, portfolio export, notes, layout regressions). Playwright starts the web app itself in `Development` mode (dev auth, throw-away SQLite DB under `e2e/.e2e-data/`). Requires Node 20+ in addition to the .NET SDK:

```bash
cd e2e
npm ci
npx playwright install --with-deps chromium   # first time only
npm test                                       # headless; `npm run test:headed` / `npm run test:ui` to watch
npm run report                                 # open the HTML report of the last run
```

Set `E2E_BASE_URL=http://localhost:15086` to run against an app you already have running (e.g. the Docker `dev` service). CI does not run the suite while the project is paused (the `e2e` and `lighthouse` jobs were removed from `.github/workflows/ci.yml`; restore them from git history), so run it locally before merging UI changes.

Quality gates in the same suite: `tests/accessibility.spec.ts` runs [axe-core](https://github.com/dequelabs/axe-core) (WCAG 2.x A/AA) against every main page and fails on any violation; Lighthouse CI (`e2e/lighthouserc.json`: accessibility and best-practices < 90 fail, performance < 80 warns) writes HTML reports to `e2e/lighthouse-report/`. Run it locally with the app up on port 5199: `cd e2e && npm run lighthouse`. Details in [`e2e/README.md`](e2e/README.md).

### Administration

Users in the `Admin` role get an **Admin** nav link (`/Admin/...`) for configuration (spec §5.1):

- **Users** – who may use the app. Rows in `UserAccounts` (object ID, e-mail, display name, role `Viewer`/`User`/`Admin`, status `Pending`/`Active`/`Disabled`) are the primary source of roles; the page lists/searches them, approves or rejects self-service access requests, adds people by e-mail ahead of their first sign-in, changes roles, disables/enables and removes. An Admin cannot lock themself out (no self-demote/disable/remove). Every change is audited.

- **Business Units** and **Resource Types** – CRUD with active/inactive flag; deletion is blocked while referenced (deactivate instead).
- **Seniority** – admin-managed catalog (seeded with Associate/Mid/Senior/Staff/Principal; sort order + active flag). Rate-card and People CSV imports add unknown seniority names to the catalog automatically, so vendor ladders such as `Level 1 (0-2 Years)` import as-is.
- **Resourcing classes** – admin-managed catalog replacing the old fixed `InternalFte`/`Vendor` enum (seeded *Internal* = 1 and *Vendor* = 2 so existing data migrates in place). Each class carries `IsVendor` (drives the Vendor picker, rate matching and vendor rollups), a `DefaultCapexPercent` for new labor lines, sort order and active flag. CSV import/export use the class name; `InternalFte` is still accepted on import.
- **Rate Cards** – Draft → Published → Retired lifecycle with an effective start date. Entries are global (shared by every business unit) and keyed by resource type × seniority × location × internal/vendor (× vendor). Entries can be added inline or bulk-imported via CSV (`ResourceType,Seniority,Location,ResourcingClass,HourlyRate[,Vendor][,Discipline]`; a legacy `BusinessUnit` column is ignored; unknown resource types and seniority names are added to their catalogs – a new resource type takes the optional `Discipline` or an *Unassigned* discipline; merge or replace; the file is rejected as a whole if any row is invalid). Export and a template download are available. Published cards cannot be deleted – retire them so historical baselines stay reproducible.
- **Sizing** – T-shirt / story-point → hours conversions and optional allocation templates (phase × resource type × seniority percentages that must total 100%).
- **Work calendar** – hours per working day (single row, default 8), the fiscal-year start month (1–12, default 1 = calendar year; drives `FiscalCalendar` labels such as `FY2027` / `FY2027 Q1`) and a holiday list (unique weekday dates). Working days are Mon–Fri minus holidays; used by fixed-duration initiatives.
- **Cost catalog** – `CostCatalogItem` rows (non-labor `CostCategory` × name, unique per category; vendor, `BillingModel` One-time/Monthly/Annual, unit cost, default `CapexPercent` 0–100, active flag) that initiatives can pick to prefill non-labor lines. `Labor` is rejected as a category (labor is priced from rate cards); referenced items cannot be deleted.

Every admin create/update/delete/publish/retire/import writes an `AuditEvent` row (user, timestamp, JSON diff).

### Initiatives (scoping)

`/Initiatives` (spec §5.2–5.3) is readable by every role; Admins and Users can create initiatives. The creator becomes the initiative's **Owner** member; per-initiative editing is limited to Admins and members with the Owner/Contributor role, and member management to Admins/Owners. Members are picked from the known-user directory (people who have signed in or been added under Admin → Users) and every stored user ID is rendered as *Name (e-mail)* via `IUserDirectory`.

- **Phases** – planned start/end with sequence; every date change is recorded in `PhaseDateHistory` (old/new dates, who, why).
- **Allocations** – phase × resource type × seniority × location × internal/vendor × quantity × estimated hours (per person; forecast = quantity × hours × rate). Seniority lives on the allocation, not the resource type. Each allocation (and non-labor line) carries a `CapexPercent` (0–100, default 0 = all Opex, 100 = all Capex); `CapexSplit` apportions a line's cost as Capex = round(cost × % / 100, 2) and Opex = cost − Capex, which `MonthlyPhasing.ByFiscalPeriod` uses for the fiscal-year and quarter Capex / Opex columns; baseline lines snapshot the percentage and scenarios copy it. An allocation may optionally name roster **people** (`InitiativeAllocationPerson` rows, at most `Quantity`) whose resource type / seniority / BU / class / vendor match it; each fills one seat and the rest are `UnassignedSeats`. Pricing is unchanged, baseline lines snapshot one line per named seat (`PersonId`/`PersonName`) plus one for the unnamed seats, Capacity gains a per-person view and actuals imports match by name against people named on the initiative.
- **Planning mode** – *Effort-driven* (default: hours are entered) or *Fixed duration* (`TargetEnd` required; phases must start on `TargetStart`, be contiguous and not run past `TargetEnd`, with full coverage enforced as an activation blocker). In fixed mode each allocation stores an `AllocationPercent` and `EstimatedHours` is strictly computed by `DurationCalculator` as `percent/100 × working days × hours/day`, re-derived whenever phase dates or the target window change. Everything downstream (forecast, baselines, variance, ETC/EAC, portfolio, exports) keeps consuming `EstimatedHours`.
- **Non-labor costs** – `InitiativeNonLaborCost` lines (category, optional catalog item, description, billing model, quantity, unit cost, optional phase scope and explicit start/end, contract reference, cost centre). `NonLaborCostCalculator` bills whole periods counted from the window start (a partial month/year counts as full; one-time bills once) over the explicit dates, else the phase window, else the initiative's `TargetStart`–`TargetEnd`. `ForecastResult` exposes `LaborCost`, `NonLaborCost` and `TotalCost` (`TotalHours` stays labor-only); baselines freeze `ForecastBaselineNonLaborLine` rows; variance adds a by-category view; `ActualAdjustment.Category` lets invoices land against the right category; portfolio and exports carry a non-labor column. An empty billing window blocks activation.
- **Sizing** – *Direct* hours, or *Apply size* (T-shirt / story points) which looks up the admin conversion + allocation template, creates any missing template phases and generates allocation lines from the template percentages (optionally replacing existing lines).
- **Forecast** – live cost uses the published rate card in effect at each phase's planned start with exact-match rate resolution; lines with no matching rate show as **Unpriced** and the initiative forecast is flagged **Incomplete**. Rollups by phase, resource type and internal vs vendor, plus a Gantt-style phase timeline, are on the details page.
- Scope (phases/allocations/sizing) is editable only while the initiative is **Draft** or during an approved re-baseline (below).

### Lifecycle, baselines and re-baselining

- **Activate** requires at least one phase, at least one allocation and no unpriced lines. It freezes the live forecast as **Forecast Baseline v1** (`ForecastBaseline` + per-line `HourlyRate`/`Cost`), sets the status to **Active** and locks scope. Baseline values never change when rate cards are later republished. Administrators activate directly; an Owner member instead **requests activation** (optional note, e-mail to administrators), and an Administrator **approves** – which activates and captures v1 in one step – or **rejects** from the initiative page or the `/Approvals` queue (e-mail back to the requester). Requests can be withdrawn while pending and are withdrawn automatically when the initiative is cancelled.
- **Status transitions**: Draft → Active (via Activate) / Cancelled; Active → OnHold / Complete / Cancelled; OnHold → Active / Cancelled. Complete is terminal. A Cancelled initiative can be **reopened** (back to Draft if it was never baselined, otherwise On hold with its baselines intact) or **deleted**; Draft and Cancelled initiatives can be deleted, except a Cancelled one with recorded actuals, which stays for the financial record.
- **Re-baseline** (spec §5.4): an Owner requests a re-baseline with a reason → an **Administrator** approves (or rejects) from the initiative page or the `/Approvals` queue → scope is unlocked → the Owner **finalizes**, which captures baseline v*N+1*, marks it current and locks scope again. Every prior version is retained; `/Initiatives/{id}/Baselines` lists versions, line-level deltas vs. the previous version and the live-forecast drift vs. the current baseline. Withdrawing an open request re-locks scope; Cancelling an initiative withdraws any open request.
- **Change requests** – a formal per-initiative change log (`ChangeRequest`, codes CR-1, CR-2, … per initiative) for scope / schedule / cost / resource changes on Active initiatives: title, description, reason, requester, optional estimated cost / hours impact and proposed target end, plus a *before* snapshot of the live forecast, current baseline version and target end. Administrators approve or reject (with a note) from the **Changes** tab or the `/Approvals` queue; approving on an Active initiative opens (or joins) an approved re-baseline, and finalizing that re-baseline marks the linked requests **Implemented** with the *after* forecast, realised impact and resulting baseline version. Portfolio flags pending / approved changes and both exports carry a **Change requests** table; every step is audited (`ChangeRequest`, `ChangeRequestDecision`, `ChangeRequestImplemented`).
- **Audit log** – `/Audit` (all roles, filterable by entity/id/action/user) shows every configuration, scope, status, baseline and re-baseline event. Each initiative page links to its own history.

### Actuals, roster and variance

- **People roster** (`/Admin/People`, Administrator) – each person carries the rate-card dimensions (resource type, BU, seniority, location, internal/vendor) plus semicolon-separated **external IDs** (Planview resource id, e-mail, Jira account id…). External IDs are unique across the roster (case-insensitive); inactive people never match new imports; people with imported actuals can only be deactivated, not deleted. **CSV import/export** (`Import`, `Export`, `Template` on the People page): columns `DisplayName,ExternalIds,ResourceType,BusinessUnit,Seniority,Location,ResourcingClass[,IsActive][,Vendor][,Discipline][,Pods]`; rows are matched to existing people by any shared external ID, then by display name, and updated in place (others are added); the whole file is rejected on any parse, unknown-reference, duplicate or ambiguous-match error.
  - Optional **Pods** (aliases `Pod`, `Development Pod`) accepts `Delivery:40;Platform`: trimmed, case-insensitive pod names, with optional membership % 1–100 (decimal point `.`). Missing memberships are added at the explicit % or 100; existing percentages change only when explicitly supplied. An empty/missing column and unlisted memberships change nothing. Unknown pods are created active in the row's person's BU; later rows reuse them even across BUs (the first row's BU wins). Inactive pods are used without reactivation and trigger a warning. Malformed/duplicate entries or invalid percentages reject the whole file without changes. Import summaries list created pods and membership adds/updates (up to five examples per category), plus inactive-pod and over-100% total warnings; complete details and before/after membership changes are audited. Export includes all memberships with explicit percentages, and the downloadable template demonstrates both forms. Edit percentages on the pod pages.
- **Source mappings** – on the initiative page an Owner/Administrator maps external project ids per source (`Csv`, `Planview`, `Jira`). `(Source, ExternalProjectId)` is unique case-insensitively.
- **Import** (`/Actuals`, Administrator or Finance/PMO) – upload a CSV `ExternalProjectId,ExternalPersonId,WorkDate,Hours[,Cost][,Reference]` (`WorkDate` = `yyyy-MM-dd`; template at `/Actuals/Template`). Files with any invalid row are rejected before anything is written. Rows are matched to an initiative via source mappings and to a person via external IDs (or, failing that, the display name of exactly one person named on that initiative's allocations); a row missing either lands in the **unmapped queue**. `Cost` from the source wins; otherwise cost = hours × the exact published rate in effect on the work date (no fallback — a missing rate leaves the row *unpriced*, counted as $0 and flagged). Rows whose `(Source, Reference)` was already imported are skipped, so re-uploading a file is idempotent. Every import records who/when/file/counts/log; `/Actuals/Imports/{id}` lists its rows.
- **Unmapped review** (`/Actuals/Unmapped`) – assign an initiative and/or person to a row (re-priced on assignment, audited) or *Re-apply mappings* after adding mappings/people.
- **Adjustments** – initiative managers add hours/cost adjustments with a mandatory reason (creator and time recorded, audited); they are included in variance.
- **Variance** (`/Initiatives/{id}/Actuals` and the summary on the initiative page) – mapped actuals + adjustments vs. the **current** baseline, in total and by phase (actuals bucketed by work date) and by resource type (from the person's roster record). Cost variance % is compared with the initiative's `VarianceThresholdPct` (default `Variance:DefaultThresholdPct`). Historical baselines are never touched by imports, rate changes or roster edits. **ETC/EAC**: the estimate to complete is schedule-based – the baseline cost of work not yet elapsed as of today (future phases in full, the in-progress phase pro-rated by remaining calendar days, finished phases zero) – and EAC = actual to date + ETC; the *projected variance* (EAC − baseline) is shown alongside spent-to-date variance and flagged against the same threshold.
- `IActualsSource` is the connector seam: the CSV upload and future Planview/Jira connectors feed the same `IActualsImporter`.

### Portfolio dashboard and exports

- **Portfolio** (`/Portfolio`, any signed-in role) – one row per initiative with live forecast (internal/vendor split), current baseline, actuals + adjustments, cost variance and %, burn bar, and badges for threshold breaches, unpriced forecast/actuals and open re-baseline requests; rollups by business unit and by status. Filter by status / business unit; Complete and Cancelled initiatives are hidden unless *Include Complete/Cancelled* is checked. All numbers come from `PortfolioCalculator`, which reuses `ForecastCalculator` and `VarianceCalculator`, so the dashboard always agrees with the initiative pages.
- **Exports** (Administrator or Finance/PMO) – `/Portfolio/Export?format=csv|xlsx` (respects the current filters) and `/Initiatives/{id}/Export?format=csv|xlsx` (summary, forecast lines, current baseline lines, variance by phase / resource type, actual entries, adjustments). XLSX uses one worksheet per table; CSV concatenates tables separated by a blank line and a `# <table>` marker. Unknown formats return 400. Every export writes an `Export` audit event.

### PostgreSQL

Local setups are described under [Local development](#local-development) (Docker `dev` profile, or `LocalPostgres` launch profile against `docker compose up -d postgres`).

Migrations live in `InitiativeScoping.Infrastructure` and target PostgreSQL (Npgsql). `DateTimeOffset` columns map to `timestamp with time zone`, so all timestamps must be UTC (the app uses `TimeProvider.GetUtcNow()` throughout):

```bash
dotnet ef migrations add <Name> -p src/InitiativeScoping.Infrastructure -s src/InitiativeScoping.Web -o Persistence/Migrations -- --Database:Provider=PostgreSql
```

To apply migrations without starting the web server (used by the Cloud Run migrate job): `dotnet InitiativeScoping.Web.dll --migrate`.

## Deployment (GCP)

> **Decommissioned (October 2026):** both GCP projects are deleted and the deploy workflow is disabled; nothing below is live. How to bring it back is in [`ENVIRONMENTS.md`](ENVIRONMENTS.md).

See [`deploy/gcp/README.md`](deploy/gcp/README.md): Terraform for Cloud Run + Cloud SQL (PostgreSQL 16) + Secret Manager + Artifact Registry + Workload Identity Federation, and `.github/workflows/deploy.yml` which builds the image, runs the migrate job, deploys and smoke-tests `/health`. Live URLs, console links and identifiers for every environment are listed in [`ENVIRONMENTS.md`](ENVIRONMENTS.md). An interactive architecture diagram (hosting, data, identity, pipelines, OpenTelemetry) is in [`docs/environment-diagram.html`](docs/environment-diagram.html) — open it in a browser.

## Authentication (non-development)

Microsoft Entra ID via OpenID Connect (`Microsoft.Identity.Web`) authenticates; the app authorizes. Configure `AzureAd:TenantId`/`ClientId` (+ `ClientSecret` via user secrets or environment). On every request `AppClaimsTransformation` (`Web/Authorization`) resolves the effective role through `UserAccessService` as the highest of: an Entra app role on the token (`Admin`/`User`/`Viewer`; legacy `Administrator`→Admin, `InitiativeOwner`/`Contributor`/`FinancePmo`→User), `Auth:BootstrapAdmins` (object IDs or e-mails; Terraform `bootstrap_admins`), and the user's **Active** `UserAccounts` row. The sign-in also upserts the row's object ID, display name, e-mail and last-seen time (a row pre-created by e-mail is linked to the object ID here). Results are cached for one minute per user (`AccessCache`, invalidated on admin changes). Authenticated users with no role are redirected by `AccessGateMiddleware` to `/Access`, where they can file an access request (a `Pending` row). Policies: `Admin`, `CanEdit` (Admin, User), `CanView` (all three); exports are `CanView`. Note that Entra roles and bootstrap entries override a pending/disabled row by design (they exist to guarantee someone can always get in), so revoke both when removing a person.

## Configuration keys

| Key | Purpose |
|-----|---------|
| `Database:Provider` | `PostgreSql` (default) or `Sqlite` |
| `Database:MigrateOnStartup` | Apply migrations (PostgreSQL) / create schema (SQLite) at startup |
| `ForwardedHeaders:Enabled` | Honour `X-Forwarded-For/Proto` from a TLS-terminating proxy (set in the container image; required for correct OIDC redirect URIs behind Cloud Run) |
| `Database:SeedOnStartup` | Seed a sample BU, resource types, sizing conversions, and a published rate card |
| `Auth:UseDevelopmentAuth` | Bypass Entra ID with a fixed dev identity (ignored in Production) |
| `Variance:DefaultThresholdPct` | Cost-variance % that flags an initiative when it has no threshold of its own (default 10) |
| `Limits:MaxRequestBodyBytes` | Kestrel/multipart request body cap (default 12 MB; actuals CSV uploads are capped at 10 MB regardless) |
| `Culture` | Request culture used for currency/date formatting (default `en-US`) |
| `OpenTelemetry:Enabled` | Register OpenTelemetry tracing/metrics (default `true`; instrumentation is in-process only until an exporter endpoint is set) |
| `OpenTelemetry:ServiceName` | `service.name` resource attribute (default `initiative-scoping`) |
| `OpenTelemetry:Otlp:Endpoint` / `OTEL_EXPORTER_OTLP_ENDPOINT` | OTLP/gRPC collector endpoint, e.g. `http://localhost:4317`; when blank nothing is exported |
| `DataProtection:KmsKeyName` | Cloud KMS key (`projects/…/locations/…/keyRings/…/cryptoKeys/…`) used to wrap Data Protection keys at rest; when blank keys are stored unwrapped (local development) |

## Operations and hardening

- **Read paths** – the portfolio dashboard, exports and initiative pages load with `AsNoTracking` + `AsSplitQuery` (`Web/Services/PortfolioQueries.cs`) so wide graphs (phases × allocations × baseline lines) don't multiply into cartesian result sets. Migration `Phase7Indexes` adds indexes for the hot filters: `Initiatives(Status)`, `ForecastBaselines(InitiativeId, IsCurrent)`, `RebaselineRequests(InitiativeId, Status)`, `ActualEntries(InitiativeId, IsUnmapped, WorkDate)`, `ActualEntries(IsUnmapped)`, `RateCards(Status, EffectiveStart)`, `AuditEvents(At)`, `AuditEvents(Action)`.
- **HTTP hardening** – every response carries `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy`, `Permissions-Policy` and a `Content-Security-Policy` that only allows same-origin assets (all JS/CSS is served from `wwwroot/lib`; the policy allows form posts to `login.microsoftonline.com` for Entra sign-in). HSTS and the generic error page are enabled outside Development. 403/404/413 responses re-execute to `/Home/Status` for a friendly page while preserving the status code.
- **Uploads** – actuals imports are capped at 10 MB by a controller check that rejects oversize files with a message and no DB writes; the endpoint's `[RequestSizeLimit]` transport cap sits at 12 MB so the friendly message is reachable rather than a connection reset.
- **Health** – `/health` (anonymous) runs an EF Core connectivity check; use it for load-balancer probes.
- **Data Protection keys** – the keys that encrypt auth/antiforgery/TempData cookies are persisted in the `DataProtectionKeys` table (`AddDataProtection().PersistKeysToDbContext`) so every instance and revision shares one key ring. When `DataProtection:KmsKeyName` is set, `Infrastructure/DataProtection/KmsXmlEncryptor.cs` wraps each key with Cloud KMS before it is stored (and unwraps on load); the runtime identity needs `roles/cloudkms.cryptoKeyEncrypterDecrypter` on that key. Keys written before KMS was enabled stay readable (unwrapped) until they expire; delete their rows to force a fresh wrapped key (signs everyone out once).
- **Observability (OpenTelemetry)** – `Web/Telemetry/TelemetryExtensions.cs` registers traces for incoming requests (ASP.NET Core, `/health` excluded), outgoing `HttpClient` calls and Npgsql database commands, plus metrics for ASP.NET Core, `HttpClient`, the .NET runtime and Npgsql. Application-level telemetry lives in `Application/AppTelemetry.cs` (source/meter `InitiativeScoping`): an `actuals.import` span with source/row counts, and counters `initiative_scoping.actuals.imports`, `initiative_scoping.actuals.records` (by outcome), `initiative_scoping.baselines.captured` (activation/rebaseline) and `initiative_scoping.initiatives.status_changes`. Serilog console lines carry `trace=`/`span=` so logs correlate with traces. Export is OTLP/gRPC and only happens when `OTEL_EXPORTER_OTLP_ENDPOINT` (or `OpenTelemetry:Otlp:Endpoint`) is set — locally, e.g. `docker run -p 4317:4317 -p 16686:16686 jaegertracing/all-in-one` then `OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317 dotnet run`. On Cloud Run the Terraform stack runs the Google-Built OpenTelemetry Collector as a sidecar that forwards to Cloud Trace / Cloud Monitoring (see `deploy/gcp/README.md`).
- **Tests** – `dotnet test` runs domain unit tests and integration tests (in-process TestServer + throwaway SQLite DB per factory). `HardeningTests` cover headers, friendly error pages, upload limits and a 60-initiative portfolio load. See `HowTo.md` for day-to-day walkthroughs.
