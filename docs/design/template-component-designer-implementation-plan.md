# SCORM Factory Template & Component Designer — Implementation Plan

## Status and approval boundary

**Approved 2026-12-05.** This document records repository findings and the approved phased
implementation approach. Implement one phase per pull request and wait for approval before starting
each subsequent phase.

**Implementation update:** Phase 1 has been approved and its workspace/document foundation is
implemented. The user reports that the outstanding manual checks "seem fine"; specific platforms,
versions, and scenarios were not provided, so this is not recorded as detailed Windows or Mac Catalyst
acceptance. The authoring editor remains the built-in MAUI `Editor` with no syntax coloring. No
CodeMirror/Monaco dependency or Windows WebView prototype has been added; revisiting syntax highlighting
requires a separate verified editor-control evaluation.

The scope is authoring infrastructure for external packages, not production of the future library of
140 templates. Course Designer behavior, project schema versions 1.0 and 1.1, the existing renderer,
and SCORM 1.2 export remain regression constraints.

## 1. Current architecture assessment

### Application and workspace

- `ScormFactory.App` is a .NET MAUI desktop application targeting Windows and Mac Catalyst. Windows is
  the primary platform. `MainPage.xaml` currently provides the IDE shell: File/Edit/Project/View/Tools
  menus, a toolbar, a left project explorer and page list, document tabs, status indicators, a split
  JSON/preview area, and a WebView preview.
- The Course Designer's page JSON editor already has document tabs, line numbers, bounded undo/redo,
  search-next, validation feedback, dirty-state display, and Save/Discard/Cancel protection. It uses
  MAUI's plain `Editor`; there is no syntax coloring, general-purpose replace, multi-file document
  service, or reusable editor control. `WorkspaceState` is course-specific and owns a single current
  project and its page documents. Workspace layout preferences are persisted, but independent
  Template/Component workspace sessions do not yet exist.
- The app has an application settings store, project/file and folder-access helpers, a template library
  session, recent-project access, and an external preview browser action. Existing activity-bar entries
  and some Tools menu entries for Templates and Components are disabled placeholders.
- Unsaved course changes are kept in memory while the current project is open. The common
  Save/Discard/Cancel guard is already used for protected course operations. The proposed workspace
  switch should preserve each in-memory session rather than treating a workspace switch as closing a
  document. This is not a crash-recovery or cross-restart draft guarantee.

### Core services and package contracts

- `ScormFactory.Core` is UI-independent and owns file-based project parsing and validation, atomic and
  conflict-aware project saves, rendering, template-library discovery, course generation, and SCORM
  1.2 packaging. It already references Scriban, JSON Schema, and AngleSharp; the MAUI app references
  CommunityToolkit.Maui. There is no database or existing rich-text/code-editor dependency.
- Project schemas 1.0 and 1.1 are supported. Schema 1.0 retains the legacy HTML rendering contract;
  structured pages in 1.1 can pin an exact template version. Existing pages are not implicitly upgraded
  to a newer template version.
- The external file-based library uses `library.json` and
  `<kind-plural>/<id>/<exact-version>/metadata.json`. The supported package kinds are template,
  component, layout, theme, and runtime. Metadata format 1.0 is strict: unknown properties, invalid or
  case-colliding paths, path traversal, symbolic links, duplicate identities, missing files, and
  unresolved dependencies are rejected.
- Template format 1.0 declares `html`, `schema`, `thumbnail`, and `examples.standard/minimal/extensive/
  invalid`, with optional CSS and JS path arrays. Component format 1.0 declares `html`, `schema`,
  `example`, and optional CSS/JS arrays. Schemas use JSON Schema Draft 2020-12 with local-fragment
  references only. Dependencies are exact component identities; no ranges or implicit latest version
  are supported. `Samples/TemplateLibrary` is the concrete contract example.
