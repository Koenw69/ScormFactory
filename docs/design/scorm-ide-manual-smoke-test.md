# SCORM IDE desktop smoke-test checklist

Run this checklist on both Windows and Mac Catalyst using the same sample project and a writable output
folder. Record the app version, OS version, date, and any failures with each run. These checks are pending
until completed on their respective platforms.

On 2026-12-05 the user reported successful smoke tests for Foundation Hardening Phases 1 and 2, and
reported Phase 3 smoke-tested and approved. The OS/app version and individual checks were not supplied;
the boxes below remain open until their specific results are recorded.

## Setup

- [ ] Build and launch the app on the target platform.
- [ ] Confirm the window title and **Help > About SCORM Factory** show the version from
      `ApplicationDisplayVersion` (currently `1.0.5`).
- [ ] In **Tools > Application Settings**, confirm the current Template Library location is shown; select
      a valid library folder and verify that it loads without restarting.
- [ ] To cover legacy schema `1.0` projects, keep legacy HTML templates in the selected folder/parent or
      install them into the packaged fallback folder before opening `Samples/sample-course.json`.
- [ ] Restart the app and confirm the selected Template Library location persists independently of the
      open project and its project JSON.
- [ ] Open `Samples/sample-course.json` and choose a writable output folder outside the template folder.

## Project editing and navigation

- [ ] Open the project using **Open Project** and verify its name, pages, output setting, and recent-project
      entry appear.
- [ ] Search the Page List, select a result, and confirm the Explorer, editor tab, and preview follow the
      selected page. Clear the search and confirm the selected page remains visible.
- [ ] Search the page JSON, press Enter, and confirm the next match is selected in the editor.
- [ ] Make a valid JSON edit; verify the page updates, the preview refreshes, and the workspace indicates
      unsaved changes.
- [ ] Make an invalid JSON edit; verify the invalid buffer remains visible, saving is blocked, and the last
      valid preview remains available. Correct the JSON and verify saving is enabled again.
- [ ] Exercise Undo and Redo, save the project, close and reopen it, and confirm the edit persists.
- [ ] Apply a supported page or project setting, save, reopen, and confirm the setting persists without
      removing unrelated or unknown project JSON properties.
- [ ] With unsaved changes, cancel and then exercise Save and Discard for document/project close,
      **File > Exit**, and the Windows title-bar close button. Confirm Cancel keeps editing available
      and Save persists the changes.
- [ ] With invalid page JSON or a failed project save, choose Save from the Windows title-bar close
      prompt. Confirm the application stays open, the buffer remains available, and the original
      project file is unchanged.
- [ ] With unsaved changes, choose Discard from the Windows title-bar close prompt and confirm the
      application closes without saving the edits.

## Template and component workspace foundation

The user reports the outstanding checks seem fine (2026-12-05); platform, version, and individual
scenarios were not specified. Keep the platform-specific boxes below unchecked until results can be
attributed to a specific run.

- [ ] Create drafts from a template and component file. Edit both, switch between all three workspaces,
      and confirm tabs, selection, and unsaved course and draft buffers are preserved.
- [ ] Save each draft and confirm the source library files and course project remain unchanged. Confirm
      the visible draft path identifies the file that was saved.
- [ ] Edit a JSON draft to invalid syntax and select its diagnostic; confirm the cursor reaches the
      reported location. Undo, redo, find and replace, and verify dirty indicators.
- [ ] Change a draft externally, return to its tab, and confirm the change is reported. Exercise compare,
      keep editing, and reload; confirm reload requires explicit discard of the unsaved buffer.
- [ ] Exercise Save, Discard, and Cancel when closing a dirty draft and when exiting with changes in
      multiple workspaces. A failed save must keep the application and unsaved buffer open.
- [ ] Verify keyboard, clipboard, line numbers and large-file behavior of the current native editor.
      The CodeMirror Windows WebView prototype and its offline/accessibility checks remain outstanding.

