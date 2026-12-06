# SCORM Factory

A .NET MAUI desktop app (Windows and Mac Catalyst) that generates a multi-page HTML course from JSON and
local HTML templates, then packages it as a SCORM 1.2 ZIP. Every page is a **separate HTML file** (no
single-page app, no hidden sections).

## Layout

| Path | Purpose |
|---|---|
| `src/ScormFactory.Core` | UI-independent parsing, validation, rendering and generation (net11.0) |
| `src/ScormFactory.App` | MAUI app (Windows + Mac Catalyst, net11.0, CommunityToolkit.Maui `FolderPicker`) |
| `tests/ScormFactory.Core.Tests` | xUnit tests for Core |
| `Samples/` | Legacy course/templates, versioned `TemplateLibrary`, INF-01 example project, and example settings |

## Prerequisites

- .NET 11 SDK – see `global.json`.
- MAUI workload: `dotnet workload install maui` (Windows build needs Windows 10 1809+; Mac Catalyst build needs macOS with Xcode).
- For Windows builds in Visual Studio, install the **MSVC C++ x64/x86 build tools** individual component using Visual Studio Installer.
- Core tests build on any OS: `dotnet test tests/ScormFactory.Core.Tests/ScormFactory.Core.Tests.csproj`.
- App: `dotnet build src/ScormFactory.App -f net11.0-maccatalyst` (macOS) or `-f net11.0-windows10.0.19041.0` (Windows).
  In Visual Studio on Windows, select the Windows framework and **Windows Machine** as the debug target, not Mac Catalyst.
  The solution includes the app, so a full-solution build may require the relevant MAUI workloads.

## Application version

The application version is shown in the window title and **Help > About SCORM Factory**. For each
application update, increment `ApplicationDisplayVersion` (major.minor.patch) and the integer
`ApplicationVersion` in `src/ScormFactory.App/ScormFactory.App.csproj`. The displayed version and
assembly version are derived from `ApplicationDisplayVersion`; the increment is a release-maintainer
step, not automatic.

## Template Library location

Choose the Template Library folder at runtime from **Tools > Application Settings**. The app displays
the current location, validates a selected library before switching, and can reload the active library
without restarting. The selected location is stored in the app's local application settings, separately
from project JSON. A selection must contain a readable versioned library either at its root or in a
`TemplateLibrary/` child; invalid selections leave the current location unchanged. If legacy HTML templates
are present in the selected folder or its parent, they are used there. Otherwise, existing schema `1.0`
projects continue to use the packaged legacy-template location.

Existing installations without a saved application setting continue to use the packaged
**`src/ScormFactory.App/Resources/Raw/templatesettings.json`** default (separate Windows and macOS entries):

```json
{ "windows": "C:\\ScormFactory\\Templates", "macOS": "/Users/Shared/ScormFactory/Templates" }
```

Examples: `Samples/templatesettings.windows.example.json`, `Samples/templatesettings.macos.example.json`.
The packaged value remains a deployment fallback; changing the active location no longer requires editing
the file or rebuilding the app.

**Install the legacy templates** into the packaged fallback folder (or into the selected library folder or
its parent to make them active there):

```
<template-folder>/text-page.html          <- Samples/Templates/text-page.html
<template-folder>/assets/styles.css       <- Samples/Templates/assets/styles.css
<template-folder>/assets/course.js        <- Samples/Templates/assets/course.js
```

A page's `templateId` resolves to `<template-folder>/<templateId>.html`. Templates are never modified.
`styles.css` and `course.js` are required. Any additional JavaScript files directly in `assets` (for example
`scorm.js`) are also copied into each generated course and included in its SCORM ZIP and manifest. Reference
them explicitly in the HTML templates using their root-level names, such as
`<script src="scorm.js" defer></script>`; files are not loaded automatically. Asset filenames must be unique
ignoring case. Subdirectories and non-JavaScript extra assets are not copied.

### Versioned library and INF-01 (Phase 2)

Copy the entire **`Samples/TemplateLibrary` folder** into the selected library folder, or into a
`TemplateLibrary/` subfolder of a parent that also contains legacy templates. For example:

```
C:\ScormFactory\Templates\TemplateLibrary\library.json
C:\ScormFactory\Templates\TemplateLibrary\templates\
C:\ScormFactory\Templates\TemplateLibrary\components\
C:\ScormFactory\Templates\TemplateLibrary\layouts\
C:\ScormFactory\Templates\TemplateLibrary\themes\
C:\ScormFactory\Templates\TemplateLibrary\runtimes\
```

