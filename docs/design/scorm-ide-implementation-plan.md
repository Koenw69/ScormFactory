# SCORM Factory IDE Implementation Plan

## Purpose and constraints

This plan maps the IDE requirements to the current SCORM Factory implementation. It was approved before implementation. Phases 1–6 are implemented with the editor syntax-coloring and native-window-close limitations recorded below; Phase 7 has not started.

The work retains the existing .NET 11 and .NET MAUI targets, uses the project JSON file as the learning-content source of truth, keeps application preferences in local settings JSON, and introduces no database. Existing project files must remain readable and unknown JSON properties must survive edits and saves.

The requirements name `docs/design/scorm-ide-mockup.png`, but that exact file is not present in the repository. The available visual reference, `docs/design/SCORM Course IDE Preview.png`, was used for this analysis.

## Existing solution and reusable functionality

The solution already separates UI from a UI-independent Core project:

- `src/ScormFactory.App` is a .NET MAUI app targeting Windows and Mac Catalyst. `MainPage.xaml` and `MainPage.xaml.cs` currently provide a single-page project/generation workflow.
- `src/ScormFactory.Core` owns course parsing, validation, template rendering, generation, project persistence and SCORM 1.2 packaging.
- `tests/ScormFactory.Core.Tests` contains xUnit coverage for generation, packaging, project settings, recent projects and parsing.

Reusable functionality:

- **Project opening and source data:** `ProjectStore.OpenAsync` reads and validates a project JSON file and retains its original JSON text in `OpenProject`. `CourseParser` rejects malformed JSON, duplicate properties, unsupported schema versions and invalid required fields.
- **Preserving project data:** `ProjectStore.SetOutputFolderAsync` updates JSON through `JsonNode`, checks that the file has not changed externally, and writes atomically through `AtomicFile`. Tests verify that unrelated and unknown properties survive this operation. This is a useful foundation for a generalized, conflict-aware page/project save path.
- **Project-specific output setting:** `projectSettings.outputFolder` is already persisted in project JSON; older projects without `projectSettings` remain supported.
- **Application-local persistence:** `ApplicationSettingsStore` atomically stores recent projects and bookmarks in local settings JSON. `ProjectAccess` handles platform-specific file access, including macOS security-scoped bookmarks. Add layout preferences here rather than to project content.
- **Rendering and export:** `TemplateRenderer`, `NavigationBuilder`, `CourseGenerator` and `Scorm12Packager` implement the existing template placeholder rules, multi-page HTML generation, shared asset copying and SCORM 1.2 ZIP packaging. `CourseGenerator` validates and renders all pages before writing a new version folder and does not overwrite prior outputs.
- **Existing UI actions:** `MainPage` already opens/reopens/closes projects, chooses and persists an output folder, generates a course, creates a SCORM ZIP, opens generated output and reports errors/status. Preserve these behaviors and route them through the new workspace instead of replacing their underlying services.
- **Templates and assets:** `TemplateFolderProvider` resolves the configured platform template folder, and the sample templates/assets demonstrate the current rendering contract.

## Current gaps and contract mismatches

Phases 1–6 add the shell, menus, toolbar, activity bar, resizable panes, status bar, project-backed navigation, document tabs, safe page editing, embedded learner preview, basic page/template/project settings, a project validation command, and persistent layout/pane preferences. New Project and Reports remain disabled.

The parsed project contract is narrower than the mockup:

- The supported course shape has `course.title`, `course.identifier`, `course.language`, and an ordered, flat `pages[]` list. A page has `id`, `templateId` and string-valued `content`; it has no first-class title, chapter/module, language, learning-objectives, completion-rule, duration or voice-over properties.
- Some sample pages have `content.title`, but this is content supplied to a template, not a required or guaranteed page-title field.
- Templates are HTML files resolved by `templateId`; there is no template metadata catalog for descriptions, supported/required/optional properties or validation rules.
- The renderer currently produces the complete course for export. It does not expose a page-preview service or a WebView-hosted preview flow.
- Existing validation covers the current JSON contract and generation/template errors. It does not include a JSON Schema, rich page validation statuses or template metadata-based validation.

These are scope/contract decisions, not reasons to fabricate data. Until a compatible schema extension is approved, show the actual flat page structure, derive a display title only when a defined field is present (otherwise use the page ID), and label unavailable metadata/settings as unavailable. If chapter grouping or the additional page/project properties are mandatory, define an additive, versioned JSON contract and backward-compatibility behavior before implementing them.

