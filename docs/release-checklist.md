# Release checklist

Run this checklist from a clean clone on a Windows PC or through the pinned GitHub Actions workflows. Never place a
password in a tracked publish profile or release artifact.

## Repository settings

These settings live on GitHub and cannot be enforced by repository files:

- Enable private vulnerability reporting, Dependabot alerts and secret scanning with push protection when available.
- Protect `main`. Require a pull request, block force pushes and deletion, and require the `test` and `security` jobs.
- Restrict release creation and tag deletion to the repository owner.

## Before the release pull request

- [ ] Update `Directory.Build.props` and `CHANGELOG.md` to the intended version.
- [ ] Replace the changelog's `Unreleased` marker with the release date.
- [ ] Confirm `ROADMAP.md` describes the current milestone and blockers.
- [ ] Confirm no production credentials or patient data are present.
- [ ] Run `dotnet restore`, `dotnet build --configuration Release` and `dotnet test --configuration Release`.
- [ ] Confirm the CI `test`, `security` and `package` jobs pass.
- [ ] Download the package artifact and verify `SHA256SUMS`.
- [ ] Review the web, CLI and ops ZIP contents. Confirm `web.config`, `LICENSE`, deployment files and datasets are present.

## Tag and publish

Create the tag only from the reviewed release commit. A signed tag is preferred when GPG signing is configured.

```powershell
git tag -s v0.1.0 -m "SPL Redline v0.1.0"
git push origin v0.1.0
```

The release workflow reruns tests and security checks, verifies that the tag matches `VersionPrefix`, and creates a
GitHub Release with versioned ZIP files and SHA-256 checksums.

## Deployment evidence

- [ ] Record the release URL, tag and full commit SHA.
- [ ] Record the SHA-256 of the deployed web, CLI and ops ZIP files.
- [ ] Retain this release and the previous known-good release outside ephemeral CI artifact storage.
- [ ] Complete `deploy/DEPLOYMENT-INPUTS.md` with nonsecret values and secret-store references.
- [ ] Complete `deploy/REHEARSAL.md` before the first controlled deployment.
- [ ] Record the database backup, migration output, smoke results, rollback owner and observation window.
