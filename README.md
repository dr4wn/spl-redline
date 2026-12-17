# SPL Redline

Change control for FDA drug labels from DailyMed: version history, redlines, and a review and approval workflow with
e-signatures modeled on 21 CFR Part 11. Built with ASP.NET Core and SQL Server.

![Redline between two published Keytruda labels](docs/screenshots/redline.png)

## What it does

Every prescription drug sold in the US has a label, the prescribing information, that the manufacturer keeps
current with the FDA. Labels are published as Structured Product Labeling (SPL), an XML format, and DailyMed keeps
every published version. A labeling team needs to see what changed between two versions, propose its own changes, get
them reviewed and approved by the right people, and show afterwards who approved what and when.

SPL Redline does that over real, public DailyMed data:

- **Import.** The CLI downloads every archived version of a label from DailyMed, parses the SPL into sections keyed
  by their LOINC section codes, and stores each version with a SHA-256 of its content. `reference/datasets.json`
  lists 21 labels in five therapeutic sets; Keytruda alone has 105 published versions.
- **Read.** Each product has a version history with publish dates and content hashes. Each version renders as a
  readable label with a table of contents, built from an allow-list of SPL tags so third-party XML never reaches the
  page as markup.
- **Redline.** Any two versions compare section by section and word by word. Sections are matched by code, or by
  title when the code changed. The page counts modified, added and removed sections and flags what needs a reviewer:
  changes to high-risk sections (boxed warning, indications, dosage, dosage forms, contraindications, warnings,
  overdosage, package label) and any change to a dose or unit value, such as "400mg".
- **Change control.** An Author starts a change from the Effective label and edits sections as SPL XML. The change
  moves Draft → In review → Approved → Effective, with send back (with a note), reject and withdraw. Making a change
  Effective supersedes the previous version.
- **Signatures.** The author signs to submit, a Reviewer signs when the redline flags a high-risk or dose change, and
  a QA Approver signs approval. Each signature re-enters the password and records the signer, the meaning
  (Authored, Reviewed, Approved), the time and the content hash. Every page re-checks each signature against the
  current content, so an edit after signing shows that signature as no longer matching.
- **Audit trail.** Every import, edit, transition, signature and user change is written to an append-only ledger
  table and shown at `/audit` to Admins and QA Approvers.
- **User administration.** Admins create users, grant and revoke the four roles (Author, Reviewer, QA Approver,
  Admin), and deactivate and unlock accounts. Users are never deleted, so every signature keeps its signer.
- **JSON API.** `/api/v1` exposes the same reads and the full workflow, with an OpenAPI document.
- **Workflow simulator.** `spl-redline simulate` runs 17 synthetic users (4 authors, 10 reviewers, 3 QA approvers)
  through hundreds of review cycles to load-test the rules and the database. Everything it creates is labeled
  synthetic.

Electronic signatures are modeled on 21 CFR Part 11. This is a portfolio project, not a validated or compliant system.

## Screenshots

From a local run with the 21 reference labels imported and the simulator run once.

| | |
|---|---|
| ![Product list with live filter, synthetic Effective versions marked](docs/screenshots/products.png) | ![Keytruda version history with status, publish date and content hash](docs/screenshots/product-history.png) |
| Products: live filter, Effective version, version and synthetic change counts | Version history: status, publish and revision dates, SHA-256, a redline link per version |
| ![Keytruda label rendered with high-risk sections marked](docs/screenshots/label.png) | ![Redline in dark mode](docs/screenshots/redline-dark.png) |
| A published label rendered from SPL, high-risk sections marked | The redline above in dark mode |
| ![Simulated change with its synthetic notice](docs/screenshots/synthetic-change.png) | ![Audit trail with synthetic users marked](docs/screenshots/audit-trail.png) |
| A change made by the simulator, marked synthetic | Audit trail |

<img src="docs/screenshots/approval.png" alt="Change in review with the QA Approver signature form" width="49%">

A change in review as a QA Approver: signatures, history, sign approval, send back, reject

## How it is built

Three tiers: Razor Pages and a minimal API on ASP.NET Core (.NET 10), a core library, and SQL Server 2022, where the
business rules live in stored procedures.

```
src/SplRedline.Web    Razor Pages, /api/v1, Identity cookie auth, CSP, health check
src/SplRedline.Core   SPL parser and renderer, diff, Dapper data access, workflow, simulator, SQL migrations
src/SplRedline.Cli    migrate, import, import-dataset, simulate, user management
tests/                xUnit: parser and diff, SQL Server integration (Testcontainers), browser (Playwright, axe)
deploy/               IIS install script
```

- **Database.** Migrations in `src/SplRedline.Core/Sql` run through DbUp. The app's SQL login has EXECUTE on the
  stored procedures and no table rights, so role checks, separation of duties (an author cannot review or approve
  their own change, a reviewer of a change cannot approve it) and content-hash checks hold even if the web tier is
  bypassed. A test asserts that a direct table read fails.
