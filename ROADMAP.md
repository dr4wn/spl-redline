# SPL Redline roadmap

Last reviewed: 2026-12-23.

SPL Redline is a portfolio project that models FDA label change control. It is not a validated or compliant system.

## Current state

The feature MVP is complete:

- DailyMed SPL history import and section parsing
- label rendering and version redlines
- role-based draft, review, approval and effective workflows
- password re-entry for signatures bound to a content hash
- append-only audit records and user administration
- offline-verifiable evidence ZIPs with canonical JSON, printable HTML and SHA-256 manifests
- JSON APIs, a workflow simulator and accessible browser tests
- SQL Server migrations, an execute-only application login and IIS packaging

CI builds and tests the application on Linux with SQL Server in Testcontainers. It does not prove that IIS setup,
Windows certificate binding, production SQL TLS, backup restoration or an upgrade cutover works.

## Milestone R1: release and security baseline

Target: `v0.1.0`.

- [x] Keep the test and security jobs green on the release commit.
- [x] Fail restore on known NuGet vulnerabilities, including transitive dependencies.
- [x] Scan full Git history for committed secrets.
- [x] Pin every GitHub Action to an immutable commit and enable Dependabot updates.
- [x] Define versioned web and CLI ZIP releases with SHA-256 checksums.
- [x] Add release notes, an MIT license file and a private vulnerability-reporting path.
- [x] Protect `main` and require the test and security jobs before merge.
- [ ] Retain the release artifact and the previous known-good artifact outside ephemeral CI storage.

Exit criterion: the reviewed `v0.1.0` tag produces a GitHub Release whose checksums verify and whose contents match the
tested commit.

## Milestone R2: first IIS rehearsal

Run on an isolated Windows Server and SQL Server environment with synthetic data only.

- [ ] Record the target host, IIS and Hosting Bundle versions, hostname, certificate thumbprint and SQL endpoint.
- [ ] Use a hostname-valid HTTPS certificate and validated SQL TLS for migration and runtime connections.
- [ ] Use separate migration and execute-only runtime SQL identities. Do not deploy with `sa`.
- [ ] Back up the database and retain the previous application artifact before migration.
- [ ] Rehearse a clean install and an upgrade from the previous schema.
- [ ] Verify login, label reads, a role-gated signed workflow, its audit event and session survival after app-pool recycle.
- [ ] Restore both the previous database and application artifact, then repeat the smoke checks.
- [ ] Complete `deploy/REHEARSAL.md` with evidence and an operator and rollback owner.

Exit criterion: every rehearsal check passes twice, including rollback. `/health` alone is not sufficient.

## Milestone R3: first controlled deployment

Blocked until R1 and R2 are complete and a deployment owner supplies the production hostname, certificates, SQL trust
chain, credentials, backup destination, monitoring destination and recovery owner.

- [ ] Approve a maintenance window and notify affected users.
- [ ] Verify a fresh database backup before applying migrations.
- [ ] Deploy the exact rehearsed artifact by checksum.
- [ ] Run automated and manual smoke checks and record the release evidence.
- [ ] Monitor application, IIS and SQL errors through the agreed observation window.
- [ ] Close the release only after the rollback window expires.

## Later work

- Automated backup-restore drills and recovery-time measurements
- Windows/IIS integration tests on a self-hosted or disposable runner
- Centralized operational logs and alerts with documented retention
- Additional SPL datasets and performance baselines
- Formal validation only if the project scope changes beyond a portfolio demonstration
