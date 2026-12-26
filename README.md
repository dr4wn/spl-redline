# SPL Redline

Change control for FDA drug labels from DailyMed: version history, redlines, and a review and approval workflow with
e-signatures modeled on 21 CFR Part 11. Built with ASP.NET Core and SQL Server.

![Redline between two published Keytruda labels](docs/screenshots/redline.png)

## What it does

Sign in and open **Dashboard** (`/dashboard`) for team queues and the ten most recent workflow events.
Required reviews move to QA after a matching review in the current submission round. Changes without a
review requirement go directly to QA. Approved changes stay open until made effective.
Overdue includes every open stage after seven elapsed days from creation. Set `Dashboard__OverdueDays`
to 1–3650 days to change this display threshold. Run the CLI migration through `0011_dashboard.sql` before upgrading the web app.

- **Imports** every published version of a label from DailyMed and splits it into sections
- **Redlines** any two versions word by word, and flags edits to high-risk sections or dose values as needing a reviewer
- **Runs change control**: Draft → In review → Approved → Effective, with send back, reject and withdraw
- **Signs** each step with a re-entered password, bound to a SHA-256 of the content, and re-checked on every view
- **Audits** every action in append-only ledger tables
- **Exports evidence** for a closed change as canonical JSON, printable HTML, and SHA-256 checksums in a verifiable ZIP
- **Simulates** a 17-person review team to load-test the rules, with all of its output labeled synthetic

Signatures are modeled on 21 CFR Part 11. This is a portfolio project, not a validated or compliant system.

The feature MVP is complete. `v0.1.0` is waiting on the release baseline and an isolated IIS rehearsal. See the
[roadmap](ROADMAP.md), [release checklist](docs/release-checklist.md), [deployment runbook](docs/deploy.md) and
[security policy](SECURITY.md).

## Screenshots

The dashboard shows four synthetic changes. Two need review and two await QA approval. One change in each queue is overdue.

| Dashboard in light mode | Dashboard in dark mode |
|---|---|
| ![Light dashboard showing four open changes and recent activity](docs/screenshots/dashboard-light.png) | ![Dark dashboard showing the same review and approval queues with two overdue changes](docs/screenshots/dashboard-dark.png) |

| | |
|---|---|
| ![Product list](docs/screenshots/products.png) | ![Version history](docs/screenshots/product-history.png) |
| Products with live filter | Version history |
| ![Rendered label](docs/screenshots/label.png) | ![Redline in dark mode](docs/screenshots/redline-dark.png) |
| Rendered label, high-risk sections marked | Redline in dark mode |
| ![Simulated change](docs/screenshots/synthetic-change.png) | ![Audit trail](docs/screenshots/audit-trail.png) |
| Change made by the simulator | Audit trail |
| ![Change in review](docs/screenshots/approval.png) | |
| QA Approver signing a change | |

## How it is built

- **Web:** ASP.NET Core (.NET 10) Razor Pages and a JSON API at `/api/v1`, server-rendered, strict CSP
- **Data:** SQL Server 2022 with Dapper and DbUp. The app login can only execute stored procedures, which enforce
  roles, separation of duties and content hashes.
- **Auth:** ASP.NET Core Identity over custom Dapper stores, with lockout after five failed passwords
- **Tests:** 87 xUnit tests: parser and diff, evidence archives, SQL Server through Testcontainers, Playwright with axe for WCAG 2.1 AA
- **Deploy:** IIS in-process, see [docs/deploy.md](docs/deploy.md)

Design decisions are in [docs/adr](docs/adr). Release changes are recorded in [CHANGELOG.md](CHANGELOG.md).
The evidence bundle format and its verification limits are documented in [docs/evidence.md](docs/evidence.md).

## Run it

Needs the .NET 10 SDK and Docker. Copy `.env.example` to `.env` and set the three passwords.

<details>
<summary><b>macOS on Apple Silicon</b></summary>

SQL Server is amd64 only, so Docker must use Rosetta (`colima start --vm-type vz --vz-rosetta`, or Docker Desktop
with Rosetta turned on).

