# Change-control evidence bundles

An Admin or QA Approver can download an evidence ZIP from a closed Effective, Superseded or Rejected change. The
application reads the recorded baseline, target sections, signatures, transitions and version-scoped audit events in
one serializable transaction through the execute-only runtime SQL identity.

The export does not modify the workflow, signatures or audit ledger.

## Format v1

Each ZIP contains exactly three UTF-8 files:

- `evidence.json`: the canonical machine-readable snapshot
- `evidence.html`: a self-contained, script-free printable rendering and redline generated from that JSON
- `SHA256SUMS`: SHA-256 digests for the JSON and HTML payloads

The JSON records the product and change metadata, complete baseline and target section bytes, stored and calculated
content hashes, all signature rounds, workflow transitions and every audit event whose entity type and ID identify the
target label version. Synthetic actors and changes remain marked.

Historical signatures are not discarded. `matchesTargetContent` says whether a signature hash matches the exported
target bytes. `isCurrentReviewRound` separately says whether it belongs to the round started by the latest `Authored`
signature. This distinction matters when a change is sent back and resubmitted without another content edit.

ZIP entry timestamps are fixed and JSON properties, arrays and timestamps have deterministic ordering and formatting.
Repeated exports of the same closed change with the same application version therefore produce the same bytes.

## Offline verification

The published CLI needs no connection string or network access:

```text
spl-redline evidence verify spl-redline-change-42-evidence.zip
```

The command exits `0` only when all of these checks pass:

- the archive has the exact v1 file set and stays within the safety limits
- both payload digests match `SHA256SUMS`
- `evidence.json` uses the canonical supported schema
- baseline and target sections reproduce their recorded content hashes
- signature content-match and review-round flags can be independently reproduced
- final Effective or Superseded changes have the applicable authored, reviewer when required, and approval signatures
- `evidence.html` is the deterministic rendering of `evidence.json`

## Trust boundary

Successful verification establishes archive integrity and internal content-hash agreement only. The manifest is stored
inside the same unsigned ZIP, so someone who replaces the records can also generate new checksums. The bundle does not
independently prove database origin, signer identity or audit completeness and does not make SPL Redline a validated or
Part 11-compliant system.

Establishing external provenance would require a separately trusted signature or timestamp over the manifest plus
documented identity, key-management, retention and validation procedures.
