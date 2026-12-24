# Changelog

All notable changes to SPL Redline are recorded here. The format follows Keep a Changelog, and versions follow Semantic
Versioning.

## [0.1.0] - Unreleased

### Added

- Closed change requests can be exported by an Admin or QA Approver as a versioned evidence ZIP containing canonical
  JSON, self-contained printable HTML and a SHA-256 manifest.
- `spl-redline evidence verify <bundle.zip>` verifies an evidence bundle offline, including its archive structure,
  manifest, content hashes, review-round flags and deterministic HTML rendering.
- DailyMed SPL import, version history, section rendering and redline comparison
- Draft, review, approval, effective, rejection, withdrawal and send-back workflows
- ASP.NET Core Identity with role enforcement, lockout and password re-entry for signatures
- SQL-computed content hashes, append-only audit records and execute-only application access
- Razor Pages UI, JSON APIs, workflow simulation and accessible browser coverage
- SQL Server migrations, IIS configuration, CI packaging and deployment documentation
- Deployment intake template for server values, recovery ownership and secret-store references
- Dependency auditing, secret scanning, Dependabot and checksummed release bundles

### Fixed

- The IIS installer now recognizes ASP.NET Core 10 when `dotnet --list-runtimes` returns multiple installed runtimes.
- IIS environment variables are committed only after all required attributes are populated and are not echoed to the
  deployment log.
- IIS site and certificate bindings use one `Microsoft.Web.Administration` commit, avoiding `New-Website` failures on
  Windows rehearsal hosts.
- The deployment smoke test now preserves HTTP error status and response bodies instead of masking them with a
  missing `Content` property error.

### Security

- Production cookies are secure, HTTP-only and SameSite Strict.
- Production responses use HSTS, a restrictive CSP, anti-framing and MIME-sniffing protection.
- Data Protection keys persist outside the release directory and use DPAPI on Windows.
- The readiness probe now exercises a required stored procedure through the runtime login.

Before tagging `v0.1.0`, replace `Unreleased` with the release date.
