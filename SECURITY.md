# Security policy

SPL Redline is a portfolio project, not a validated or compliant production system.

## Supported versions

No public release is supported yet. Security fixes are applied to `main` while `v0.1.0` is prepared. After the first
release, only the latest minor release will receive security fixes.

## Reporting a vulnerability

Do not open a public issue with exploit details, credentials or sensitive data.

Use GitHub's private advisory form at
<https://github.com/dr4wn/spl-redline/security/advisories/new>. If private reporting is unavailable, contact the
repository owner through the private contact listed on <https://github.com/dr4wn>.

Include the affected commit or version, impact, reproduction steps and any suggested mitigation. Expect an initial
acknowledgement within three business days. No bounty or production service-level agreement is offered.

## Secrets

Never commit passwords, connection strings, certificate private keys, `.env` files, publish profiles containing
credentials or IIS configuration exports. Rotate a secret immediately if it appears in Git history. Removing it in a
later commit is not sufficient.
