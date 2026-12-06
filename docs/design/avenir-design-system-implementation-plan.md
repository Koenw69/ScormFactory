# Avenir Reply Design System — Implementation Plan

## Status and approval boundary

**Status: approved on 2026-12-06; Phase 2 is in progress.** This document records the Phase 0 plan.
Implementation work is delivered in separate pull requests. Phase 2 is explicitly authorized while the
Phase 1 pull request is open and will depend on it; later phases remain gated on review and approval.

The design system and supplied tokens are **version 0.1 draft**. Passing technical checks does not
constitute brand approval, licensing approval, LMS acceptance, or production approval.

## 1. Repository and architecture findings

- The application is a .NET MAUI desktop client. `ScormFactory.Core` owns package discovery,
  validation, versioned rendering, course generation, and SCORM 1.2 packaging. Preview and export share
  `CourseRenderService`; the plan retains that pipeline and does not add another renderer.
- The external Template Library uses strict `formatVersion: "1.0"` packages under
  `templates/<id>/<version>`, `components/<id>/<version>`, `layouts/<id>/<version>`, and
  `themes/<id>/<version>`. Package identity and dependencies use exact semantic versions. Published
  identities are immutable; edited packages must use a new version.
- `library.json` selects exactly one layout, theme, and runtime for a library. The project schema does
  not select a theme. The existing library selects `basic@1.0.0`, `default@1.0.0`, and
  `scorm12@1.0.0`. Preserve this contract and the default package. Theme switching in this plan means
  changing the library's exact theme selection and re-rendering; it does not add per-project theme
  selection or change project schemas.
- The current basic layout owns the document shell, stylesheet/script links, course title, page
  position, and navigation. The theme supplies CSS resources. Neither requires a redesign for this work.
- The five requested templates already exist at version `1.0.0`. They compose the existing `image`,
  `steps`, and `accordion` components where appropriate. SingleChoice uses its own semantic form,
  feedback and quiz hooks. Existing class names provide a starting point for theme styling; add a
  shared component only if implementation finds a concrete reusable need.
- The Template and Component Designer workflows already operate on versioned packages and use the same
  renderer for previews. This work reuses those workflows; it does not add Designer workspaces.
- `docs/template-library-authoring.md` documents package contracts, catalogue evidence and release
  checks. `validation.json` is an author assertion tied to the whole-library fingerprint, not
  independent certification. A library change can stale evidence for every template, so the five
  pilot packages' evidence must be refreshed only after final package contents and browser checks are
  complete.
- The repository includes sample library copies in `Samples/TemplateLibrary` and
  `Ready to Copy/SCORM Factory/Templates/TemplateLibrary`. Keep any distributable copies consistent
  with the canonical package set and do not update a second copy selectively.

### Branding materials reviewed and gaps

Reviewed all five files in `docs/branding/`: `design-system.md`, `design-tokens.json`, `theme.css`,
`pedagogical-guidelines.md`, and `copilot-instructions.md`. The checked-in files are draft references,
not a validated theme package. The inspected repository assets do not include the cited official
PowerPoint style guide, approved logo files, or the two Rise exports. The documented course conventions
are therefore observations from the draft, not independently verified visual evidence. Do not copy
proprietary course code, assets, fonts, or illustrations.

## 2. Conflicts and human decisions

These are not to be silently resolved:

1. **Petrol value:** the design-system text reports official styleguide RGB `0, 65, 73` (`#004149`)
   but prescribes `#004857`; the token and CSS drafts use `#004857`. Obtain brand-owner confirmation of
   the production value. Until then, retain the draft value only in review output and label it
   provisional.
2. **Pink and plum roles:** pink `#E2007C` is described as corporate, while plum `#361531` is inferred
   from two course exports and is explicitly not confirmed as corporate. Confirm approved usage and
   validate contrast before using either for text or controls. Do not assume observed Rise conventions
   are brand rules.