## Proposed phases

### Phase 0 — Contract and platform feasibility gate

**Work**

- Confirm whether the initial IDE supports the current flat `pages[]` schema only, or whether chapter/page-property and project-setting extensions are required. Define how display titles are obtained and which page settings are actually editable.
- Decide the representation for template metadata. The current repository provides template IDs and HTML files only; any descriptions or rules need an explicit metadata source (for example, an optional sidecar file) and fallback behavior.
- Validate MAUI `WebView` local-file/relative-asset behavior on both Windows and Mac Catalyst, including navigation between generated page files and refresh behavior.
- Select and prototype a MAUI-compatible JSON editor control that provides syntax highlighting, line numbers and editing operations on both targets. Do not change the UI framework; avoid locking in an editor dependency until its target-platform and licensing/package suitability are confirmed.
- Define workspace state, save/dirty-state ownership, error-display conventions, and how the existing generation/export commands integrate.

**Acceptance criteria**

- The supported JSON fields and the treatment of unsupported mockup properties are documented with concrete examples from existing projects.
- Template metadata source/fallback is agreed; the UI will not claim rules that cannot be read from available metadata.
- A minimal editor and embedded-WebView proof of concept builds and runs on both supported desktop targets, or platform-specific limitations and an accepted fallback are recorded.
- No project schema, UI framework or database change is made without explicit approval.

**Dependencies:** None. This is the prerequisite decision gate for Phases 1–6.

**Technical risks:** MAUI control/library compatibility may differ by target; a rich editor may require an additional package. WebView file-origin security and local asset resolution may differ across Windows and Mac Catalyst. The current data model does not express several mockup concepts.

### Phase 1 — IDE shell, command routing and status foundation

**Progress: Implemented. The user reported that the application opens without errors and looks good on their machine; the platform and other workflows were not specified. Builds and desktop workflow smoke tests remain unverified in this Linux environment.**

**Work**

- Replace the single-workflow presentation with a MAUI IDE shell matching the reference: English File/Edit/Project/View/Tools/Help menus, toolbar, left activity bar, resizable panel regions, workspace and status bar.
- Add command/state routing so actions are enabled only when applicable. Move the current open/close, output-folder, generate, package and open-output actions into the shell without changing their Core behavior.
- Provide explicit, non-operational/disabled affordances for activity areas and commands that do not yet have working functionality. Do not make Reports or Templates appear operational before their behavior exists.
- Introduce an application workspace state model for the current project, current selection, open documents, busy/error state and unsaved state.

**Acceptance criteria**

- [ ] The app builds for existing MAUI targets and starts in a stable shell. (Not verified: MAUI workloads are unavailable in this environment.)
- [x] Existing project open/recent-project, output-folder, generate, SCORM ZIP and open-output flows remain reachable through shell commands; their existing Core handlers are retained.
- [x] Required menus and toolbar actions are present; inapplicable actions are disabled, and unimplemented areas are identified as later-phase work.
- [x] The shell uses adaptive scrollable toolbar and draggable workspace splitters for the principal panes.
- [x] New shell labels and messages are in English.

**Implementation notes**

- Added the File, Edit, Project, View, Tools and Help menus, the quick-action toolbar, activity bar, Explorer/Page List placeholders, editor/preview placeholders and status bar.
- Routed existing open/recent-project, close, output-folder, generate, package and open-output handlers into the shell. New Project, Save, Save As, Preview, Validate, Reports and other later-phase actions remain disabled.
- Added `WorkspaceState` for the active project, selected page, open-document IDs, busy/error and unsaved state. Page/document editing is intentionally not implemented in this phase.
- Added focused state lifecycle tests. No project schema, Core generation behavior, persistence format or database was changed.
- Validation: 27 Core tests passed (including 2 new workspace-state tests). The MAUI app build could not run because .NET reports missing `maui-tizen` and `wasm-tools` workloads; platform UI smoke tests were not performed.

**Dependencies:** Phase 0.

**Technical risks:** The reference is desktop-oriented while MAUI layout behavior and platform window/menu integration differ by target. Reworking the existing page can accidentally hide working project/export controls unless workflows are preserved and tested.

### Phase 2 — Project Explorer and searchable Page List

**Progress: Implemented; model and regression tests pass. Desktop build and navigation smoke tests remain outstanding because the required MAUI workloads/platform are unavailable in this Linux environment.**

**Work**

- Build a Project Explorer from the loaded `OpenProject` JSON/model, not hardcoded content. Show project name/settings, course and pages in their defined order.
- Build a searchable Page List with page number/order, display title, template ID, validation status and media availability status. Synchronize selection bidirectionally with the Explorer and workspace.
- Implement the current supported model honestly: the existing schema is a flat ordered `pages[]` list, so do not invent chapters or module groupings. Use a defined page-title value only when present and otherwise fall back to the page ID.
- Add a project-structure adapter/view model so UI tree/list components do not depend on direct JSON parsing.

**Acceptance criteria**

- [x] Navigation uses every parsed project page in JSON order; no sample or hardcoded pages are inserted. Desktop rendering remains unverified.
- [x] Search filters by number, title, ID or template ID without changing source order; both views and the workspace share the selected page. Desktop interaction remains unverified.
- [x] A non-blank `content.title` is displayed when present; otherwise the page ID is used. Page validation is **Not checked** and media availability **Unavailable**.
- [x] No chapter/module hierarchy is fabricated for the flat schema.
- [x] Existing project file-open and generator Core paths are unchanged; desktop workflow regression remains unverified.

When search hides the current selection, the Explorer and workspace retain it; clearing search restores the list highlight. Selecting a filtered-out page in the Explorer clears the search. Changing the output folder retains the page selection. Page editing and document tabs were delivered in Phase 3.

**Validation:** All 36 Core and workspace/navigation tests pass. The MAUI app build is blocked here by missing workloads; XML well-formedness is checked, but it does not replace a Windows or Mac Catalyst build and smoke test.

**Dependencies:** Phase 1; Phase 0's schema/title decision.

**Technical risks:** `CourseDefinition` currently exposes only required fields and a flat page list. Unknown project properties must remain available for preservation, while UI display should use validated structured data. Media existence cannot be reliably determined until the project/media path convention is defined.

### Phase 3 — Multi-document page editor and safe save path

**Progress: Implemented. All Core/workspace tests pass. MAUI build and desktop editor/save smoke tests remain unverified in this Linux environment because required workloads/platforms are unavailable.**

**Work**

- Add tabbed documents so multiple pages can be opened, switched and closed independently. Indicate the selected page and unsaved state per document.
- Add a JSON editor for only the selected page fragment, with the Phase 0-approved editor control, syntax highlighting, line numbers, search, undo/redo and normal copy/paste.
- Add page-fragment parsing/validation and a safe project edit/save service in Core. Apply only valid edits to the in-memory project; preserve unknown root, project, page and content properties. Saving must update the original project JSON without overwriting unrelated content.
- Extend the existing external-change check and atomic-write approach beyond output-folder changes. Define handling for Save, Save As, invalid edits, close-project and app-exit with unsaved changes.

**Acceptance criteria**

- [x] Multiple pages can remain open in independent tabs with per-document text and dirty state; switching preserves buffers. Automated state tests pass; desktop verification remains outstanding.
- [x] The editor opens and edits only the selected page JSON fragment. Page IDs are kept immutable to preserve stable document/tab identity.
- [x] Invalid JSON/page-schema edits are shown with an error and do not replace the last valid in-memory page. Save and Save As refuse while any open tab has invalid text.
- [x] Valid edits are merged into the parsed in-memory project; Core save tests verify unknown properties and unrelated pages survive.
- [x] Saves compare against the original on-disk snapshot and use the existing atomic writer. External edits are reported rather than overwritten.
- [x] Save As writes through the MAUI CommunityToolkit FileSaver and switches the workspace only after reopening the written project.
- [x] Close Project, document tab close, and File > Exit prompt with Save/Discard/Cancel.
- [ ] Native operating-system window close button interception is not implemented; users need File > Exit to receive the unsaved-changes prompt.
- [ ] JSON syntax coloring is not implemented. The MAUI built-in `Editor` is used with a numbered gutter, search, clipboard operations and undo/redo; syntax colors remain deferred until a cross-platform editor is validated.

**Deviations and limitations**

- Phase 0's editor feasibility prototype was not completed. A prerelease `CodeEdit.Maui` candidate was inspected, but its compatibility with this app's existing Windows and Mac Catalyst targets could not be verified because the required MAUI build workloads are unavailable here. To avoid an unverified UI framework or deployment-target change, this phase uses the built-in MAUI `Editor`; syntax colors are therefore deferred. No package or project framework changes were made.
- The page `id` is immutable in the fragment editor because it is the stable key for open documents and tabs. Other schema-valid page properties can be edited.
- Native titlebar close is not guarded; use the in-app File > Exit command.

