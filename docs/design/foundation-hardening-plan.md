# SCORM Factory Foundation Hardening Plan

## Status and approval boundary

**Approved 2026-12-05.** Implementation proceeds one phase and one pull request at a time, with approval required before each subsequent phase.

## Baseline before Foundation Hardening

- `ScormFactory.Core` owns file-based project parsing, validation, atomic/conflict-aware saves, the shared preview/export rendering pipeline, SCORM 1.2 packaging, and template-library discovery. The MAUI app owns project/workspace interaction and stores recent projects, bookmarks, and workspace preferences in local `settings.json`.
- The versioned `TemplateLibrary` scanner accepts the configured folder itself as a library root or a parent containing a `TemplateLibrary` child. It supports explicit rescans, and `GetCatalogueJsonAsync` already filters for enabled templates, passing fixtures, and current recorded browser evidence.
- Project schema versions `1.0` and `1.1` are supported. The workspace retains the last valid page JSON; saving is blocked while an open page has invalid JSON. At the start of Phase 2, Save/Discard/Cancel guards covered new/open/close-project, exit-menu, and dirty document-tab close actions; failed project saves returned a blocking result.
- Template-root settings currently come from packaged `Resources/Raw/templatesettings.json`. README instructions explicitly say to edit it and rebuild. Application settings have no template-root field, and the current UI has no settings or library-reload command.
- The catalogue currently exports `formatVersion`, a snapshot fingerprint, and eligible template ID/version/name/description/schema/dependency identities. It does not include usage guidance, example content, dependency schemas/examples, or project-envelope/schema guidance needed by an external generator.
- Before Phase 2, the Windows native title-bar close was documented as not intercepted. The MAUI app targets Windows and Mac Catalyst; Windows is the primary target.

### Baseline checks (before implementation)

- `dotnet test tests/ScormFactory.Core.Tests/ScormFactory.Core.Tests.csproj`: **passed, 132/132**.
- `node --test tests/*.test.mjs`: **passed, 9/9**.
- `dotnet test ScormFactory.slnx --no-restore`: **blocked before tests** with `NETSDK1147`; the installed SDK requests unavailable MAUI `maui-tizen` and `wasm-tools` workloads while evaluating the app target. This is an environment/build limitation, not a Core or JavaScript test failure.
- Windows application build and smoke tests cannot be run in this Linux environment and remain manual Windows verification.

## Conflicts and implementation decisions

1. **Template folder semantics:** Existing instructions configure a parent folder that contains legacy HTML templates and may contain `TemplateLibrary/`; the scanner also accepts a direct library root. The settings UI should retain both supported forms. Legacy projects continue to resolve their HTML files from the selected root/parent when present, or from the packaged legacy-template location otherwise. Validation must scan a candidate library before committing the new setting; an invalid candidate must not replace the saved or active configuration. On Mac Catalyst, any chosen path also needs valid user-selected folder authorization; this plan does not expand unrelated Mac Catalyst behavior.
2. **Application vs project settings:** The root belongs in the existing local application settings store, not project JSON. Existing settings without the new optional field must continue loading and use the packaged per-platform setting as a migration fallback.
3. **Close interception:** Windows uses the cancellable WinUI `AppWindow.Closing` event. The handler cancels the immediate close before awaiting the shared Save/Discard/Cancel workflow, then closes the native window only after approval. Mac Catalyst native window-close interception remains out of scope; use **File > Exit** for the protected exit flow there. The user reported a successful Phase 2 smoke test; individual close scenarios were not specified.
4. **Catalogue completeness:** The contract was extended additively with project guidance, examples and component schemas. Validation records are author-recorded evidence, not independent certification. Application settings and library file locations are not exported; library-authored descriptions, schemas and examples are included verbatim and must not contain secrets or private paths.
5. **Desktop verification:** The user reported successful Phase 1 and 2 smoke tests and approved Phase 3 after smoke testing. Platform versions and individual results were not supplied; detailed checklist scenarios remain unverified. A Linux test run cannot establish desktop behavior.

## Phase 4 regression status