```sh
docker compose up -d --wait
set -a; . ./.env; set +a
export SPLREDLINE_ADMIN_CS="Server=127.0.0.1,1433;Database=splredline;User ID=sa;Password=$MSSQL_SA_PASSWORD;TrustServerCertificate=True"
export SPLREDLINE_APP_LOGIN=splredline_app
export SPLREDLINE_APP_CS="Server=127.0.0.1,1433;Database=splredline;User ID=splredline_app;Password=$SPLREDLINE_APP_PASSWORD;TrustServerCertificate=True"
cli() { dotnet run --project src/SplRedline.Cli -- "$@"; }

cli migrate
cli import-dataset all                      # 21 labels, about 5 minutes
echo "$SPLREDLINE_DEMO_PASSWORD" | cli user add author "Ana Author" Author
echo "$SPLREDLINE_DEMO_PASSWORD" | cli user add reviewer "Rui Reviewer" Reviewer
echo "$SPLREDLINE_DEMO_PASSWORD" | cli user add qa "Quinn QA" QAApprover
echo "$SPLREDLINE_DEMO_PASSWORD" | cli user add admin "Ada Admin" Admin

ConnectionStrings__App="$SPLREDLINE_APP_CS" dotnet run --project src/SplRedline.Web --launch-profile http
```

Tests with Colima: set `DOCKER_HOST=unix://$HOME/.colima/default/docker.sock` and
`TESTCONTAINERS_DOCKER_SOCKET_OVERRIDE=/var/run/docker.sock`, then `dotnet test -c Release`.
</details>

<details>
<summary><b>Windows (x64, Docker Desktop)</b></summary>

```powershell
docker compose up -d --wait
Get-Content .env | Where-Object { $_ -match '^\s*[^#\s][^=]*=' } | ForEach-Object {
    $n, $v = $_ -split '=', 2; Set-Item "env:$($n.Trim())" $v }
$env:SPLREDLINE_ADMIN_CS = "Server=127.0.0.1,1433;Database=splredline;User ID=sa;Password=$env:MSSQL_SA_PASSWORD;TrustServerCertificate=True"
$env:SPLREDLINE_APP_LOGIN = "splredline_app"
$env:SPLREDLINE_APP_CS = "Server=127.0.0.1,1433;Database=splredline;User ID=splredline_app;Password=$env:SPLREDLINE_APP_PASSWORD;TrustServerCertificate=True"

dotnet run --project src/SplRedline.Cli -- migrate
dotnet run --project src/SplRedline.Cli -- import-dataset all
@(("author","Ana Author","Author"), ("reviewer","Rui Reviewer","Reviewer"), ("qa","Quinn QA","QAApprover"), ("admin","Ada Admin","Admin")) |
    ForEach-Object { $env:SPLREDLINE_DEMO_PASSWORD | dotnet run --project src/SplRedline.Cli -- user add $_[0] $_[1] $_[2] }

$env:ConnectionStrings__App = $env:SPLREDLINE_APP_CS
dotnet run --project src/SplRedline.Web --launch-profile http
```

Tests: `dotnet test -c Release`.
</details>

Verify an exported evidence bundle without a database or network connection:

```powershell
dotnet .\spl-redline.dll evidence verify .\spl-redline-change-42-evidence.zip
```

Then open http://localhost:5143 and sign in as `author`, `reviewer`, `qa` or `admin` with the demo password.

## Simulator

`dotnet run --project src/SplRedline.Cli -- simulate all --seed 7` runs 4 authors, 10 reviewers and 3 QA approvers
through edit, review, send-back, reject and approval cycles on every product. It also attempts actions the rules
forbid and fails if any succeeds. Simulated changes can become a product's Effective label; the real versions stay in
its history.

On an Apple Silicon Mac (SQL Server under Rosetta): 998 workflow actions in 10 s, 42 forbidden actions refused, none
allowed. The run exposed a deadlock in draft creation, fixed with indexes in migration 0009, which also cut the
largest label page from 170 ms to 52 ms.



## License

[MIT](LICENSE)
