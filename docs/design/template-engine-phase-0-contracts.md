# Template engine Phase 0: proposed contracts

## Status and scope

**Approved on 2026-12-04; not yet implemented.** The repository contains no prior specifications,
catalogue, or schemas for the five requested template IDs. The fields and behaviors below are therefore
the approved Phase 0 proposals, not claims about pre-existing specifications. Phase 1 was separately
authorized on 2026-12-04.

This document defines version 1.0.0 of the five initial template contracts, the project migration,
library and catalogue contracts, validation gates, and acceptance examples. It does not implement a
template engine, schemas in the runtime, a designer, or additional templates.

## 1. Project format and migration

### Existing projects

- Continue to read schemaVersion `"1.0"` with its current rules, including string-only `content`.
  Existing `templateId` values resolve exclusively to the current top-level `<id>.html` legacy renderer
  and existing `assets` contract. Do not silently map `text-page` to INF-01 or reinterpret old
  placeholders as Scriban. Existing `"1.0"` files remain usable without adding any property.
- Preserve unknown properties, page order, identifiers, save-conflict checks, atomic writes, and
  output-folder behavior. Opening, rendering, validating, or exporting must not migrate or save a
  project.
- A missing legacy template is an error; never substitute a new template with the same ID.

### New structured projects

- Introduce project schemaVersion `"1.1"` as an additive, explicit opt-in. Keep the existing root,
  course and page envelope and existing validation for identifiers, language, pages and output
  settings. `content` is a JSON object and may contain structured values. New pages using a library
  package have an exact `templateVersion`; both `templateId` and `templateVersion` are required for
  such pages. No unpinned library package is selected automatically.
- A `"1.1"` project may contain an existing legacy page without `templateVersion`; it follows the
  legacy rendering path. A page with `templateVersion` follows the library path exclusively, including
  when its ID happens to match a legacy file. Missing, disabled, or invalid exact versions fail with
  an actionable error. A `"1.0"` project containing `templateVersion` must fail explicitly rather than
  silently ignoring a request to pin a package.
- The default layout, theme and SCORM 1.2 runtime are explicitly pinned in the library configuration
  described below; their exact versions and content fingerprints are recorded in generated metadata.
  Their selection is not persisted into project JSON by rendering.
- Upgrading a `"1.0"` project is an explicit user action in a later implementation: change the schema
  version while preserving unknown properties and legacy pages; replace an individual page with a
  library template only after its content has been edited to satisfy the new schema and its exact
  version selected. Do not automatically convert fields. A failed edit or upgrade leaves the source
  unchanged. Existing editors must round-trip nested content; until a structured settings editor exists,
  preserve nested fields and edit them through JSON rather than flattening or losing them.

Example page within a `"1.1"` project:

```json
{
  "id": "welcome",
  "templateId": "INF-01",
  "templateVersion": "1.0.0",
  "content": {
    "title": "Welcome",
    "body": "Start here."
  }
}
```

## 2. Library and catalogue contract

### Package identity and metadata

- The versioned library root is selected at runtime through Application Settings. It may be the
  library directory itself or a parent containing `TemplateLibrary/`. Legacy top-level HTML templates
  in the selected folder or its parent are used there; otherwise the packaged legacy-template folder
  remains available for projects without a pinned template version.
- Package kinds are `template`, `component`, `layout`, `theme`, and `runtime`. Package identity is
  `(kind, id, version)`. IDs use ASCII letters, digits, hyphens and underscores; comparisons and
  collision detection are case-insensitive across all supported platforms. Preserve original spelling
  for display. Versions are exact stable SemVer `major.minor.patch` values, without prerelease or build
  suffixes in this first release. No implicit latest version, ranges, or fallback are supported.
- A package directory is `<plural-kind>/<id>/<version>/`, with required `metadata.json`. Its declared
  identity must match the directory identity. Duplicate identities invalidate every duplicate; report
  all locations. Case-only collisions are duplicates even on case-sensitive filesystems.
