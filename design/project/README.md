# BeharDB

A lightweight database manager, named for the spring blossom.

*Behar* is the blossom of a fruit tree in spring: plum, apple, cherry. The identity takes its colours from one flowering branch and gives most of the weight to the branch, not the flower. Dark bark and pale petal carry the interface; blossom pink appears once, where it matters.

## Principles

1. **Branch first, blossom second.** At least nine tenths of any screen is `bark-*`, `petal-*` and the `surface-*` tokens. Blossom is an accent, never a background wash.
2. **One blossom per view.** `accent` marks the single primary action, the selected item and focus. If two things on a screen are pink, one of them is wrong.
3. **Flat and exact.** Solid fills, 1px hairlines, small radii. No gradients, glows, soft shadows or decorative flowers.
4. **Data is the content.** Query text and results are set in the mono family and are never tinted with brand colour, except by syntax highlighting.
5. **Colour never speaks alone.** Every state colour comes with a word or an icon, because `danger` and `accent` are both warm.

## Voice

Plain, short and literal. BeharDB talks like a careful colleague, not a product.

- Say what happened and the number: "2,500 rows in 12 ms", "Stopped after 100,000 rows (row limit)".
- Buttons are verbs: "Run", "Cancel", "Test connection", "New query".
- Errors quote the server and add the position: "Error at character 14: syntax error at or near "x"".
- Sentence case everywhere. No exclamation marks, no emoji, no "Oops".
- The name is written **BeharDB**: one word, capital B, capital DB. Never "Behar DB", "BEHARDB" or "beharDB".

## Colour

Six colours come from the blossom branch. Each has a job.

| From the branch | Scale | Job |
| --- | --- | --- |
| Bark | `bark-950` to `bark-400` | Ink, dark surfaces, the body of the mark |
| Petal | `petal-50` to `petal-200` | Light surfaces, text on dark |
| Blossom | `blossom-100` to `blossom-800` | The accent and the one coloured petal of the mark |
| New leaf | `sprout-300`, `sprout-600` | Success; the secondary identity colour |
| Stamen | `pollen-400`, `pollen-700` | Centre of the mark; warning |
| Spring sky | `sky-300`, `sky-600` | Information |

`ember-300` and `ember-600` are not from the branch. They exist so that errors are orange-red and stay apart from blossom.

### Use the semantic tokens in the interface

Build screens from the theme-aware tokens, not from the scales. They hold the right value in light and dark.

- **Grounds:** `surface-app` for the window, `surface-panel` for the object tree, toolbars and status bar, `surface-raised` for editors, grids, inputs and dialogs.
- **Text:** `text` and `text-muted`. Both pass 4.5:1 on all three surfaces in both themes.
- **Lines:** `border` for hairlines and grid lines, `border-strong` for the outline of an input or button.
- **Accent:** `accent` with `on-accent` text for the primary button; `accent` as text for links; `accent-subtle` behind the selected row or tree item.
- **States:** `success`, `warning`, `danger`, `info`. Each is text-safe on all three surfaces.

### Rules

- Do not set body text in `blossom-500` or `blossom-300` on light surfaces; use `accent`.
- Do not fill a toolbar, sidebar or dialog with any blossom tone.
- A connection's environment is a filled badge with its code in `surface-app`: LOCAL on `text-muted`, DEV on `success`, TEST on `info`, STAGE on `warning`, PROD on `danger`. Beside the connection name in a tab the badge has the full word, such as "Production". It is never colour alone.
- Syntax highlighting: keywords `accent`, strings `success`, numbers `warning`, comments `text-muted`, functions `info`.

## Typography

Two families. Inter for the interface, a monospace for everything that came from or goes to a database.

- **Interface (Inter):** `display` 28/34 for the product name and empty states, `title` 18/24 for dialog and panel headings, `body` 14/20, `body-strong` 14/20 semibold, `caption` 12/16 for status bars and hints.
- **Data (Cascadia Code, then JetBrains Mono, then Consolas):** `code` 13/20 in the SQL editor, `grid` 12/18 in result grids and messages.
- **Grid cells use Cascadia Mono**, the same face without ligatures: Cascadia Code draws `->` or `!=` in the data as one sign, which is not what is stored. Column names are labels, so they are `caption` semibold in the interface font. Numbers are set to the right.

Weights are 400 and 600. Use 650 to 700 only for the name in the lockup. No italics for emphasis; NULL in a grid is the one italic.

## Shape and space

- Spacing runs on a 4px base: `space-1` 4, `space-2` 8, `space-3` 12, `space-4` 16, `space-6` 24.
- Radii are small: `radius-sm` 3 for badges, `radius-md` 6 for buttons, inputs and tabs, `radius-lg` 10 for dialogs.
- Regions are separated by a 1px `border` line, not by shadow.
- Density is that of a developer tool: 28px control height in toolbars, 24px grid rows.

## Logo

The mark is a five-petal blossom seen from above. Four petals are ink; one is blossom; the centre is pollen gold. Read it as one flower opening on a dark branch, or as one row selected among five.

- `assets/Logos/behardb-mark.svg`: on light grounds (`petal-50`, white).
- `assets/Logos/behardb-mark-dark.svg`: on dark grounds (`bark-900`, `bark-950`).
- `assets/Logos/behardb-mark-mono.svg`: one ink, for print, stamps and engraving.
- `assets/Logos/behardb-icon.svg`: the app icon, the dark-ground mark on a `bark-900` tile.
- `assets/Logos/behardb-lockup.svg` and `behardb-lockup-dark.svg`: mark and name.

### Rules for the mark

- The coloured petal is always the top one. Do not rotate the mark.
- Clear space on every side equals the width of one petal.
- Smallest size is 16px; below 24px use the app icon, which keeps its own ground.
- Do not recolour petals, add a gradient or outline, or set the mark on a blossom-coloured ground.
- In the lockup, "Behar" is Inter 700 in `text` and "DB" is Inter 400 in `text-muted`, with no space between them. The lockup files set the name as live text and fall back to Segoe UI where Inter is missing; for print, convert the name to outlines from Inter.

## Iconography

Interface icons are 16px, drawn on a 1.5px stroke in `text-muted`, and turn `text` on hover. They are never filled with blossom. Action icons live in `src/BeharDB.App/Themes/Icons.axaml`. An icon-only button always has a tooltip with its name, shortcut and one line on what it does; actions that open a tab or run a query keep their word beside the icon. Until icons are drawn for them, object kinds in the tree use short letter badges in `caption` semibold: DB, S, T, V, MV, F, SQ.

## Where the values live

`tokens.json` in this system is generated from `design/palette.mjs` in the BeharDB repository, which also checks every text and ground pair for contrast in both themes. Change colours there, run it, and publish again.
