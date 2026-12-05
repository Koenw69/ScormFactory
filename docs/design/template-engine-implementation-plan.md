# SCORM Factory Template Engine Foundation — Implementation Plan

## Status and approval boundary

This document is a proposal only. No application code, dependencies, project formats, or sample
templates have been changed. Implementation should begin only after this plan is explicitly approved.

The work is divided into small pull requests. The first implementation PR must resolve the
specification gaps identified below before its scope is considered ready.

## 1. Current architecture assessment

### Application and rendering

- `ScormFactory.Core` is UI-independent and owns parsing, validation, rendering, generation, project
  persistence, and SCORM 1.2 packaging. `ScormFactory.App` is a .NET MAUI desktop application for
  Windows and Mac Catalyst. Core tests use xUnit.
- `CourseRenderService.RenderAsync` parses a complete project JSON file, finds one `<templateId>.html`
  file per distinct page template, reads shared assets, builds navigation, and renders every page.
- `TemplateRenderer` implements a custom one-pass `{{content.name}}` / `{{system.name}}` replacement
  syntax. Content and non-trusted system values are HTML-encoded; only generated navigation is trusted
  HTML. Missing and unsupported placeholders fail rendering.
- `CourseGenerator` calls `CourseRenderService` and writes all rendered pages, copied assets, and
  metadata into a new versioned output directory. `MainPage` calls the same renderer for preview.
  `GeneratorTests.SharedPreviewRendererProducesTheSamePagesAndAssetsAsExport` protects that parity.
- The preview is served from a local cache in the MAUI WebView. Preview and export currently resolve
  the same complete project, rather than using a separate page renderer.
- `ProjectValidator` combines render errors/warnings with output-folder checks. `TemplateCatalog`
  enumerates top-level `.html` files and extracts required content placeholders; it is informational,
  not a metadata/schema-backed registry.
- `Scorm12Packager` creates a SCORM 1.2 ZIP with a root `imsmanifest.xml` and one SCO. The copied
  `Samples/Templates/assets/course.js` searches for the SCORM 1.2 API, manages initialize/commit/finish,
  and records course completion. It does not currently implement quiz scoring.

### Project data and persistence

- Project JSON version `"1.0"` has course metadata and an ordered flat `pages` array. The parser
  requires `content` to be an object whose values are all strings. `CoursePage` consequently exposes
  `IReadOnlyDictionary<string, string>`.
- `ProjectStore` keeps the source JSON, updates page fragments through a JSON tree, and saves through
  an atomic temporary-file replacement. Unknown project/page properties are retained when editing a
  page through that path.
- The existing format has no template version, page hierarchy, media references, theme selection, or
  structured content contract for arrays/objects such as process steps and quiz options.

### Existing template material and specifications reviewed

The repository inventory contains `Samples/Templates/text-page.html`, its shared CSS and JavaScript,
`Samples/sample-course.json`, the README's JSON/template and SCORM 1.2 contracts, and the IDE design
documents. There is no separate SCORM specification document, template catalogue, JSON Schema, or
template specification for INF-01, INF-02, INF-14, INT-01, or QUIZ-01.

The sample's `text-page` identifier is not one of the requested IDs. It demonstrates the current
three-field text page (`title`, `introduction`, `body`), navigation and runtime conventions, but it
cannot be assumed to be the authoritative INF-01 specification. The five template content contracts,
examples, and expected interactions must therefore be supplied or agreed before those implementations
can be accepted. Phase 0 records this as a release-blocking input, rather than inventing fields or
behavior.

### Reusable functionality

Reuse and preserve:

- Project loading, conflict-aware atomic saving, unknown-property preservation, and output-folder
  validation in `ProjectStore`.
- Existing course JSON parsing as the legacy contract during migration; extend rather than silently
  replace it.
- The shared render invocation for preview and export, generation's write-after-success behavior,
  versioned output folders, and the existing file naming/relative-link rules.
- `NavigationBuilder` where its course-navigation behavior remains applicable.
- Existing `course.js` SCORM 1.2 API discovery and lifecycle code. Extend it for assessment data instead
  of introducing a second runtime or changing its API lifecycle.