Existing installations with `library.json` and these directories directly in the selected folder
continue to work. If both layouts exist, the nested `TemplateLibrary/` takes precedence; its configuration and
packages are not combined with the old files. Back up any customized library before replacing it.
Open the installed `development tests/Text Only.json` to preview or export INF-01. The project selects INF-01
version `1.0.0` explicitly; `library.json` selects the layout, theme and runtime. Generated files run
without the Factory or an AI provider.

The [Phase 0 contracts](docs/design/template-engine-phase-0-contracts.md) describe `library.json`,
package directories, metadata and dependency identities. The IDE discovers packages when this folder
is configured and shows discovery diagnostics in Template Info when the library is present.
Changes trigger a debounced reload; callers can also explicitly call `TemplateLibrary.ReloadAsync`.
`GetSnapshotAsync` rescans from disk and returns an immutable snapshot. Symbolic links within the
library are currently rejected, including links that point inside the library. Edits to external templates,
layout, theme and runtime take effect on the next render without rebuilding or restarting.

The Template Designer provides a searchable, filterable view of discovered template versions and
app-owned draft packages. Create, duplicate, new-version, import, and export operations work on
disabled drafts and do not modify the active library. Imported executable packages require confirmation,
are structurally checked, and lose any imported `validation.json`; see the
[template package archive format](docs/design/template-package-archive-format.md). **Edit Files** opens
an isolated working copy. **Publish** validates and copies a new exact identity, including unsaved
editor buffers, into the library disabled; it never replaces an existing version. Select the published
library entry and use **Enable** to run local fixture validation and enable it separately.

The Component Designer discovers components and their known library references. Component packages can
be created, duplicated, versioned, imported, exported and edited as disabled drafts. Preview renders
example or custom parameters through the existing renderer, either in an isolated host or a compatible
template's standard example. The Validate action checks rendering and dependencies; it does not certify
browser, accessibility or LMS behavior. Preview JavaScript is trusted author code and is not sandboxed.
Component publication and enablement follow the same separate, validated steps; enabled library packages
that depend on a component block disabling it. Editing shared runtime or theme packages is not provided.
Template impact identifies exact-version pages in the open course; component impact reports known library
references. Other projects are not indexed, so these summaries are not a complete project inventory.

Choose **Tools > Export Template Catalogue...** to save the current machine-readable catalogue as JSON;
the application reports how many templates were exported. The catalogue includes a schema and example
project for version `1.1`, exact template identities, content schemas, valid examples, component schemas
and usage descriptions. Media paths in examples are placeholders: supply the referenced local files.
The project schema describes the versioned-template subset; schema `1.0` legacy projects remain supported.
Page IDs and quiz choice IDs must be unique within their respective scopes.

Core exposes the same data via `TemplateLibrary.GetCatalogueJsonAsync`. It
reports library-wide scan errors instead of a successful empty result. A template is included only if
enabled, its fixtures pass the renderer, and its `validation.json` records passing JavaScript,
accessibility, responsive and runtime checks for the current library snapshot fingerprint. The sample
evidence records limited browser and mock SCORM API checks, not a real LMS acceptance test.
Evidence is a **trusted author assertion**, not proof: protect the library from untrusted writers,
perform the stated checks, and refresh evidence after library or renderer changes. The fingerprint
tracks package and library configuration contents, not the application version. Changes to those files
can invalidate evidence even for unrelated templates. Local validation and enablement do not create
browser evidence. An enabled valid template can render in an explicitly pinned course even if missing or
stale evidence excludes it from the catalogue. Catalogue eligibility does not replace target-LMS or desktop
acceptance testing.
The export does not include application settings or library file paths. Package descriptions, schemas
and examples are authored library content and are included verbatim; library authors must keep secrets
and private paths out of those fields before sharing a catalogue.

The library supports INF-01, INF-02, INF-14, INT-01 and QUIZ-01, reusable versioned components, one layout and one theme.
For INF-02, project image paths are relative to the project JSON's folder. PNG, JPEG, GIF and WebP
images are accepted only after path, symlink and file-signature checks; SVG is rejected. Media is copied
to deterministic, content-hashed root-level files in preview and export. Components are invoked from a
template with `component.render "id@version" "contentProperty"`; their declared schemas validate the
selected content property. Identical resources with the same filename are shared; conflicting contents
fail rendering.

Stylesheets currently cannot contain `url(...)` or `@import`, output references must name generated
root-level files, and inline scripts/styles are rejected. Schema references must be local fragments.
Templates and components are trusted presentation code, not a sandbox for untrusted authors.