## Template Explorer and package management

- [ ] Search and filter the Template Explorer; confirm exact versions, enablement, category, and
      validation status are shown. Confirm unknown ID prefixes are labeled Uncategorized.
- [ ] Create a template draft and verify its metadata is strict format 1.0, it is disabled, and the
      active library remains unchanged.
- [ ] Duplicate a discovered template and create a new exact version; confirm both drafts are isolated,
      new identities do not collide, and source package files are unchanged.
- [ ] Import a compatible package ZIP; confirm executable-content confirmation, disabled draft status,
      and removal of imported `validation.json`. Cancel the confirmation and verify no draft is created.
- [ ] Import archives with traversal paths, symbolic links, duplicate paths, unsupported package
      metadata, excessive entry counts, and oversized files; confirm the import fails and no partial
      draft or active-library change remains.
- [ ] Export a package, import that archive into a separate draft area, and confirm the single
      `package/` wrapper and package files are preserved. Confirm validation evidence is not exported.
- [ ] Open active and draft package folders and confirm the operating-system file explorer opens the
      selected location. Confirm export cancellation and overwrite confirmation work as expected.
- [ ] Select an active template and confirm its standard example previews without changing the library.
      Choose **Edit Files** and verify a disabled working copy is opened with a visible tab for each
      declared editable file (metadata, Scriban/HTML, schema, examples, and CSS/JavaScript where declared).
      Select different tabs, edit a file, switch workspaces and return, then confirm the tabs and unsaved
      changes remain. Close a modified tab and check the Save/Discard/Cancel choices.
- [ ] Open files for one template version, edit a file and select another version. Verify Save and
      Discard close the old tabs, while Cancel or a failed save keeps the selection and tabs unchanged.
      Open the new version's files and confirm no tabs from the previous package remain. Repeat for
      components, and confirm switching between workspaces itself still preserves their documents.
- [ ] Edit the template markup and schema without saving; confirm the preview uses the editor buffers and
      the active library and course project remain unchanged. Save, close, and reopen the working copy to
      confirm saved draft files persist independently.
- [ ] Preview Standard, Minimal, Extensive, Invalid fixture, Custom JSON, and a compatible exact-version
      course page. Confirm invalid JSON/schema/fixture diagnostics appear and do not replace the last good
      preview. Verify debounced automatic and manual refresh.
- [ ] Try Desktop, Tablet, and Mobile widths, Editor Only/Split/Preview Only, and Open in Browser from the
      Template Designer. Confirm external navigation from the embedded preview is blocked.
- [ ] Use the View menu in Course, Template and Component Designer to switch editor/preview layouts.
- [ ] Confirm activation and enablement are not implicit in import or draft creation; packages remain
      disabled after publication and require a separate validation-confirmed Enable action.

## Component Designer

- [ ] Search discovered components and inspect their exact dependencies and known library references.
- [ ] Create, duplicate, version, export and import component drafts. Confirm imported packages remain
      disabled and archive overwrite requires confirmation.
- [ ] Edit component markup, schema, example, CSS and JavaScript where declared; switch tabs and
      workspaces, then confirm unsaved changes remain and the active library is unchanged.
- [ ] Preview the standard example and custom parameters in desktop, tablet and mobile widths. Try a
      compatible template host and check interactive behavior; invalid parameters and missing dependencies
      should produce diagnostics without replacing the last good preview.
- [ ] Run **Validate** and confirm it does not claim browser, accessibility or LMS certification.
- [ ] Publish a new template and component from saved and unsaved draft buffers. Confirm the published
      exact identity contains the working-buffer content, starts disabled, does not overwrite an
      existing identity, and leaves the source draft and earlier versions unchanged.
- [ ] Enable a valid package and confirm local validation is run; confirm templates lacking current
      author-recorded evidence remain excluded from catalogue export. Confirm a failed enable preserves
      the prior metadata and operational library.