- Existing SCORM 1.2 manifest generation, MAUI WebView preview, validation UI, status reporting, and
  xUnit project/test conventions.

## 2. Proposed architecture

### Design principles

1. Treat the external template library as versioned data, not compiled application resources.
2. Keep the project JSON as the source of truth; rendering reads it and never mutates or saves it.
3. Use Scriban for data binding, conditionals, iteration, and composition. Do not extend the current
   placeholder syntax into a second template language.
4. Make a single Core rendering pipeline the only route to preview HTML and exported HTML.
5. Keep master layout, page presentation, components, theme, and course runtime separately addressable
   and versioned.
6. Preserve current project behavior by supporting the existing `text-page` contract during migration.
7. Prefer a small number of cohesive services. Keep package discovery/validation details out of the
   MAUI page and keep rendering decisions out of the packager.

### Library and package model

Use the configured external template folder as a library root. A package is identified by its kind,
ID, and independent semantic version. Metadata declares the entry files, JSON Schema, supported
dependencies, and enabled state. Template/component schemas validate their own data; the course schema
continues to validate the project envelope.

Proposed layout (exact filenames and metadata fields are to be fixed in Phase 0):

```text
<template-library>/
  library.json
  layouts/
    basic/1.0.0/
      metadata.json
      layout.sbn
      schema.json
  themes/
    default/1.0.0/
      metadata.json
      theme.css
  templates/
    INF-01/1.0.0/
      metadata.json
      schema.json
      page.sbn
      thumbnail.png
      examples/
        standard.json
        minimal.json
        extensive.json
      tests/
        invalid.json
    INF-02/1.0.0/
      ...
  components/
    ...
  runtimes/
    scorm12/1.0.0/
      metadata.json
      runtime.js
```

The proposed starting set is INF-01 TextOnly, INF-02 TextImageLeft, INF-14 ProcessSteps, INT-01
Accordion, and QUIZ-01 SingleChoice, plus one basic layout, one default theme, and the existing SCORM
1.2 runtime. No designer, additional theme/layout, or other template implementation is included.

The library loader should:

- Discover package directories and validate metadata, IDs, version strings, required files, schemas,
  and dependency declarations.
- Detect duplicate `(kind, id, version)` packages and report both conflicting locations.
- Resolve exact versions where specified and a documented compatible default for legacy content.
- Detect missing/incompatible dependencies and component cycles before a package is eligible.
- Exclude disabled, invalid, ambiguous, or unresolved packages from the AI-facing catalogue.
- Provide explicit reload plus debounced file-system change reload; publish a new immutable catalogue
  snapshot only after discovery/validation completes. A failed reload must report its error; changed or
  unverified packages must not remain eligible through a stale snapshot. A failed library-wide scan
  exposes an error rather than a stale success.
- Avoid keeping template contents compiled into the application. Cache parsed metadata/schema and
  compiled Scriban templates by package path/version, invalidating those entries when reloading.

Template file changes should be visible without recompilation or app restart. Changing the library
root itself remains subject to platform file permissions and configuration. Preserve the current
per-platform folder setting during the first migration; assess whether users also need a runtime
library-root setting in Phase 0.

### Rendering flow

```text
Project JSON
  -> parse project envelope and preserve source data
  -> validate project/page data and template-specific schemas
  -> resolve template ID/version, layout, theme, runtime, and dependencies
  -> build dependency graph; reject missing, incompatible, or cyclic dependencies
  -> render components in dependency order
  -> render page template with a restricted Scriban context
  -> insert page markup into external master layout
  -> apply selected theme and required runtime/resources
  -> validate generated HTML, local resource references, and unresolved template output
  -> return immutable rendered pages, resources, warnings, and errors
       -> IDE preview writes these results to its local preview cache
       -> export writes the same results to a new version directory and packages as requested
```

The renderer should not write to the project, library, or output directory. `CourseGenerator` remains
responsible for writing only after the full render succeeds. Preview and export should consume the same
render result and resource manifest.

