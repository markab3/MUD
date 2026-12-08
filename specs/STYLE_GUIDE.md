# Planar Realms website style guide

The owner's guide below is copied verbatim. The clarification and the "how the CSS maps to it" section follow.

## Owner's guide (2026-11-30, verbatim)

Planar Realms - Website Style Guide (owner, 2026-11-30)

Create a classic high-fantasy RPG aesthetic inspired by traditional fantasy literature and tabletop games. Avoid a corporate appearance while retaining modern usability and readability.

Visual Design
- Header: Dark charcoal/blue-gray smooth carved stone, with subtle cracks, beveled edges, and silver detailing.
- Logo: Metallic silver serif lettering. PLANAR stacked above REALMS, equal-sized words, with a horizontal sword pointing right between them. Subtle teal accents.
- Background: Light, cool gray-beige parchment with subtle texture. Avoid yellow or sepia tones.
- Typography: Classical serif fonts, dark readable text, clear heading hierarchy, italic explanatory notes, and deep blue underlined links.
- Panels: Deep teal textured headers with silver and muted gold ornamental borders. Light parchment interiors.
- Buttons: Primary buttons use deep teal, metallic edging, and light text. Secondary buttons use parchment backgrounds and dark text.

Color Palette
- Dark charcoal slate / blue-gray.
- Pale cool gray-beige parchment.
- Deep teal / blue-green.
- Silver / cool steel.
- Muted antique gold.
- Dark charcoal text and deep blue links.

Implementation
- Preserve existing functionality and page structure.
- Maintain responsive layouts, especially on mobile.
- Use consistent, reusable CSS styling.
- Prefer CSS textures, gradients, borders, and shadows over bespoke images.
- Reuse a small number of textures and decorative assets.
- Use SVG for scalable icons and ornamentation.

Design Goal
The website should resemble a well-crafted fantasy RPG administration interface, combining carved stone, metallic lettering, parchment, and ornate teal panels. Fantasy atmosphere without sacrificing practical usability.

## Owner clarification (same day)

