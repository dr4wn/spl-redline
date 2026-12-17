# 1. Data access through stored procedures, app login has EXECUTE only

Status: accepted

## Context

Label content, signatures and audit events must not change outside the workflow rules. If the web app's SQL login
can read and write tables, any bug or injected query in the app can bypass those rules.

## Decision

All data access goes through `dbo.usp_*` procedures called with Dapper. The app login is in role `app_executor`,
which holds `GRANT EXECUTE ON SCHEMA::dbo` and nothing else. Migrations (DbUp) run under a separate admin
connection from the CLI, never from the web app.

## Consequences

- Workflow rules (role, status, content hash, separation of duties) are checked inside the procs, so the API,
  the pages and the CLI cannot disagree.
- `ImportIntegrationTests` asserts that a direct `SELECT` or `INSERT` from the app login fails with error 229.
- Every new query needs a proc and a migration, which is slower than writing SQL inline.
- ASP.NET Core Identity's stock EF Core stores need table access, which leads to ADR 2.