Generated courses should contain ordinary HTML, CSS, and JavaScript, with relative local references,
and must not depend on the Factory or an AI provider. The minimal layout/theme/runtime are emitted as
course assets. Keep established output entry points and metadata where feasible so the existing
SCORM packager continues to consume generated output.

### Scriban safety and error behavior

- Compile templates during package validation/reload and surface syntax errors with package ID, version,
  path, and useful line/column information.
- Expose only explicit, read-only data and a small set of approved helpers. Do not expose .NET objects,
  filesystem/network access, arbitrary method invocation, or template-controlled file includes.
- Establish and test an explicit HTML-escaping contract for all untrusted strings, including component
  output and attributes. Any deliberate safe-HTML value must have a narrow, documented path; do not
  treat all rendered strings as trusted.
- Report missing values, invalid schema data, failed partial/component rendering, and unresolved
  output markers as errors. Do not silently substitute empty or success-shaped output.
- Template code is executable presentation logic. Document the trust boundary: the library must be
  writable only by trusted authors; schema validation does not make arbitrary JavaScript safe.

### Shared components, resources, themes, and runtime

- Components are external packages with metadata, schema, examples, HTML/Scriban, optional CSS and
  JavaScript, and declared versioned component dependencies.
- Resolve components with a graph traversal and cycle detection. Merge resources by stable package
  identity/content hash, deduplicating identical resources while reporting filename/content conflicts.
- Components receive validated data and explicit child-component output. Do not permit template paths
  to escape package roots.
- Themes are CSS assets using CSS Custom Properties for shared visual tokens. The basic default theme
  is the only theme in this delivery.
- The external layout owns the document shell and insertion points for rendered content, theme CSS,
  and runtime scripts. The basic layout is the only layout in this delivery.
- The external SCORM 1.2 runtime retains the current API discovery and lifecycle. Quiz behavior reports
  score/status through this existing runtime contract; assessment interaction logic remains separate
  from generic navigation and template presentation.

### Required service boundaries

Names below describe responsibilities, not a mandate to add one class per line. Keep interfaces
minimal and introduce only the abstractions needed for testing and dependency separation.

| Service/interface | Responsibility |
|---|---|
| `ITemplateLibrary` | Discover, validate, reload, and expose an immutable snapshot of package metadata and load status. |
| `ITemplateCatalog` | Resolve an enabled, validated package by kind, ID, and version; expose only eligible templates for the machine-readable catalogue. |
| `IContentSchemaValidator` | Validate project/page/component payloads against the resolved JSON Schemas and return path-specific diagnostics. |
| `ITemplateDependencyResolver` | Resolve versioned dependencies, detect missing/incompatible packages and cycles, and provide deterministic render order. |
| `ICourseRenderService` | Run the complete render pipeline and return pages, deduplicated resources, validation results, warnings, and errors without mutating project JSON. |
| `IGeneratedOutputValidator` | Validate rendered HTML/output structure, local media/resource references, unresolved tokens, and package/runtime compatibility. |
| `CourseGenerator` | Persist a successful render result to a new version directory; retain output safety and failure cleanup. |
| `ProjectValidator` | Combine project/schema/render/output-folder diagnostics without saving or generating files. |
| `Scorm12Packager` | Package generated output using the existing SCORM 1.2 manifest contract. |

`MainPage` should depend on the shared renderer and catalog abstractions rather than selecting template
files or interpreting template metadata itself. Dependency injection should use the existing MAUI
registration pattern.

## 3. Implementation phases and pull requests

Each phase is a separate PR. Later phases depend only on previously accepted phases; phase 0 is a
contract/documentation PR and does not add engine functionality.

### Phase 0 — Resolve contracts and migration rules

**Scope:** Obtain/agree the five template specifications and representative content fixtures; define
metadata, package identity/version rules, dependency version syntax, disabled-package behavior,
legacy version resolution, JSON Schema dialect, and catalogue output shape. Record the approved
contracts and update this plan or companion design documentation. No template engine implementation.

