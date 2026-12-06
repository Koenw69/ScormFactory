# Avenir Reply E-Learning Design System — v0.1 draft

## Sources and precedence
Official AVENIR STYLEGUIDE.pptx (June 2017), slides 2–3, governs brand marks and corporate colours. The white 16:9 PowerPoint theme provides secondary palette references. The two supplied Articulate Rise SCORM 1.2 exports provide observed digital-learning conventions, not official brand rules. Authoring Standard v2.3 governs pedagogy and publication. Existing SCORM Factory repository contracts govern technical implementation. Escalate conflicts; do not silently override sources.

## Brand
Use corporate petrol #004857 (HTML value) and pink #E2007C. The styleguide lists petrol RGB 0,65,73 (= #004149), which conflicts with the HTML value; seek brand approval. Use the official Gradient Pink for digital documents; exact stops and direction must be confirmed from approved assets before publication. Use approved colour logo on neutral/light backgrounds and approved negative version on dark backgrounds; white-on-company-background variant is reserved for Pantone 219 C. Preserve logo proportions and legibility. Do not redraw logos.

## Observed course conventions
Both Continuous Improvement and Copilot in Teams use #361531 accent, rounded blocks, classic theme, sidebar navigation, search and lesson counts. Both use a centred overlay cover and include knowledge checks, reflection and a final assessment. Continuous Improvement uses Open Sans for heading/body and Lato for UI; Copilot in Teams uses Lato heading/UI and Merriweather body. These are export configuration observations, not rendered visual verification. Use plum provisionally for primary actions; do not assume it is an official corporate colour.

## Proposed digital design rules
Use light surfaces, readable dark text, restrained accent colour, clear hierarchy, generous whitespace, rounded cards, consistent buttons and visible keyboard focus. Use one primary action per interaction. Use responsive layouts, not fixed 16:9 slides. Proposed baseline: 17px equivalent body text, 1.65 line height, 8px spacing rhythm, 12px card radius. Use Arial/system fallback until font redistribution rights and preferred e-learning typeface are approved. Do not embed fonts without rights. Keep decorative elements subordinate to learning content. Avoid colour-only status cues. Test WCAG 2.1 AA per authoring standard; target 2.2 AA where practical per Factory specification. Support reduced motion, captions, transcripts and keyboard access. Dark mode is deferred until separately validated.

## Illustration library
Reserve an asset namespace for approved bee illustrations and other brand graphics. No bee imagery has yet been supplied for this design system. Do not invent a mascot or copy illustrations from course packages without confirming reuse rights. Record asset ID, source, rights, alt text, decorative status, variants and intended usage. Use bees purposefully, not on every page.

## Implementation
Keep theme tokens separate from templates, components and master layout. The accompanying JSON and CSS are draft reference inputs, not a drop-in package verified against the repository. Use semantic theme variables; no customer-specific hardcoded colours in generic templates. Do not copy Articulate runtime, CSS, fonts or course content. No external runtime dependencies or telemetry. Validate on desktop, tablet and mobile, and test exported SCORM in a real LMS.
