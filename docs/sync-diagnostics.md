# Sync failure details

Keep the current recovery guidance prominent. Place a quiet **Technical details** disclosure beneath it in the import detail panel. Expanding it reveals the import ID, provider, stage, failure category and a selectable diagnostic transcript, with a **Copy details** action. Keep this inline so administrators can compare the technical cause with the suggested action without opening another dialog.

Use the existing surface, ink, divider and green tokens (`#ffffff`, `#273732`, `#e6eae4`, `#315c4b`) and existing Inter/Segoe UI typography. Reserve monospace for the transcript. Align text left, wrap long lines, and cap transcript height with internal scrolling. Keyboard focus remains visible; the disclosure announces its expanded state. Reuse system/light/dark styles.

```text
Failure description
Suggested recovery steps
[Technical details v]
  Import ID / provider / stage / category      [Copy details]
  Exception type, message, HTTP/socket codes and causes
  Stack trace
```

This adds one troubleshooting control to the existing workflow, without a new page or modal. The transcript is collapsed initially and resets when a different import is opened. Older imports explain that exception details were not captured and recommend retrying after upgrading.

Capture bounded, sanitized exception chains for new failures and write the same transcript to application logs with the import ID. Remove configured credentials, authorization values, URL credentials, query strings and fragments before persistence or logging. Do not collect request headers, request bodies, response bodies or exception `Data`. Stack traces contain method names without source file paths. Detailed transcripts are administrator-only, excluded from listing summaries, and expire with the existing sync history retention policy.
