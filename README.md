# SCORM Factory

A .NET MAUI desktop app (Windows and Mac Catalyst) that generates a multi-page HTML course from JSON and
local HTML templates. Every page is a **separate HTML file** (no single-page app, no hidden sections).
SCORM packaging is intentionally not implemented yet.

## Layout

| Path | Purpose |
|---|---|
| `src/ScormFactory.Core` | UI-independent parsing, validation, rendering and generation (net11.0) |
| `src/ScormFactory.App` | MAUI app (Windows + Mac Catalyst, net11.0, CommunityToolkit.Maui `FolderPicker`) |
| `tests/ScormFactory.Core.Tests` | xUnit tests for Core |
| `Samples/` | `sample-course.json`, `Templates/text-page.html`, `Templates/assets/{styles.css,course.js}`, example settings |

## Prerequisites

- .NET 11 SDK – see `global.json`.
- MAUI workload: `dotnet workload install maui` (Windows build needs Windows 10 1809+; Mac Catalyst build needs macOS with Xcode).
- For Windows builds in Visual Studio, install the **MSVC C++ x64/x86 build tools** individual component using Visual Studio Installer.
- Core and tests build on any OS: `dotnet test ScormFactory.slnx`.
- App: `dotnet build src/ScormFactory.App -f net11.0-maccatalyst` (macOS) or `-f net11.0-windows10.0.19041.0` (Windows).
  In Visual Studio on Windows, select the Windows framework and **Windows Machine** as the debug target, not Mac Catalyst.
  The app is deliberately not part of `ScormFactory.slnx` so Core/tests build without MAUI.

## Template folder configuration (fixed, not chosen by the user)

The template folder is set centrally in
**`src/ScormFactory.App/Resources/Raw/templatesettings.json`**, with separate entries per platform:

```json
{ "windows": "C:\\ScormFactory\\Templates", "macOS": "/Users/Shared/ScormFactory/Templates" }
```

Examples: `Samples/templatesettings.windows.example.json`, `Samples/templatesettings.macos.example.json`.
The shipped file leaves both empty; the app then shows a clear "not configured" message. Rebuild after editing.

**Install the samples** into that folder:

```
<template-folder>/text-page.html          <- Samples/Templates/text-page.html
<template-folder>/assets/styles.css       <- Samples/Templates/assets/styles.css
<template-folder>/assets/course.js        <- Samples/Templates/assets/course.js
```

A page's `templateId` resolves to `<template-folder>/<templateId>.html`. Templates are never modified.

**macOS (sandbox):** a stored path does not grant access. `Platforms/MacCatalyst/Entitlements.plist` enables
the app sandbox, `files.user-selected.read-write` and `files.bookmarks.app-scope`. The chosen output folder is
persisted as a *security-scoped bookmark* and re-resolved on start-up. The fixed template folder is granted
through a read-only absolute-path exception in the same plist; **change that path together with the `macOS`
setting**. If access is missing the app reports it instead of failing silently.
(That exception is acceptable for direct distribution; the Mac App Store may reject it.)

## Running the two-page example

1. Install the sample templates and set the template path (above), build and run the app.
2. The editor is pre-filled with the sample JSON (`Samples/sample-course.json`). Click **Choose Output Folder**
   (must not be the template folder or inside it).
3. Click **Generate**, then **Open Course**. Next/Previous move between `index.html` and `summary.html`.

## Output structure and versioning

```
<output-root>/version-<yyyyMMdd-HHmmssfff>/
  index.html  summary.html  styles.css  course.js  course-metadata.json
```

Every generation creates a new folder; previous versions are never touched. All pages are validated and
rendered in memory before anything is written. On a failure only the folder created by that attempt is removed.
Only one generation runs at a time. The first page is always `index.html`; other pages are `<page-id>.html`
(case-insensitive collisions, including with `index.html`, are rejected). Files are UTF-8 and use relative links only.

## JSON / template contract

- `schemaVersion` must be `"1.0"`; duplicate JSON properties are rejected.
- `course.title`, `course.identifier`, `course.language` required. `identifier`, page `id`, `templateId`: ASCII letters, digits, `-`, `_`.
- `pages` (ordered, at least one) each with unique `id`, `templateId`, and `content` – an object whose values are all strings.
- Template placeholders are replaced in one pass; inserted text is never re-scanned.
  - `{{content.<name>}}` – HTML-encoded; use only in HTML text nodes. Missing field → error; unused field → warning.
  - `{{system.courseTitle}}`, `{{system.language}}` (use in `lang`), `{{system.pagePosition}}` (“Page X of Y”),
    `{{system.navigation}}` (the only trusted-HTML value, generated from page order).
- Navigation: first page Next; middle Previous + Next; last Previous + **Finish course** button; single page only Finish.
- **Finish course** calls the one handler in `course.js`: `window.markCourseComplete()` if an integration provides it,
  otherwise it shows “Course finished in preview mode. No LMS completion was recorded.” Nothing is stored in local storage.

## Still to add for SCORM

SCORM runtime/API calls, `imsmanifest.xml`, ZIP packaging, and a `window.markCourseComplete` integration.
Future SCORM integration must explicitly handle runtime lifecycle across navigation between separate HTML
documents; do not assume a JavaScript runtime stays initialized after changing pages.

## Implemented vs. verified

- **Verified (Linux, .NET 11 SDK):** Core library and its 16 xUnit tests pass (`dotnet test ScormFactory.slnx`).
- **Implemented but NOT built or run:** the MAUI app, folder picker, macOS security-scoped bookmarks, entitlements,
  file/folder opening on Windows and Mac Catalyst. The MAUI workloads were not available in the authoring
  environment, so **no Windows or macOS build/run testing was performed**. Expect to fix small compile issues on first build.
- Not verified in a browser: generated pages and `course.js` behaviour (only checked via string assertions).