- **Content hash.** Computed in SQL from the stored sections, so a signature binds to exactly what the database holds.
- **Identity.** ASP.NET Core Identity over custom Dapper stores that call the same procedures. Five failed passwords
  lock the account for 15 minutes. Role changes and deactivation rotate the security stamp, which open sessions pick
  up within a minute.
- **Front end.** Server-rendered, no inline script or style, CSP `default-src 'self'`, self-hosted fonts. The only
  script is a same-origin file that filters the product list as you type; the server applies the same filter without
  it.
- **Accessibility.** Browser tests run axe (WCAG 2.1 AA) in light and dark mode and check reflow at 320 px and the
  skip link.

## Build and run

You need the .NET 10 SDK and SQL Server 2022. `compose.yaml` runs SQL Server in a container on `127.0.0.1:1433`.
The tests start their own SQL Server through Testcontainers, so they need Docker too.

Copy `.env.example` to `.env` and set the three passwords. SQL Server requires upper case, lower case, a digit and a
symbol.

### macOS on Apple Silicon

SQL Server has no arm64 image, so Docker must run amd64 images through Rosetta: Colima started with
`colima start --vm-type vz --vz-rosetta`, or Docker Desktop with "Use Rosetta for x86_64/amd64 emulation" turned on.

```sh
brew install --cask dotnet-sdk          # or the installer from dot.net
cp .env.example .env                    # fill in the passwords
docker compose up -d --wait

set -a; . ./.env; set +a
export SPLREDLINE_ADMIN_CS="Server=127.0.0.1,1433;Database=splredline;User ID=sa;Password=$MSSQL_SA_PASSWORD;TrustServerCertificate=True"
export SPLREDLINE_APP_LOGIN=splredline_app
export SPLREDLINE_APP_CS="Server=127.0.0.1,1433;Database=splredline;User ID=splredline_app;Password=$SPLREDLINE_APP_PASSWORD;TrustServerCertificate=True"

dotnet build
dotnet run --project src/SplRedline.Cli -- migrate                  # creates the database and the app login
dotnet run --project src/SplRedline.Cli -- import-dataset all       # 21 labels, every version, about 5 minutes

# demo users, password read from stdin
echo "$SPLREDLINE_DEMO_PASSWORD" | dotnet run --project src/SplRedline.Cli -- user add author "Ana Author" Author
echo "$SPLREDLINE_DEMO_PASSWORD" | dotnet run --project src/SplRedline.Cli -- user add reviewer "Rui Reviewer" Reviewer
echo "$SPLREDLINE_DEMO_PASSWORD" | dotnet run --project src/SplRedline.Cli -- user add qa "Quinn QA" QAApprover
echo "$SPLREDLINE_DEMO_PASSWORD" | dotnet run --project src/SplRedline.Cli -- user add admin "Ada Admin" Admin

export ConnectionStrings__App="$SPLREDLINE_APP_CS"
dotnet run --project src/SplRedline.Web --launch-profile http       # http://localhost:5143
```

Tests, with Colima (Docker Desktop needs neither variable):

```sh
export DOCKER_HOST=unix://$HOME/.colima/default/docker.sock TESTCONTAINERS_DOCKER_SOCKET_OVERRIDE=/var/run/docker.sock
dotnet test -c Release
```

### Windows

An x64 PC with Docker Desktop (WSL 2 backend, Linux containers). In PowerShell, from the repository folder:

```powershell
winget install Microsoft.DotNet.SDK.10
Copy-Item .env.example .env              # fill in the passwords
docker compose up -d --wait

# load .env into this session
Get-Content .env | Where-Object { $_ -match '^\s*[^#\s][^=]*=' } | ForEach-Object {
    $name, $value = $_ -split '=', 2; Set-Item "env:$($name.Trim())" $value }
$env:SPLREDLINE_ADMIN_CS = "Server=127.0.0.1,1433;Database=splredline;User ID=sa;Password=$env:MSSQL_SA_PASSWORD;TrustServerCertificate=True"
$env:SPLREDLINE_APP_LOGIN = "splredline_app"
$env:SPLREDLINE_APP_CS = "Server=127.0.0.1,1433;Database=splredline;User ID=splredline_app;Password=$env:SPLREDLINE_APP_PASSWORD;TrustServerCertificate=True"

dotnet build
dotnet run --project src/SplRedline.Cli -- migrate
dotnet run --project src/SplRedline.Cli -- import-dataset all

$env:SPLREDLINE_DEMO_PASSWORD | dotnet run --project src/SplRedline.Cli -- user add author "Ana Author" Author
$env:SPLREDLINE_DEMO_PASSWORD | dotnet run --project src/SplRedline.Cli -- user add reviewer "Rui Reviewer" Reviewer
$env:SPLREDLINE_DEMO_PASSWORD | dotnet run --project src/SplRedline.Cli -- user add qa "Quinn QA" QAApprover
$env:SPLREDLINE_DEMO_PASSWORD | dotnet run --project src/SplRedline.Cli -- user add admin "Ada Admin" Admin

$env:ConnectionStrings__App = $env:SPLREDLINE_APP_CS
dotnet run --project src/SplRedline.Web --launch-profile http       # http://localhost:5143

dotnet test -c Release
```

