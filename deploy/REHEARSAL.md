# IIS deployment rehearsal record

Use synthetic data only. Attach command output and screenshots without credentials.

## Target

- Date: 2026-12-24
- The operator used Windows integrated SQL administration and non-elevated IIS file deployment.
- Rollback owner: `dr4wn`
- Release tag and commit: no tag; `edc63ef51cddb4943229379bbd8661412925d891`
- Web ZIP SHA-256: `3E611A8109585044475A72F76BFC3AA8327C5CB37F2D3746029E4E36426014DB`
- CLI ZIP SHA-256: `A3265A636F9E687BC1D5BEC40F8C5D803E8D5E95A80C9FB72DB4CA6383CFF776`
- Ops ZIP SHA-256: `2F60A77C54003F7AB5BA3BB1448D78F7339A11ED043D75F9FCFCC90E29DB1899`
- Windows Server version: Windows 10 Pro 10.0.19045 isolated workstation rehearsal. Windows Server production parity is not tested.
- IIS and ASP.NET Core Hosting Bundle version: IIS 10.0; ASP.NET Core Runtime 10.0.16
- HTTPS hostname and certificate details are retained in local deployment evidence.
- Local SQL Server 16.0.4335.5
- Prior build `a4a95f9ea9a65332bb10971be5124441c59389cc` was built locally with SDK 10.0.405. IIS used the original CI ZIPs from run 51263691849 under `staging\ci-a4a95f9`.
- Prior web SHA-256 `E0EE01B73010F0437631456D7F5FEE307A56DBD415309FD2D7F81845D65A9BA3`
- Prior CLI SHA-256 `12D778B04C30648358BC1357ED97CFB83C8C7C2116B778864521F6CBEC4E16C9`
- Baseline database `spl_drill_a4a95f9` with migrations 0001 through 0009, three rehearsal accounts and 18 imported label versions.
- The SQL backup passed checksum verification. The backup identifier is retained locally. Windows denied direct file hashing.

## Security preflight

- [x] HTTPS certificate and hostname validation passed.
- [x] Baseline and upgrade migrations and IIS runtime used integrated authentication with `Encrypt=True;TrustServerCertificate=False`. The earlier installation used a certificate trust override for migration.
- [x] Separate migration and runtime identities. The migration operator had SQL sysadmin rights. Under SQL `EXECUTE AS LOGIN` for the IIS service account, direct zero-row SELECT and INSERT on dbo.Product each returned permission error 229 on the original, upgraded and restored databases. Application procedures worked.
- [x] Rehearsal accounts used Windows DPAPI. Evidence contains no passwords.
- [x] On 2026-12-24 the operator replaced the web tree after inherited write grants persisted on administrator-owned children. All 82 files matched the deployed ZIP. The protected root grants SYSTEM and Administrators full control, the named deployment owner Modify and the service account Read and Execute. All 106 descendants inherit this policy.
- [ ] Verify IIS configuration and key directory ACLs with an elevated account. The deployment parent still inherits broad Modify permissions. Keep it out of production pending review.
- [x] Both sets of web, CLI and ops ZIP hashes matched SHA256SUMS.

## Installation and session checks

- [x] Migration, HTTPS smoke, sign-in and label read passed.
- [x] Two applications of the installer web ACL helper produced identical security descriptors for all 107 live entries. HTTPS smoke passed and version 20 remained effective. Evidence in `web-acl-1224.json` has SHA-256 `83DDE7CD122D18EE36D82C44F6D72ECCA43384A3875CED3FDFC6D2E6CB768D2E`.
- [ ] Windows rejected the full installer preflight with `ScriptRequiresElevation`. Run `deploy/Test-SplRedlineInstaller.ps1` on this isolated site from an authorized elevated session. Supply the existing custom pool identity, skip identity configuration and retain the named deployment owner. Compare both passes and unrelated bindings before closing this gate.
- [x] Original workflow version 20 reached Effective. The earlier evidence collector failed after the first workflow reached Effective, so the retry created a second version.
- [x] Audit events 34-39 contain `DraftCreated`, `SectionEdited`, `Submitted`, `Reviewed`, `Approved` and `MadeEffective`; signatures 4-6 are Authored, Reviewed and Approved and match content hash `3D81130C95C5581FA35FF70CF9BBF6B81FCAC8AC2F89E9456D38D3475F8F9121`.
- [x] IIS in-process worker replacement via ANCM `app_offline.htm` changed the sole w3wp PID from 26896 to 4504. One QA login and the same cookie jar returned 200 with the same QA identity on /Audit before and after. Anonymous /api/v1/audit returned 401 both times. Direct IIS pool administration was unavailable.

## Upgrade and rollback

- [x] Restored the baseline into `spl_test_up9` with unique files. CHECKDB, label hashes, baseline sign-in and label read passed. Backed up the original database separately with CHECKSUM and preserved its web directory.
- [x] Upgraded to edc63ef and migration 0010 in 17.418 seconds through smoke and signed acceptance.
- [x] Starting 2026-12-24T08:58:09.8273262Z, took the drill app offline, restored the paired backup into `spl_test_back9`, ran CHECKDB, verified nine migrations and all 18 baseline content hashes, then redeployed the prior web build with its drill database setting.
- [x] Recovery took 16.212 seconds through HTTPS smoke, authenticated label read, Author submission, Reviewer signature, QA approval, effectivity and final smoke. The target was 60 minutes. Each drill database retained version 19 with three distinct matching signers and six audit events.
- [x] No baseline label versions were lost. The only new workflow on the upgraded copy was synthetic and remains in that database. The RPO 0 comparison covers the isolated baseline with no concurrent business writes.
- [x] An earlier swap left a worker serving the previous database. For the timed run, forced worker turnover after each swap and checked the effective version. Returned the original site to version 20 and rechecked smoke and its original signed hash.

## Result

**Workstation recovery drill passed. Controlled deployment remains NO-GO.** The deployment operator must verify the remaining permissions, confirm full installer idempotence and repeat acceptance on Windows Server with a tagged release. Approval remains with dr4wn.

Local evidence includes deployment-verification.json, workflow-rehearsal.json, recycle-drill.json, upgrade-20261224035738.json, rollback-20261224035738.json and rollback-timing-20261224035738.json. The timing record SHA-256 is `4F9C774D9F12F864F7CAB7060978F10B67074ECF222029DF80A4FA52C99F26DD`.
