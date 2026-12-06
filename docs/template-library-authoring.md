# External template library authoring guide

The versioned library is an external, trusted folder. Its templates and assets are read at render time,
so editing a package does not require recompiling or restarting the Factory. Keep a backup before editing
an installed library. Do not install packages from authors you do not trust: Scriban templates and their
JavaScript/CSS run in the learner's browser and are not a sandbox.

## Library structure

Select the Template Library folder through **Tools > Application Settings**. Copy the whole
`Samples/TemplateLibrary` folder into the selected folder, or select its parent when it is stored as
`<parent>/TemplateLibrary`. The Factory prefers the nested `TemplateLibrary` when both layouts exist.
The selected location is stored in application settings and can be reloaded without restarting.

```text
TemplateLibrary/
  library.json
  templates/<template-id>/<version>/
  components/<component-id>/<version>/
  layouts/<layout-id>/<version>/
  themes/<theme-id>/<version>/
  runtimes/<runtime-id>/<version>/
```

`library.json` pins exactly one enabled layout, theme and runtime by ID and stable `major.minor.patch`
version. Package IDs use ASCII letters, digits, `_` and `-`; identities are case-insensitive, and versions
are exact (no ranges, prereleases or implicit "latest"). Existing projects without `templateVersion`
continue to use the legacy HTML renderer. Versioned pages require `schemaVersion: "1.1"` and an exact
`templateVersion`; `schemaVersion: "1.0"` remains legacy-only.

## Packages and files

Each package has `metadata.json` declaring `formatVersion: "1.0"`, its matching kind/ID/version, a
nonblank name and description, an explicit `enabled` Boolean, its files and exact dependencies. Unknown
metadata properties, duplicate identities, missing files, duplicate/case-colliding paths, absolute paths,
`..`, backslashes, and symbolic links are rejected. Dependencies must reference enabled, valid components;
cycles and conflicting output resource names fail validation.

Package file roles:

| Kind | Required files | Optional files |
|---|---|---|
| Template | `html`, `schema`, `thumbnail`, `examples` (`standard`, `minimal`, `extensive`, `invalid`) | `css`, `js` arrays |
| Component | `html`, `schema`, `example` | `css`, `js` arrays |
| Layout | `html` | `css`, `js` arrays |
| Theme | nonempty `css` array | — |
| Runtime | nonempty `js` array | — |

Use the corresponding Phase 0 package examples and metadata in `Samples/TemplateLibrary` as the source
of truth for exact JSON shapes. Components and templates are rendered in dependency order, and their
local CSS/JavaScript is deduplicated by resource name and contents.

## Designer workflow

Select a template or component and choose **Edit Files** to work on an isolated draft. Use **New Version**
when the intended identity already exists in the library; publication does not overwrite existing
identities. Changes, including unsaved editor buffers, can be previewed without changing the library.
Switching workspaces preserves open documents; selecting a different package closes the previous
package's documents after Save/Discard/Cancel for unsaved edits.

Use **Validate** for local diagnostics and **Publish** to validate and copy a draft into the library as
a disabled new exact identity. Select that library entry and choose **Enable** to validate and enable it.
Disabling a component is blocked when enabled library packages depend on it. Template impact covers
exact-version references in the open course; component impact covers known library references. Other
projects are not indexed. These checks do not certify browser, accessibility or LMS behavior.

To try an enabled template in a course, use a schema `1.1` project and set the page's `templateId` and
`templateVersion` to its exact published identity. Preview and generate the course, then export its
SCORM package. Existing project pins are not automatically changed.

## Content schemas and Scriban

Content schemas must declare JSON Schema Draft 2020-12. `$ref` may point only to a local fragment in the
same schema document; schemas are not fetched from the network. Include valid standard, minimal and
extensive examples plus an invalid example that the renderer must reject. Add semantic checks in Core
only where JSON Schema cannot express a template invariant.

Use Scriban for bindings, conditionals, loops and declared component composition. `content` is structured
page data; `system` contains renderer-supplied values. Values are HTML-encoded before they are exposed to
templates, so insert ordinary values with standard Scriban expressions and do not apply a raw/trusted
output escape. Keep inline scripts, inline styles, event-handler attributes and remote resource links out
of output. Components are invoked by exact declared identity, for example:

```scriban
{{ component.render "image@1.0.0" "image" }}
```

The second argument names a property on the current content object; that value is validated against the
component's schema. Component authors can use `component_instance` plus a loop index to generate unique
control IDs.

Layouts provide the document shell, load the generated stylesheet and script links, and place the rendered
page markup and navigation. Themes should use CSS custom properties and should contain styles only. Runtime
scripts must work in the standalone generated course, without Factory services or AI access.

## Reload, errors and catalogue eligibility

Edits trigger a debounced library reload; renders and catalogue reads also rescan the folder. The IDE's
Template Info panel shows package discovery diagnostics. Missing or invalid selected packages cause an
actionable render error; failed scans do not fall back to a stale successful catalogue.

Only enabled templates that pass metadata/dependency checks, all four fixtures, generated-output checks,
and recorded browser JavaScript/accessibility/responsive/runtime checks are exposed by the machine-readable
catalogue. `validation.json` is a trusted author assertion tied to the current complete library fingerprint,
not proof that the checks were performed. Recompute the fingerprint and rerun the listed checks after any
package, dependency, theme, layout, runtime or library configuration change. Refresh the evidence in all
template packages only after checking the final library snapshot. Renderer changes also require rerunning
checks even though the current fingerprint does not include the application version.
Local validation and enablement do not create this evidence. An enabled valid template with missing or
stale evidence may still render in an explicitly pinned course while being excluded from the catalogue.

Use **Tools > Export Template Catalogue...** to save the current eligible catalogue as JSON. In addition
to the original template identity, description, schema and dependency fields, it includes supported project
schema versions, a `1.1` project schema, valid content and project examples, component schemas and examples,
and semantic guidance. Media examples reference placeholder files relative to the project folder. Exported
descriptions, schemas and examples are authored content: do not put credentials or private absolute paths
in them. The export does not read application settings or export package file locations.

## Release checks

Before distributing an edited library, run the Core suite and browser/runtime tests, verify preview/export
parity, inspect the generated SCORM ZIP and confirm its manifest declares local resources only. Exercise the
course in Windows and Mac Catalyst WebViews. Import the package into a real target LMS and confirm launch,
navigation, score and completion there; mock SCORM API tests do not replace LMS acceptance. See
`design/template-engine-implementation-plan.md` and `design/scorm-ide-manual-smoke-test.md`.