**Validation:** All 42 tests pass, including focused fragment-validation, unknown-property preservation, external-change conflict, multi-document state and undo/redo tests. XAML parses and event handlers resolve statically. The app build is blocked by missing MAUI workloads (`NETSDK1147`); no Windows or Mac Catalyst editor/save smoke test was performed.

**Dependencies:** Phases 0–2. The safe Core save mechanism is required before exposing page edits as persistent.

**Technical risks:** JSON editing at fragment level while preserving comments/formatting is not supported by `System.Text.Json`; current project files are ordinary JSON and unknown values can be preserved structurally, but exact whitespace/property ordering may change on serialization. Concurrent external writes and invalid partial edits require clear document-vs-project state ownership.

### Phase 4 — Shared rendering path, embedded preview and split layouts

**Progress: Implemented. Core regression tests verify the shared renderer returns the same rendered pages and assets used by export. MAUI build and platform WebView smoke tests remain unverified in this Linux environment.**

**Work**

- Extract or introduce a UI-independent page/course rendering service so preview and export use the same template, placeholder, navigation and asset behavior. Keep `CourseGenerator` and SCORM packaging behavior compatible.
- Add an embedded MAUI `WebView` preview for the selected page. Supply required CSS/JavaScript/media assets and page navigation through a controlled local preview output/cache; do not create a separate template implementation.
- Add manual refresh, short debounced refresh after valid edits, desktop/tablet/mobile viewport presets, zoom and external-browser opening.
- Add JSON-only, preview-only and split modes. Default to split and allow independent resizing. Keep the last successful preview visible when a later render fails.

**Acceptance criteria**

- [x] Preview uses the shared Core renderer and selects the current page with current valid project data.
- [x] Existing generated page and asset outputs are preserved; Core regression tests compare shared renderer output with generated output.
- [x] Existing export-supported relative stylesheet and JavaScript assets are copied into the controlled preview cache. The project schema has no media-path convention; project images/audio/video are not supported or guessed.
- [x] Manual refresh and debounced valid-edit refresh are wired. Invalid edits and render failures leave the previous successful WebView source unchanged and surface status.
- [x] JSON-only, preview-only and split modes are wired; split is the default and retains the resizable splitter. Desktop/tablet/mobile viewport widths and zoom controls are provided.
- [x] Preview navigation is restricted to rendered course pages and synchronizes page selection. Opening externally is an explicit button action.
- [ ] Windows and Mac Catalyst builds, WebView local-file permissions, viewport/zoom behavior and full UI interactions remain unverified on this Linux host.

**Deviations and limitations**

- No Phase 0 WebView feasibility spike was recorded before implementation. The preview uses MAUI `WebView` loading generated files from an app-owned cache directory, and a navigation allow-list confines in-WebView navigation to generated page files. Validate local-file behavior on both supported desktop platforms before release.
- Viewport presets constrain the WebView's rendered width; they do not emulate mobile user-agent/device capabilities. Zoom uses the WebView document's CSS `zoom` property.
- The current project contract does not define project media paths. Only existing export assets (the stylesheet, course runtime and root-level JavaScript assets) are supplied; project images, audio and video are not resolved.
- Existing WebView and cache behavior is statically checked but cannot be platform-tested in this Linux environment.

**Validation:** All 43 Core tests pass. A focused regression test compares every rendered page and shared asset from `CourseRenderService` with the corresponding generated output. XAML parses, handlers resolve, and named controls are unique. The MAUI app build is blocked by `NETSDK1147` (missing `maui-tizen` and `wasm-tools` workloads).

**Dependencies:** Phases 0–3. The safe valid-edit signal from Phase 3 drives preview refresh; Phase 0's WebView spike gates the local preview strategy.

**Technical risks:** WebView local-file security, media path conventions and platform-specific viewport/zoom support may require platform handlers or controlled preview files. A separate preview renderer would cause behavior drift, so shared rendering extraction must be tested against export output.

### Phase 5 — Page settings, template information and project settings

**Progress: Implemented. Supported values share the Phase 3 conflict-aware project save path; template availability and required content placeholders are read from configured template HTML. The MAUI app and settings UI remain unverified on desktop because this host lacks required workloads.**

**Work**