3. **Gradient:** the official digital gradient's stops and direction are unverified. Omit it until an
   approved source is supplied.
4. **Typography and redistribution:** Arial/system is the draft fallback; Open Sans, Lato, and
   Merriweather appear only in descriptions of existing course exports. Confirm the preferred typeface
   and redistribution rights before bundling any font. Use system fallbacks until then.
5. **Logos and illustrations:** no approved logo or bee artwork was found in the inspected assets.
   Do not invent, redraw, or extract corporate characters. The theme may reserve a documented,
   replaceable asset namespace; include approved media only after source, rights, alt text, and intended
   use are recorded.
6. **Theme selection scope:** the package contract supports one selected theme per library, not a
   different theme per course. This plan preserves library-level switching. Per-course selection would
   be an architectural/project-contract change and is out of scope unless separately approved.

Brand-owner confirmation, asset/font licensing, human visual approval, and target-LMS acceptance remain
separate gates. Where approval is unavailable, record the limitation rather than presenting a draft
choice as approved.

## 3. Proposed implementation

- Add a separately versioned `avenir-reply` theme package using the existing theme metadata contract
  (`metadata.json` plus CSS). Start from the supplied tokens, expressed as CSS custom properties, and
  map them to the existing semantic template/component classes. Keep generic templates customer-neutral
  and keep the default theme package and behavior unchanged. Tokens cover corporate colors, typography,
  heading/body hierarchy, spacing and density, buttons, cards, borders and shadows, images/captions,
  navigation/progress, interactive and quiz states, feedback, tables/lists, responsive breakpoints,
  focus, and reduced motion.
- Use a stable draft package version aligned to the supplied `0.1` status. Do not overwrite any
  existing package identity. Keep the Avenir Reply package disabled and out of the default
  `library.json` until validation and human approval. Stage its source at
  `Samples/ThemePackages/avenir-reply/0.1.0`; temporarily copy and enable it only in an isolated test
  library to render and review it. Promote it into the canonical and distributable library copies only
  after final validation, so unverified package changes do not stale existing browser evidence.
- Reuse and improve `image`, `steps`, and `accordion` packages where required. If their files change,
  publish new exact component versions and update only dependent new template versions. Retain the
  current semantic accordion controls, image alt/caption behavior, ordered process markup, and quiz
  form/feedback/runtime hooks. Avoid duplicate markup, styles, or JavaScript.
- Apply the theme to INF-01, INF-02, INF-14, INT-01, and QUIZ-01. Prefer theme CSS over template markup
  changes; create a new exact template version only when a template package itself must change.
  Preserve schemas and functional behavior unless a focused validation failure proves a change is
  necessary; any such contract change requires separate approval.
- Design the stylesheet for responsive content, readable hierarchy and density, focus visibility,
  reduced motion, non-color status cues, feedback states, optional/missing media, and accessible quiz
  controls. Keep the brand palette and future illustration assets replaceable through theme tokens and
  package assets.
- Keep pedagogical sequencing in course design. The templates should enable relevant content and
  activity patterns without claiming every screen implements inductive, 4MAT, active, or systems
  learning.
- Align `Samples/TemplateLibrary` and its checked-in distribution copy only after package validation.
  Keep the existing default selection working. Demonstrate Avenir Reply selection by changing the
  exact theme identity in a test library, not by adding a new project schema field.
- Do not add a database, SCORM 2004, AI integration, new Designer workspaces, new characters, external
  runtime dependencies, or the other 135 templates.

## 4. Phases and pull-request boundaries

Each phase is a separate pull request. Do not begin Phase 1 before this plan is approved. Do not begin
the next implementation phase until the preceding phase is reviewed and approved.

### Phase 1 — Avenir Reply theme package

Create the versioned theme and token mapping using the existing CSS-only theme contract. Preserve
`default@1.0.0`; test exact theme selection and rendering in an isolated library. Do not change project
schemas or the master layout unless a verified contract gap requires a separately approved change.