- Metadata uses `formatVersion: "1.0"`, `kind`, `id`, `version`, `name`, `description`, `enabled`,
  `files`, and `dependencies`. `enabled` is an explicit Boolean, not inferred from missing data.
  Dependencies are a list of `{ "kind", "id", "version" }` exact identities. Unknown metadata
  properties are rejected in format 1.0. File paths in `files` are relative to the package root.
- `name` and `description` are nonblank strings. `files` is an object containing only the keys
  specified for its kind. `html`, `schema`, `thumbnail`, and `example` are nonblank path strings;
  `css` and `js` are arrays of distinct nonblank path strings. `examples` is an object with exactly
  the four named nonblank path strings. `dependencies` is an array, possibly empty, of distinct exact
  identities; each identity has exactly the three stated string properties. Missing required properties,
  unexpected types/properties, unsupported kinds and invalid identities are errors.
- Required file keys by kind:
  - Template: `html`, `schema`, `thumbnail`, and `examples` with `standard`, `minimal`, `extensive`,
    `invalid`. Optional `css` and `js` are arrays of paths.
  - Component: `html`, `schema`, `example`; optional `css` and `js` arrays.
  - Layout: `html`; optional `css` and `js` arrays.
  - Theme: `css`, a nonempty array.
  - Runtime: `js`, a nonempty array.
- A declared file must exist, be readable and resolve inside its package, including after resolving
  symlinks. Reject absolute paths, `..`, symlink escapes, duplicate paths and case-insensitive resource
  collisions; do not fetch remote dependencies. Metadata and schemas use UTF-8.
- `library.json` declares `formatVersion: "1.0"` and exact `layout`, `theme`, and `runtime` identities.
  The selected packages and every transitive dependency must be enabled and valid. This configuration is
  version-controlled with the library, not injected into project JSON. Its only allowed properties are
  `formatVersion`, `layout`, `theme`, and `runtime`, all required; each selection has exactly `id` and
  `version` string properties. The selection's kind is implied by its property name.
- Dependencies refer only to components in this first release. Resolve them transitively in declared
  order, render children before parents, deduplicate identical identities, and report a complete path
  for a missing, disabled, invalid or cyclic dependency. Different versions are distinct identities;
  incompatible resource names must fail rather than overwrite. The library's layout, theme, runtime,
  and each selected template may declare component dependencies.

Illustrative metadata (not a complete package):

```json
{
  "formatVersion": "1.0",
  "kind": "template",
  "id": "INF-01",
  "version": "1.0.0",
  "name": "TextOnly",
  "description": "A heading and text.",
  "enabled": true,
  "files": {
    "html": "page.sbn",
    "schema": "schema.json",
    "thumbnail": "thumbnail.png",
    "examples": {
      "standard": "examples/standard.json",
      "minimal": "examples/minimal.json",
      "extensive": "examples/extensive.json",
      "invalid": "tests/invalid.json"
    },
    "css": [],
    "js": []
  },
  "dependencies": []
}
```

For example:

```json
{
  "formatVersion": "1.0",
  "layout": { "id": "basic", "version": "1.0.0" },
  "theme": { "id": "default", "version": "1.0.0" },
  "runtime": { "id": "scorm12", "version": "1.0.0" }
}
```

### Validation and publication

- Use JSON Schema Draft 2020-12 for content schemas. Schema validation must not fetch network
  references. `$ref` may refer only to local fragments within the same schema document in this phase.
  Duplicate JSON keys are errors. Schema validation is followed by the semantic checks specified below;
  both are required to accept content.
- A template is **validated** only when metadata, declared files, schema, Scriban syntax, dependency
  graph, standard/minimal/extensive/invalid fixtures, generated HTML and local resource checks all pass,
  and its required browser interaction, accessibility, responsive and runtime-compatibility checks pass.
  Invalid fixtures must be rejected; the other fixtures must be accepted. Checks are identified and
  recorded with their tool/version, result and a fingerprint over the package, its resolved dependencies,
  selected layout/theme/runtime and their assets. A metadata flag alone cannot establish validation.
