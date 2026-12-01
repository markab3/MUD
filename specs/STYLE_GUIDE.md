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
| Carved stone header, cracks, bevel, silver detailing | `.mud-orn-stone` (gradient, grain, three gradient hairline cracks) + `.mud-orn-bevel` on `.mud-topbar`; silver `border-bottom` as the trim line |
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
| `.mud-label`, `.mud-badge` (+ `-ok`, `-warn`, `-bad`, `.mud-label-hook`) | Pills with a steel edge and a bevel; the colour is in the edge and the text, and the text says the state. | Hooks, kinds, states. |
| `.mud-example`, `.mud-updatelog`, `.mud-modlog-lines`, `.mud-config pre`, `.mud-gridpreview` | Monospace on parchment-dark, a darker edge, inset shadow. | Code, YAML, logs, the grid preview. |
| `.mud-usage-bar` / `-fill` | Inset parchment track; fill is the teal gradient with a silver end; warn is antique gold, high is red. | The usage page. Chart: grid in silver / steel, line teal, last dot gold. |
| `.mud-map` | The canvas keeps its colours; the frame gets a gold-light inner line and the sheet a gold top edge. | The room map page. |

Readability is measured: `ControlContrastTests` reads every pair above from the variables (4.5:1 text, 3:1 UI) and fails when a colour change breaks one.