**Decision:** [Phase 0 contracts](template-engine-phase-0-contracts.md) records the schemas, examples,
behavior and migration decisions approved by the user on 2026-12-04. These are newly agreed contracts,
not pre-existing template specifications. Phase 1 was separately authorized on 2026-12-04.

**Acceptance criteria**

- Each requested template has an agreed schema and standard/minimal/extensive/invalid example.
- Accordion interaction and accessibility expectations are explicit.
- SingleChoice answer, feedback, attempt, score, completion, and SCORM 1.2 reporting behavior are
  explicit.
- The old project schema's string-only content migration and version-selection rules are documented.
- Library metadata, package version semantics, dependency resolution, enabling/disabling, and AI
  catalogue eligibility are specified sufficiently for deterministic tests.
- No invented template fields or undocumented legacy fallbacks remain.

### Phase 1 — External package discovery and catalogue

**Scope:** Add the library/package model, metadata validation, semantic version parsing, discovery,
duplicate detection, enabled state, reload snapshots, and machine-readable eligible-template catalogue.
Do not render the five new templates yet. Keep the existing renderer operational.

**Acceptance criteria**

- Packages are loaded from disk and edits are visible after reload without rebuilding.
- Invalid metadata, duplicate identities, invalid versions, and missing package files produce
  actionable diagnostics and are not listed as usable templates.
- Disabled or invalid packages never appear in the machine-readable catalogue.
- Reload is atomic: readers see either the previous snapshot or the complete new snapshot.
- Catalog tests cover valid packages, malformed metadata, duplicates, disable/enable, and reload.

### Phase 2 — Schema validation and complete INF-01 pipeline

**Scope:** Add Scriban and the selected JSON Schema validator in Core; implement the single rendering
pipeline, generated-output checks, one basic external layout, one default external theme, and INF-01
TextOnly. Adapt preview, validation, and generation to consume the shared result. Maintain the legacy
`text-page` behavior through the documented compatibility path.

**Acceptance criteria**

- INF-01 is discovered from disk, schema-validated, rendered with data binding, and included in the
  eligible catalogue only when enabled and validated.
- Standard, minimal, extensive, and invalid fixtures pass/fail as specified.
- Escaping, conditional/iteration behavior, unresolved variables, malformed templates, required
  fields, and output references have focused automated coverage.
- Preview and export produce byte-identical rendered HTML and equivalent resources from the same
  project input.
- Master layout and theme are external files; changing them and reloading changes output without a
  rebuild or restart.
- The pipeline does not modify source project JSON and performs no AI calls.
- Existing project-open/edit/save, preview, generation, and SCORM ZIP workflows remain operational.

### Phase 3 — Components and non-interactive templates

**Scope:** Implement component package resolution/rendering, resource deduplication, and dependency
validation. Add INF-02 TextImageLeft and INF-14 ProcessSteps using their approved schemas. These are
the first templates to exercise media and structured iteration.

**Acceptance criteria**

- Components can be reused by templates, independently versioned, schema-validated, and disabled.
- Missing/incompatible dependencies and direct or indirect cycles are rejected with an actionable
  dependency path.
- Identical resources are included once; conflicting resources are reported, not silently overwritten.
- INF-02 and INF-14 render their standard/minimal/extensive examples and reject invalid examples.
- Media references resolve only to safe project-relative files as specified in the Phase 0 proposal;
  missing or unsafe paths fail.
- Output remains standalone and all page resources are available in preview and exported courses.

### Phase 4 — Interactive Accordion

**Scope:** Add INT-01 Accordion with external interaction assets, component integration, and its
approved keyboard/accessibility behavior. Keep the feature independent of quiz scoring.

**Acceptance criteria**

- Accordion schema, dependencies, examples, and generated behavior are validated.
- Keyboard operation, focus visibility, semantic expanded state, and accessible names pass the
  agreed automated/manual checks.
- Interaction works in standalone generated HTML and the IDE WebView without Factory services.
- Preview and export use the same rendered markup and scripts.

### Phase 5 — SingleChoice assessment and SCORM reporting

**Scope:** Add QUIZ-01 SingleChoice and extend the existing SCORM 1.2 runtime for the agreed score,
feedback, and completion behavior. Do not add a second runtime or change the launch/package format
unless the approved specification requires it.

