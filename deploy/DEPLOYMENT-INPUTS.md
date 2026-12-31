# SPL Redline deployment inputs

Copy this file for each isolated rehearsal or controlled deployment. Record nonsecret values and secret-store
references only. Never put passwords or connection strings in this file, Git, an issue, chat or a support bundle.

## Scope and ownership

- Environment: isolated rehearsal / controlled deployment
- Windows Server computer name and FQDN:
- Windows Server version and patch level:
- Approved maintenance window, including time zone:
- Elevated deployment operator:
- Rollback owner:
- Write-freeze and traffic-release owner:
- Remote-access dependency on IIS, the binding or a planned reboot: none / details

## IIS and HTTPS

- Public application DNS name:
- HTTPS port: 443 / other
- IIS site and application-pool name: `spl-redline` / other
- Site path: `C:\inetpub\spl-redline` / other
- Data Protection key path: `C:\inetpub\spl-redline-keys` / other
- Installed IIS version:
- Installed ASP.NET Core Hosting Bundle 10.x version:
- Certificate thumbprint in `Cert:\LocalMachine\My`:
- Certificate subject/SAN includes the application DNS name: yes / no
- Certificate has a private key and expires more than 14 days after deployment: yes / no
- Certificate chain is trusted from the server and smoke-test client: yes / no
- Existing HTTPS SNI binding and site-name conflict check: clear / details
- HTTP behavior: no listener / redirect URI (the smoke test expects HTTPS on the host and port in `BaseUri`; paths and queries may differ)

## SQL Server and recovery

- SQL Server DNS endpoint, including instance or port:
- Database name:
- SQL Server version:
- SQL certificate subject/SAN matches the DNS endpoint: yes / no
- SQL certificate chain is trusted by the server: yes / no
- Runtime login name:
- Runtime login provisioning: DBA preprovisioned / CLI initial provision / rotation
- SQL authentication enabled if the CLI provisions the runtime login: yes / not applicable
- Backup destination:
- Predeployment backup identifier:
- Last successful restore-test date and location:
- Approved recovery point and recovery-time objectives:
- Previous known-good database and application baseline, or empty-install reversal plan:

## Release identity

- Release tag:
- Full commit SHA:
- Web ZIP SHA-256:
- CLI ZIP SHA-256:
- Ops ZIP SHA-256:
- `SHA256SUMS` verified before extraction: yes / no
- Previous known-good web, CLI and ops bundles retained: yes / no / first install

## Secret-store references

Record only the vault, secret name or delivery owner. The operator resolves values directly into the deployment process.

- Approved secret-delivery method:
- Migration connection string reference (`SPLREDLINE_ADMIN_CS`):
- Execute-only runtime connection string reference (`SPLREDLINE_APP_CS` and IIS `ConnectionStrings__App`):
- Runtime password reference (`SPLREDLINE_APP_PASSWORD`, initial provisioning or rotation only):
- Synthetic Author password reference:
- Synthetic Reviewer password reference:
- Synthetic QA Approver password reference:

Both SQL connection strings must use `Encrypt=True;TrustServerCertificate=False`. The migration identity must not be
`sa`; the runtime identity must have execute-only application access. Keep credential rotation out of the application
cutover unless recovery of the server-level SQL login and matching IIS secret is explicitly rehearsed.

## Rehearsal fixtures and gates

- Approved synthetic label fixture:
- Synthetic Author username:
- Synthetic Reviewer username:
- Synthetic QA Approver username:
- Public smoke-test client:
- External traffic withholding method until acceptance passes:
- Evidence storage location:
- Go/no-go approver:
