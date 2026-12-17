# spl-redline

Label versioning and approval workflow for FDA Structured Product Labeling (SPL), built on public DailyMed data.

ASP.NET Core (.NET 10) Razor Pages and a JSON API over SQL Server stored procedures, ASP.NET Core Identity, xUnit with
Testcontainers and Playwright, deployed to IIS.

| | |
|---|---|
| ![Product list with 21 labels and their synthetic change counts](docs/screenshots/products.png) | ![Version history of the Keytruda label](docs/screenshots/product-history.png) |
| ![Simulated change, marked synthetic](docs/screenshots/synthetic-change.png) | ![Redline between two simulated changes](docs/screenshots/redline.png) |
| ![Audit trail with synthetic users marked](docs/screenshots/audit-trail.png) | ![User administration in dark mode](docs/screenshots/users-dark.png) |

## Run locally (macOS, Apple Silicon)

Needs .NET 10 SDK and a Docker runtime that can run amd64 images (Colima with `--vz-rosetta`, or Docker Desktop with Rosetta enabled).

```sh
cp .env.example .env            # fill in the passwords
docker compose up -d --wait     # SQL Server 2022 on 127.0.0.1:1433

set -a; . ./.env; set +a
export SPLREDLINE_ADMIN_CS="Server=127.0.0.1,1433;Database=splredline;User ID=sa;Password=$MSSQL_SA_PASSWORD;TrustServerCertificate=True"
export SPLREDLINE_APP_LOGIN=splredline_app
export SPLREDLINE_APP_CS="Server=127.0.0.1,1433;Database=splredline;User ID=splredline_app;Password=$SPLREDLINE_APP_PASSWORD;TrustServerCertificate=True"

dotnet run --project src/SplRedline.Cli -- migrate
dotnet run --project src/SplRedline.Cli -- import 43e2c8d1-3704-4323-bcaf-f582572b81f7
dotnet run --project src/SplRedline.Cli -- versions 43e2c8d1-3704-4323-bcaf-f582572b81f7

# demo users, password read from stdin
echo "$SPLREDLINE_DEMO_PASSWORD" | dotnet run --project src/SplRedline.Cli -- user add author "Ana Author" Author
echo "$SPLREDLINE_DEMO_PASSWORD" | dotnet run --project src/SplRedline.Cli -- user add reviewer "Rui Reviewer" Reviewer
echo "$SPLREDLINE_DEMO_PASSWORD" | dotnet run --project src/SplRedline.Cli -- user add qa "Quinn QA" QAApprover
echo "$SPLREDLINE_DEMO_PASSWORD" | dotnet run --project src/SplRedline.Cli -- user add admin "Ada Admin" Admin

export ConnectionStrings__App="$SPLREDLINE_APP_CS"
dotnet run --project src/SplRedline.Web --launch-profile http   # http://localhost:5143
```

Pages: product list, version history, rendered label (`/versions/{id}`), redline (`/compare?from=&to=`),
sign-in, section editor for drafts, audit trail (`/audit`, Admin or QA Approver), user administration
(`/admin/users`, Admin: create, grant and revoke roles, deactivate, unlock).
API (`/api/v1`, OpenAPI at `/openapi/v1.json`):

| | |
|---|---|
| read, public | `GET /products`, `/products/{setId}`, `/products/{setId}/versions`, `/versions/{id}`, `/versions/{id}/workflow`, `/diff?from=&to=` |
| session | `POST /session` `{userName, password}` sets the auth cookie, `DELETE /session` |
| change control | `POST /products/{setId}/changes`, `PUT /versions/{id}/sections/{sectionId}`, `POST /versions/{id}/submit`, `/review`, `/approve` (each `{password, expectedHash}`), `/send-back`, `/reject` (`{reason}`), `/effective` |
| audit | `GET /audit?before=&take=` (Admin or QA Approver) |

Writes run through the same procs as the pages, so roles, separation of duties and content-hash checks are identical.
Rule failures come back as problem details with 403, 404, 409 or 422; no sign-in gives 401, never a redirect.

## Change control

