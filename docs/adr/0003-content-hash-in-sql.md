# 3. Signatures bind to a content hash computed in SQL

Status: accepted

## Context

A signature has to mean "this person approved this exact content". If the app computed the hash and passed it
in, a bug or a tampered request could sign content other than what is stored.

## Decision

`dbo.fn_LabelVersion_Hash` computes SHA-256 over the stored sections (section key, title and SPL XML in ordinal
order, UTF-8). Signing procs take the hash the user saw as `@ExpectedHash`, refuse with 50409 if it differs from
the stored content, and store the hash computed in SQL on the signature row. The C# `ContentHash` uses the same
encoding so pages can show and re-verify it.

Whether a reviewer must sign is decided at submit. The proc requires review when `fn_HighRiskChanged` finds a
changed high-risk section. The app can also flag dose-value changes it finds in the text diff, but it cannot
clear a requirement the proc has set.

## Consequences

- Every page re-checks each signature against the current hash and shows "Content changed after signing" on a
  mismatch.
- `MakeEffective` requires an Approved signature whose hash equals the current content.
- SQL and C# hashing must stay byte-identical; a test checks parity on four real label versions.
- A send back returns the change to Draft; resubmitting starts a new review round, and only signatures from
  that round count. Earlier signatures stay in the append-only ledger.
