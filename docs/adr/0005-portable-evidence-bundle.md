# 5. Portable evidence bundles are versioned snapshots, not authenticity proofs

Status: accepted

## Context

A closed change must be reviewable without a running SPL Redline deployment. The application already binds workflow
signatures to ordered section bytes, but earlier edits are not retained as full section snapshots and the audit API is
global and paginated. A checksum stored beside exported files cannot establish who created them.

## Decision

Format v1 exports one closed change and its recorded baseline through a role-checked stored procedure. The procedure
uses the execute-only application identity and a serializable read transaction. It returns complete target and baseline
sections, all signature rounds, transitions and audit events scoped by both entity type and label version ID.

The ZIP contains canonical JSON, deterministic script-free HTML generated from that JSON, and a SHA-256 manifest. The
offline verifier rejects unknown archive members and schema versions, reproduces the existing section hashes, derives
signature content matches and review-round membership, and regenerates the HTML.

## Consequences

- Admin or QA Approver access is required, and only closed changes can be exported.
- Historical signatures remain visible. Matching current content and belonging to the current review round are separate
  facts.
- Repeated exports are deterministic within the format and exporter version.
- Verification establishes internal consistency only. It does not prove database origin, audit completeness or signer
  identity because the manifest is unsigned and travels inside the archive.
- A future authenticity layer must sign or externally timestamp the manifest without changing v1 interpretation.