Draft → InReview → Approved → Effective, with send back, reject and withdraw. An Author starts a change from the
Effective label and edits sections as SPL XML; the author signs to submit, a Reviewer signs when the change touches a
high-risk section or a dose, a QA Approver signs approval and makes it Effective, superseding the old version.

Electronic signatures are modeled on 21 CFR Part 11; this is a portfolio project and not a validated or compliant system.

- signing re-enters the password; five failures lock the account for 15 minutes
- each signature stores name, meaning, time and the SHA-256 of the content; the hash is recomputed in SQL from the
  stored sections, and every view re-checks each signature against the current content
- the database enforces the rules: the app login has EXECUTE only, procs check role, status and content hash, the
  author cannot review or approve, and a reviewer of the change cannot approve it
- signatures and audit events live in append-only ledger tables
- users are deactivated, never deleted, so every signature keeps its signer; role changes, deactivation and unlocks
  are audited under the admin who made them, and an admin cannot remove their own Admin role or deactivate themselves
- a role change or deactivation rotates the user's security stamp, so open sessions pick it up within a minute

Not built: threaded review comments (send-back and reject reasons are the notes), adding or removing sections in a draft, forced password change at first sign-in.

## More data and a simulated review team

`reference/datasets.json` lists 21 public DailyMed labels in five sets (cardiovascular, diabetes, anti-infectives,
neuroscience, oncology-immunology), picked for long version histories; Keytruda has 105 versions, Humira 69. It ships
next to the CLI.

```sh
dotnet run --project src/SplRedline.Cli -- import-dataset all          # every archived version, about 5 minutes
dotnet run --project src/SplRedline.Cli -- simulate all --seed 7 --cycles 6
```

`simulate` creates 4 authors, 10 reviewers and 3 QA approvers (`sim-*`) and runs change cycles on every product in
parallel: edit, submit, review, send back with notes, reject, approve, make Effective. It also tries actions the rules
forbid (an author signing their own review, a reviewer approving) and fails if any of them succeeds. Every action goes
through the same procs as the web app; only the password ceremony is skipped. The same seed gives the same decisions.

Synthetic data is marked in the product: `AppUser.IsSynthetic` on the users, a Synthetic badge on their versions,
audit rows and accounts, a notice on each simulated change, and inserted text that reads "Synthetic edit by the
spl-redline simulator, not FDA labeling text". A simulated change that reaches Effective becomes the product's current
label; the real DailyMed versions stay in its history as Superseded. Use a separate database if that matters.

On the Mac dev box (SQL Server amd64 under Rosetta, so slow): 21 products and 720 real versions (up to 210 sections each), 120
changes and 998 workflow actions in 10 s, 42 forbidden actions refused, none allowed. Running it found a deadlock in
`usp_Draft_Create`: two drafts copying sections at once each scanned the other's uncommitted rows. Migration 0009 adds
the missing indexes and forces seeks for that copy; `WorkflowStore` also retries a deadlock victim up to three times,
safe because each proc is one transaction. The indexes took the 697 KB Keytruda label page from 170 to 52 ms and its
redline from 300 to 53 ms.

## Tests

`dotnet test` runs parser tests, SQL Server integration tests (Testcontainers) and browser tests (Playwright with
axe-core: WCAG 2.1 AA scan, 320 px reflow, keyboard skip link, author path in Chromium). The first run downloads
Chromium into the Playwright cache. With Colima, set `DOCKER_HOST=unix://$HOME/.colima/default/docker.sock` and
`TESTCONTAINERS_DOCKER_SOCKET_OVERRIDE=/var/run/docker.sock`.

## Deploy

IIS in-process hosting with Web Deploy; see [docs/deploy.md](docs/deploy.md). CI publishes the web app and the CLI as
an artifact on every push. `/health` checks the database connection as the app login.

## Decisions

- [1. Stored procedures, app login has EXECUTE only](docs/adr/0001-stored-procedures-execute-only.md)
- [2. ASP.NET Core Identity with custom Dapper stores](docs/adr/0002-identity-over-dapper-stores.md)
- [3. Signatures bind to a content hash computed in SQL](docs/adr/0003-content-hash-in-sql.md)
- [4. Server-rendered pages with no client script](docs/adr/0004-server-rendered-no-script.md)
