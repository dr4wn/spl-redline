# 2. ASP.NET Core Identity with custom Dapper stores

Status: accepted

## Context

Sign-in, password hashing, lockout and the re-entered password at signing should use ASP.NET Core Identity
rather than hand-rolled code. The stock `Microsoft.AspNetCore.Identity.EntityFrameworkCore` stores query tables
directly, which conflicts with ADR 1.

Options considered:

- custom stores over procs
- EF Core Identity in a separate schema with a second login that has table rights there
- cookie auth with a hand-rolled password hash proc

## Decision

`DapperUserStore` implements `IUserPasswordStore`, `IUserSecurityStampStore`, `IUserLockoutStore` and
`IUserRoleStore` over `usp_User_*` and `usp_UserRole_*` procs. `AddIdentityCore<AppUser>` with
`RoleClaimsFactory` puts roles and the display name into the cookie. `AuthSetup.AddSplRedlineIdentity` is
shared by the web app, the CLI and the tests so password and lockout rules cannot drift.

## Consequences

- One login, one permission model; procs read role membership from the same tables Identity writes.
- Identity's `PasswordHasher`, lockout and security-stamp validation are used unchanged.
- The store is about 150 lines that EF would have provided. `AuthTests` covers sign-in, lockout,
  duplicate names and concurrency stamps.
- Users cannot be deleted because signatures reference them forever. The store treats an inactive account as
  missing, so it can neither sign in nor sign.
