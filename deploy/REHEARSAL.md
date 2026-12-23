# IIS deployment rehearsal record

Copy this file for each rehearsal. Use synthetic data only. Attach command output and screenshots without credentials.

## Target

- Date:
- Operator:
- Rollback owner:
- Release tag and commit:
- Web ZIP SHA-256:
- CLI ZIP SHA-256:
- Ops ZIP SHA-256:
- Windows Server version:
- IIS and ASP.NET Core Hosting Bundle version:
- Hostname and certificate thumbprint/expiry:
- SQL Server endpoint and version:
- Database backup identifier and restore location:
- Previous application artifact:

## Security preflight

- [ ] HTTPS certificate chains to a trusted root and matches the public hostname.
- [ ] Migration and runtime SQL connections use `Encrypt=True;TrustServerCertificate=False`.
- [ ] Migration and runtime identities are separate. The runtime identity is execute-only.
- [ ] Credentials were supplied through an approved secret channel and are absent from logs and process arguments.
- [ ] IIS configuration and the Data Protection key directory have the documented ACLs.
- [ ] The release ZIP hashes match `SHA256SUMS`.

## Clean installation

- [ ] Database migration completed without errors.
- [ ] IIS setup completed and can be rerun without changing unrelated sites or bindings.
- [ ] `deploy/Test-SplRedline.ps1` passed.
- [ ] A user signed in and read a label.
- [ ] Author, reviewer and QA users completed a signed workflow.
- [ ] The audit page contains every expected event and signature hash.
- [ ] The app pool was recycled and the existing session remained valid.
- [ ] A direct table `SELECT` and `INSERT` using the runtime login were refused.

## Upgrade and rollback

- [ ] A database backup and previous web artifact were captured before migration.
- [ ] The release was installed over the previous schema and the checks above passed.
- [ ] The previous database was restored and the previous web artifact redeployed.
- [ ] The previous version passed its smoke and workflow checks after rollback.
- [ ] The measured deployment and recovery times were recorded.

## Result

- Outcome: PASS / FAIL
- Deployment time:
- Recovery time:
- Evidence location:
- Open findings and owner:
- Approval to proceed to a controlled deployment:
