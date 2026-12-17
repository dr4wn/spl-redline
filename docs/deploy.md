# Deploying to IIS

The app is framework-dependent and runs in-process under IIS (`web.config`, ASP.NET Core Module V2).
Steps run on the Windows server unless noted.

## Once per server

1. Enable IIS (Web Server role, or "Internet Information Services" in Windows Features) and the Web Management
   Service if you deploy with Web Deploy.
2. Install the ASP.NET Core Hosting Bundle for .NET 10 and Web Deploy 4, then run `iisreset`.
3. SQL Server 2022 reachable from the server. Migrate and create the app login from any machine with the CLI:

   ```powershell
   $env:SPLREDLINE_ADMIN_CS = "Server=SQLHOST;Database=splredline;User ID=sa;Password=...;TrustServerCertificate=True"
   $env:SPLREDLINE_APP_LOGIN = "splredline_app"; $env:SPLREDLINE_APP_PASSWORD = "..."
   dotnet run --project src/SplRedline.Cli -- migrate
   ```

4. Put a certificate in `LocalMachine\My` and run, as Administrator:

   ```powershell
   .\deploy\Install-SplRedline.ps1 -CertificateThumbprint <thumbprint> `
       -AppConnectionString "Server=SQLHOST;Database=splredline;User ID=splredline_app;Password=...;Encrypt=True"
   ```

   It creates the `spl-redline` app pool (no managed code, ApplicationPoolIdentity), the site with an HTTPS
   binding, and `C:\inetpub\spl-redline-keys` for the Data Protection key ring, readable only by the pool and
   administrators and encrypted with DPAPI. Connection string, environment and key path are set as app pool
   environment variables in `applicationHost.config`, outside the site folder.

## Each release

From a Windows machine with Web Deploy:

```powershell
dotnet publish src/SplRedline.Web -p:PublishProfile=IIS `
    -p:DeployHost=https://SERVER:8172/msdeploy.axd -p:DeployUser=USER -p:Password=...
```

Web Deploy takes the site offline (`app_offline.htm`) while copying, then removes it. Without Web Deploy, copy
the `web` folder from the CI artifact (`spl-redline-<sha>`) into `C:\inetpub\spl-redline`.

Run new migrations with the CLI from the same artifact before switching the site over.

## Check

- `https://SERVER/health` returns `Healthy` (it opens a connection and runs `SELECT 1` as the app login).
- Response headers: `Strict-Transport-Security`, `Content-Security-Policy`, no `Server` or `X-Powered-By`.
- Sign in, then recycle the app pool: the session survives because the key ring is on disk.

## Status

The install script and the Web Deploy profile have not been run against a server yet. The published output and
the health endpoint are tested in CI and locally.