- Core and JavaScript suites exercise legacy and versioned projects, all five templates, preview/export
  parity, catalogue eligibility and SCORM 1.2 packaging. See the Phase 4 PR for current test results.
- The Windows build and detailed desktop checks cannot be reproduced in this Linux environment.
  The user's smoke-test reports are recorded above without inferring which scenarios were exercised.
- Mac Catalyst native window close is not guarded; use **File > Exit**. Mac Catalyst desktop verification
  and the unchecked scenarios in `scorm-ide-manual-smoke-test.md` remain outstanding.
- The earlier attempt to update `scorm-ide-implementation-plan.md` was denied; historical statements in
  that file about native close may be outdated. This plan and the smoke-test checklist describe current behavior.

## Phased implementation

### Phase 1 — Template Library Configuration

- Add an optional template-root preference to `ApplicationSettings` and preserve old-settings loading through the existing packaged setting fallback.
- Expose the active location, folder selection, candidate-structure validation, persistence, and explicit reload in application settings UI.
- Build and scan a candidate library before changing the active library or persisted path; preserve the previous setting/library on selection, validation, or persistence failure. Reuse the existing folder-picker/access services and `TemplateLibrary.ReloadAsync`/snapshot validation.
- Add focused tests for settings round-trip/default migration, invalid/unavailable roots, direct and nested library roots, switching/reloading, and preservation of the old configuration on failure.
- Verify Core and JavaScript suites; run a Windows app build if an equipped Windows environment is available.

### Phase 2 — Unsaved Changes Protection

- Route new/open/close-project, File > Exit, document-tab close, and native Windows close through one Save/Discard/Cancel decision path.
- Intercept the Windows title-bar close with WinUI `AppWindow.Closing`; document File > Exit as the safe alternative for Mac Catalyst.
- Ensure Cancel blocks the operation and a failed or invalid-JSON save blocks it. Preserve atomic saves, external-file-change detection, last-valid JSON behavior, and the existing buffer/preview behavior.
- Add focused automated coverage for dirty-state decisions and failed-save/invalid-JSON blocking, reusing or extracting testable workspace-level behavior rather than adding UI-only test infrastructure unnecessarily.
- Windows smoke-test title-bar close for Save, Discard, Cancel, and failed saves. If the native lifecycle cannot safely intercept close, record the limitation and request approval for the fallback before claiming completion.

### Phase 3 — AI-Ready Catalogue Export

- Expose the existing `TemplateLibrary.GetCatalogueJsonAsync` through an application command and let the user choose a JSON export destination; report the number of included templates.
- Add compatible catalogue fields for supported project schema versions/shape, examples, usage guidance when present, and the schema/example material for required dependencies. Keep exact template IDs and versions; include only currently eligible templates.
- Keep evidence provenance explicit, and test that disabled, fixture-failing, stale-evidence, and invalid packages are excluded. Test export content for valid examples, required schemas, backward compatibility, and absence of absolute paths or unrelated settings.
- Verify Core and JavaScript suites and manually inspect an export generated from the app on Windows.

### Phase 4 — Final Regression and Documentation

- Run the complete available Core and JavaScript suites after all phases; add or extend regression coverage for legacy `1.0` and structured `1.1` projects, preview/rendering, and SCORM 1.2 packaging.
- Update README, architecture/design documentation, and the desktop smoke-test checklist to describe the actual settings, reload, close-protection, catalogue contract, and known limitations.
- Perform Windows build and smoke tests for library switching/reload, unsaved-change workflows, catalogue export, existing five templates, preview, generation, and SCORM ZIP output. Record manual checks that could not be run; do not infer Windows success from Linux Core tests.
- Keep the implementation within the existing MAUI/Core architecture, file-based persistence, shared rendering pipeline, five-template library, and SCORM 1.2 behavior. No database or out-of-scope product features.

## Approval gates and pull requests

Approve this plan before Phase 1. Submit each phase as an independently reviewable pull request, then wait for approval before starting the next phase. Any acceptance criterion that cannot be met within the existing supported platform lifecycle must be surfaced for a decision rather than silently weakened.
