# Transform the SCORM Factory into an IDE-Style Application

## 1. Objective

Transform the existing SCORM Factory into a professional IDE-style desktop application for creating, editing, previewing, validating and exporting e-learning courses.

Use `docs/design/scorm-ide-mockup.png` as the primary visual design reference. The application should have the look and feel of a modern development environment, inspired by Visual Studio.

The reference image illustrates the desired layout and user experience. It is not a specification of the underlying JSON structure.

## 2. Architectural Constraints

- Review the existing solution and architecture before implementing changes.
- Retain the existing .NET version and UI framework.
- Reuse existing services, models, templates and rendering functionality.
- Do not introduce a database.
- Continue using the JSON project file as the single source of truth.
- Do not introduce breaking changes to existing project files.
- Keep the UI, business logic, persistence and rendering responsibilities separated.
- All application menus, labels and messages must be in English.

## 3. Main Application Layout

Create an IDE-style main window containing:

- Menu bar.
- Main toolbar.
- Left-hand activity bar.
- Project Explorer.
- Page List.
- Tabbed editor workspace.
- Embedded browser preview.
- Status bar.

Use resizable panels and splitters to allow users to customise their workspace. Follow the visual style of the reference image as closely as reasonably possible.

## 4. Menu Bar

Provide the following menus: File, Edit, Project, View, Tools and Help. Integrate existing application functionality into the appropriate menus.

## 5. Main Toolbar

Provide quick access to:

- New Project
- Open Project
- Save
- Save As
- Preview
- Validate
- Export
- Reports

Only enable actions when they are applicable to the current project state.

## 6. Activity Bar

Provide a vertical navigation bar on the left-hand side, containing:

- Project
- Templates
- Media
- Components
- Reports

Existing functionality should be integrated where available. Functionality that has not yet been implemented should be clearly identified and must not pretend to be operational.

## 7. Project Explorer

Display the structure of the currently loaded JSON project as a hierarchical tree containing:

- Project name.
- Project settings.
- Course.
- Modules or chapters.
- Individual pages or screens.

Allow users to expand and collapse chapters. Selecting a page should open that page in the editor workspace. The Project Explorer must reflect the actual project structure rather than hardcoded sample data.

## 8. Page List

Provide a searchable, flat list of all pages in the project. Display the following columns:

- Page number.
- Page title.
- Template ID.
- Validation status.
- Media availability status.

Display the pages in their defined course order. Selecting a page in the Page List must synchronise the selection in the Project Explorer and the editor workspace.

## 9. Editor Workspace

Allow multiple pages to be opened simultaneously in separate document tabs, similar to Visual Studio. Each opened page should provide the following views.

### JSON View

- Display only the JSON fragment belonging to the selected page.
- Provide JSON syntax highlighting.
- Display line numbers.
- Support editing, undo, redo, copy, paste and search.
- Validate JSON syntax and schema compliance.
- Highlight validation errors.
- Indicate unsaved changes.
- Apply valid changes to the in-memory project model.
- Persist changes to the original project JSON when saving.

Editing an individual page must never overwrite unrelated project content.

### Preview View

Display the selected page exactly as it would appear to a learner in a browser.

- Use an embedded browser control compatible with the existing UI framework.
- Reuse the actual SCORM rendering engine.
- Render the selected template using the current project data.
- Support images, audio, video, CSS, JavaScript and interactive components.
- Allow manual refresh.
- Automatically refresh after valid JSON changes, using a short debounce delay.
- Support desktop, tablet and mobile viewport sizes.
- Support zooming.
- Allow opening the preview in an external browser.

The preview must not use a separate template implementation.

### Page Settings View

Display and allow editing of relevant page properties, including:

- Page title.
- Template ID.
- Language.
- Learning objectives.
- Completion rules.
- Estimated duration.
- Voice-over settings.

Use the existing project schema to determine which properties are supported.

### Template Information View

Display information about the template used by the selected page:

- Template ID.
- Template name.
- Description.
- Supported properties.
- Required properties.
- Optional properties.
- Validation rules.

## 10. Workspace Layout Modes

Support three editor layout modes:

- JSON only.
- Preview only.
- Split view: JSON editor and browser preview side by side.

Use split view as the default layout. Allow the user to resize both panels independently. Remember the user's preferred layout between application sessions.

## 11. Project Settings

Provide a dedicated project settings view. Integrate existing project-level configuration, including:

- Project name.
- Course language.
- Output folder.
- SCORM version.
- Theme.
- Relevant export settings.

The output folder must be persisted in the project JSON. Application-wide preferences must be stored separately in a local configuration file.

## 12. Status Bar

Display relevant information about the current project:

- Project file name.
- Output folder.
- JSON validation status.
- Project validation status.
- Schema version, if available.
- Runtime version, if available.
- Unsaved changes.

## 13. Project Persistence

Preserve the previously defined file-based project management functionality.

- Open projects directly from JSON files.
- Maintain a persistent recent projects list.
- Load projects into memory.
- Save changes to the original JSON file.
- Preserve unknown JSON properties.
- Protect project files against corruption during saving.
- Warn users before closing projects with unsaved changes.
- Restore application layout preferences after restarting.

No database should be introduced.

## 14. Error Handling

The application must remain usable when:

- A page contains invalid JSON.
- A template cannot be rendered.
- A media file is missing.
- A project file cannot be opened.
- A project file cannot be saved.
- The configured output folder is unavailable.

Invalid JSON edits must not replace the last valid in-memory page or corrupt the project file. Display meaningful error messages and retain the last successful preview where possible.

## 15. Implementation Approach

Before making changes:

1. Analyse the existing application architecture.
2. Identify reusable components and services.
3. Identify the changes required to implement the IDE-style workspace.
4. Propose a phased implementation plan.
5. Present the plan for approval before starting implementation.

Suggested implementation phases:

- Phase 1: Main window and IDE layout.
- Phase 2: Project Explorer and Page List.
- Phase 3: Tabbed JSON editor.
- Phase 4: Embedded browser preview and split view.
- Phase 5: Page settings and template information.
- Phase 6: Validation, persistence and error handling.
- Phase 7: Visual refinement and automated testing.

Do not perform unrelated refactoring.

## 16. Acceptance Criteria

- The application visually resembles the supplied reference image.
- Users can open existing JSON projects.
- All project pages are visible in the Project Explorer and Page List.
- Users can open multiple pages in separate editor tabs.
- Users can edit the JSON of individual pages.
- Users can preview individual pages using the actual rendering engine.
- JSON and browser preview can be displayed side by side.
- Changes can be saved without losing unrelated project information.
- Project-specific settings are persisted in the project JSON.
- Recent projects and application preferences survive application restarts.
- Existing SCORM generation and export functionality continues to work.
- No database is introduced.
- Automated tests are added and existing tests continue to pass.
- Relevant technical documentation is updated.