For package metadata, file roles, schemas, Scriban usage, reload behavior, catalogue eligibility and
release checks, see the [external template library authoring guide](docs/template-library-authoring.md).

Open the installed `development tests/Text and Image.json` with its neighboring `media/` folder to preview the
responsive text-and-image template. `development tests/Process Steps.json` demonstrates the ordered
process-steps template. The component packages and templates are under `Samples/TemplateLibrary/`.
`development tests/Accordion.json` demonstrates INT-01: sections start collapsed when JavaScript
loads, work with Enter and Space, and remain readable without JavaScript.
`development tests/Single Choice.json` demonstrates a two-question quiz; the last submission per
question replaces its previous score, and unanswered questions count as incorrect.

Run the interaction checks with `node --test tests/accordion.test.mjs tests/scorm12-runtime.test.mjs`.

**macOS (sandbox):** a stored path does not grant access. `Platforms/MacCatalyst/Entitlements.plist` enables
the app sandbox, `files.user-selected.read-write` and `files.bookmarks.app-scope`. A folder selected in
Application Settings is persisted as a *security-scoped bookmark* and re-resolved on start-up. The packaged
absolute-path exception remains available for the fallback location. If selected-folder access is missing or
stale, the app reports it and the folder can be selected again.

## Project files and recent projects

### Ready-to-copy Windows resources and test projects

The `Ready to Copy/SCORM Factory` folder contains the templates, assets and
example projects for `C:\ScormFactory`, including `Projects\development tests`.
The separate `Ready to Copy/SCORM Factory Test` folder contains the same example
JSON projects and media: copy its contents into
`C:\ScormFactory\Projects\development tests` to restore them.
The examples use the production template library, not a separate test library.
These folders do not include the application executable; build or install an
application version containing this workflow. The packaged legacy-template
fallback points to `C:\ScormFactory\Templates`; select the versioned library
from **Tools > Application Settings** if it is installed elsewhere.

**Back up existing projects, media, customized templates, and output before
replacing folders.** Application settings and bookmarks live in the app data
directory, not in these resources. A project with media must be moved with its
media files, preserving their relative paths.

Use **New Project**, enter a customer and project name, then select a folder
named `Projects` (the picker starts at the configured factory's `Projects`
folder). The app creates or reuses the customer folder and writes a new JSON
file without overwriting an existing project. Opening a project requires the
structure `Projects/customer/project.json`; move older projects and their
media into that structure first. Save As creates a new file in the same customer
folder, keeping relative media paths valid. Existing projects are not moved
automatically.

Open a JSON project with **Open Project** instead of pasting it into the app. Projects are validated when
opened; the selected file is the source of truth for learning content. Recent projects and their last-opened
timestamps are stored in the local application data directory. Missing files are shown as unavailable, and
removing a recent entry does not delete the project.

The output folder is stored under the application-owned `projectSettings` section of the project JSON and
saved to that same file when changed, for example `"projectSettings": { "outputFolder": "/path/to/output" }`.
Existing project JSON without this section remains supported.
Generation still creates a new version folder beneath the selected project-specific output folder.

## IDE workspace (Phases 1–7)

The app now opens in an IDE-style shell with File, Edit, Project, View, Tools and Help menus, a quick-action
toolbar, activity bar, resizable workspace panels and a status bar. Existing project open/recent-project,
output-folder, generation, SCORM ZIP and generated-output actions remain available through the shell.
Use **Export** to generate a course, then **SCORM ZIP** in the toolbar to package it; the same packaging
command is also available under **Project → Create SCORM 1.2 ZIP**.

The Project Explorer shows the project, output setting, course and its flat list of pages. The Page List
shows the same pages in course order and can be searched by page number, title, page ID or template ID.
Selecting a page in either view updates the other view and the workspace selection. If a search hides the
selected page, the selection remains in the Explorer; clearing the search restores its list highlight.
Selecting a hidden page in the Explorer clears the search so that both views show the selection.

Page titles come from non-blank `content.title` when present; otherwise the page ID is shown. Page
validation starts as **Not checked** and updates after using **Validate Project**. The media management
panel is unavailable; versioned image templates can nevertheless resolve project-relative image files.
The current schema has no chapters, so none are invented.

Selecting a page opens it in a document tab. Multiple pages can remain open independently. The JSON editor
shows one page fragment at a time; valid edits update the in-memory project, while invalid edits leave the
last valid page in place and prevent saving. Save checks that the project file has not changed externally
and writes atomically. Page fragments retain unknown properties; edits cannot change the page ID. Save As
creates a new file in the same customer folder and changes the active project only after it can be reopened.
Unsaved changes are indicated in tabs and the status bar. Closing a dirty document or project, opening or
creating another project, choosing File > Exit, or closing the Windows window offers Save, Discard or
Cancel. Cancel and failed saves leave the current project open. On Mac Catalyst, use File > Exit; native
window close is not intercepted.