- `TemplateLibrary` scans and fingerprints the library, reports package diagnostics, watches for file
  changes, and produces snapshots. `TemplateLibrarySession` supports candidate loading, validated
  switching, and reload. `VersionedTemplateRenderer` resolves dependencies, renders component/template
  Scriban, validates fixtures and output, and supplies assets. `CourseRenderService` is the common
  complete-course rendering path used by preview and export. The preview and exported pages must
  continue to agree; no second template language or competing renderer is proposed.
- Template catalogue eligibility is narrower than basic package validity. It requires an enabled
  template, valid dependencies and fixtures, valid generated output, and current author-recorded
  browser evidence. `validation.json` asserts browser checks against the fingerprint of the entire
  library snapshot. It is not independent certification; the fingerprint does not identify the renderer
  version. The authoring UI must preserve these meanings.
- Project and SCORM persistence already use file-based, atomic write patterns. `PathSafety` and library
  scanning enforce package-root constraints. Reuse these services rather than duplicating path or
  rendering logic in UI handlers.

### Baseline automated checks

- The initial `dotnet test tests/ScormFactory.Core.Tests/ScormFactory.Core.Tests.csproj --no-restore`
  command exited successfully but did **not** run tests because restored test dependencies were absent.
  It is not a valid pre-change baseline. After dependencies were restored during Phase 1 work, the Core
  suite ran and passed **148/148**, including the new Phase 1 tests; this is not a pre-change result.
- `node --test tests/*.test.mjs` passed: **9/9**.
- The solution-level MAUI build/test and Windows application smoke tests are platform/workload
  dependent. The Foundation Hardening plan records a prior solution run blocked by missing MAUI
  workloads (`NETSDK1147`) and Windows desktop testing unavailable on Linux. These do not replace the
  Core and JavaScript test baseline above.

## 2. Conflicts, gaps, and proposed resolutions

1. **Draft status is not a package metadata field.** Metadata format 1.0 strictly rejects unknown
   properties. Store editor lifecycle state in the authoring session/UI; do not add `draft`,
   `validationStatus`, or similar ad hoc metadata. A new package starts with `enabled: false`; enable
   is separate from validation.
2. **Template and component evidence differ.** Templates have four fixtures and a `validation.json`
   author assertion. Components have one example and no component-specific invalid fixture or evidence
   contract. Component validation can safely cover metadata, schema, example, Scriban compilation,
   dependency graph, resource collisions, and rendering through the existing pipeline. Independent
   browser/accessibility certification cannot be inferred. Add component evidence only through a
   separately reviewed, versioned contract change.
3. **Library-wide evidence invalidation is expensive.** The current evidence fingerprint covers the
   whole library. Publishing any package can therefore make evidence stale for unrelated templates,
   including all existing and future packages. A library-changing publish may require re-running or
   refreshing evidence for every enabled template before catalogue eligibility is restored. Do not
   silently weaken this rule. Consider a separately approved contract version using a dependency-closure
   fingerprint (including selected layout, theme, runtime, and renderer identity) as a future
   alternative; it is not part of this proposal's initial implementation.
4. **No archive import/export format is defined.** Package contracts define directory layout, not a zip
   wrapper. Define a narrow, documented archive format for importing/exporting one package, preserving
   the unchanged package contents and metadata. Reject unsupported entries and validate the extracted
   package before it can enter the active library. Never infer archive paths as trusted.
5. **Preview APIs currently render complete courses.** There is no separate component-only render
   pipeline. Add a Core authoring/preview service that builds a temporary in-memory or isolated
   file-based 1.1 course/package view and calls the existing renderer, or factors reusable rendering
   internals without creating a second rendering implementation. A component preview should use a
   compatible template where available and a restricted host for isolated rendering. Working changes
   must be staged outside the active library and source project; preview must not publish files.
6. **Draft packages are disabled and library selection requires a usable template.** New work must be
   authorable and previewable without making the draft discoverable by Course Designer or replacing the
   active library. Keep drafts in a separate app-managed staging area and render from a temporary
   candidate snapshot. A candidate that cannot satisfy the existing library's pinned layout/theme/
   runtime is not publishable.