**Acceptance criteria**

- Validated quiz data renders answer choices, feedback, and score/results according to the agreed
  behavior; invalid choices/answers are rejected.
- Automated JavaScript tests cover correct/incorrect answers, score boundaries, repeated interaction,
  and preview behavior without an LMS API.
- Runtime tests verify SCORM 1.2 score/status calls and error reporting against a controlled mock API.
- Generated package contains only local resources and has a correct SCORM 1.2 manifest.
- Package is imported and exercised in at least one real target LMS; record LMS/version, launch,
  navigation, score, completion, and observed results before declaring LMS acceptance.

### Phase 6 — Hardening and release acceptance

**Scope:** Complete regression, accessibility, responsive, runtime-compatibility, security-boundary,
and platform smoke checks; update user/developer documentation and sample library. Address only
template-engine issues found by these checks.

**Acceptance criteria**

- All five enabled templates and required packages appear in the machine-readable catalogue; invalid
  or disabled packages do not.
- Full automated test suite passes, including existing persistence, workspace, render, and packaging
  tests.
- Windows and Mac Catalyst checks cover library permissions/reload, IDE preview, generation, and ZIP
  export.
- Real LMS acceptance has been recorded, or is explicitly reported as outstanding rather than claimed.
- Documentation explains package authoring, supported schemas, reload behavior, errors, compatibility,
  and trusted-library requirements.

## 4. Testing strategy

### Unit tests

- Metadata parsing, package identity/version validation, duplicate detection, enablement, reload
  snapshots, catalogue filtering, and error diagnostics.
- JSON Schema validation for valid/minimal/extensive/invalid content and precise instance paths.
- Scriban binding, conditionals, loops, component composition, escaping, missing values, malformed
  templates, and unresolved markers.
- Dependency version selection, missing/incompatible dependency detection, cycles, deterministic order,
  resource hashing/deduplication, and resource conflicts.
- Generated-output validator checks for HTML structure, local resource links, unsafe/escaping paths,
  missing media, unresolved variables, and required runtime assets.

### Integration and regression tests

- Render each required fixture through the real external package loader and complete rendering pipeline.
- Assert preview and generation consume equivalent render results and output resources.
- Generate and inspect a SCORM 1.2 ZIP: root manifest, launch page, declared local files, and no
  undeclared dependencies.
- Preserve existing tests for project format, unknown-property retention, atomic/conflict-aware saves,
  output folder safety, generation isolation, and package behavior.
- Verify rendering failures do not mutate JSON or write partial generated courses.

### Browser/runtime tests

- Execute component and quiz JavaScript in a headless browser where available; use a mocked SCORM 1.2
  API for initialize, score, status, commit, and finish assertions.
- Check interaction behavior, keyboard access, responsive widths, console/runtime errors, and local
  resource loading.
- Keep target-LMS acceptance separate from unit tests: a simulated API does not prove LMS integration.

### Manual acceptance

- On Windows and Mac Catalyst, test external library permissions, edits plus reload, preview, export,
  generated standalone course, and SCORM ZIP creation.
- In a real LMS, import and launch the package; verify navigation and the agreed quiz score/completion
  values in the LMS grade/progress views. Record environment and evidence.

## 5. Backward compatibility considerations

- Do not require conversion of existing project files or discard unknown JSON properties.
- Keep schema version `"1.0"` readable. Make any optional metadata/version fields additive and
  backward-compatible; if structured content requires a schema-version change, define an explicit
  migration or dual-read contract before implementation.
- Preserve the current `text-page` sample and legacy string fields until users have a supported
  migration path. Do not silently reinterpret its placeholders as Scriban or change legacy output.
- Define deterministic resolution for old pages that contain only `templateId` and no version. New
  authoring should be able to pin an exact version so later library updates cannot unpredictably
  change a course.
- Preserve generated `index.html`, page filenames, `course-metadata.json`, relative links, and
  SCORM 1.2 packaging assumptions unless a compatibility test demonstrates a necessary change.