The editor uses the built-in MAUI text editor with a numbered gutter, search, copy/paste and bounded undo/
redo. Press Enter in the JSON search field to select the next match. Primary workspace controls have
stable accessibility/test identifiers; the JSON search and editor expose accessibility hints. Validation
and unsaved status is distinguished by text and color. Syntax coloring is not available in this control
and is deferred until a compatible editor can be validated for both supported desktop targets.

The activity bar also offers Template and Component workspaces. Save writes authoring files to the
app's local drafts, not the original library or course project. Open tabs and unsaved edits remain in
memory when switching workspaces. Selecting a different package closes the previous package's tabs
after a Save/Discard/Cancel decision for unsaved edits; Cancel or a failed save keeps the old selection.
JSON and JSON Schema files receive JSON syntax diagnostics in the editor; package validation is a separate
action. The current plain-text control has no syntax highlighting; the proposed Windows WebView editor
prototype and desktop checks remain pending.

The embedded learner preview uses the same Core course renderer as export, with page navigation, explicit
refresh, a short debounce after valid edits, desktop/tablet/mobile viewport widths, zoom, and an explicit
Open in Browser action. Navigation inside the preview is limited to generated course pages and synchronizes
the selected page. JSON-only, split and preview-only layouts are available; split is the default and its
panes remain resizable. A failed render leaves the last successful preview displayed.

Preview output includes the template stylesheet and JavaScript files supported by the existing export
contract. Versioned image templates resolve supported local images relative to the project folder;
audio/video and media management are not implemented. Detailed WebView local-file and viewport/zoom
checks remain pending on Windows and Mac Catalyst.

The Inspector also provides **Page Settings**, **Template Info**, and **Project Settings**. Page Settings
edits the selected page's template ID and existing string content fields; its page ID is read-only while
document tabs use it as stable identity. Project Settings edits the existing course title, identifier and
language fields. Apply updates the in-memory project; **Save** persists through the same conflict-aware
atomic save path. The output folder continues to use the existing validated folder picker.

Template Info reports the legacy HTML file and its required `{{content.name}}` placeholders, or the
selected versioned library package and its schema's required fields. Discovery does not itself imply
catalogue eligibility. Settings absent from the current schema remain unavailable; unknown JSON
properties are preserved.

**Validate Project** checks the course against the shared renderer, updates per-page and project validation
status, reports template errors and unused-content warnings, verifies the configured output folder, and
warns if the project file changed externally. It does not save project JSON or generate a course.
Output-folder write access is checked with a temporary probe file that is removed immediately. Invalid
editor buffers are reported separately from the last valid project model; the previous successful preview
remains available after render failures. The separate media management status is shown as unavailable;
render validation still checks versioned image references.

The status bar shows the project filename, output folder, schema version, validation state, media
availability and saved/unsaved state. Layout mode and supported pane sizes persist in the existing local
application settings JSON using its atomic writer; older settings files receive default preferences.
Window dimensions and runtime version are not persisted or reported because the app has no reliable
cross-platform preference contract for them.

Full template management, Media, Components and Reports remain later-phase work. Their controls remain
disabled or explicitly marked as planned.

## Running the two-page example

1. Install the sample templates and set the template path (above), build and run the app.
2. Open the installed `development tests/Legacy Two Page.json` and click **Choose Output Folder**
   (must not be the template folder or inside it).
3. Click **Generate**, then **Create SCORM 1.2 ZIP**. **Open Course** previews the generated HTML; Next/Previous
   move between `index.html` and `summary.html`.

To preview a page in the IDE, select it in the Page List or open its JSON tab. Valid changes refresh the
embedded preview after a short pause; invalid JSON leaves the last successful preview visible.

## Output structure and versioning

```
<output-root>/version-<yyyyMMdd-HHmmssfff>/
  index.html  summary.html  styles.css  course.js  course-metadata.json
<output-root>/version-<yyyyMMdd-HHmmssfff>-scorm12.zip
```

Every generation creates a new folder; previous versions are never touched. All pages are validated and
rendered in memory before anything is written. On a failure only the folder created by that attempt is removed.
Only one generation runs at a time. The first page is always `index.html`; other pages are `<page-id>.html`
(case-insensitive collisions, including with `index.html`, are rejected). Files are UTF-8 and use relative links only.