Stick with the ORIGINAL PALETTE (the Coolors set in `mobile.css` `:root`: #931621, #28464B, #326771, #2C8C99, #42D9C8) to some degree; do NOT treat the sample image as a literal requirement: it is a mockup / guide only.

So: the guide gives the character; the mockup illustrates it and is not reproduced pixel by pixel. Teal stays the primary and panel colour.

## How the CSS maps to it (`MUD.Web/wwwroot/css/mobile.css`, one file)

The file is ordered: `:root` (palette and theme tokens), base (page, type, links, focus, controls), ornament primitives, top bar and drawer, pages.

| Guide | CSS |
|---|---|
| Dark charcoal slate / blue-gray | `--mud-stone`, `--mud-stone-light`, `--mud-stone-deep` (new; the header and the drawer use them via `.mud-orn-stone`, card 2) |
| Pale cool gray-beige parchment | `--mud-parchment-light` (cards, inputs: `--mud-surface`), `--mud-parchment-mid` (page: `--mud-page`), `--mud-parchment-dark` (hover: `--mud-hover`). Cool by test: blue >= red, low saturation |
| Deep teal / blue-green | the original `--mud-teal-dark`, `--mud-teal`, `--mud-cyan-ink`, `--mud-cyan-deep`; primary button = teal gradient |
| Silver / cool steel | `--mud-silver` (on dark), `--mud-steel` (on light) |
| Muted antique gold | `--mud-gold` (on light), `--mud-gold-light` (on dark) |
| Dark charcoal text, deep blue links | `--mud-text`, `--mud-text-soft` (original); `--mud-link`, `--mud-link-visited`, `--mud-link-hover` |
| Classical serif, italic notes | `--mud-serif` (Georgia, Palatino stack: system fonts, no webfont); `h1` small caps with a gold-to-steel rule; `.mud-hint`, `.mud-empty` italic; labels weight 600; monospace kept for code and grids |
| Subtle parchment texture | `--mud-grain`: inline SVG feTurbulence, 7% alpha, under a gradient wash; `none` under `prefers-contrast: more` |
| Silver and gold ornamental borders, bevels, gems | `.mud-orn-hairline`, `.mud-orn-hairline-dark`, `.mud-orn-bevel`, `.mud-orn-bevel-in`, `.mud-orn-gems` (uses `--mud-gem`, the second and last SVG asset), `.mud-orn-divider`. Defined once, documented in the CSS; pages apply them from restyle cards 2 and 3 |
| Buttons | `.mud-btn` parchment with dark text and a bevel; `.mud-btn-primary` deep teal, silver edge, light text |

Rules kept: texture assets total about 1 KB; no external fonts, CDN or script; textures are static (nothing to stop under `prefers-reduced-motion`); map terrain and legend colours are data colours and are not themed. Proposal for the owner (not done): a self-hosted serif webfont (about 100 KB per weight) would make the type identical on every device; the system stack is used until then.

## Site chrome (restyle card 2)

| Guide | CSS |
|---|---|
| Carved stone header, cracks, bevel, silver detailing | `.mud-orn-stone` (gradient, grain, the 512x768 stone tile with its cracks) + `.mud-orn-bevel` on `.mud-topbar`; silver `border-bottom` as the trim line |
| Logo | the owner's PNG unedited; `filter: drop-shadow` dark under-shadow plus silver glow (`--mud-glow`) |
| Pull-out menu | same stone; silver headings; `.mud-orn-divider` between sections; gold-light bar for the current page; plus button teal with silver edge |
| Teal ornamental strip | `.mud-updatebanner`: teal gradient, gold-light bottom edge, silver top line |

Proposal for the owner (not built): the guide's metallic silver logo (PLANAR above REALMS, equal size, a horizontal sword between, teal accents) needs new artwork. Best supplied as an SVG (scalable, small, crisp at 40px height and on high-density phones; fills can stay as gradients) with a transparent background and light lettering, or a transparent PNG at 3x (about 350x120 px). The current image is cracked-stone lettering with a sword underneath, one line, light on transparent; it reads acceptably on the dark stone (checked in screenshots) but is small at 40px and its thin letter strokes lose definition against the grain.


## Panels and controls (restyle card 3): component catalogue

New variables of this card (all in `:root`, next to the others): `--mud-red-deep` (hover / pressed danger, dark end of the danger bar), `--mud-bevel-out`, `--mud-bevel-in`, `--mud-inset`, `--mud-lift`, `--mud-lift-up` (shared shadow stacks), `--mud-bar-fill` (the teal gradient of bars, primary buttons, table heads, usage fills), `--mud-gems`, `--mud-gem-at` (the four-gem layers of `.mud-orn-gems`, reused by the section bar). No new texture asset (still the two SVGs). `prefers-contrast: more` turns the gems off and `--mud-bar-fill` flat.

| Class / element | Looks like | Use it for |
|---|---|---|
| `details.mud-collapse` (+ `.mud-section`) | Steel-edged parchment panel. The `summary` is a deep teal bar (teal gradient, fine grain, silver edge, gold-light inner line, a gem at each corner), small-caps light serif, chevron at the LEFT on the label line, count at the right end. Open: gold rule under the bar, lighter parchment body (`.mud-section-body`) with a thin inner border. Bar height stays 44px. | Every page part. |
| `.mud-danger` (on a `.mud-collapse`) | Same panel, red edge and red bar (white on red 8.8:1). | Delete / destructive sections. |
| Quiet variant: `.mud-module`, `.mud-bh`, and any `.mud-collapse` or `.mud-config` nested inside another | No gems, no gradient: a parchment-dark bar with dark teal text and a steel edge. | Long lists of entries (modules, behavior rows, config blocks) so 30 of them are not noisy. `.mud-itemgroup` groups of a list keep the loud bar (they are the page's sections). |
| `.mud-btn` | Parchment, dark text, steel edge, raised bevel. Hover: darker parchment, teal edge. Pressed (and `aria-pressed="true"`, the selected range button): inset bevel. Disabled: flat, dashed edge, soft text. | Secondary actions. |
| `.mud-btn-primary` | Deep teal gradient, silver edge, light text, bevel. Hover: lighter teal, gold edge. Pressed: darkest teal. Disabled: stone with silver text. | The one main action of a page or form. |
| `.mud-btn-danger` | Red, deep red on hover / pressed. | Destructive actions. |
| `.mud-btn-block`, `.mud-actions > .mud-btn`, `.mud-pinbar .mud-btn`, `.mud-map-tools .mud-btn`, range buttons | The same button states (one rule set). | Full-width and grouped buttons. |
| `.mud-pinbar` | Carved stone strip, silver top edge, gold-light inner line, over the page. The Save button keeps its teal / silver edge. | The pinned Save bar (`PinnedSave`). |
| `input`, `select`, `textarea` | Parchment, dark-steel edge, slightly inset shadow; focus: dark teal edge and the turquoise halo. Checkbox and radio stay native with `accent-color`. `textarea.mud-code` is monospace. Labels are bold serif, `.mud-hint` is italic. | All forms. |
| `.mud-combo-list` | Parchment list, steel edge, small lift; the active row is teal (white on cyan-ink 5.9:1). | Room key autocomplete. |
| `p.mud-ok`, `p.mud-error`, `.mud-draft`, `.mud-confirm`, `.mud-link-warn` | A parchment (warning wash for draft, confirm and warn) block with a thick left edge: green, red or antique gold. Text keeps the AA ok / error / ink colours. | Notices and the confirm dialog. A bare `.mud-ok` / `.mud-error` on a span stays coloured text. |
| `.mud-row-card`, `.mud-cardlist li`, `.mud-behavior`, `.mud-refs li`, `.mud-character`, `.mud-phase` | Parchment cards: steel edge, a pale hairline just inside, a small lift. | Lists of records and rows. |
| `.mud-table` | Teal head with small-caps light text, zebra parchment rows, hover shade. | Players, modules (from 600px; stacked cards below). |
| `.mud-label`, `.mud-badge` (+ `-ok`, `-warn`, `-bad`, `.mud-label-hook`) | Pills with a steel edge and a bevel in page bodies; the colour is in the edge and the text, and the text says the state. In a Section bar (`.mud-itemgroup-title > .mud-badge`, `.mud-module > summary > .mud-badge`) the badge is plain text, 0.9rem, in the bar colour, no oval, no colour cue (card t_532b1420). The bar count `.mud-itemgroup-count` is a bold number in the bar colour, no box (the metal plate of earlier rows is gone). | Hooks, kinds, states. |
| `.mud-example`, `.mud-updatelog`, `.mud-modlog-lines`, `.mud-config pre`, `.mud-gridpreview` | Monospace on parchment-dark, a darker edge, inset shadow. | Code, YAML, logs, the grid preview. |
| `.mud-usage-bar` / `-fill` | Inset parchment track; fill is the teal gradient with a silver end; warn is antique gold, high is red. | The usage page. Chart: grid in silver / steel, line teal, last dot gold. |
| `.mud-map` | The canvas keeps its colours; the frame gets a gold-light inner line and the sheet a gold top edge. | The room map page. |

Readability is measured: `ControlContrastTests` reads every pair above from the variables (4.5:1 text, 3:1 UI) and fails when a colour change breaks one.

## Final state and sweep (restyle card 4 of 4)

Every page, the drawer and the banners were walked at 360x640 and 1024x768, normal and with `prefers-contrast: more` + `prefers-reduced-motion: reduce` forced (`E2E_PHASES=sweep`, see WEB_BLAZOR.md "Restyle sweep"). Fixes made by the sweep, all in `mobile.css`:
- Sortable table head link (Players, "Name (A-Z)"): it was deep blue on the teal head (1.0:1); `.mud-table th a` is now light (white on teal 6.3:1).
- Bare `p` and `h1`-`h6` were sans-serif: Fluent's `reboot.css` sets `font-family: var(--body-font)` on them and loads first. One rule, `p, h1, h2, h3, h4, h5, h6 { font-family: inherit; }`, hands them back to the serif stack.
- The drawer's "Areas" heading link rendered larger than "Player" and "Creator" (an `a` inside an `h2` took the link size); it now inherits the heading size.
- `--mud-border` `#6F878C` -> `#6A8287` (3.2:1 on the darkest parchment, 3.8:1 on the lightest; it was 2.99:1 on `--mud-parchment-dark`). The grain alpha went from 7% to 5% so ok-green and cyan-ink text keep 4.5:1 at the worst grain pixel on the mid and dark parchments.
- Removed as unused by any page: `.mud-orn-hairline`, `.mud-orn-hairline-dark`, `.mud-orn-bevel-in`, `.mud-orn-gems` (the bars, buttons and cards draw their own edges from the shared shadow stacks and `--mud-gems`), and `.mud-card-actions .mud-btn`. Kept: `.mud-orn-bevel`, `.mud-orn-divider`, `.mud-orn-stone` (the chrome uses them).
- Palette variables no longer used by any rule: `--mud-cyan` only (kept: the spec, the original-palette test and the Fluent mapping comment reference it). The `--accent-*`, `--focus-stroke-*`, `--foreground-on-accent-*` and `--error` names are Fluent's own tokens, read by the Fluent components, not by this file.

### One contrast test for the whole stylesheet (`SweepContrastTests`)
1. Every rule that sets a text `color` and a background (colour or both ends of a gradient) is parsed out of `mobile.css`, resolved through the variables and measured, states included (hover, active, disabled, pressed, danger, quiet bar): 4.5:1.
2. Every ink colour on every light surface, every light colour on every dark surface (the whole matrix, not the pairs somebody remembered).
3. Text on the grain at the worst pixel, on the carved stone at the lightest pixel (stone plus the chisel highlight), on the teal fill at both gradient ends.
4. Focus rings (3:1) on every surface they can sit on, and the meaningful edges and fills (3:1).
It reads the variables, so a colour edit in `:root` re-runs all of it. The older `ThemeContrastTests`, `ChromeContrastTests` and `ControlContrastTests` stay (they name the pairs by purpose). The e2e sweep additionally measures the computed colour of every visible text node against its first opaque background (gradients are skipped there, they are the test's job).

### Known deviations from the owner's guide (and why)
| Guide | As built | Why |
|---|---|---|
| Logo: metallic silver serif lettering, PLANAR above REALMS, equal size, a sword between, teal accents | The owner's existing PNG, unedited, with a dark under-shadow and a soft silver glow | New artwork is needed; the current image is one line, cracked-stone lettering. A proposal is in the open questions |
| Header: subtle cracks, bevelled edges, silver detailing | Three gradient hairline cracks, a bevel and a silver trim line, drawn in CSS | Stays CSS only (no bespoke image); cracks are deliberately faint so light text keeps 10:1 |
| Panels: silver AND gold ornamental borders | Silver edge plus a gold-light inner line, gem at each corner (one small SVG asset) | The mockup's exact filigree would need per-panel artwork; the gem is defined once and reused |
| The mockup's exact ornaments, sword divider, icons | Not reproduced (the owner said the mockup is a guide) | Scope; the divider rule and the gems carry the character |
| Classical serif | System stack (Georgia, Palatino Linotype, Book Antiqua, Palatino, Times New Roman) | No webfont (weight, privacy); looks slightly different per device |
| Textures | Two inline SVGs (grain, gem), 351 and 146 characters | Under the "two assets" limit; both switched off under `prefers-contrast: more` |

### Open questions for the owner
1. A self-hosted serif webfont (about 100 KB per weight) would make the type identical on every device. Worth it?
2. New logo artwork per the guide (SVG, light lettering on transparent, PLANAR over REALMS with the sword)?
3. A light/dark option? Today there is one parchment-and-stone theme; a dark variant would need its own surface and text tokens and a re-run of the contrast matrix.
4. Is the bar's chevron-at-left plus count-at-right enough ornament, or should the gold rule and gems also mark the quiet entries (modules, behaviors)?

## Restyle correction 1: page frame, cusped stone header, logo, background (owner feedback 2026-12-01)

The first restyle was colour only (its cards were told CSS only, no markup, small bars). The mockup (`style-mockup-area-editor.png`) is now the target for STRUCTURE and ORNAMENT. This correction builds the page-level shapes; correction 2 builds the bars, buttons and inputs.

### Assets (all in `MUD.Web/wwwroot/img`, each reused through CSS classes; 31.9 KB together, budget for both corrections about 250 KB)
| File | What | Made from |
|---|---|---|
| `planar-realms-sword.webp` (27.7 KB, 424x160, transparent) | The logo: PLANAR / REALMS in silver chiselled serif, the sword between, blue gems. The header image. | **A crop of the owner's mockup** (x 280-712, y 10-196), matted by brightness against the stone (dark stone becomes transparent), specks and frame fragments removed, so it sits on any stone. |
| `planar-realms-logo.png` | The owner's earlier logo | Unchanged; no longer referenced by the header, kept as the fallback. |
| `frame.svg` | The page frame, one border-image: very dark outer, dark stone, mid-gray, light inner edge, then dark rings that fade out (the recess); feTurbulence speckle | Drawn |
| `frame-corner.svg` | The corner ornament: a turquoise gem on a silver rim with scrollwork, used four times by mirroring | Drawn |
| `header-lobe.svg` | The pointed lobe under the logo, layered like the header's bottom edge | Drawn (the mockup's lobe cannot be sliced alone: it sits on the band) |
| `stone.svg`, `parchment.svg` | Tileable feTurbulence textures: stone flecks (20% over the stone) and cool mottling (10% ink over the page) | Drawn |

### Where things are
- **Header**: `.mud-topbar` is 68px (phone) / 88px (from 600px): the frame's top edge plus the band, carved stone (`.mud-orn-stone`, now with the stone texture), a layered bottom edge (`--mud-ridge`: steel, silver, then a dark border) and `.mud-lobe` (`<span aria-hidden>` in `NavShell.razor`) hanging below the band under the logo. The logo is centred (absolute, 50%); the burger is three thick off-white bars at the left; the user name is at the right, off-white, underlined. `.mud-main` has the lobe height at its top so the lobe never covers content. The drawer starts below the header (`--mud-bar-h`) and carries the same layered edge. The update banner is the same stone (`.mud-orn-stone`).
- **Background**: `body` is the cool gray-beige page colour under `parchment.svg` (mottling), the fine grain and a radial vignette (`--mud-vignette`). Not yellow.
- **Fallbacks**: `prefers-contrast: more` sets `--mud-mottle`, `--mud-stone-tex`, `--mud-vignette` to nothing. The textures are static, so reduced motion needs nothing.

### New variables (`:root`)
`--mud-lobe-w` (170px / 260px), `--mud-lobe-h` (26px / 38px), `--mud-logo-h` (54px / 68px), `--mud-ridge`, `--mud-stone-fleck` (the lightest colour of the stone texture, used by the contrast tests), `--mud-vignette`, `--mud-mottle`, `--mud-stone-tex`. `--mud-bar-h` changed from 56px to 68px / 88px. No variable was renamed.

### Contrast
`FrameAndHeaderTests` checks white, parchment-light (the burger), silver and border-soft against `--mud-stone-fleck` and against the stone with the texture at its file opacity (4.5:1). The earlier `ChromeContrastTests` and `SweepContrastTests` still run on the stone plus chisel highlight. The first texture strength (28%) failed for silver headings; it was reduced to 20%.

### Where this deliberately differs from the mockup
| Mockup | As built | Why |
|---|---|---|
| Header artwork is a painted cracked-stone image | CSS stone gradient, feTurbulence flecks, three hairline cracks | A painted full-width band would be a large raster and would not scale from 360px to wide screens; the owner's guide prefers CSS and SVG |
| Frame of painted carved stone with scrollwork along its length | A layered border-image (dark, stone, steel, silver, recess rings) with a gem-and-scroll corner at each corner | Same: one small SVG reused on every page; the scrollwork runs only at the corners |
| The lobe is part of the painted band | A separate SVG hanging under the band with the same layers | It must follow the band at every width |
| Username and burger inside the band | Same | -- |
| Parchment is a painted crackle texture | Two procedural textures and a vignette | Small; static; off for `prefers-contrast: more` |
| The mockup's section bars, Save finials, chamfered buttons, inset inputs | Not in this card | Correction 2 |
| Logo with the sword behind the text on a cracked band | The mockup's own crop, matted onto the stone | -- |

### Not verified
A real phone and a real screen reader; Windows forced-colors mode; Safari / Firefox (checked in Chromium 1228 only; `border-image` with an SVG and `inset` shorthand are standard); the drawer with a very long area list over the frame; the Update banner while an update really runs (the stand-in core has no update status, so the banner was not on screen).

## Restyle correction 2: gem-cornered bars, pointed Save bar, chamfered buttons, inset fields (owner feedback 2026-12-01)

Correction 1 built the page (frame, header, background). This one builds the shapes the mockup puts on every page: the section bars, the Save bar, the buttons and the fields. They are applied through the shared classes, so every page picks them up; no markup, id, text, behaviour or order changed.

### How a shape is built
Each edge is ONE SVG used as a nine-slice `border-image` (`--mud-edge-*` tokens in `:root`, next to the fills). The corner (gem, bracket, chamfer) is drawn once in the file and mirrored there (`<use>` with a flipped transform, four times), the straight sides stretch, so any width or height of bar, button or field reuses it. NO `clip-path` is used on any control: the focus ring (dark outline plus turquoise halo) is drawn on the element's own rectangular box and is never clipped (checked in screenshots for every button type, the bars, inputs, selects, textareas and the Save bar; `ShapesTests` fails on any `clip-path`).

| Token / file | What | Used by |
|---|---|---|
| `--mud-edge-bar` `img/bar.svg` (red: `bar-red.svg`) | THREE border layers (very dark outer 1.5, silver-gray metal bevel 3 as a light-to-dark gradient, dark teal inner 1.5) and a metal bracket with a rotated-diamond teal gem at each of the four corners; the corner pieces stand 8px out of the box | `.mud-collapse > summary` (loud bars), `.mud-collapse.mud-danger` |
| `--mud-edge-bar-sm` `bar-sm.svg` (`-red`) | the same three layers, bracket studs without gems, 4px | `.mud-btn-primary`, `.mud-btn-danger` |
| `--mud-edge-quiet` `bar-quiet.svg` | ONE steel layer and small corner brackets, no gems | quiet bars: `.mud-module`, `.mud-bh`, nested `.mud-collapse` / `.mud-config` |
| `--mud-edge-btn` `btn.svg` (`btn-off.svg` for disabled) | CHAMFERED corners (45 degrees, 8px), dark outer line, light highlight along the top, darker shadow along the bottom | `.mud-btn` (secondary) |
| `--mud-edge-field` `field.svg` | chamfered 6px, fine dark-steel line, white top highlight fading to a light bottom shadow | `input`, `select`, `textarea` |
| `--mud-edge-save` `save.svg` | the bar with POINTED FINIALS (an arrowhead-like taper to a point at the middle of each end, a small gem in each); 32px ends, the middle stretches; its fill is in the image | `.mud-pinbar .mud-btn-primary` |
| `--mud-holder` `holder.svg` | the diamond metal holder of the bar's chevron | `.mud-collapse > summary::before` |
| `--mud-select-chevron` `chevron.svg` | the themed chevron of a select (dark ink on the field) | `select` |
| `--mud-marble` `marble.svg` | pale and dark veins over the teal (16% opacity, written in the file; the contrast test reads it) | bars, primary and danger buttons |

New variables: `--mud-metal` (+ `-light`, `-dark`: the count plate and the chevron holder's metal), `--mud-btn-fill` (+ `--mud-btn-light`, `--mud-btn-dark`, `--mud-btn-hover-light`, `--mud-btn-hover-dark`: the warm-gray gradient of a secondary button), `--mud-field-fill` (cream parchment of an input), `--mud-pressed`. Removed: `--mud-gem`, `--mud-gems`, `--mud-gem-at` (the gem is part of `bar.svg` now; one inline texture, the grain, is left).

### Component catalogue changes
| Class | Now |
|---|---|
| `details.mud-collapse` (+ `.mud-section`) | The summary is a bar 56px high (touch target well over 44px): marbled teal fill from lighter teal at the top to deeper teal at the bottom, three border layers, four gem brackets, small-caps light serif. The chevron sits in the diamond metal holder at the LEFT (pointing right when closed, turned down when open; arrows stay left per the site rule). The count at the right is a small metal plate with dark ink. Open: the body is a parchment panel under the bar, side edges steel. The bar's gems stand 8px out of the box, so adjacent bars (`.mud-itemgroup`) sit 20px apart (the rhythm of every other section). |
| `.mud-danger` | The same bar in red (`bar-red.svg`, white on red 8.6:1). |
| Quiet variant | Nested entries (module and behavior lists, nested sections, config blocks): ONE steel layer, small corner brackets, no gems, no marble, parchment-dark fill, the small drawn chevron, 44px. Same corner language, so a page with 30 entries is not a wall of ornament. |
| `.mud-btn` (secondary) | Warm-gray parchment gradient (light top, darker bottom) with the grain, chamfered corners, dark outer / light top / darker bottom edge, dark serif text. Hover: darker gradient. Pressed (and `aria-pressed`): the gradient reversed, an inset shadow, the label one pixel lower. Disabled: flat parchment-dark, dashed chamfered edge, soft text. 44px. |
| `.mud-btn-primary` / `-danger` | The small bar: marbled teal (red), three layers, bracket studs without gems, light text. Disabled: stone, silver text. |
| `.mud-pinbar` Save | The bar with pointed finials (64px high, round 3) on the page ground, no dark band. Hover brighter, pressed darker, disabled grayscale. `--mud-pinbar-h` is 80px (8 + 64 + 8). |
| `input`, `select`, `textarea` | Light cream with the chamfered inset edge, serif text, 18px left padding. Selects lose the native arrow and carry the themed chevron. Focus: the turquoise halo on top of the inset. Placeholder and the italic `.mud-hint` caption unchanged. |
| Everything else | Links in an open section are deep blue and underlined on parchment (unchanged from correction 1); `.mud-table td .mud-btn` never wraps letter by letter; h1's gold rule unchanged. |

### Fallbacks
`prefers-contrast: more` sets every `--mud-edge-*`, `--mud-holder` and `--mud-marble` to `none`: plain 2-3px solid borders on buttons and fields, flat teal bars with a double plain edge, the drawn chevron instead of the holder, a flat stone Save bar with a silver edge. The textures and images are static, so reduced motion needs nothing (the chevron's 0.15s turn is already stopped by the existing reduced-motion rule).

### Contrast (`ShapesTests`, extending `SweepContrastTests`)
Ink and soft ink on the button, hover, field and count-plate fills at the worst grain pixel; white on the marbled teal and red at the lightest vein and at both gradient ends; the select chevron colour equals `--mud-text`. The e2e sweep (normal and forced modes, both viewports) re-ran with 0 findings; its gem-overlap check now measures the 16px gems that stand 8px out of the bar.

### Where this deliberately differs from the mockup
| Mockup | As built | Why |
|---|---|---|
| Bars, brackets and gems are painted, with scrollwork and cracked-stone detail | Vector corner ornament (bracket, rotated diamond with a teal centre, three flat-gradient layers) drawn in SVG and mirrored; marble from feTurbulence | A raster crop cannot be stretched to any bar width without distortion; the SVG is 1.3 KB per bar and reused everywhere |
| The Save bar's finials are ornate carved arrowheads | A smooth concave taper to a point with a small gem | Same reason; the shape (pointed, arrowhead-like, with the layered edge) is kept |
| Buttons are textured stone-beige | Warm-gray gradient with the fine grain | The card asks for a gradient; AA contrast of the dark text was measured on it |
| The mockup's count is plain light text | A small metal plate with dark ink | The card asks for the same metallic style as the holder |
| Chevron holder sits flat in the bar | Diamond holder 28px | Same; it turns 90 degrees when the section opens |
| Page cards (rows, notices, the key autocomplete list, badges) | Keep their 6-8px rounded corners | The mockup shows none of them; changing them was not asked for. Backlog: give them the chamfer language |
| Pinned strip behind Save is the header's stone | Same stone gradient and texture | -- |
| Bar height about 56px | 56px loud, 44px quiet and buttons, 64px Save (round 3) | -- |
| A real phone and Safari / Firefox | Not verified | Chromium 1228 (Playwright) only; `border-image` with SVG, `@media not (...)` and `appearance: none` are standard |

### Measured size
`mobile.css`: 70.4 KB raw, 18.0 KB gzipped (was 58.3 KB / hermes). New images (12 SVG files): about 16.0 KB. Images in `img/` in total (both corrections): about 71 KB of the 250 KB budget.

## Restyle correction 3 (PR 180; its bars, buttons, panel, header and chevron holder are superseded by "Sliced artwork" below): bars, buttons, fields and textures built from the mockup's own pixels (owner feedback 2026-12-01)

Corrections 1 and 2 redrew the mockup as small vector SVGs; they read as hairline gradients, not carved. This correction REPLACES the section-bar, Save-bar, button, field and open-panel edges and the three textures with RASTER SLICES cut from the mockup itself. Round 2 (review) also replaced the page frame, header band and lobe of correction 1 with slices and added the chevron holder; the logo crop stays.

### Source and recipe (regenerate, do not hand-edit the images)
`MUD.Web/assets-src/` holds `style-mockup-area-editor.png` (the owner's artwork, 1024x1536), `slices.json` (every crop rectangle in mockup pixels, cap widths, matte settings, texture strengths) and `slice.py` (`python3 MUD.Web/assets-src/slice.py [--preview]`; needs Pillow with WebP and numpy). The folder is excluded from the publish output (`MUD.Web.csproj`). The script writes `MUD.Web/wwwroot/img/*.webp` and `assets-src/measured.json` (real sizes and the texture alpha maxima the contrast tests read). `--preview` writes 3x sheets on magenta and grey to `assets-src/preview/` (git-ignored by not being added) to check every slice at 100/200/300%.
Method: (1) crop the rectangle; the shape's near-black outline is closed and the background outside it is flood-filled to transparent (a 2 px halo of light pixels beside the outline goes too, so no grey fringe); (2) the INTERIOR fill is knocked out where CSS paints it (theme colour plus texture), the carved border, brackets, gems and finials stay as the mockup's pixels; (3) the left cap is cut and the right cap is its MIRROR (the mockup's two ends differ only in noise; mirroring makes the corners symmetrical), the stretchable middle is the rail rows averaged along the mockup's straight stretch; buttons and fields keep all four real corners (light comes from the top left); (4) textures are luminance overlays: a patch's deviation from its own low-pass becomes white or black pixels at an alpha (so the same texture rides on any theme colour), made seamless by blending the tile with itself shifted by half; the patches are text-free (the first try showed ghost lettering from the mockup's own text and was replaced).
All slices are at the mockup's native resolution and are shown at 0.5 css px per source px: that IS the 2x asset (a 360 px phone shows a bar about 330 css px wide = 660 device px at 2x, the mockup has 940 px of bar). No upscaling anywhere; 1x screens downsample.

### Asset catalogue (`MUD.Web/wwwroot/img`, 133 KB of slices + the 28 KB logo crop + 3 small SVG of correction 1; budget about 700 KB)
| File | Size | What | Used by |
|---|---|---|---|
| `bar.webp` / `bar-red.webp` | 136x79 | Collapsed NPC templates bar (the plain rows between its two brackets taken out, round 3): thick carved metal rails, bracket and gem at each corner. Nine-slice `39 64 39 64`, interior transparent. Red = the same with the teal hue-rotated to the palette red | `.mud-collapse > summary`, `.mud-danger`, and at 12/16 px as the small bar of primary and danger buttons |
| `quiet.webp` | 40x40 | ONE rail of the same metal (the bar's top rail, cut into a mitred frame): the quiet variant | `.mud-module`, `.mud-bh`, nested sections |
| `save.webp` | 208x140 | The Save bar: two pointed finials with the gem (100 px each, one mirrored), rails in the middle | `.mud-pinbar .mud-btn-primary` |
| `btn.webp` | 32x32 | The beige button's chamfered corners and edges (outline, light top bevel, shadow), interior transparent | `.mud-btn` |
| `field.webp` | 32x32 | The inset input's chamfered edge | `input`, `select`, `textarea` |
| `panel.webp` | 88x64 | Side rails and the two bottom bracket corners of an open section | `.mud-collapse > .mud-section-body` |
| `chevron-closed.webp`, `chevron-open.webp` | 27x36, 43x24 | The mockup's own cream chevrons | the bar's `::before` |
| `tex-teal.webp` | 388x68 | Marbled teal overlay (white at most 17%, black at most 30%) | bars, Save, primary and danger buttons |
| `tex-parchment.webp` | 220x150 | Parchment grain overlay (white 16%, black 8%) | buttons, fields, section bodies |
| `tex-ground.webp` | 170x154 | Fine grey grain overlay for the page (white 12%, black 8%), round 3 | body, the pinned Save strip |
| `tex-stone.webp` | 512x768 | Seamless stone overlay, white at most 7.1%, black at most 16.1%, three short cracks inside the tile; made by `art/slice-ui.py` | `.mud-orn-stone` (drawer, update banner, the Style guide drawer sample) |
| `header.webp` | 120x188 | Header band: carved corner chunks (56 px caps, the right one mirrored) and the two rails, stone between transparent. Nine-slice `19 56 21 56` shown at 8/22 px (phone) or 10/28 px (600 px up) | `.mud-topbar` |
| `lobe.webp` | 282x49 | The pointed lobe under the logo, parchment removed | `.mud-lobe` |
| `holder.webp` | 64x64 | Diamond holder: the bar's own rail wrapped round a diamond, dark veil inside | `.mud-collapse > summary::before` |
Round 2 (review): textures were strengthened (the overlay's deviation is scaled by 1.5 sigma instead of 2.0, alpha maxima white 17-34% / black 12-45%), and the contrast tests re-run at the new maxima.
The three textures are tiles whose seams were checked at 2x. Colour still comes from the variables underneath, so the theme and the contrast tests keep working. The old `bar*.svg`, `btn*.svg`, `field.svg`, `save.svg`, `holder.svg`, `marble.svg`, `stone.svg`, `parchment.svg` were removed (no longer referenced), and in round 2 `frame.svg`, `frame-corner.svg`, `header-lobe.svg` as well. `chevron.svg` (the select's arrow) is the only SVG left. Total image weight about 150 KB of slices plus the 28 KB logo.

### How it is wired (`mobile.css`)
`--mud-edge-bar`, `-bar-red`, `-bar-sm`, `-quiet`, `-btn`, `-field`, `-save`, `-panel` are `url() slice / width / outset stretch` border-images; `--mud-tex-teal|parchment|stone` the overlays; `--mud-bar-raster` (+ `-red`) the fill under a bar. Background stacking is always overlay texture, grain, theme-colour gradient, `background-clip: padding-box`. `prefers-contrast: more` sets every edge and texture token to `none` (plain borders, flat teal, drawn chevron); forced colours and print use the same plain rules through the existing system colour handling. No `clip-path` (focus rings stay visible).

### Quiet variant
How it was made: take the bar's top rail (outer dark line, metal with the highlight, inner dark line: 16 source px), mitre it at four corners (no brackets, no gems), no marble, parchment fill with the parchment texture. A 30 entry list reads as a list; only the page's own sections are loud.

### How to add a component in the same material
1. Add its rectangle (the whole shape, outline included) to `slices.json`; 2. add a `make_*` function to `slice.py` in the same four steps (cut, knock out the interior, mirror one cap, average the rails); 3. run `slice.py --preview` and look at the sheets at 100/200/300% on magenta and grey; 4. add an `--mud-edge-*` token with slice / width / outset, and an entry in the prefers-contrast block; 5. let the texture overlay and the theme colour paint the interior; 6. add the lightest-point contrast to `ShapesTests`.

### Contrast (extending `ShapesTests`)
White text on the teal bar is measured at the texture's lightest pixel (tint (190,240,240) at 17% over the lighter fill end) and at both gradient ends, red likewise; dark ink on every parchment surface at the darkest crack (black 9%) plus the grain. `SweepContrastTests`, `FrameAndHeaderTests` (stone: white 18%) and the older suites still run. The e2e sweep (both viewports, normal and forced) and the pinbar phase re-ran.

### Where it deliberately differs from the mockup
| Mockup | As built | Why |
|---|---|---|
| The mockup's chevron is loose on the teal (measured at 5x: no diamond round it in the mockup's pixels) | A diamond holder (`holder.webp`) built from the bar's OWN top-rail rows wrapped round a diamond, around a dark veil; the live chevron sits on it at the left | The card and the review ask for the holder; the mockup has none to cut, so it is made from the mockup's rail pixels (see `make_holder`) |
| Header: a painted band with carved corner chunks and a lobe | `header.webp` nine-slice: the mockup's left end (56 px, carved chunks and oval rim) cut, right end mirrored, rails averaged, stone between painted by CSS plus `tex-stone`; `lobe.webp` the mockup's own lobe | Mirroring the left end puts a copy of the left chunks at the right (the mockup's right end carries the user name) |
| Count shown as plain light text | A small metal plate (kept from correction 2) | Contrast and the card's earlier request |
| Button gradient, field fill | The theme colour and texture under the mockup's edge | Theme variables and AA must keep working |
| Open panel corners | Bracket cut from the mockup, bottom only | The mockup's panel has no top brackets (the bar is its top) |

### Round 3 (review): thicker rails and brackets, a full-width Save bar, a grey page and panel
Review round 2 found the bars thin (rails about 6-8 px against the mockup's 16-20 px), the Save bar a small button in a dark band, and the page and open panel near-white. What changed:
- **Bar rails and brackets are about 45% thicker.** `bar.webp` is now 136x79 (was 136x103): the mockup's bar is 103 px tall only because its two brackets are tall, and the 24 rows between the upper and the lower bracket (source rows 38-62) hold nothing but the bracket's plain vertical edge, so `slices.json` (`bar.squeeze`) removes them. Every pixel left is the mockup's own, and the image is now shown at 0.72 css px per source px instead of 0.5 (nine-slice `39 64 39 64`, `--mud-bar-edge: 28px 46px`): the rail is 12 css px (was 8), the brackets are 46 px wide and 56 px tall, still inside the 56 px bar. **This is the one place a source pixel is shown at more than 0.5 css px: 1.44 device px on a 2x phone, so it is upscaled by 1.44x on a 2x screen (soft, not blocky).** A 1x screen shows it at 0.72, no upscale. The small bar of primary and danger buttons uses the same slice at 10/16 px.
- **Save bar:** `save.webp` is 208x140 (finials 100 px wide, cut flush at the tip: the crop held stray specks that cost 50 px of transparent margin, `tip_run` in `slices.json`). The button is 64 px high (`--mud-pinbar-h` 80 px: 8 + 64 + 8, no border) and as wide as the content column (936 px at 1024, 300 px at 360), finials 46 px, with the teal painted between the rails (`border-image ... fill`, border 9 px 40 px so the CSS fill stops inside the rails). **The dark stone band is gone:** the strip behind Save is the page ground itself (`--mud-page` + `tex-ground`), so the bar reads as the mockup's Save bar lying on the page. The flush-bottom measurement of PR 176 was re-run: button 22 px above the viewport bottom (8 px padding + the 14 px frame), bar 80, spacer 94, `lastClear` true at 560 and 640 high, both pages.
- **Page ground is the mockup's grey grain.** `--mud-page` is `#D8DDDE` (was `#E8ECEC`), over a new `tex-ground.webp` (170x154, white 12% / black 8%) cut from a plain stretch of the mockup's parchment and low-passed hard (lowpass 4) so only fine grain is left (the first try, a patch with the mockup's cloudy mottling, tiled as visible blocks and was replaced). The vignette went from 8% to 5%. The old leaf-veined parchment overlay is no longer on the page.
- **Open panel:** `--mud-panel` `#DADFE0` (was `--mud-parchment-light` `#F6F8F8`), texture `tex-parchment` softened to white 16% / black 8% (was 34% / 12%, which made the veined near-white look).
- **Where the mockup is still darker:** the mockup's page is about `#B0B1B0` and its panel `#C6C5C3`. The real page cannot go that dark: the palette's deep red (`#931621`) and soft ink are only AA (4.5:1) down to about `#B3B8B9` at the texture's darkest pixel plus the vignette (measured by the new test: red 4.44:1 at `#D4D9DA` (failed), passing at `#D8DDDE`). Darkening further means darker inks, which changes the palette; not done. Two ink variables moved because of the greyer ground: `--mud-text-soft` `#415156` to `#36474C`, `--mud-ok` `#0E700E` to `#0A560A`; `.mud-new-badge` uses `--mud-teal-dark` instead of `--mud-cyan-ink` (3.2:1 on the grey, below AA).
- **Contrast:** `ShapesTests.EveryInk_OnTheGreyPageAndPanel_MeetsAA_AtTheDarkestPixelOfTheirTexture` measures every ink at the surface under the texture's black maximum (from `measured.json`), the grain, and (page) the vignette.

### Not verified
A real phone; high-density displays other than 2x (Chromium device scale factor 2 only); Safari / Firefox; Windows forced-colors mode; print preview.

## Sliced artwork (card t_55acdd7c; owner request 2026-12-02)

The owner's sliced UI sheet (`MUD.Web/art/ui-slices/`, names in its `NAMES.md`) replaces the earlier SVG bars, buttons, header and card styles. Names below are the owner's and are used in the CSS, the comments and the tests. Recipe: `MUD.Web/art/slice-ui.py` (crop rectangles, mirrored middles, output heights, the shade values; run `python3 -I MUD.Web/art/slice-ui.py`).

### How a piece that varies in width is built (3-slice)
LEFT END CAP | MIDDLE | RIGHT END CAP. `<name>-caps.webp` holds the two caps side by side and is used as `border-image: ... 0 CAP 0 CAP / 0 Wpx 0 Wpx stretch` with a left and right border of the cap's CSS width, so the pointed ends keep their shape at any width and are never stretched sideways. `<name>-m.webp` is the middle, mirrored once so it tiles seamlessly, repeated along x in the padding box (`repeat-x`, `auto 100%`). The text sits on the middle, never on a cap. Height variation: the caps are vertical stretches of one row of pixels only where a box is taller than its file; the buttons and bars are fixed height (44 / 52px) with `min-height`, and a wrapped two-line label grows the box so only the short end caps stretch.
2x phones: every file is cut at TWICE its CSS height and is drawn at half its pixel size (bar 104px file -> 52px, button 88 -> 44, Long teal button 104 -> 52, Panel border 288px file, slice 72 drawn at 36px), so one image pixel equals one device pixel at 2x. The sheet is 1224 px wide: nothing is drawn larger than its file.

### Element catalogue (the owner's names)
| Name | CSS | Files | Use |
|---|---|---|---|
| Stone header | `.mud-topbar` (tokens `--mud-img-header-*`, `--mud-header-cap`, `--mud-header-centre`) | `stone-header-caps.webp`, `stone-header-m.webp`, `stone-header-centre.webp` (ONLY the two silver spikes and their trim, feathered; the stone around them is transparent so the middle shows through) | The top bar. Burger, logo, user name keep their places. Fits 360 to 1100px. No shade is laid over the middle (card t_d6414b83): the caps, the middle and the centre piece are the artwork as cut. |
| Section bar | `.mud-collapse > summary` | `section-bar-caps.webp`, `section-bar-m.webp` (arrow removed) | Every collapsible section. 52px. Label (the h2) and the count badge are live text. No shade over the middle (card t_d6414b83). |
| Section arrow | `.mud-collapse > summary::before` (`--mud-img-arrow`) | `section-arrow.webp` (53x38, points DOWN) | At the LEFT on the label line. Open: as drawn (down). Closed: `rotate(-90deg)` (right). `transition: transform 0.15s`; the global `prefers-reduced-motion` rule removes it. |
| Section plus | `.mud-nav-plus-glyph` (`--mud-img-plus`) | `section-plus.webp` (52x52, drawn by `slice-ui.py` in the arrow's colours; shown at 26x26) | The new-area plus beside the Areas heading of the drawer: no box, no border, no background; the 44x44 link `a.mud-nav-plus` is the tap target and keeps its `aria-label`. Hover `brightness(1.12)`, pressed `brightness(0.82)`. |
| Panel (Panel border, Panel fill; Panel corner and Panel edge are inside the border file) | `.mud-collapse > .mud-section-body`, `.mud-panel`, `.mud-confirm`, `.mud-draft`, `.mud-character` | `panel-border.webp` (288x288: four 72px corners, edges as a mirrored 72px sample, centre clear; metal and ornament ONLY, the parchment inside the corners and along the edges is transparent with a feathered edge, `knock_out_parchment()` in the recipe, so the Panel fill shows through in one colour), `panel-fill.webp` (256x256 seamless) | Body of an open section and other large boxes. `border-image: ... 72 / 36px / 0 round`: corners stay, edges repeat, any height. Fill repeats at 128px under a 40% light veil (`--mud-panel-veil`), so ink is 7:1 and link blue 4.5:1 at the fill's darkest pixel. The confirm and draft notices use a warning-yellow veil. |
| Quiet entries | `.mud-module > summary`, `.mud-bh > summary`, nested `.mud-collapse` / `.mud-config` | the Panel border at 8px, the Panel fill, the Section arrow darkened (`brightness(.55)`) | Modules and behavior lists, nested sections. NOT the bar: the plain Panel border at a small size, so thirty entries do not read as thirty bars. |
| Teal button (gold) | `.mud-btn-primary` | `teal-button-gold-*.webp` | Primary buttons. 44px. |
| Long teal button | `.mud-btn-primary.mud-btn-block`, `.mud-pinbar .mud-btn-primary` | `long-teal-button-*.webp` | The Save bar button and every full-width primary button. 52px. |
| Cream button (gold) | `.mud-btn` | `cream-button-gold-*.webp` | Secondary buttons. 44px. |
| Cream button (bronze) | `.mud-btn-bronze` | `cream-button-bronze-*.webp` | Available, used by no page. |
| Teal button (silver) | `.mud-btn-silver` | `teal-button-silver-*.webp` | Available, used by no page. |
| Danger | `.mud-btn-danger`, `.mud-collapse.mud-danger > summary` | `bar-red.webp` (kept from restyle correction 3) | Destructive actions. No red slice exists, so the earlier red treatment stays. |

Button states are filters on the same image: hover `brightness(1.12)`, pressed and `aria-pressed` `brightness(.82)`, disabled `grayscale(1) brightness(.9)` (teal: `.8`, silver text). Focus: the 5px turquoise halo on the element's rectangle, no `clip-path`, so the pointed ends never clip it. Touch targets stay 44px; the ends are borders, so text never runs under a cap.

### Fallbacks and what was left alone
`prefers-contrast: more` sets every `--mud-img-*` token to `none`: plain 2-3px borders, flat teal bars and buttons (white border), a flat stone header and Save strip, flat parchment bodies. Reduced motion: no arrow transition. Not changed by this card: inputs, selects, textareas (`field.svg`, `chevron.svg`), the page frame (`frame*.svg`), the stone and parchment textures, the count badge metal, the drawer (still `.mud-orn-stone`), the update banner, cards and rows (`.mud-row-card`, `.mud-cardlist li`, ... keep their earlier look; backlog: give them the Panel border).

### Removed
From restyle correction 3 (PR 180, merged into hermes before this card): `bar.webp`, `btn.webp`, `save.webp`, `panel.webp`, `quiet.webp`, `header.webp`, `lobe.webp`, `holder.webp`, `chevron-closed.webp`, `chevron-open.webp` and their tokens: its bar, button, Save bar, panel, header, lobe and chevron-holder styles are REPLACED; its fields, frame, textures and danger bar stay. Earlier SVGs: `bar.svg`, `bar-sm.svg`, `bar-quiet.svg`, `btn.svg`, `btn-off.svg`, `save.svg`, `holder.svg`, `header-lobe.svg`; the tokens `--mud-edge-bar`, `-bar-sm`, `-quiet`, `-btn`, `-btn-off`, `-save`, `--mud-holder`, `--mud-lobe-w`, `--mud-btn-fill`, `-dark`, `-hover-*`; the `.mud-lobe` span; the gem brackets. Images in `img/` now total about 167 KB (the sliced artwork 109 KB WebP; budget 700 KB).

## Names (the owner's names for the artwork; the page `/admin/style-guide` is their source)

The admin page **Style guide** (`/admin/style-guide`, `StyleGuide.razor`, `AdminOnly`) draws every element below with the site's own CSS next to its name and a one-line description of where the site uses it. THIS PAGE IS THE ONE PLACE A NEW NAME IS ADDED: add the entry to the page first, then a row here (`StyleGuidePageTests` fails when the two lists differ). The names are used in the code, the CSS comments, cards and conversation. The first group are the owner's names from the sliced UI sheet (`MUD.Web/art/ui-slices/NAMES.md`); the rest name pieces the site already had, in the same style. Where this document used a class name earlier (`details.mud-collapse`, `.mud-btn-primary`, ...), this table gives the plain name for it.

| Name | CSS | Where it is used |
|---|---|---|
| **Stone header** | `.mud-topbar` | The top bar of every page |
| **Section bar** | `.mud-collapse > summary` | The teal bar of every collapsible section |
| **Section arrow** | `.mud-collapse > summary::before` | At the left of a Section bar; down open, rotated right closed |
| **Section plus** | `.mud-nav-plus-glyph` | The plus beside the Areas heading of the drawer menu (new area): the Section arrow's look, drawn as a plus |
| **Quiet entries** | `.mud-module`, `.mud-bh`, nested `.mud-collapse` / `.mud-config` | Small framed rows of long lists; the Panel border, not the bar |
| **Pinned Save bar** | `.mud-pinbar` (`PinnedSave`) | The bottom strip of an edit page with the Save button |
| **Panel** | `.mud-collapse > .mud-section-body`, `.mud-panel`, `.mud-confirm`, `.mud-draft`, `.mud-character` | Body of an open section and the other large boxes; any height |
| **Panel border** | `--mud-img-panel-border` (`panel-border.webp`) | The metal frame of a Panel |
| **Panel corner** | the four 72px corners of the Panel border | Kept at their shape at any Panel size |
| **Panel edge** | the four sides of the Panel border | Repeat along the side |
| **Panel fill** | `--mud-img-panel-fill` (`panel-fill.webp`) | The repeating parchment inside a Panel |
| **Long teal button** | `.mud-btn-primary.mud-btn-block`, `.mud-pinbar .mud-btn-primary` | A primary button spanning its line; the Save button |
| **Cream button (gold)** | `.mud-btn` | Secondary buttons |
| **Teal button (gold)** | `.mud-btn-primary` | Primary buttons that do not span |
| **Cream button (bronze)** | `.mud-btn-bronze` | Not used on any page yet |
| **Teal button (silver)** | `.mud-btn-silver` | Not used on any page yet |
| **Danger button** | `.mud-btn-danger` | Destructive actions; the red one |
| **Text input** | `input` | One-line fields |
| **Select** | `select` | Choosing an existing record |
| **Checkbox** | `input[type="checkbox"]` | Yes / no options |
| **Notice** | `p.mud-ok` (ok), `.mud-link-warn` (warning), `p.mud-error` (error) | Messages above or inside a page |
| **Confirm dialog** | `.mud-confirm` (`ConfirmDialog`) | The box that asks before a destructive action |
| **Badge** | `.mud-badge` (`-ok`, `-warn`, `-bad`) | Plain smaller text in a Section bar (module and behavior source state; the bar count beside it is a bold number, no box); small pills for a state or kind in page bodies |
| **Link** | `a` | Text links; deep blue, underlined |
| **Progress bar** | `.mud-usage-bar` / `-fill` | The usage bar (Usage page) |
| **Drawer menu** | `.mud-drawer` | The pull-out menu |

Earlier rows of this document that say "section bar", "panel", "button" or "danger" mean the names above. Not named yet because no page shows them as their own element: the logo, the cards and rows of lists, tables, the autocomplete list. When one is needed, add it to the page first.

### Seam fixes (card t_817a30bc)
Owner feedback on a phone: content showed through under the pinned Save bar, the Panel corners were darker grey squares, and the header centre was a lighter plate. Measured first with the `seams` phase of `scripts/e2e/driver.mjs` (360x640 and 1024x768, 3x), then fixed:
- **Save bar:** `.mud-pinbar` is `bottom: 0` and its opaque ground runs to the viewport bottom. Before: the strip under the bar changed with the scroll position in all four cases (360 and 1024, with and without a 34px inset); after: constant. (The page frame this was written around was removed by card t_d6414b83: the bar's bottom padding is now `8px + safe-area inset` and it is as wide as the content column.)
- **Panel border:** the parchment inside each corner averaged (147,141,128) against the Panel fill's (215,205,191). `panel-border.webp` is now the metal and ornament only; the same Panel border serves open sections, `.mud-panel`, confirm and draft notices, character cards and the quiet entries (drawn at 8px).
- **Stone header:** the centre piece was lighter and bluer than the middle it sat on (63,78,84 against 54,65,69). `stone-header-centre.webp` keeps only the spikes; `stone-header-caps.webp` and the centre piece carried the header shade the CSS laid over the middle (both shades were removed by card t_d6414b83).
Asset weights: `panel-border.webp` 9.5 -> 10.2 KB, `stone-header-caps.webp` 8.0 -> 5.9 KB, `stone-header-centre.webp` 4.1 -> 2.7 KB (replacements, no new files).

### Shade and page frame removed (card t_d6414b83)
Owner feedback on a phone: the middles of the Stone header, the Section bars and the buttons read darker than their ends, and a grey border showed around the whole page.
- **Shade:** `--mud-shade` (25%) and `--mud-shade-header` (40%) and every `linear-gradient(var(--mud-shade...))` layer in a `background-image` list are gone (Teal, Long teal and Teal (silver) buttons, Section bar, the style guide's Section bar sample, the Stone header). `stone-header-caps.webp` and `stone-header-centre.webp` no longer have the 40% baked in (`slice-ui.py` no longer has `SHADE` or `shaded()`); every other tile regenerated byte for byte. The red treatment (`bar-red.webp`, the Danger button) never had an overlay.
- **Page frame:** `.mud-frame` and its corners, `frame.webp`, `frame-corner.webp`, `--mud-frame`, `--mud-corner-w/-h`, `--mud-frame-shadow`, `--mud-edge-frame`, `--mud-frame-corner`, the `prefers-contrast` fallbacks, the markup in `MainLayout.razor`, the style guide's Page frame entry and its sample, and the recipe's `make_frame*()` are removed. `.mud-main` pads 8px at the sides and 24px at the bottom; the Save bar is `bottom: 0`, as wide as the content column, bottom padding `8px + safe-area inset`, spacer `--mud-pinbar-h + safe-area inset`; the header and drawer offsets (`--mud-bar-h`) never contained the frame.