- [ ] Attempt to disable a component referenced by an enabled package; confirm the action is refused
      with the known dependents listed. Disable an unused component and confirm the library reloads.
- [ ] Review publish/enable/disable impact prompts. Confirm exact template pins in the open course and
      configured-library component references are identified, and that unopened/external projects are
      explicitly outside the impact scan.

## Preview, validation, generation and packaging

- [ ] Refresh the embedded preview and try Desktop, Tablet, and Mobile viewport widths and each zoom level.
- [ ] Switch Editor Only, Split, and Preview Only layouts; resize the workspace panes and restart the app to
      confirm layout and pane preferences are restored.
- [ ] Run **Validate Project**. Confirm page/project statuses and actionable errors or warnings are shown,
      and that validation neither saves project JSON nor generates course files.
- [ ] Validate an unavailable or unsuitable output folder; confirm the issue is reported and the project
      remains usable.
- [ ] Generate the course, open the generated HTML, and confirm page navigation and completion behavior.
- [ ] Click **SCORM ZIP** in the toolbar. Confirm `imsmanifest.xml` is at the archive root and `index.html`
      is the launch page. Confirm the toolbar action is disabled before generation and enabled afterward.
- [ ] Generate again and confirm a new version is created without changing or deleting the earlier version.
- [ ] Use **Open Output Folder** and confirm the generated files are accessible.
- [ ] Close and reopen the project from Recent Projects; remove its recent entry and confirm the project
      file itself is not deleted.

## Platform-specific notes

- [ ] Confirm project, template, output, preview, and generated-file access works with the platform's
      native file permissions and sandbox behavior.
- [ ] Confirm the app remains usable after resizing the desktop window and that keyboard focus remains
      visible while navigating controls.

## Versioned template library acceptance

- [ ] Complete an end-to-end authoring flow: create a new template version, edit its markup, schema
      and example, preview unsaved changes, create and reference a component, and validate both.
      Review impact, publish and enable the required packages, pin the template's exact version in a
      schema `1.1` course, then preview, generate and export a SCORM 1.2 ZIP.
- [ ] Select the complete `Samples/TemplateLibrary` folder in Application Settings and confirm the IDE reports
      all five enabled templates and their dependencies.
- [ ] Select an empty, missing, or malformed library and confirm a useful error appears and the previously
      selected location remains active; then reload a valid library without restarting.
- [ ] Choose **Tools > Export Template Catalogue...**, save the JSON to a chosen location, and confirm the
      reported count matches its template array. Inspect versioned project examples, schemas, component
      examples, and evidence provenance; verify cancellation and an unwritable destination are handled.
- [ ] Generate a project from a catalogue example, provide any referenced media, then open and render it.
      Confirm disabled or stale-evidence templates are absent from a freshly exported catalogue.
- [ ] Change a template file while the app is running; confirm a new render uses the edit without restart.
- [ ] Temporarily make the selected package invalid, confirm preview/export reports a clear error and does
      not write a partial course, then restore the file and verify recovery.
- [ ] Open each installed development test project: Text Only, Text and Image, Process Steps, Accordion,
      and Single Choice. Confirm IDE preview and generated HTML agree.
- [ ] For Accordion, check collapsed initial state and keyboard operation. For Single Choice, check
      required-answer feedback, resubmission, score restoration after navigation and completion reporting.
- [ ] Export the Single Choice project, inspect the SCORM ZIP, and verify that the learner page launches.
- [ ] In a real target LMS, confirm question navigation, the quiz score and completion. Record the LMS
      name/version, test date and results; mock SCORM API tests alone are insufficient.

On Windows, the native title-bar close is intercepted through the WinUI `AppWindow.Closing` event and
uses the Save/Discard/Cancel workflow. On Mac Catalyst, native window-close interception is not
implemented; use **File > Exit** to receive the Save/Discard/Cancel prompt.