## JSON / template contract

- `schemaVersion` is `"1.0"` for legacy projects or `"1.1"` for versioned pages; duplicate JSON properties are rejected.
- `course.title`, `course.identifier`, `course.language` required. `identifier`, page `id`, `templateId`: ASCII letters, digits, `-`, `_`.
- `pages` (ordered, at least one) each have a unique `id`, `templateId`, and `content` object.
  Legacy pages omit `templateVersion` and require string content values. Versioned pages use `"1.1"`,
  pin an exact stable `templateVersion` such as `"1.0.0"`, and validate structured content against
  their template's JSON Schema. Legacy and versioned pages may coexist in a `"1.1"` project.
  No project is automatically migrated; use the JSON editor to change a versioned ID and version together.
- Legacy template placeholders are replaced in one pass; inserted text is never re-scanned.
  - `{{content.<name>}}` – HTML-encoded; use only in HTML text nodes. Missing field → error; unused field → warning.
  - `{{system.courseTitle}}`, `{{system.language}}` (use in `lang`), `{{system.pagePosition}}` (“Page X of Y”),
    `{{system.navigation}}` (the only trusted-HTML value, generated from page order).
- Navigation: first page Next; middle Previous + Next; last Previous + **Finish course** button; single page only Finish.
- **Finish course** calls the one handler in `course.js`: `window.markCourseComplete()` when the SCORM runtime is
  available, otherwise it shows “Course finished in preview mode. No LMS completion was recorded.” Runtime
  lifecycle state is kept in tab-scoped session storage.

## Creating a SCORM 1.2 package

After generating a course, click **SCORM ZIP** in the toolbar (or choose **Project → Create SCORM 1.2 ZIP**).
The app creates
`<version-folder-name>-scorm12.zip` beside the generated course folder. The ZIP contains `imsmanifest.xml`
at its root and declares the course as one SCO, with `index.html` as the launch page.

The shared `course.js` searches the LMS window hierarchy for the SCORM 1.2 `API`, initializes the runtime
once, and uses tab-scoped session state to preserve that initialized session and submitted quiz answers while
the separate HTML pages load. For courses containing QUIZ-01 pages, Finish course writes `cmi.core.score.min`,
`cmi.core.score.max`, and `cmi.core.score.raw` (percentage correct, rounded to the nearest integer; unanswered
questions count as incorrect), then marks completion, commits, and finishes the runtime. Latest valid
submissions replace earlier answers. If an LMS call fails, the runtime reports the failure and keeps local
answers available for retry. A course without quiz pages does not write score fields. Leaving the course
before completion commits and finishes without marking it complete. Open a generated course directly in a
browser to preview interaction and local score; the preview explicitly does not record an LMS result.

This package targets SCORM 1.2 and assumes the LMS exposes its standard API object through the launch window's
parent or opener. Validate the ZIP in the target LMS; behavior when an LMS uses a non-standard launch setup
depends on that LMS.

## Implemented vs. verified

- **Phase 2:** Core tests cover INF-01 fixtures, schema validation, rendering, catalogue evidence, legacy compatibility and SCORM packaging. The user confirmed the generated course worked in their LMS; LMS details were not specified.
- **Phase 3:** Core tests cover INF-02/INF-14 fixtures, component resolution, media validation, resource deduplication, and SCORM packaging. Browser checks cover responsive output and mock SCORM API behavior. The new templates have not been independently accepted in a real LMS.
- **Phase 5:** Core and JavaScript tests cover QUIZ-01 schemas, feedback, score aggregation, SCORM score/status calls and retry failures. The user reports that the Windows ready-to-copy setup works and real-LMS acceptance succeeded; LMS/version details were not provided. See the [Phase 6 acceptance record](docs/design/template-engine-phase-6-acceptance.md).
- **Phase 1 user check:** The user reported that the application opened without errors and looked good; the platform and other workflows were not specified.
- **Phase 7:** Visual/accessibility refinements are in place and the Windows/Mac Catalyst manual smoke-test checklist is in `docs/design/scorm-ide-manual-smoke-test.md`.
- **Desktop verification outstanding:** The Linux environment lacks MAUI workloads; a Mac Catalyst build stops with `NETSDK1147` for missing `maui-tizen` and `wasm-tools`. Mac Catalyst build and IDE/WebView smoke tests remain outstanding. No MAUI UI test project is currently configured.
- SCORM runtime lifecycle was exercised with browser and Node.js mock harnesses; these checks do not replace acceptance in each target LMS.