Without Docker, a local SQL Server 2022 (Developer or Express) works for running the app: enable SQL Server
authentication and point the connection strings at it (`Server=localhost` or `Server=.\SQLEXPRESS`). The tests still
need Docker.

On either platform, the first test run downloads Chromium into the Playwright cache.

## Using it

Sign in as `author`, open a product and use **Start a label change** to copy the Effective label into a draft. Edit a
section, then **Sign and submit for review**. Sign in as `reviewer` if the redline asks for a reviewer, then as `qa`
to sign approval and **Make Effective**. The reviewer or QA approver can instead send the change back with a note or
reject it, and the author can withdraw a draft. `/audit` shows every step.

Pages: product list (`/`), version history (`/products/{setId}`), label (`/versions/{id}`), redline
(`/compare?from=&to=`), audit trail (`/audit`), users (`/admin/users`).

API (`/api/v1`, OpenAPI at `/openapi/v1.json`):

| Area | Endpoints |
|---|---|
| read, public | `GET /products`, `/products/{setId}`, `/products/{setId}/versions`, `/versions/{id}`, `/versions/{id}/workflow`, `/diff?from=&to=` |
| session | `POST /session` `{userName, password}` sets the auth cookie, `DELETE /session` |
| change control | `POST /products/{setId}/changes`, `PUT /versions/{id}/sections/{sectionId}`, `POST /versions/{id}/submit`, `/review`, `/approve` (each `{password, expectedHash}`), `/send-back`, `/reject` (`{reason}`), `/effective` |
| audit | `GET /audit?before=&take=` (Admin or QA Approver) |

Writes run through the same procedures as the pages. Rule failures come back as problem details with 403, 404, 409 or
422; a request without a session gets 401, never a redirect.

## Simulated review team

```sh
dotnet run --project src/SplRedline.Cli -- simulate all --seed 7 --cycles 6
```

`simulate` creates `sim-author-01..04`, `sim-reviewer-01..10` and `sim-qa-01..03`, then runs change cycles on every
product in parallel: edit, submit, review, send back with notes, reject, approve, make Effective. It also tries actions
the rules forbid, such as an author signing their own review or a reviewer approving, and exits with an error if any
of them succeeds. Every action goes through the same procedures as the web app; only the password prompt is skipped.
The same seed gives the same decisions.

Synthetic data is marked everywhere it appears: `AppUser.IsSynthetic` on the users, a synthetic badge on their
versions, audit rows and accounts, a notice on each simulated change, and inserted text that reads "Synthetic edit
by the spl-redline simulator, not FDA labeling text". A simulated change that reaches Effective becomes the product's
current label, and the real DailyMed versions stay in its history as Superseded. Use a separate database if that
matters.

Results on an Apple Silicon Mac, with SQL Server running amd64 under Rosetta (slower than native):

| Run | Result |
|---|---|
| import all 21 labels | 720 versions, up to 210 sections each, in 320 s |
| simulate, seed 7, 6 cycles | 120 changes and 998 workflow actions in 10 s; 42 forbidden actions refused, none allowed |
| Keytruda label page (697 KB) | 170 ms before migration 0009, 52 ms after |
| Keytruda redline | 300 ms before, 53 ms after |

The first simulator run found a deadlock in `usp_Draft_Create`: two drafts copying sections at once each scanned the
other's uncommitted rows. Migration 0009 adds the missing indexes and forces index seeks for that copy, and
`WorkflowStore` retries a deadlock victim up to three times, which is safe because each procedure is one transaction.

## Tests

`dotnet test -c Release` runs 83 tests: SPL parser and diff, SQL Server integration through Testcontainers (import,
workflow rules, signatures, API, user administration, the simulator, EXECUTE-only access), and browser tests in
Chromium (axe WCAG 2.1 AA in light and dark mode, 320 px reflow, skip link, the author path, theme toggle, live
filter with and without script). CI runs them on every push to main and every pull request.

## Deploy

IIS in-process hosting with Web Deploy, see [docs/deploy.md](docs/deploy.md). CI publishes the web app and the CLI
(with `reference/datasets.json`) as an artifact. `/health` checks the database connection as the app login.

Not built: threaded review comments (send-back and reject reasons are the notes), adding or removing sections in a
draft, forced password change at first sign-in.

## Decisions

- [1. Stored procedures, app login has EXECUTE only](docs/adr/0001-stored-procedures-execute-only.md)
- [2. ASP.NET Core Identity with custom Dapper stores](docs/adr/0002-identity-over-dapper-stores.md)
- [3. Signatures bind to a content hash computed in SQL](docs/adr/0003-content-hash-in-sql.md)
- [4. Server-rendered pages with no client script](docs/adr/0004-server-rendered-no-script.md)
