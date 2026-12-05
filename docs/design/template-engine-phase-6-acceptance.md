# Template engine Phase 6 acceptance status

Updated: 2026-12-05

## Automated and local checks

- Core regression suite: 132 passed.
- JavaScript interaction/runtime suite: 9 passed.
- Chrome 158.0.8127.88: all 15 standard/minimal/extensive template fixtures loaded at 320, 768 and
  1280 pixels without horizontal overflow. Checks included headings, navigation, image loading and
  alternatives, accordion Enter operation, quiz validation/feedback, preview completion, and mock SCORM
  initialize/completion/commit/finish and quiz score calls.
- All five template fixtures, preview/export parity, generated course resources, ready-to-copy folder
  parity, and SCORM 1.2 ZIP packaging are covered by the Core tests.
- Quiz runtime tests cover SCORM score/status/commit/finish behavior, retries, session persistence,
  preview mode, and mixed informational/legacy pages.
- The application build was attempted on Linux but could not run because the required MAUI workloads
  (`maui-tizen` and `wasm-tools`) are not installed.

## User-reported acceptance

- The user reports that the Phase 5 Single Choice course was copied into the ready-to-copy installation
  and works in their Windows application.
- The user reports that import and testing in their LMS succeeded.
- The LMS name/version, test date, score view and completion evidence were not provided. These details
  are therefore recorded as user-reported success, not independently reproduced or fully documented
  LMS acceptance.

## Still outstanding

- Mac Catalyst build and IDE/WebView acceptance, including external-library reload, preview, export and
  SCORM ZIP workflows.
- Record the target LMS name/version and observed score/completion values if a complete acceptance
  record is required.

Use `scorm-ide-manual-smoke-test.md` for the remaining platform and release checks.
