# spl-redline

Label versioning and approval workflow for FDA Structured Product Labeling (SPL), built on public DailyMed data.

ASP.NET Core (.NET 10) Razor Pages and a JSON API over SQL Server stored procedures, ASP.NET Core Identity, xUnit with
Testcontainers and Playwright, deployed to IIS.

| | |
|---|---|
| ![Version history of a lisinopril label](docs/screenshots/product-history.png) | ![Draft change with its summary of changed sections](docs/screenshots/change-gist.png) |
| ![Redline of a draft against the Effective label](docs/screenshots/redline.png) | ![User administration in dark mode](docs/screenshots/users-dark.png) |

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

Not built: review comments, adding or removing sections in a draft, forced password change at first sign-in.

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