- Add Page Settings and Template Info views for the selected tab/page.
- Populate editable fields only from the supported, approved project contract. Current guaranteed page fields are `id`, `templateId` and string-valued `content`; course title/language and `projectSettings.outputFolder` are project-level data already supported.
- Add a template catalog/metadata reader for IDs, file availability and agreed metadata. Until descriptions/rules are supplied, display only verifiable information (for example, template ID and whether its HTML file is available).
- Add project settings for current project values and preserve unknown values. Add any additional project settings only when Phase 0 approved their additive JSON representation.

**Acceptance criteria**

- [x] Page settings are selected-page-bound and update only the template ID and existing string content fields; Save uses the same conflict-aware atomic project path as JSON edits.
- [x] Page ID is displayed read-only to keep open document identity stable.
- [x] Project settings edit the supported course title, identifier and language values; output-folder selection uses the existing picker and validation/save path.
- [x] JSON-node updates retain unknown project/page/content values. No additional schema fields are introduced.
- [x] Template Info shows template file availability, configured path, available template IDs, and content placeholders extracted from the actual HTML.
- [x] Missing descriptions/metadata are explicitly identified; no template descriptions or validation rules are fabricated.
- [ ] Windows and Mac Catalyst settings UI and output-folder workflow remain unverified in this Linux environment.

**Deviations and limitations**

- Page ID remains immutable in Page Settings for stable tab identity; the JSON editor also enforces this rule.
- Page Settings edits existing content keys only. Adding/removing arbitrary content keys remains available through the JSON editor rather than this structured form.
- No template description or broader metadata format exists in the repository. Required fields shown are the actual `{{content.name}}` placeholders found in the selected HTML template; they are not described as optionality or validation rules.
- Course settings are applied to the in-memory project and then persisted through Save. Output-folder selection retains its pre-existing immediate persistence behavior after prompting to save any other unsaved work.

**Validation:** All 48 tests pass, including unknown-property preservation, settings validation, page/course dirty-state composition, recent-project name updates, and template availability/placeholder discovery. XAML parses, event handlers resolve, and named controls are unique. The MAUI build remains blocked by missing workloads (`NETSDK1147`).

**Dependencies:** Phases 0, 1, 3 and 4 (for selection, save path and final UI integration).

**Technical risks:** The mockup requests properties absent from the current schema. Adding fields without a schema/version and migration policy could make existing validation or generation incompatible. Template HTML placeholder inspection can identify required content keys but cannot supply descriptions or distinguish optional properties without metadata.

### Phase 6 — Validation, error handling and persistent workspace preferences

**Progress: Implemented and Core-tested. Validate Project reuses the shared renderer and checks output-folder readiness and external project-file changes without saving project JSON or generating a course. Layout and pane preferences use the existing atomic local settings file. MAUI desktop verification is blocked by missing workloads; native OS window-close interception remains unavailable.**

**Work**

- Add explicit JSON/project validation status and project-level Validate command. Reuse `CourseParser` and generation/render validation; report page-specific errors and warnings without discarding valid prior state.
- Handle project open/save failures, unavailable output/template folders, missing media and rendering failures in the workspace with actionable messages.
- Extend local application settings JSON with the user's layout mode and supported pane/window preferences. Keep these out of project files. Use the existing atomic local-settings writer and retain recent-project/bookmark behavior.
- Warn before closing a dirty document/project or exiting; make recovery/cancellation choices explicit.
- Complete status-bar data using actual available values: project filename, output folder, JSON/project validation, schema version, unsaved state, and runtime version only if the app can reliably obtain it.

**Acceptance criteria**

- [x] Invalid editor JSON, parser/render failures, unavailable template/output/project files, external project-file changes, and save failures produce actionable status details.
- [x] Invalid editor buffers are reported separately; the last valid model and successful preview remain available after invalid edits or render failures.
- [x] Validate Project updates per-page and project status, reports page/template errors and warnings, and checks the output folder without saving project JSON or generating a course.
- [x] Closing dirty documents/projects and using File > Exit offers Save, Discard or Cancel; Cancel returns to editing.
- [ ] Native OS window-close interception remains unavailable; use File > Exit to receive the unsaved-changes prompt.
- [x] Layout mode and supported pane sizes persist in local application settings. Legacy settings without preferences load defaults; recent projects and bookmarks remain persisted.
- [x] Status bar values come from current state: project filename, output path, schema version, validation state and unsaved state. Media is explicitly unavailable because the schema has no media paths; no runtime version is guessed.
- [ ] Windows and Mac Catalyst build and manual workflow verification remain outstanding because the current Linux host lacks MAUI workloads.