- Publication is fail-closed: a changed or unverified package or dependency is not catalogue-eligible
  until the checks for its new fingerprint pass. Any failed, missing or stale required evidence makes it
  ineligible. A validation run must not publish the package while only a subset of checks has passed.
  The explicit reload action and debounced watcher rebuild an immutable snapshot. Existing in-flight
  renders may finish with their captured snapshot; new renders and catalogue reads must not use a stale
  success for changed files. Unreadable/invalid packages are reported and excluded. If the root cannot be
  scanned reliably, report the failure and expose no new eligible results rather than silently presenting
  stale validation as current.
- Changing any file or disabling a dependency invalidates its dependants. Re-enabling a package does not
  bypass validation. Diagnose disabled, invalid, duplicate, unresolved and stale packages in the IDE;
  never return them as eligible choices to an AI agent.
- Eligible catalogue entries are JSON containing a catalogue format version, snapshot fingerprint, and
  an array of template records with `id`, `version`, `name`, `description`, embedded content `schema`,
  and exact `dependencies`. They contain no local absolute paths or unverified entries. Sort entries by
  ID and version for deterministic output. An empty array is valid when none are eligible; a failed
  library scan must instead report an error.

Foundation Hardening Phase 3 extends the `1.0` catalogue additively: it includes supported project
versions, a versioned-page `1.1` project schema and guidance, three passing content examples and an example
project per template, plus schemas and examples for transitive component dependencies. Descriptions,
schemas and examples are supplied by library authors; they must not contain secrets or private paths.
Evidence remains an author assertion, not independent certification.

Phase 2 implementation note: `validation.json` is a trusted library author's record of the browser
checks, not a cryptographically verified test result. It records a fingerprint of the entire library
snapshot (excluding the evidence file), so unrelated library changes also invalidate it. The fingerprint
does not identify the renderer version; rerun the browser checks and refresh the evidence when the
renderer changes. The sample evidence covers only the specific browser and mock SCORM API checks
listed in that file; it does not establish real LMS or desktop-platform acceptance.

Example shape:

```json
{
  "formatVersion": "1.0",
  "snapshotFingerprint": "sha256:<digest>",
  "templates": [
    {
      "id": "INF-01",
      "version": "1.0.0",
      "name": "TextOnly",
      "description": "A heading and text.",
      "schema": { "type": "object" },
      "dependencies": []
    }
  ]
}
```

The abbreviated schema in this shape example is illustrative only; actual entries contain the complete
approved schema, including its `$schema` declaration.

### Rendering and resources

- The pipeline validates the project and content, resolves the exact package/dependency snapshot,
  renders components then the page and master layout, applies the theme/runtime, validates output, and
  returns a complete in-memory result. Preview and export consume the same result. Rendering never
  changes project JSON and uses no AI service.
- Plain-text content is escaped for its output context. Only renderer-produced, validated component and
  navigation markup may enter trusted HTML slots. Content is never interpreted as HTML, CSS, JavaScript,
  or a template expression. Disallow inline script construction from content and unsafe URL schemes.
- A template invokes a declared direct dependency with `component.render "id@version" "contentProperty"`.
  The named property is read from the current `content` object and validated against that component's
  schema. Component templates use the same helper for their direct dependencies, with the property
  read from their component input object. Exact identity matching prevents templates from invoking
  undeclared packages; returned markup is still subject to complete page output validation.
  `component_instance` is a page-local sequence number available in component templates for generating
  unique IDs; combine it with a component-specific prefix and the loop index.
- Project media references are relative paths rooted at the directory containing the project JSON.
  They must name regular, readable files inside that root after symlink resolution. Reject absolute paths,
  URLs, query/fragment parts, backslashes, `.`/`..` path segments and escapes. Percent characters are
  rejected in the stored path to avoid ambiguous decoding. Accept PNG, JPEG, GIF and WebP only for
  INF-02; SVG is rejected unless a future renderer can prove it safe for image use. Copy approved media
  into generated local assets and write escaped relative URLs; no remote requests are needed.
- Assets are deduplicated by content hash when compatible, with deterministic output paths. Different
  bytes assigned the same case-insensitive output path cause a diagnostic. Update preview/generation
  writers and `Scorm12Packager` to support any nested output paths and manifest every generated file;
  retain `index.html` and the single-SCO SCORM 1.2 launch contract. Do not let ZIP entries escape the
  generated root.
