# LabelFlow

Label versioning and approval workflow for FDA Structured Product Labeling (SPL), built on public DailyMed data.

## Run locally (macOS, Apple Silicon)

Needs .NET 10 SDK and a Docker runtime that can run amd64 images (Colima with `--vz-rosetta`, or Docker Desktop with Rosetta enabled).

```sh
cp .env.example .env            # fill in both passwords
docker compose up -d --wait     # SQL Server 2022 on 127.0.0.1:1433

set -a; . ./.env; set +a
export LABELFLOW_ADMIN_CS="Server=127.0.0.1,1433;Database=labelflow;User ID=sa;Password=$MSSQL_SA_PASSWORD;TrustServerCertificate=True"
export LABELFLOW_APP_LOGIN=labelflow_app
export LABELFLOW_APP_CS="Server=127.0.0.1,1433;Database=labelflow;User ID=labelflow_app;Password=$LABELFLOW_APP_PASSWORD;TrustServerCertificate=True"

dotnet run --project src/LabelFlow.Cli -- migrate
dotnet run --project src/LabelFlow.Cli -- import 43e2c8d1-3704-4323-bcaf-f582572b81f7
dotnet run --project src/LabelFlow.Cli -- versions 43e2c8d1-3704-4323-bcaf-f582572b81f7
```

## Tests

`dotnet test` runs parser tests and SQL Server integration tests (Testcontainers). With Colima, set
`DOCKER_HOST=unix://$HOME/.colima/default/docker.sock` and `TESTCONTAINERS_DOCKER_SOCKET_OVERRIDE=/var/run/docker.sock`.
