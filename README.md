# spl-redline

Label versioning and approval workflow for FDA Structured Product Labeling (SPL), built on public DailyMed data.

## Run locally (macOS, Apple Silicon)

Needs .NET 10 SDK and a Docker runtime that can run amd64 images (Colima with `--vz-rosetta`, or Docker Desktop with Rosetta enabled).

```sh
cp .env.example .env            # fill in both passwords
docker compose up -d --wait     # SQL Server 2022 on 127.0.0.1:1433

set -a; . ./.env; set +a
export SPLREDLINE_ADMIN_CS="Server=127.0.0.1,1433;Database=splredline;User ID=sa;Password=$MSSQL_SA_PASSWORD;TrustServerCertificate=True"
export SPLREDLINE_APP_LOGIN=splredline_app
export SPLREDLINE_APP_CS="Server=127.0.0.1,1433;Database=splredline;User ID=splredline_app;Password=$SPLREDLINE_APP_PASSWORD;TrustServerCertificate=True"

dotnet run --project src/SplRedline.Cli -- migrate
dotnet run --project src/SplRedline.Cli -- import 43e2c8d1-3704-4323-bcaf-f582572b81f7
dotnet run --project src/SplRedline.Cli -- versions 43e2c8d1-3704-4323-bcaf-f582572b81f7

export ConnectionStrings__App="$SPLREDLINE_APP_CS"
dotnet run --project src/SplRedline.Web --launch-profile http   # http://localhost:5143
```

Pages: product list, version history, rendered label (`/versions/{id}`), redline (`/compare?from=&to=`).
API: `/api/v1/products`, `/api/v1/products/{setId}/versions`, `/api/v1/versions/{id}`, `/api/v1/diff?from=&to=`; OpenAPI at `/openapi/v1.json`.

## Tests

`dotnet test` runs parser tests and SQL Server integration tests (Testcontainers). With Colima, set
`DOCKER_HOST=unix://$HOME/.colima/default/docker.sock` and `TESTCONTAINERS_DOCKER_SOCKET_OVERRIDE=/var/run/docker.sock`.