- Phase 3 emits media as root-level `media-<sha256>.<extension>` files, preserving compatibility with
  the current preview writer and SCORM packager. Package fingerprints cover every regular package file
  except `validation.json`, including fixture media; only declared resources are emitted in courses.

## 3. Template content contracts

Each schema below describes the page's `content` only. All strings are plain text. Required strings
must contain a non-whitespace character. `additionalProperties: false` applies to the new template
content, not to the existing project envelope. The schema blocks and example blocks in this section
are proposals to be converted into external package files during implementation.

### INF-01 — TextOnly

Present `title` as the page heading and `body` as text, preserving paragraph/line breaks as text.
`introduction`, if present, precedes the body.

```json
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "type": "object",
  "required": ["title", "body"],
  "properties": {
    "title": { "type": "string", "minLength": 1, "pattern": "\\S" },
    "introduction": { "type": "string", "minLength": 1, "pattern": "\\S" },
    "body": { "type": "string", "minLength": 1, "pattern": "\\S" }
  },
  "additionalProperties": false
}
```

Standard:

```json
{"title":"Welcome","introduction":"Start here.","body":"Read the introduction before continuing."}
```

Minimal:

```json
{"title":"Welcome","body":"Start here."}
```

Extensive:

```json
{"title":"A longer introduction","introduction":"Review the objectives and context before proceeding.","body":"First paragraph: this course introduces the topic in detail.\n\nSecond paragraph: take time to review each step and return to earlier pages if needed.\n\nThird paragraph: use the navigation controls to continue."}
```

Invalid (missing `body`):

```json
{"title":"Welcome"}
```

### INF-02 — TextImageLeft

Display the image before the text in reading order and to its left at wide viewports; stack it above
the text on narrow screens. `alt` is required; use an empty string only for a deliberately decorative
image. Paths follow the project media rules above.

```json
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "type": "object",
  "required": ["title", "body", "image"],
  "properties": {
    "title": { "type": "string", "minLength": 1, "pattern": "\\S" },
    "body": { "type": "string", "minLength": 1, "pattern": "\\S" },
    "image": {
      "type": "object",
      "required": ["src", "alt"],
      "properties": {
        "src": { "type": "string", "minLength": 1, "pattern": "\\S" },
        "alt": { "type": "string" },
        "caption": { "type": "string", "minLength": 1, "pattern": "\\S" }
      },
      "additionalProperties": false
    }
  },
  "additionalProperties": false
}
```

Standard:

```json
{"title":"A workspace","body":"Review this workspace.","image":{"src":"media/workspace.png","alt":"A desk with a notebook"}}
```

Minimal:

```json
{"title":"Example","body":"Observe the image.","image":{"src":"media/example.png","alt":""}}
```

Extensive:

```json
{"title":"Workspace details","body":"Observe the layout, the materials on the desk, and how the different elements are arranged.\n\nUse the caption as additional context.","image":{"src":"media/workspace-detail.png","alt":"A desk with a notebook, lamp, and laptop","caption":"An example workspace arranged for a lesson."}}
```

Invalid (missing alternative text):

```json
{"title":"Example","body":"Observe the image.","image":{"src":"media/example.png"}}
```

The examples' media paths are placeholders; the package's actual validation fixtures must supply
corresponding local files. Also test missing files, traversal, unsafe SVG, and disallowed extensions.

### INF-14 — ProcessSteps

Render `steps` as an ordered list, in source order. Each step has a heading and description.

```json
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "type": "object",
  "required": ["title", "steps"],
  "properties": {
    "title": { "type": "string", "minLength": 1, "pattern": "\\S" },
    "introduction": { "type": "string", "minLength": 1, "pattern": "\\S" },
    "steps": {
      "type": "array",
      "minItems": 1,
      "items": {
        "type": "object",
        "required": ["title", "body"],
        "properties": {
          "title": { "type": "string", "minLength": 1, "pattern": "\\S" },
          "body": { "type": "string", "minLength": 1, "pattern": "\\S" }
        },
        "additionalProperties": false
      }
    }
  },
  "additionalProperties": false
}
```