7. **Component and project impact have different visibility.** Exact package dependencies are
   discoverable from library metadata. Project impact can only be reported for the open project and
   projects in known/recent locations that the application can access. Clearly label the scan scope;
   never claim a complete global project inventory.
8. **Scriban support and editor highlighting are not the same.** The editor must edit `.sbn` content,
   but Scriban highlighting should be added only using an existing maintained grammar/mode. Do not
   author a custom syntax-highlighting engine.

## 3. Proposed workspace architecture

Keep the current MAUI IDE shell and add a workspace selector/activity-bar navigation for Course,
Templates, and Components. Each workspace owns its explorer selection, open documents, active document,
dirty state, diagnostics, and preview state. Switching workspaces changes the explorer, commands, and
workspace content while leaving inactive workspace sessions alive. Switching must not save, discard, or
close another workspace's documents.

Introduce UI-independent workspace/document services in Core (or a small app-independent authoring
assembly only if Core's existing responsibilities become inappropriate). UI event handlers should
delegate package/document operations to these services. The services should provide explicit results
and errors for create, duplicate, version, edit, validate, import, export, publish, and enable actions.
No authoring logic that future AI tools need should live only in MAUI event handlers.

Preserve Course Designer and its current page editor behavior. Move common editor behavior behind a
shared document model/service and keep its course page JSON as one document provider; template and
component package files use a file-backed provider. Document identity should include canonical path,
workspace/package identity, encoding, last saved content/fingerprint, dirty state, diagnostics, and
undo/redo state. All package edits are drafts until explicitly published.

Reuse shared shell elements (menus, toolbar, tabs, status bar, activity bar, splitters, preview host)
where they fit. Add workspace-specific explorer panels and commands rather than mixing course pages with
library packages. Keep activity-bar and menu labels/status clear about active workspace and package
state.

## 4. Shared document editor infrastructure

### Document services and behaviors

Create a reusable document session for HTML, CSS, JavaScript, JSON, JSON Schema, Scriban, and plain
text, with:

- Multi-document tabs, active-document selection, dirty indicators, undo/redo, find and replace.
- Line numbers, editor language identification, validation diagnostics, and navigation to a file/line
  when the parser supplies a location.
- Atomic saves to package files. Detect external changes by comparing the opened version/fingerprint
  before save; offer reload/compare/keep-editing rather than silently overwriting. Handle encoding and
  newline style predictably.
- Save/Discard/Cancel when closing a dirty document, changing package, closing a workspace session, or
  exiting. Workspace switching alone preserves documents without prompting.
- JSON/JSON Schema and package validation diagnostics from Core; use existing parsers and render/fixture
  services where possible. Do not duplicate validation logic in the editor.
- Clear dirty state only after a successful save. Preserve existing file content if a save fails.

Use the existing project atomic-save/conflict patterns as prior art. Package-local operations should
validate canonical paths and stay under the draft or package root. The active library is never an editor
working directory.

### Editor control/library evaluation

Evaluate and prototype these options before taking a dependency:

| Option | Benefits | Tradeoffs |
|---|---|---|
| Current MAUI `Editor` | Already available; native control; no new package; user reports current editor checks seem fine | Plain text only; limited control over history, language services, and rich editing; no syntax highlighting |
| Monaco in a local MAUI WebView | Mature HTML/CSS/JavaScript/JSON editing, line numbers, history, search/replace, diagnostics APIs | Larger bundled assets and lifecycle; WebView/native bridge needs strict isolation; Scriban needs an existing grammar or plain-text fallback |
| CodeMirror 6 in a local MAUI WebView | Modular, smaller footprint, HTML/CSS/JavaScript/JSON support, line numbers, history and search extensions | More integration work than a native control; Scriban grammar availability must be verified; WebView/native bridge still needs isolation |

**Phase 1 decision:** keep document services independent of the control and use MAUI's built-in `Editor`
for the initial workspaces. This avoids a new editor dependency and preserves the current Course Designer
control. It does not provide syntax coloring. A CodeMirror 6 local-WebView prototype remains a future
evaluation, not a Phase 1 deliverable; do not claim HTML/CSS/JavaScript/JSON highlighting until it has
been implemented and verified on Windows. Do not write a custom highlighting engine.

## 5. Template and component exploration and management

### Explorers

Template Explorer lists each exact `(id, version)` separately and displays name, category, version,
description, enabled state, and lifecycle/validation state. Provide text search and filters for category,
enabled/disabled, and validation status. Component Explorer lists exact component identities with name,
identifier, version, description, validation state, direct dependencies, and known references.

Derive package metadata and dependency edges from the scanner's immutable snapshot. Derive template
category from existing metadata only if the contract actually supplies it; current metadata format 1.0
does not define a category field. Do not add a `category` property under strict metadata 1.0. Initially
show “Uncategorized” unless a separately approved, compatible contract extension defines categories.

### Authoring operations

Create, duplicate, edit, and create-version operations make a package in app-managed draft storage.
Generation of IDs/versions must be explicit and collision checked case-insensitively. A new package
starts disabled and requires validation. Duplicate copies declared files and metadata into a new draft,
then requires a new identity/version and revalidation. Creating a version copies the chosen exact
version and does not change any project dependency.

Do not silently overwrite an ID/version, package, unrelated file, or active library package. A deliberate
replacement must require a distinct explicit confirmation and must be blocked when known dependencies
or projects depend on the target. Prefer publish-new-version over replacement. Folder-opening uses the
platform's existing file opener and only opens resolved package folders.

Import/export operates on a single package archive format defined in the implementation. Import first
extracts to a fresh temporary directory, validates the archive entry paths and package contract, then
copies into a new draft. It must not enable an imported package automatically. Since packages contain
trusted executable Scriban/JavaScript, a separate explicit confirmation is required before enabling or
publishing an imported package into the active library. Export includes only that package's declared
contents and metadata, not arbitrary sibling files or absolute paths.

## 6. Draft, validation, publication, and enablement lifecycle

Represent state as independent dimensions; do not collapse enabled and validated:

1. **Draft/modified:** working files differ from the saved draft baseline.
2. **Saved draft:** package files are atomically saved in authoring storage, not the active library.
3. **Validation required:** no current evidence/validation result exists for the draft's current content
   and dependency snapshot.
4. **Validation failed/passed:** results are attached to a fingerprint of all relevant working inputs.
   Any relevant change makes prior results stale and returns to validation required.
5. **Published:** a validated candidate is copied into a new, non-colliding exact package directory by
   a staged atomic operation; the active library is reloaded only after the operation succeeds.
6. **Enabled/disabled:** metadata's explicit boolean, changed only by a separate author action. Enable
   requires confirmation for imported executable code and the current contract's eligibility gates.

Validation should run at file, package, dependency/library, and template-fixture levels. For templates,
execute the existing standard/minimal/extensive/invalid fixtures through `VersionedTemplateRenderer`,
validate generated output and dependencies, and report browser evidence provenance and staleness
separately. For components, validate metadata, schema, example, Scriban, exact dependency closure,
cycles, missing/incompatible dependencies, resource collisions, and rendering through the existing
template pipeline. Do not describe a schema/example render as browser or accessibility certification.

Before publish/enable, show impact and require explicit confirmation. Stage publication in a sibling
temporary location, validate paths and complete destination contents, and move into a destination that
does not already exist. Never partially replace the active package. If a move/reload fails, preserve the
old active library and draft, report the error, and clean only the operation's own temporary files. After
success, reload the active library and verify the resulting snapshot before reporting success.

The current whole-library validation fingerprint is a release risk: publishing one package can stale all
template evidence. Until a separately approved evidence-contract change, the UI must honor the existing
gate and report exactly which templates become ineligible; it must not fabricate or silently refresh
browser evidence. This may require deliberate evidence refreshes for the complete library before the
new template becomes catalogue-eligible.

## 7. Preview strategy

### Template preview

Provide example selection for standard, minimal, extensive, custom JSON, and content copied from a
compatible course page. Validate custom JSON against the selected exact template schema before rendering.
Provide desktop/tablet/mobile widths, manual refresh, and automatic refresh after valid working changes;
automatic refresh should be debounced and stale render results discarded. Provide JSON-only, preview-only,
and split layouts, plus an external-browser action.

Construct a temporary working-library view from the active immutable snapshot plus draft package files.
Build a minimal in-memory 1.1 project/page pinned to the draft's exact identity, then call
`CourseRenderService` with the temporary library root and suitable project folder. Use the same render
result that export consumes. Temporary preview data must not alter the source course, active library,
draft's published state, or output folders. For a compatible existing course page, copy its data into
the preview request; do not save or change that course.

### Component preview

Show component example parameters and custom JSON validated against the component schema. Render
through the same component/template/layout pipeline in an isolated preview host, with responsive widths
and the component's declared CSS/JavaScript. Also allow selecting a compatible template that references
the exact component version to inspect real composition. Do not expose MAUI/native APIs, credentials,
application file access, or privileged WebView handlers to preview scripts. Keep preview content in a
separate local origin/cache context from application UI where platform support permits, and serve only
the renderer-produced local output/resources.

If existing Core internals cannot render a component-only request without duplicating Scriban logic,
factor the reusable package rendering operation into Core and test it against complete-course output.
Do not create a second UI-only rendering engine.

## 8. Dependency and impact analysis

Use exact dependency identities from metadata and the current library snapshot. Display transitive
component closure, direct dependants, templates depending on the selected component, missing or disabled
packages, incompatible exact versions, resource-name collisions, and cycles with a readable dependency
path. Resolve and show the actual package versions; never auto-upgrade dependants.

For project impact, inspect the open course and projects available through the app's known/recent project
locations. Show scope, unreadable paths, and projects not inspected. A project outside known or
accessible locations is unknown, not unaffected. Before disabling/replacing/deleting a package, block
destructive action when known library or project dependencies exist; otherwise show a warning if the
scan is incomplete. Never automatically edit projects or dependent templates.

Package deletion is outside initial create/edit/version/publish workflows unless required by the UI.
If included, it must be a separate explicit operation, with dependency checks and no recursive deletion
outside the exact resolved package directory.

## 9. Security and reliability

- Treat package Scriban and JavaScript as trusted author code, consistent with the existing contract.
  State clearly that schema validation is not a sandbox and enabled learner JavaScript executes in the
  learner's browser.
- Resolve every archive and metadata path relative to a canonical package root. Reject absolute paths,
  `..`, backslashes where prohibited by contract, duplicate/case-colliding paths, symlinks/reparse
  points, and archive entries that escape the extraction root. Bound archive entry count and expanded
  size to prevent resource exhaustion.
- Extract imports only into a new private staging directory. Validate structure and content before
  offering activation. Never overwrite unrelated files or activate imported executable content without
  explicit confirmation.
- Use same-volume staging and atomic moves for publication; use atomic file writes for documents.
  Detect outside edits before overwriting, surface all IO/permission/validation errors, and preserve the
  previous operational library if a candidate fails.
- Preview must not expose unrestricted MAUI WebView messaging or native application APIs. Restrict
  navigation to the local preview output, deny external navigation by default, avoid remote resources,
  and ensure preview scripts cannot use an application bridge. Test that preview cannot mutate source
  projects, active packages, or application settings.
- The current trusted-author model means this is not a secure sandbox for hostile package authors.
  Document that native/browser vulnerabilities and executable library code remain residual risk; only
  install and enable packages from trusted authors.

## 10. Phases and acceptance criteria

Each phase is an independently reviewable PR. Following each merge, stop and wait for explicit approval
before beginning the next phase.

### Phase 1 — Shared workspace and editor foundation

- Add workspace navigation and workspace-specific shell/explorer surfaces while preserving Course
  Designer state when switching.
- Add reusable document sessions for multiple formats, tabs, undo/redo, find/replace, dirty-state,
  validation hooks, atomic save, external-change detection, and Save/Discard/Cancel.
- Retain the native MAUI `Editor` for the shared authoring surface; no rich-editor dependency or custom
  syntax highlighter is introduced. Syntax coloring remains deferred pending a separately verified
  Windows WebView editor prototype.
- Acceptance: switching among the three workspaces preserves each session and unsaved buffers; a
  failed save never clears dirty state; external edits are detected; Course Designer still opens,
  edits, saves, previews, validates, and exports projects unchanged. The user reports that the manual
  checks seem fine, but individual platform/scenario results remain unspecified.
- Tests: Core/app-independent document lifecycle tests for save conflicts, atomic failure, undo/redo,
  search/replace, dirty tabs, and switch preservation; regression tests for existing `WorkspaceState`
  and `UnsavedChangesGuard`; editor proof-of-concept test/manual checklist on Windows.

### Phase 2 — Template Explorer and package management

- Discover templates from the existing snapshot; show metadata, exact versions, enabled state, and
  validation state; add search and filters.
- Add draft create, duplicate, new-version, import/export, and folder-open operations using the exact
  format 1.0 contract and the single-package ZIP wrapper in
  [`template-package-archive-format.md`](template-package-archive-format.md).
- New packages are disabled and collision-safe. Do not activate or mutate the active library as a side
  effect of editing.
- Acceptance: multiple exact versions appear separately; create/duplicate/version/import do not
  overwrite existing identities; an invalid or hostile archive leaves the active library unchanged;
  metadata contains no unknown contract properties.
- Tests: package identity collisions, strict metadata parsing, file/path/link traversal, archive
  limits, extraction rollback, atomic draft writes, and read-only explorer behavior.
- Phase 2 implementation status: the Template Explorer now reads the active library snapshot and
  app-owned drafts, supports search/status filters, and offers create, duplicate, new-version,
  import/export, and folder-open operations. Package operations leave the configured library
  unchanged. Imported packages are forced disabled and their author validation evidence is removed.
  Core tests cover draft creation, identity collisions, archive round-tripping, hostile paths,
  symbolic links, unknown metadata properties, and cleanup after failed import.
- Contract gaps: format 1.0 has no category property, so the explorer derives known categories from
  the established `INF`, `INT`, and `QUIZ` ID prefixes and labels other IDs `Uncategorized`; it does
  not write a category into package metadata. The approved contracts did not define the archive
  wrapper, so Phase 2 defines the transport-only `package/` ZIP structure in the linked document.
  Enablement remains a publication action for Phase 5; Phase 2 does not edit or activate library
  packages. Desktop acceptance and app build remain unverified in this environment.

### Phase 3 — Template editing and preview

- Edit all declared template files, including metadata, Scriban markup, CSS, JS, schema, examples, and
  invalid fixture; provide diagnostics and valid-data preview through the shared renderer.
- Implement example/custom/course-page data selection, responsive widths, manual/debounced automatic
  refresh, split/JSON/preview modes, and external browser preview.
- Acceptance: unsaved draft changes appear in preview without modifying the active library or source
  project; invalid JSON/schema/fixture/template output is reported and does not replace the last good
  preview; preview output matches normal rendering for the same project and package snapshot.
- Tests: working-copy overlay isolation, preview/export parity, schema and fixture diagnostics,
  stale-render cancellation, no writes to project/library, and responsive/external-preview checks.

Implementation note: the Template Designer opens declared text files from an app-owned, disabled
working copy; selecting a library template alone remains read-only. Unsaved editor buffers are overlaid
on the active immutable library snapshot and rendered by the existing `VersionedTemplateRenderer`.
Desktop/tablet/mobile widths, data fixtures, custom JSON, compatible exact-version course pages,
debounced refresh, manual refresh, split/JSON/preview views, and external-browser opening are available.
Package fixture validation does not create or refresh browser-validation evidence. The preview runs
trusted package JavaScript in the existing local-file WebView without a native application bridge; this
is authoring convenience, not a sandbox or browser/LMS certification. Windows/MAUI UI acceptance remains
a manual test.

### Phase 4 — Component Designer

- Add component exploration, exact dependency/reference display, draft create/duplicate/edit/version,
  import/export, declared-file editing, schema/example validation, and component preview.
- Acceptance: a component can be edited in draft, rendered in isolation and through a compatible
  template, and its dependency tree explains missing, disabled, incompatible, or cyclic dependencies.
  Component evidence is not represented as browser certification.
- Tests: dependency closure/cycle/path diagnostics, component schema/example/render validation,
  resources conflicts, isolated preview and no privileged preview bridge.

Implementation note: component operations use isolated disabled drafts and the existing package and
renderer infrastructure. Preview supports example or custom parameters in an isolated host and the
standard example of a compatible library template. The explorer lists direct package references from the
configured library only; it does not discover external projects. Automated validation is not browser,
accessibility or LMS certification. Preview JavaScript remains trusted author code, not sandboxed.
Windows/MAUI UI acceptance remains a manual test; publication is still a later phase.

### Phase 5 — Validation, impact analysis, and safe publication

- Add file/package/dependency/library validation commands and a diagnostics panel with file navigation
  where locations exist. Implement impact summaries, safe publication, explicit enable/disable, and
  post-publication library reload.
- Acceptance: validation status is separate from enabled state; edits invalidate current results;
  failed validation/publication preserves the operational library; known dependencies block destructive
  replacement; only contract-eligible enabled templates are offered to Course Designer/catalogue
  consumers; existing exact project pins do not change.
- Tests: all existing fixtures, complete-library validation, evidence staleness, disabled/invalid
  catalogue exclusion, fail-closed reload/publish rollback, known dependency blocking, and exact
  version preservation. Add a test documenting the effect of whole-library fingerprints on unrelated
  template evidence.

#### Phase 5 implementation status

- Added transactional publication for new exact template/component identities. Published copies are
  staged on the library volume, validated from the staged bytes (including unsaved authoring buffers),
  forced disabled, and moved only when the destination does not exist. Imported `validation.json` is
  not copied; fixture/schema checks do not manufacture browser evidence.
- Added explicit enable/disable actions. Enabling runs the existing template fixture or component
  rendering validation; disabling a component is blocked when enabled packages depend on it. Library
  reload uses a validated candidate and only replaces the current session after a successful scan.
- The explorers show local validation state separately from enabled state, package dependencies and
  known component references. Confirmation dialogs identify exact-version pins in the open course and
  known component references in the configured library; unopened/external projects are not indexed.
- Core tests cover staged working-buffer publication, disabled-by-default behavior, identity collision
  refusal, lack of fabricated evidence, failed validated reload preservation, dependency protection,
  and failed enablement validation. The app version is `1.0.4` (integer version `5`).
- Remaining manual acceptance: Windows/Mac Catalyst UI/build, publication rollback induced at the
  filesystem/reload boundary, and complete browser/accessibility/LMS evidence workflows. A local
  fixture/render pass is not certification, and templates without current author evidence remain
  ineligible for catalogue export.

### Phase 6 — Regression, documentation, and acceptance

- Complete automated regression coverage and align README, authoring guidance, package contracts, and
  desktop smoke-test documentation with the implementation and remaining limitations.
- Acceptance: Core and JavaScript suites pass; existing schema 1.0/1.1 projects, five existing
  templates, preview, generation, and SCORM 1.2 packaging remain operational. Windows smoke tests
  cover the complete supported flow. Any unmet desktop/LMS/browser checks remain explicitly marked
  manual and unverified.
- Tests: full available Core and JavaScript suites; Windows build/smoke tests; generated HTML and SCORM
  ZIP inspection; no assertion of LMS certification without a real LMS test.

#### Phase 6 implementation status

- Automated regressions exercise existing legacy and versioned sample projects, all five supplied
  templates, preview/export parity and SCORM ZIP/manifest contents. An authoring-to-course test
  previews an unsaved template edit, publishes and enables its new exact version, and checks course
  preview, generated HTML and packaged output. It also checks that publishing can stale evidence for
  an unrelated template.
- README and authoring guidance describe publication, separate enablement, package selection,
  evidence limitations and the actual scope of impact reporting.
- Windows and Mac Catalyst builds and desktop smoke tests, browser/accessibility verification and
  real-LMS acceptance remain manual and unverified. The smoke-test checklist remains unchecked until
  specific platform runs are recorded.

## 11. Testing strategy and Definition of Done mapping

Automated tests should target UI-independent Core/document services wherever possible. Use temporary
test libraries and packages; never mutate repository samples or a developer's active library. Cover
contract parsing, path safety, package operations, validation, dependency graphs, file conflicts,
publication rollback, preview isolation/parity, and existing project/export regressions. Keep Node
runtime tests in `tests/*.test.mjs` for learner-side JavaScript and SCORM behavior.

Windows manual acceptance must demonstrate, without editing files externally: open Template Designer;
duplicate a template; edit HTML/CSS/schema/example; preview saved and unsaved changes; create and
reference a reusable component; validate both; inspect dependency impact; publish and enable a passing
template; select its exact version in Course Designer; generate and export a working SCORM 1.2 course.
Also check imported-code confirmation, Save/Discard/Cancel, external file modifications, failed
publication rollback, desktop/tablet/mobile views, and both embedded and external preview.

The definition “validated template can be published and enabled” is subject to the existing current
author-evidence contract. An IDE-generated fixture pass alone cannot manufacture the required browser
evidence. Record any remaining human evidence step and do not claim full automated eligibility until
the evidence contract's actual checks pass.

## 12. Risks and unresolved questions

- **Evidence invalidation scope:** Is retaining the current whole-library fingerprint and refreshing
  all template evidence on every library change acceptable, or should a separately approved contract
  change scope fingerprints to the selected package's dependency closure and renderer identity?
- **Editor dependency:** Does the Windows WebView proof-of-concept for CodeMirror 6 meet the required
  accessibility, keyboard, clipboard, offline, and language coverage? Scriban highlighting remains
  plain text until a maintained compatible grammar is verified.
- **Template category:** Metadata 1.0 has no category. Should categories remain UI-only/“Uncategorized,”
  or should a future metadata format add a category field?
- **Component validation evidence:** What human or automated evidence, if any, is required beyond
  schema/example/dependency/render checks? The current component package contract defines no browser
  fixture/evidence lifecycle.
- **Archive contract:** Confirm the proposed one-package archive wrapper and limits before import/export
  implementation; the existing contract only defines directory packages.
- **Component-only host:** Confirm whether a built-in restricted preview host is acceptable when no
  compatible template currently references the component.
- **Workspace persistence:** This plan preserves inactive workspace buffers and documents during the
  application session. Crash recovery and restoration of unsaved drafts after app restart are not
  specified and are not included unless separately approved.
- **Platform coverage:** Windows remains primary. Mac Catalyst filesystem permission or native WebView
  limitations must be documented rather than worked around with a new architecture.
- **140-template library scale:** The authoring system is designed for future library growth; this phase
  does not add production templates. Explorer and validation performance should be measured against a
  temporary representative large library before claiming scale readiness.

## 13. Simpler alternatives considered

- **Keep the native MAUI Editor only:** smallest change and no dependency, but does not provide usable
  syntax highlighting or a consistent multi-language editor. Could be a short-term fallback, not the
  target shared editor.
- **Edit package files directly in the active library:** less staging code, but previews and failed
  edits would affect operational packages and trigger library-wide evidence invalidation. Rejected.
- **Use the full course JSON editor as the template/component editor:** reuses existing tabs but mixes
  responsibilities, cannot safely edit package files, and does not provide package lifecycle controls.
  Rejected.
- **Build custom highlighting or a second preview renderer:** superficially avoids a dependency or
  allows arbitrary component rendering, but increases correctness and security risk and violates the
  reuse constraints. Rejected.
- **Use only a compatible template for component preview:** simplest and closest to actual use, but
  cannot provide isolated preview when no compatible template declares the component. Retain it as the
  preferred contextual preview and use a constrained host through Core rendering for the isolated case.