**Acceptance:** package metadata and paths validate, CSS uses semantic custom properties, the default
theme still renders, and selecting either theme changes only the intended presentation.

### Phase 2 — Shared visual components

Audit existing image, steps, and accordion component packages against the tokens and accessibility
requirements. Keep package version `1.0.0` immutable. Stage any needed visual revisions as disabled
`1.1.0` packages under `Samples/ComponentPackages/`, using shared semantic `--sf-*` CSS properties
with readable fallbacks so components inherit selected-theme values without requiring an Avenir-only
dependency. Add those shared tokens in a new draft `avenir-reply@0.2.0`; keep `0.1.0` immutable.
Avoid clipping keyboard focus at rounded component edges. Reuse the current component markup and
JavaScript; create no new component without a concrete need. Preserve exact dependency pins.

**Acceptance:** component schemas/examples and dependency resolution remain valid; responsive,
keyboard, focus, optional-media, and interaction behavior is retained. Isolated previews exercise the
new versions with the Avenir theme while the default library and existing packages remain unchanged.

### Phase 3 — Five reference templates

Apply the selected theme to INF-01 TextOnly, INF-02 TextImageLeft, INF-14 ProcessSteps, INT-01
Accordion, and QUIZ-01 SingleChoice. Preserve existing schemas, fixtures, and learner/runtime behavior.
Add or update standard, minimal, extensive, and invalid fixtures for any new template package version.

**Acceptance:** all five render through the existing pipeline; package versions and dependency pins are
exact; generic template files contain no customer-specific colors or artwork; existing projects and
the default theme continue to work.

### Phase 4 — Visual review and validation

Render actual course output and capture screenshots at representative desktop, tablet, and mobile
viewport sizes for each of the five templates. Across the review set, cover standard, extensive,
minimal, missing optional media, accordion interaction, quiz unanswered/correct/incorrect feedback,
and keyboard focus. Save screenshots and a decision/review document under
`docs/branding/visual-review/`. Screenshots must come from the rendered templates, not mockups.

Run all existing automated suites and focused package/rendering tests; validate all five template
fixtures; verify theme switching, component reuse, schema 1.0/1.1 backward compatibility,
preview/export parity, responsive layout, WCAG 2.1 AA contrast (target 2.2 AA where practical),
keyboard behavior, generated assets, and SCORM 1.2 ZIP/manifest contents. Record which checks are
automated and which require manual review. Do not manufacture `validation.json` evidence or claim an
LMS test that was not performed.

**Acceptance:** review artifacts are reproducible and usable for human approval; no production
publication is claimed before visual and brand review. Real LMS acceptance remains a manual external
test.

### Phase 5 — Permanent development instructions

Review the repository for existing GitHub Copilot instructions before editing. The inspected tree has
no root `.github/copilot-instructions.md`; if still absent, add a focused root instruction file and
path-specific instructions for template, component, and theme package paths without replacing the
separate branding brief. Require future work to consult approved design guidance, reuse components,
avoid hardcoded branding in generic templates, preserve exact package contracts, add fixtures, record
visual evidence, and maintain accessibility/responsiveness.

**Acceptance:** instructions match the final approved design/package contracts and do not describe
unapproved draft brand choices as production requirements.

## 5. Validation and approval record

The repository's Core tests are the existing automated test suite identified during this review.
This plan does not report a test run or claim a passing baseline. Browser evidence, screenshot review,
visual/brand approval, font/asset rights, Windows/Mac Catalyst behavior, and real target-LMS acceptance
must be recorded distinctly from automated test results.

Human approval is required for:

- This implementation plan before any application/package implementation.
- Petrol/gradient/font/logo/illustration decisions before production branding or distribution.
- Visual review before publishing or selecting the Avenir Reply theme for production courses.
- Target-LMS acceptance before claiming SCORM production readiness.

No remaining templates beyond the five pilots may be implemented until the pilot designs have received
human visual approval.
