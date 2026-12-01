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