- Continue rendering in memory before export writes. A failed library reload or render must not corrupt
  existing project or output files; stale validation must not leave changed packages catalogue-eligible.
- Preserve current preview behavior that retains the last successful preview after a failed render.
- Keep current project persistence and application preferences file-based; do not add a database.
- Pin the external runtime version in generated output/metadata so an already-exported course remains
  independent of future library changes.

## 6. Risks and unresolved questions

1. **Missing source specifications:** The requested five template definitions and schemas are absent.
   Who provides/approves their field names, semantics, examples, accessibility behavior, and quiz rules?
   This is a blocker for Phase 0 exit.
2. **Structured content migration:** The current parser rejects non-string content values. Process steps,
   accordion sections, and quiz options naturally require arrays/objects. Should schema version `"1.0"`
   be extended to accept structured content, or should a new project schema version and migration be
   introduced?
3. **Legacy template resolution:** Should the existing `text-page` be retained as an explicit legacy
   package, mapped to INF-01, or eventually deprecated? If mapped, confirm that current fields and output
   are semantically identical.
4. **Version policy:** Confirm semantic versioning, exact-version pinning, and the default resolution
   policy for old unpinned project pages. A moving “latest” choice can make identical project JSON render
   differently after library updates.
5. **JSON Schema validator:** Select a maintained .NET library and supported JSON Schema dialect during
   Phase 0/1; ensure licensing, offline use, diagnostics, and compatibility with the chosen target
   framework are acceptable. The current handwritten parser is not a JSON Schema implementation.
6. **Scriban escaping:** Verify the selected Scriban API/version and establish safe, context-appropriate
   HTML and attribute escaping. A template engine is not itself a security boundary.
7. **Executable template trust:** External JavaScript and Scriban templates are code from the app's
   perspective. Define who may write to the library, whether package signatures or trusted directories
   are needed, and how UI warnings should distinguish trusted local templates from untrusted content.
8. **Filesystem reload portability:** File watcher behavior differs across operating systems and
   filesystems. Provide explicit reload and robust debouncing/re-discovery; do not promise a change was
   loaded until the catalogue snapshot reports success.
9. **Media model:** Existing project JSON has no media-path convention. Agree how project-owned media is
   referenced, copied, validated, and kept portable without permitting path traversal or absolute
   external dependencies.
10. **SCORM 1.2 quiz mapping:** Agree the LMS interpretation for `cmi.core.score.raw`, min/max, lesson
    status, retries, and completion before implementing QUIZ-01. Real LMS behavior can differ from a
    mock API.
11. **Rendering/output validation scope:** Static HTML/resource checks cannot prove arbitrary JavaScript
    correctness. Establish which checks are mandatory in CI and which require browser or manual LMS
    acceptance.
12. **Library root configuration (resolved for foundation hardening):** The active versioned library
    root is selected through Tools > Application Settings, persisted in local application settings, and
    can be reloaded without restarting. Packaged per-platform settings remain the fallback for existing
    installations. Legacy HTML templates continue to resolve from the selected folder or its parent when
    present, or from the packaged legacy-template location otherwise.
13. **Platform acceptance:** Current repository documentation says Windows and Mac Catalyst desktop
    builds/smoke tests and real LMS package acceptance are outstanding. Plan schedule and test
    environments accordingly.

## 7. Definition of done for the overall delivery

- External templates/components/layout/theme/runtime are discovered and versioned independently of the
  compiled app, and reload works without restart.
- The five requested templates have approved schemas/fixtures, are validated, and render correctly.
- Components are reusable; dependency failures/cycles are detected and shared resources are deduplicated.
- Only validated, enabled templates are published in the machine-readable catalogue.
- Preview and export use the same rendering pipeline; rendering leaves source project JSON unchanged.
- Generated HTML/CSS/JavaScript run without the Factory or AI services.
- Existing IDE, project persistence, SCORM 1.2 packaging, and backward-compatible projects remain
  operational.
- Automated tests pass, platform smoke checks are recorded, and real LMS acceptance is completed or
  transparently documented as outstanding.
