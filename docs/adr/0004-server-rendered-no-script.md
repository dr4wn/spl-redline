# 4. Server-rendered pages with no client script

Status: accepted

## Context

The workflow pages hold signature forms. Script on those pages is the most likely path for a cross-site
scripting attack, and the label text itself is third-party XML from DailyMed.

## Decision

Razor Pages render everything on the server. The CSP is `default-src 'self'; frame-ancestors 'none';
base-uri 'none'; form-action 'self'`, with no inline script or style. SPL XML is rendered through
`SplHtml`, which emits only allow-listed tags, encodes all text and passes no attributes except row and column
spans. Fonts (Instrument Sans, IBM Plex Serif, JetBrains Mono, all OFL) are self-hosted so the CSP stays
`'self'`. Every form uses antiforgery tokens and every state change is POST with redirect-after-post.

## Consequences

- No client-side validation or live preview while editing XML; the server re-parses and reports errors.
- Disclosure and navigation use native `<details>` and anchors, which work without script and with
  the keyboard.
- `BrowserTests` runs axe (WCAG 2.1 AA) on public and signed-in pages, checks reflow at 320 px, and checks
  the skip link.