Standard:

```json
{"title":"Process","steps":[{"title":"Prepare","body":"Gather materials."},{"title":"Review","body":"Check the result."}]}
```

Minimal:

```json
{"title":"Process","steps":[{"title":"Start","body":"Begin."}]}
```

Extensive:

```json
{"title":"A complete process","introduction":"Follow the steps in order.","steps":[{"title":"Prepare","body":"Gather the required materials and review the objective."},{"title":"Plan","body":"Choose an approach and identify any constraints."},{"title":"Act","body":"Carry out the work and record the result."},{"title":"Review","body":"Compare the result with the objective."},{"title":"Improve","body":"Make a note of anything to change next time."}]}
```

Invalid (no steps):

```json
{"title":"Process","steps":[]}
```

### INT-01 — Accordion

Render all sections initially collapsed. Each heading contains a native button with an accessible name,
`aria-expanded`, and `aria-controls` pointing to its unique panel. Enter and Space toggle the focused
button; Tab and Shift+Tab move normally. Multiple panels may be open simultaneously. Hidden panels are
not focusable. Expanded content follows its trigger in reading order. IDs are unique per rendered page,
focus remains visible, and interactions work without a mouse. If JavaScript is unavailable, content
must remain accessible rather than permanently hidden.

```json
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "type": "object",
  "required": ["title", "sections"],
  "properties": {
    "title": { "type": "string", "minLength": 1, "pattern": "\\S" },
    "sections": {
      "type": "array",
      "minItems": 1,
      "items": {
        "type": "object",
        "required": ["title", "body"],
        "properties": {
          "title": { "type": "string", "minLength": 1, "pattern": "\\S" },
          "body": { "type": "string", "minLength": 1, "pattern": "\\S" }
        },
        "additionalProperties": false
      }
    }
  },
  "additionalProperties": false
}
```

Standard:

```json
{"title":"More information","sections":[{"title":"Overview","body":"Read the overview."},{"title":"Details","body":"Read the details."}]}
```

Minimal:

```json
{"title":"More information","sections":[{"title":"Overview","body":"Read more."}]}
```

Extensive:

```json
{"title":"Reference topics","sections":[{"title":"Overview","body":"Read a detailed overview of the topic."},{"title":"Preparation","body":"Prepare the materials and check the requirements."},{"title":"Procedure","body":"Follow the procedure in order, and review the result."},{"title":"Additional context","body":"Consult the supporting context when needed."},{"title":"Summary","body":"Review the key points before continuing."}]}
```

Invalid (section missing body):

```json
{"title":"More information","sections":[{"title":"Overview"}]}
```

### QUIZ-01 — SingleChoice

Present one question with at least two radio choices and a Submit button. Choice IDs must be unique
within the question, and exactly one choice is correct. The schema enforces exactly one correct choice;
unique IDs are an additional semantic validation rule. Do not expose correctness or feedback as visible
text until submission. Validation failures identify the page and the offending JSON path.

```json
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "type": "object",
  "required": ["title", "question", "choices", "feedback"],
  "properties": {
    "title": { "type": "string", "minLength": 1, "pattern": "\\S" },
    "question": { "type": "string", "minLength": 1, "pattern": "\\S" },
    "choices": {
      "type": "array",
      "minItems": 2,
      "items": {
        "type": "object",
        "required": ["id", "text", "correct"],
        "properties": {
          "id": { "type": "string", "pattern": "^[A-Za-z0-9_-]+$" },
          "text": { "type": "string", "minLength": 1, "pattern": "\\S" },
          "correct": { "type": "boolean" }
        },
        "additionalProperties": false
      },
      "contains": { "type": "object", "required": ["correct"], "properties": { "correct": { "const": true } } },
      "minContains": 1,
      "maxContains": 1
    },
    "feedback": {
      "type": "object",
      "required": ["correct", "incorrect"],
      "properties": {
        "correct": { "type": "string", "minLength": 1, "pattern": "\\S" },
        "incorrect": { "type": "string", "minLength": 1, "pattern": "\\S" }
      },
      "additionalProperties": false
    }
  },
  "additionalProperties": false
}
```

