# Deploying SPL Redline to IIS

The web app is framework-dependent and runs in-process under IIS with ASP.NET Core Module V2. Releases use the
checksummed ZIP files produced by CI. There is no supported Web Deploy profile yet.

The first live deployment is blocked until the isolated rehearsal in `deploy/REHEARSAL.md` passes, including database
restore. SPL Redline is a portfolio project, not a validated or compliant system.

## Required release files

Download all files from the same GitHub Release:

- `spl-redline-VERSION-web.zip`
- `spl-redline-VERSION-cli.zip`
- `spl-redline-VERSION-ops.zip`
- `SHA256SUMS`

Verify every ZIP before opening or copying it. On a Windows PC, run the verifier from a trusted source checkout.
Supply the expected version without the tag's leading v, or the full commit SHA for a CI artifact.

```powershell
.\deploy\Test-SplRedlineBundles.ps1 -Directory C:\Downloads\release -Version 0.1.0 | Format-List
```

Proceed only if all three hashes are returned. Use only the three listed ZIPs. The checks detect differences from
the manifest and rely on a trusted source for the manifest itself. Record the tag, full commit SHA and hashes in
the rehearsal or deployment record.

## Inputs required before touching the server

Copy `deploy/DEPLOYMENT-INPUTS.md` for the target and complete its nonsecret fields. Record secret-store references,
never secret values, in the copy.

- Windows Server hostname and an approved maintenance window
- IIS and ASP.NET Core Hosting Bundle for .NET 10
- public application hostname and a matching certificate with private key in `LocalMachine\My`
- SQL Server DNS name, trusted certificate chain and database backup destination
- separate migration and runtime SQL identities
- approved secret-delivery method, deployment operator and rollback owner
- the current and previous known-good web and CLI bundles

Both SQL connection strings must use `Encrypt=True;TrustServerCertificate=False`. The SQL Server certificate must chain
to a trusted root and match the DNS name in `Server`. Do not use `sa` or `TrustServerCertificate=True` for deployment.

## One-time server preparation

Run these steps on the Windows Server from an elevated PowerShell session. Administrator approval is required. The
installer restarts only the SPL Redline app pool. Do not run `iisreset`, because it interrupts unrelated IIS sites and
can cut off remote web access. Confirm that Tailscale, Moonlight or another remote-access path does not depend on the
site before changing bindings or firewall rules.

1. Enable IIS and install the ASP.NET Core Hosting Bundle for .NET 10. Reboot only if the installer requires it and the
   remote-access owner approves the outage.
2. Install the hostname-valid HTTPS certificate in `Cert:\LocalMachine\My`.
3. Have a DBA create the database and a dedicated migration identity. The initial migration identity needs database
   DDL rights and, only while provisioning the runtime login, the approved server permission to create or alter that
   login. Revoke the server-level permission afterward.
4. Expand the CLI ZIP into a versioned staging directory. Supply secrets to the current PowerShell process from the
   approved secret store, not as literal values in shell history:

   ```powershell
   $env:SPLREDLINE_ADMIN_CS = '<migration connection from secret store; Encrypt=True;TrustServerCertificate=False>'
   $env:SPLREDLINE_APP_LOGIN = 'splredline_app'
   $env:SPLREDLINE_APP_PASSWORD = '<runtime password from secret store>'
   dotnet .\spl-redline.dll migrate
   ```

   For later upgrades, omit `SPLREDLINE_APP_LOGIN` and `SPLREDLINE_APP_PASSWORD` unless rotating the runtime login.
5. Expand the web ZIP into `C:\inetpub\spl-redline`. Confirm `SplRedline.Web.dll` and `web.config` are at the directory
   root.
6. Load the runtime connection string into a PowerShell variable from the secret store, then configure IIS:

   ```powershell
   $appCs = '<runtime connection from secret store; Encrypt=True;TrustServerCertificate=False>'
   .\deploy\Install-SplRedline.ps1 `
       -CertificateThumbprint '<thumbprint>' `
       -AppConnectionString $appCs `
       -HostName 'labels.example.com'
   ```

The installer verifies the certificate, private key, Hosting Bundle, .NET 10 runtime and SQL TLS flags. It creates or
updates the app pool, HTTPS SNI binding, site ACL, external DPAPI key directory and app-pool environment variables. It
does not print the connection string or pass it to `appcmd`.

If an operator preconfigures a custom app-pool identity, pass `-SkipAppPoolIdentityConfiguration` together with
`-AppPoolAclIdentity 'DOMAIN\account'`. The installer will preserve that identity while granting it the required site
and key-directory access. Use `-SkipAppPoolRestart` only when the caller will start or recycle the pool after finishing
its identity configuration.

`applicationHost.config` still contains the runtime connection string. This script does not encrypt that value. It is
protected by the file's Windows ACL unless the operator separately configures IIS configuration encryption. Restrict
and back up the file through normal IIS administration, and never include it in release artifacts or support bundles.

## First rehearsal

Use an isolated IIS and SQL Server environment with synthetic data.

1. Complete the clean installation above.
2. Run the public smoke test from a Windows PC that trusts the deployed certificate:

   ```powershell
   .\deploy\Test-SplRedline.ps1 -BaseUri 'https://labels.example.com'
   ```

3. Sign in and read a label. Complete one Author, Reviewer and QA approval path. Confirm the corresponding audit events
   and signature hashes.
4. Recycle the app pool and confirm the existing session remains valid because the DPAPI key ring is external.
5. Connect with the runtime SQL login and confirm direct table `SELECT` and `INSERT` fail while stored procedures work.
6. Rehearse an upgrade from the previous schema and application bundle.
7. Restore the previous database backup and previous application bundle. Repeat smoke, login and workflow checks.
8. Record all evidence in `deploy/REHEARSAL.md`. `/health` alone is not approval to deploy.

## Each upgrade

1. Confirm the release tag, CI results and hashes. Retain the previous artifact.
2. Announce the maintenance window. Capture and verify a restorable SQL backup.
3. Expand the new web ZIP to a separate staging directory and inspect it before cutover.
4. Stop only the `spl-redline` app pool.
5. Run the new CLI migration with the dedicated migration identity.
6. Rename the current site directory to a versioned backup and rename the staged directory to
   `C:\inetpub\spl-redline`. Do not delete the previous directory during the rollback window.
7. Rerun `Install-SplRedline.ps1` to verify ACLs, protected settings and the requested certificate binding, then start
   the app pool.
8. Run `Test-SplRedline.ps1`, then the authenticated workflow checks from the rehearsal record.
9. If any gate fails, stop the app pool and restore both the database backup and previous application directory. An app
   rollback alone is insufficient because migrations commit one script at a time.

## Expected checks

- `/health` returns `Healthy` only when the runtime login can execute `dbo.usp_Product_List`.
- HTTPS responses contain HSTS, CSP, `X-Content-Type-Options` and `Referrer-Policy`.
- `Server` and `X-Powered-By` are absent.
- Login, label reads, role enforcement, signatures and audit records work.
- Sessions survive an app-pool recycle.
- Database and application rollback recover the prior version.

## Status

The repository now contains the release workflow, installer hardening, smoke test and rehearsal record. They have not
yet run against a Windows Server. A live deployment remains blocked on target details, credentials, a verified backup
destination and a passing rehearsal.