**Validation:** All 52 Core tests pass, including per-page validation status, project validation without generated output, unavailable folders, existing settings/bookmarks, preference defaults for legacy settings, and invalid preference rejection. XAML parses, all 96 named controls are unique, and all 38 handlers resolve. `git diff --check` passes. MAUI build remains blocked by `NETSDK1147` (`maui-tizen` and `wasm-tools` are unavailable).

**Limitations:** Output-folder write access is tested with a temporary access probe that is removed immediately. Media checks cannot be performed without media paths in the current schema. Preferences cover layout mode and supported pane sizes, not native window dimensions. The OS titlebar close is not intercepted on the supported desktop targets.

**Dependencies:** Phases 1, 3–5; persistence changes require the Phase 0 preference contract.

**Technical risks:** Validation must distinguish an invalid edit buffer from the last valid project. A settings-file migration/defaulting error could affect existing recent projects/bookmarks. Runtime version may not be a meaningful value in a desktop authoring app.

### Phase 7 — Visual refinement, regression coverage and release verification

**Work**

- [x] Refine status affordances and accessibility/test identifiers; pressing Enter in JSON search selects the next match. Existing panel resizing and empty/error states remain in place.
- [x] Confirm Core regression coverage for page-fragment validation/update, unknown-property preservation, conflict detection and shared preview/export rendering in the existing test suite.
- [x] Add a manual Windows/Mac Catalyst smoke-test checklist. MAUI UI automation is not configured in the solution.
- [x] Update README/design documentation for supported project fields, template metadata, preview limitations, preferences and implemented/deferred activity areas.
- [x] Run Core regression tests covering generation, SCORM packaging, recent projects and output-folder validation.
- [ ] Verify desktop builds, native file access and end-to-end workflows on Windows and Mac Catalyst; blocked on this Linux host's missing MAUI workloads.

**Acceptance criteria**

- [x] The workspace receives visual/accessibility refinements without changing the course schema or supported workflows; native platform appearance still requires desktop review.
- [x] Core tests cover the edit/save/render behaviors introduced in earlier phases and continue to pass.
- [ ] The app builds and is smoke-tested on Windows and Mac Catalyst for opening, editing, saving, previewing, validation, exporting, dirty-close warnings and preference restoration; checklist is provided, execution remains outstanding.
- [x] Existing SCORM generation/export behavior is covered by regression tests; platform output access remains unverified.
- [x] No database or UI-framework change has been introduced; project JSON remains the source of truth and unknown fields survive save/reopen.
- [x] Relevant documentation matches the implemented contract and labels deferred/unavailable functionality.

**Verification and limitations:** The Core test suite passes on Linux. XAML parsing, unique `AutomationId` checks and event-handler reference checks are part of the Phase 7 verification. No .NET workloads are installed; the Windows-targeted MAUI build stops with `NETSDK1147` requiring `maui-tizen`. Windows/Mac Catalyst UI tests and manual smoke checks remain pending; the native OS titlebar close is not intercepted, so use File > Exit for the unsaved-changes prompt. Existing Core regression tests are reused rather than duplicated because the earlier phases already added the specified edit/save/render cases.

**Manual checklist:** `docs/design/scorm-ide-manual-smoke-test.md`.

**Dependencies:** Phases 1–6.

**Technical risks:** UI automation and MAUI desktop testing may be limited by platform runners. Visual similarity can vary between Windows and Mac Catalyst controls; prioritize functional parity and an accessible, coherent layout over pixel-identical native chrome.

## Phase dependency summary

| Phase | Depends on |
|---|---|
| 0. Contract/platform gate | None |
| 1. IDE shell | 0 |
| 2. Explorer and Page List | 0, 1 |
| 3. Tabbed JSON editor and safe save | 0, 1, 2 |
| 4. Shared preview and layouts | 0, 1, 3 |
| 5. Settings and template information | 0, 1, 3, 4 |
| 6. Validation, errors and preferences | 0, 1, 3, 4, 5 |
| 7. Refinement and verification | 1–6 |

## Approval gates and non-goals

Before Phases 2–5, approve the handling of the flat page schema versus the requested chapter hierarchy, the source of page titles, whether unsupported page/project properties may be added, and whether template metadata is to be introduced. Until approved, the implementation should remain compatible with existing schema version `1.0` and should not represent absent features as functional.

This work does not include a database, replacement UI framework, unrelated refactoring, silent project-file migration, or a new SCORM format. Existing generation and SCORM 1.2 packaging remain supported throughout.