Standard:

```json
{"title":"Knowledge check","question":"Which is a primary color?","choices":[{"id":"a","text":"Blue","correct":true},{"id":"b","text":"Green","correct":false},{"id":"c","text":"Orange","correct":false}],"feedback":{"correct":"Correct.","incorrect":"Try reviewing the material."}}
```

Minimal:

```json
{"title":"Check","question":"Choose yes.","choices":[{"id":"yes","text":"Yes","correct":true},{"id":"no","text":"No","correct":false}],"feedback":{"correct":"Correct.","incorrect":"Incorrect."}}
```

Extensive:

```json
{"title":"Review the process","question":"Which action should happen before reviewing the result?","choices":[{"id":"prepare","text":"Prepare the materials","correct":false},{"id":"act","text":"Carry out the planned work","correct":true},{"id":"archive","text":"Archive an unrelated document","correct":false},{"id":"skip","text":"Skip the process entirely","correct":false}],"feedback":{"correct":"Correct. Carry out the work before reviewing its result.","incorrect":"Review the process steps and choose the action immediately before the review."}}
```

Invalid (two correct choices):

```json
{"title":"Check","question":"Choose one.","choices":[{"id":"a","text":"A","correct":true},{"id":"b","text":"B","correct":true}],"feedback":{"correct":"Correct.","incorrect":"Incorrect."}}
```

#### Interaction, score and SCORM 1.2 proposal

- Associate all radio buttons with a fieldset and legend, with explicit labels; Submit is a native
  button. If no answer is selected, announce an actionable error and do not record an attempt. After
  a valid submission show the matching feedback in an accessible live status region. Selection can be
  changed and resubmitted without a retry limit; the latest valid submission replaces the prior result
  for that page. Unsubmitted selection changes do not replace the last submitted result.
- Store submitted results in tab-scoped session storage, scoped to the current course launch and page
  ID. Restore the last submitted result and feedback when navigating back within that launch. Do not
  promise restoration after closing the browser or a new LMS launch. If storage is unavailable, show an
  explicit error and do not claim a persistent score was recorded.
- Score is the percentage of quiz pages answered correctly on their latest submission, rounded to the
  nearest integer: `round(100 * correct / totalQuizPages)`. Unsubmitted quiz pages count as incorrect;
  a course without quizzes does not write a score. A duplicate page ID remains a project error.
- Submitting an answer changes local session state; it does not call `LMSFinish`. On Finish course,
  calculate the course score and, if there are quiz pages, set `cmi.core.score.min` to `0`, max to
  `100`, and raw to the calculated integer before committing. Keep the current completion rule:
  set `cmi.core.lesson_status` to `completed` on Finish regardless of score, with no pass/fail
  threshold. Navigation and incomplete/unload handling continue to use the existing SCORM runtime.
- Check each SCORM call's result. On set/commit failure, surface the LMS error and do not claim that
  score or completion was recorded; preserve local state for a retry when the API session is still
  usable. Document and test finish-failure handling and storage cleanup so retries do not silently
  start a second session.
- In browser preview without an LMS API, allow the same interaction and display local feedback/score,
  but explicitly report that no LMS result was recorded. Never make a network or AI-provider call.
- Correctness is shipped to the browser as part of a self-contained learning package, so this is a
  formative interaction, not a tamper-resistant assessment. Real LMS acceptance is required for score,
  completion, navigation, commit and finish behavior.

## 4. Phase 0 acceptance and decision record

The user approved Phase 0 on 2026-12-04. The approved scope includes the five schemas, examples,
behavior, migration and library/catalogue rules. In particular:

1. Confirm that these newly proposed fields and examples are acceptable in the absence of source
   specifications.
2. Confirm project `"1.1"` opt-in and explicit version pinning, with the legacy path retained.
3. Confirm project-relative media, trusted-library boundaries, and the validation-evidence gate.
4. Confirm quiz retries, scoring of unanswered questions, completion independent of score, and the
   proposed SCORM fields.

No real-LMS behavior is claimed as verified by this design document.
