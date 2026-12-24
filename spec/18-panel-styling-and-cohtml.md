# 18 — Panel styling, Cohtml limits, dev harness and UI tests

How the panel looks, what the game's UI runtime can't do and how the panel works around it, and how to develop and test the UI outside the game. Components and text are in [17](17-panel-ui.md); the production bundle (webpack, `package.json`, `mod.json`) is in [02](02-build-and-packaging.md).

| Rebuilt file | Contents |
|---|---|
| `UI/src/mods/storyteller/storyteller.module.scss` | All styles, one CSS module |
| `UI/src/assets/storyteller_icon.svg` | Toolbar icon |
| `UI/vite.config.ts`, `UI/dev/**` | Browser harness |
| `UI/vitest.config.ts`, `UI/dev/test-setup.ts`, `UI/src/**/*.test.ts(x)` | Tests |
| `UI/coherent.md` | Developer notes on the runtime; the table below holds its substance |
| `tools/coherent-probe.mjs` | Inspects the running game's UI |

## The runtime

The game renders UI with Coherent Labs' Cohtml (also sold as Gameface), version 1.64 with V8 9.4. It resembles Chromium but supports a subset of CSS and lays out differently. Something that works in the browser harness has not been shown to work in the game. The game loads the bundle once, so every UI change needs a full game restart. CSS it rejects is listed in the game's `Logs/UI.log`.

| Limitation | What to do |
|---|---|
| `rem` scales with screen height: root font size is `0.0925926vh`, so 1rem is about 1px at 1080p and 1.33px at 1440p | Size in `rem`. Values from mouse events and `getBoundingClientRect` are in px |
| `gap` on flex containers is ignored | Use margins on the children |
| `display: grid` becomes `block` | Use flex |
| `flex: 1` leaves the basis at `auto` instead of 0 | Write `flex-grow: 1; flex-shrink: 1; flex-basis: 0`. `flex-basis: content` isn't supported either |
| `min-height` on a growing flex item is counted twice, leaving a gap below | `min-height: 0` on the item; enforce minimum sizes on the panel or in the resize code |
| Cross-axis `stretch` isn't a dependable default | Set `align-items: stretch` and `align-self: stretch` explicitly |
| The game's global stylesheet makes every block element a non-wrapping flex row | Set `display: block` on rendered markdown blocks, `list-item` on `li` |
| An element between text nodes takes a full-width line of its own | Put the attribute `cohinline=""` on the containing block. Borders and backgrounds of the inline children are then not painted, so links are plain coloured text, not pills. Outside prose, `inline-block` works where `inline` doesn't |
| No scrollbar is ever drawn; all scrollbar styling is ignored | Draw one ([17](17-panel-ui.md#scroll-indicator)) |
| `scrollTop` isn't clamped | Compute the maximum |
| Layout runs once per frame; measurements after a change return the previous frame | Measure in `requestAnimationFrame`. Reading a settled element in a `mousedown` handler is safe |
| The font has no emoji and few symbols (triangles, arrows, gears) | Inline SVG |
| `currentColor` doesn't reach SVG reliably, and inline SVG is sized from CSS | Fixed `fill` or `stroke` colours; `width` and `height` in CSS |
| `background` in a stylesheet rule is dropped on some elements, seen on the scroll track and thumb | Set it inline |
| Native `<select>` throws on `options.length` and, with no error boundary, blanks the whole game UI. Radio and checkbox are prototype-grade polyfills | Build controls from `div` and `button`. Text `<input>` and `<textarea>` are fine |
| Pointer events and `setPointerCapture` are unreliable | Mouse events with listeners on `document` |
| Adjacent string children can render out of order | Merge them |
| `react-markdown` stops the bundle from loading | `MarkdownLite` |

### Inspecting the live UI

The game serves the Chrome DevTools Protocol on `http://127.0.0.1:9444` (start it with `-uiDeveloperMode`). `chrome-devtools-mcp` can't connect because it needs `Browser.getContexts`, which Cohtml lacks. `Runtime.evaluate` works, including writing styles, provided they are read back a frame later. `styleSheet.cssRules` is always undefined.

`node tools/coherent-probe.mjs [expression]` (Node 22 or later, for the built-in `WebSocket`): fetch `/json`, take the first target of type `page`, replace `/json/devtools/` with `/devtools/` in its `webSocketDebuggerUrl`, connect, and call `Runtime.evaluate` with `returnByValue` and `awaitPromise`. Print strings as they are and anything else as indented JSON. Exit 1 when the game isn't reachable or has no page, 2 when the expression throws. Without an expression it reports the size, scroll metrics and key computed styles of the first elements whose class contains `panel`, `inbox`, `inboxLabel`, `inboxCard`, `body` and `chat`, which is why the CSS module's generated names keep the original name as a prefix.

## Design tokens

All lengths below are `rem` unless marked `px`. A percentage after a colour is its opacity: `ink 55%` is `rgba(230, 238, 247, 0.55)`.

| Token | Value | Used for |
|---|---|---|
| ink | `#e6eef7` (230, 238, 247) | Text |
| surface | rgb(15, 22, 30) | Panel 96%, file window 97%, popups and wizard 98% |
| white, black | — | Translucent borders, fills and insets |
| blue | `#5bb3e6` (91, 179, 230) | Links, selection, hover |
| pale | `#cfe5f5` | Text and icons on blue-tinted controls |
| primary | `#2d7dd2`, hover `#4a9bee` | Run |
| danger | `#b04040`, hover `#c95555` | Cancel |
| error | `#ff8c8c`, text `#ffb0b0` | Error row; `#ff8c8c` is also the hover colour of every `×` |
| map | rgb(80, 140, 220); border rgb(120, 180, 255); dot `#6ea8ff` | Map refresh |
| ok | rgb(80, 180, 120) | Map refreshed |
| on | rgb(70, 145, 95); border rgb(120, 200, 145) | Active events on |
| gold | `#f4c430` (244, 196, 48), hover `#ffd23f`, text on it `#1a1306` | Founding, wizard titles, main wizard button |
| amber | rgb(230, 165, 30); text cream rgb(245, 238, 225) | Banners asking for action |
| ochre | fill rgb(120, 90, 40), border rgb(220, 180, 80), text rgb(245, 215, 145) | Open events |

The font is inherited from the game. Paths, file names, keys, code and command names use `monospace`. Text runs from 8 to 20, with 11 to 13 for most. Corner radii are 8 (panel, file window), 6 (wizard, inbox), 4 (controls), 3 (list items). Borders are 1px.

Small caps-style labels, called *label* below, are uppercase, weight 600, letter spacing 0.5.

## Component styles

All styles live in one CSS module, `UI/src/mods/storyteller/storyteller.module.scss`, imported as `import styles from "./storyteller.module.scss"`. Class names are free; no test depends on them.

### Toolbar icon

Image 40 × 40; the round blue button behind it is the game's own `Button variant="floating"`.

- Unseen reply: opacity 1 → 0.3 → 1, 0.9 s, ease-in-out, forever.
- Quickstart: `filter: none` → `drop-shadow(0 0 6 gold 90%) saturate(1.5)` → none, 1.1 s, ease-in-out, forever.

```svg
<?xml version="1.0" encoding="UTF-8" standalone="no"?>
<svg width="100%" height="100%" viewBox="0 0 100 100" version="1.1" xmlns="http://www.w3.org/2000/svg" style="fill-rule:evenodd;clip-rule:evenodd;stroke-linecap:round;stroke-linejoin:round;stroke-miterlimit:1.5;">
    <rect x="0" y="0" width="100" height="100" style="fill:none;"/>
    <!-- Open book: two pages meeting at a center spine -->
    <path d="M50,30 Q35,22 18,28 L18,75 Q35,68 50,75 Q65,68 82,75 L82,28 Q65,22 50,30 Z" style="fill:none;stroke:#fff;stroke-width:6.25px;"/>
    <line x1="50" y1="30" x2="50" y2="75" style="fill:none;stroke:#fff;stroke-width:6.25px;"/>
    <!-- Two short text lines, one per page -->
    <line x1="28" y1="42" x2="42" y2="40" style="fill:none;stroke:#fff;stroke-width:5px;"/>
    <line x1="58" y1="40" x2="72" y2="42" style="fill:none;stroke:#fff;stroke-width:5px;"/>
</svg>
```

### Panel

| Element | Styles |
|---|---|
| Panel | Fixed, top 60, left 8, z-index 9000. Width 640, min-width 560, max-height 560. Surface 96%, border white 15%, radius 8, shadow `0 4 16 black 50%`. Column flex, padding 10 × 12. Sections are 8 apart: the inbox and body have a top margin of 8, the banners 14 |
| Header | Row, centred, space-between; cursor `grab`, `grabbing` while pressed; no text selection |
| Title | 14, weight 600 |
| Build stamp | Left margin 8, 10, monospace, ink 40%, selectable |
| Clear chat | No background or border, 11, ink 55%, padding 0 × 6; ink on hover; opacity 0.3 and `not-allowed` disabled; `#ff8c8c` while awaiting the second press |
| Gear | No background or border, padding 0 × 6; SVG 15 × 15, fill pale, white on hover |
| `×` | No background or border, 18, line-height 1, padding 0 × 6 |
| Resize handle | Absolute, bottom right corner, 18 × 18, cursor `nwse-resize`, lower right radius 8. Background `linear-gradient(135deg)` with two stripes at 33–45% and 60–72%, white 25%, blue 70% on hover |
| Body | Row, `align-items: stretch`, `flex: 1 1 auto`, `min-height: 0`, `min-width: 0`. The basis is not 0: until it is resized the panel has only a max-height, and a zero basis would collapse the body |
| Main column | Column, grows (1 1 0), stretched, `min-width: 0`, `min-height: 0` |
| Sidebar | Width 240, fixed; left margin 12, left border white 12%, left padding 12; column; `min-height: 0`. Its children are 6 apart |

Gear path (viewBox `0 0 24 24`):

```
M19.14 12.94a7.49 7.49 0 0 0 .05-.94 7.49 7.49 0 0 0-.05-.94l2.03-1.58a.5.5 0 0 0 .12-.62l-1.92-3.32a.5.5 0 0 0-.6-.22l-2.39.96a7 7 0 0 0-1.62-.94l-.36-2.54a.5.5 0 0 0-.5-.43h-3.84a.5.5 0 0 0-.5.43l-.36 2.54a7 7 0 0 0-1.62.94l-2.39-.96a.5.5 0 0 0-.6.22L2.27 8.86a.5.5 0 0 0 .12.62l2.03 1.58a7.49 7.49 0 0 0 0 1.88l-2.03 1.58a.5.5 0 0 0-.12.62l1.92 3.32a.5.5 0 0 0 .6.22l2.39-.96a7 7 0 0 0 1.62.94l.36 2.54a.5.5 0 0 0 .5.43h3.84a.5.5 0 0 0 .5-.43l.36-2.54a7 7 0 0 0 1.62-.94l2.39.96a.5.5 0 0 0 .6-.22l1.92-3.32a.5.5 0 0 0-.12-.62l-2.03-1.58ZM12 15.5A3.5 3.5 0 1 1 12 8.5a3.5 3.5 0 0 1 0 7Z
```

### Banners

| Element | Styles |
|---|---|
| Setup, quickstart | Amber 16%, border amber 50%, radius 4, cream 92%, 11, line-height 1.4, padding 8 × 10, top margin 14. Title gold, 12, weight 700, bottom margin 3 (setup) or 5 (quickstart) |
| `Start` | Gold, dark text, no border, radius 4, 11, weight 700, padding 4 × 12 |
| `Later` | Transparent, cream 70%, border amber 40%, radius 4, 11, padding 4 × 12; white text on hover. Left margin 6 |
| Map status | Row, centred. Map 16%, border map 40%, radius 4, ink 85%, 11, padding 4 × 8, top margin 14 |
| … dot | 6 × 6 circle, right margin 6, `#6ea8ff`, opacity 0.3 → 1 → 0.3, 1 s, ease-in-out, forever |
| … done | Ok 16%, border ok 40%, text rgba(220, 240, 230, 0.9) |
| … failed | Danger 20%, border error 45%, text `#ffb0b0` |

### Open events

| Element | Styles |
|---|---|
| Strip | Row, centred, padding 10 × 14, ochre fill 18%, border 32%, radius 6 |
| Label | *label*, 11, ochre text 85%, right margin 14, doesn't shrink |
| List | Wrapping row, grows, `min-width: 0` |
| Card | Column, left-aligned, padding 7 × 12, max-width 260, margins right 6 and bottom 4, rgba(80, 60, 30, 0.45), text `#f3e8c8`, border ochre 40%, radius 4, 12. Hover: ochre fill 60%, border rgba(240, 200, 100, 0.7) |
| Card title | Weight 600, one line with ellipsis, max-width 240, bottom margin 3 |
| Deadline | 10, ochre text 70%, letter spacing 0.3 |

### Chat

| Element | Styles |
|---|---|
| Wrapper | Relative, column, grows (1 1 0), `min-height: 0` |
| Chat | Column, grows (1 1 0), `min-height: 0`, `overflow-y: scroll`, black 25%, border white 8%, radius 4, padding 6 14 6 8 |
| Empty text | Ink 50%, 12, padding 8 × 4, centred |
| Row | Flex, top-aligned, 12, bottom margin 6 except the last |
| Role | *label*, 10, min-width 60, top padding 1, right margin 8. Blue for user, ink for assistant, `#ff8c8c` for error, ink 45% for a note |
| Text | `white-space: pre-wrap`, `word-break: break-word`, in a container that grows (1 1 0) with `min-width: 0`. Error text `#ffb0b0`, note text ink 75% |
| Scroll track | Absolute, 4 from top, right and bottom, width 10, radius 5, cursor `pointer`; inline background white 8% |
| Scroll thumb | Absolute, full track width, radius 5, at least 24 high (set by the component), cursor `grab` / `grabbing`; inline background white 50% |

### Prompt and footer

| Element | Styles |
|---|---|
| Textarea | Full width, border-box, black 40%, border white 12%, radius 4, padding 6 × 8, 13, inherited font, min-height 56, vertical resize, top margin 8; opacity 0.6 disabled |
| Footer | Row, centred, top margin 8 |
| Status | 11, ink 70%, grows, one line with ellipsis |
| Actions | Row, centred, left margin 8, 12 between children |
| Run, Cancel | White on primary or danger, no border, radius 4, padding 6 × 14, 13, weight 600. Run disabled: primary 35%, `not-allowed` |
| Toggle, Refresh map | Transparent, ink 85%, border white 20%, radius 4, padding 5 × 10, 12. Hover: white 6%, border white 35%. Disabled: ink 40% |
| Toggle on | On 32%, white text, border on 85%. Hover: on 50%, border rgb(140, 215, 165) |
| Refresh busy | Map 32%, white text, border map-border 85%, cursor `progress`, even though disabled. Pulse 1.1 s, ease-in-out, forever: shadow `0 0 0 0` map-border 55% → `0 0 0 6` at 0%, fill map 32% → 55% |
| Commands button | Inline flex, blue 18%, text pale, border blue 40%, radius 4, padding 6 × 14, 13, weight 600. Hover: blue 35%, border blue 70%, ink. Disabled: opacity 0.4 |
| … chevron | SVG 12 × 12, left margin 10, moved down 2. Path `M2 4 L5 7 L8 4` in viewBox `0 0 10 10`, stroke pale, width 1.5, round caps and joins, no fill |
| Menu | Absolute, 4 above the button, left-aligned, min-width 220, max-width 320, surface 98%, border white 15%, radius 4, shadow `0 4 12 black 50%`, padding 4, z-index 9100 |
| Menu item | Column, left-aligned, no background or border, radius 3, padding 6 × 8; blue 25% on hover. Name monospace 12 pale; description 10, ink 60%, line-height 1.3, top margin 1, wraps |

### Canon browser

| Element | Styles |
|---|---|
| Heading | *label*, 11, ink 55%, padding 2 × 0 |
| Tree | A wrapper (relative, column, `flex: 1 1 auto`, min-height 60) around the scroller (column, `flex: 1 1 auto`, `min-height: 0`). The scroll track sits at right −11, in the panel's padding, so the tree keeps its width. Groups are 6 apart |
| Empty text | 11, ink 45%, padding 4 × 2, line-height 1.4; code on white 8%, padding 1 × 3, radius 2 |
| Group header | Full-width row, left-aligned, no background or border, *label*, 10, ink 60%, padding 4 × 2; ink on hover |
| … caret, count | Caret SVG 8 × 8, fill ink 55%. Name left margin 6. Count: white 10%, ink 70%, fully round, padding 1 × 6, 9, weight 600, left margin 6, pushed right by the name |
| Files | Column, left padding 14. Item: monospace 11, ink 85%, padding 4 × 6, radius 3, one line with ellipsis. Hover: blue 18%, ink. Open: blue 30%, white |
| Close all | Transparent, ink 70%, border white 18%, radius 4, padding 5 × 10, 11, top margin 10. Hover: white 6%, border white 32%, ink |

### File window

Kept free of flex columns, which let long content spill out of the window in the game.

| Element | Styles |
|---|---|
| Window | Fixed, z-index 9050, width 480, border-box, surface 97%, border white 18%, radius 8, shadow `0 6 20 black 60%`, `overflow: hidden` |
| Header | Row, centred, space-between, padding 8 × 12, black 30%, bottom border white 10%, `grab` / `grabbing`. Path monospace 11, ink 85%, ellipsis. `×` 16 |
| Body | In a relative `display: block` wrapper that also holds the scroll track. Max-height 500, scrolls vertically, hides horizontal overflow, breaks long words, padding 12 × 16, 12, line-height 1.5, ink 90% |
| Missing | Italic, ink 55% |
| Fields | Bottom margin 12, padding 6 × 10, black 25%, border blue 25%, radius 4, 11, line-height 1.4. Rows: flex, padding 3 × 0, bottom border white 6% except the last; value left margin 12. Key: width 90, monospace, blue 85%, lowercase. Value: ink 92%, breaks long words |
| Markdown | Full width, border-box. `p`, `h1`–`h6`, `blockquote`, `pre`, `ul`, `ol` are `display: block`; `li` is `list-item`, markers inside |
| Headings | White, weight 600, margin 12 0 6; sizes 16, 14, 13, then 12 |
| `p`, lists, `li` | Margins 6, 6 (left padding 20), 2 |
| `code` | Monospace 11, white 10%, padding 1 × 4, radius 3 |
| `pre` | Black 40%, border white 10%, radius 4, padding 8 × 10, margin 8, scrolls sideways; its `code` has no background or padding |
| `blockquote` | Left border 3 blue 50%, padding 2 0 2 10, margin 8, ink 75%, italic. Its line `div`s are `display: block` |
| `hr` | Top border white 15%, margin 12 |
| `strong`, `em` | White, weight 600; ink 95% |
| Links and coordinates | Blue 95%, underlined, pointer. Also used in chat |

### Wizard and settings editor

| Element | Styles |
|---|---|
| Window | Fixed, z-index 9200, column, width 480, max-height 860, surface 98%, border gold 35%, radius 6, shadow `0 8 40 black 60%` |
| Header | Row, space-between, padding 10 × 12, bottom border white 8%, cursor `move`. Title 15, weight 700, gold. `×` 18, ink 60% |
| Body | Basis `auto`, shrinks, `min-height: 0`, scrolls, padding 12 × 14. A basis of 0 collapses it to nothing. It sits in a relative column wrapper with the same flex values, which also holds the scroll track |
| Footer | Row, right-aligned, padding 10 × 14, top border white 8%, 8 between buttons |
| Busy line | 11, line-height 1.4, rgba(245, 215, 145, 0.9), padding 0 14 6 |
| Field | Bottom margin 14. Label 12, weight 600, ink 92%, bottom margin 5. Hint 10, ink 45%, line-height 1.35, top margin 4 |
| Text input, dropdown head | Full width, border-box, black 30%, border white 12%, radius 4, 12, padding 6 × 8, top margin 4. Head: row, space-between, black 40% on hover; caret SVG 8 × 8, left margin 8 |
| Dropdown list | Column, top margin 3, border white 12%, radius 4, clipped. Item: black 25%, ink 80%, 12, padding 6 × 8, bottom border white 6% except the last; hover blue 18%; chosen blue 28%, white |
| Pill | White 6%, ink 75%, border white 12%, radius 4, 11, padding 4 × 10; hover white 12%; chosen blue 28%, border blue 70%, white. Rows wrap, 5 apart: each pill has a right and bottom margin of 5 and the row takes them back with negative margins |
| Checkbox | Row, white 6%, ink 80%, border white 12%, radius 4, 11, padding 5 × 10; hover white 12%; on blue 22%, border blue 60%, white; disabled opacity 0.4. Rows wrap, 6 apart, by the same margin scheme as pills. Box 14 × 14, border white 40%, radius 3, right margin 6, holding a 10 × 10 white check |
| Advanced toggle | No background or border, blue 85%, 12, weight 600, padding 4 × 0; `#8fd0ff` on hover. Caret SVG 8 × 8, right margin 6, fill blue 85%: open `M0 2 L8 2 L4 7 Z`, closed `M2 0 L7 4 L2 8 Z`. Swap the path; don't rotate |
| Advanced section | Top margin 8, top padding 8, top border white 8%. Section label uppercase, 10, weight 700, letter spacing 0.08em, ink 40%, margin 10 0 8 |
| Main button | Gold, dark text, no border, radius 4, 13, weight 700, padding 6 × 16; disabled opacity 0.4, `not-allowed` |
| Other button | Transparent, ink 60%, border white 15%, radius 4, 12, padding 6 × 14; white on hover |
| Waiting phases | Centred column, children 8 apart, padding 32 × 24. Title 14, weight 700. Text 11, line-height 1.45, ink 60%, max-width 320. Spinner 22 circle, border 3 blue 25% with top `#6ea8ff`, one turn per 0.8 s, linear |
| Result | Column, children 8 apart, padding 20 × 16. Name 20, weight 700, gold. Meta 11, ink 55%. Premise 12, italic, line-height 1.5, ink 90%. Reminder 10, line-height 1.4, cream 80%, amber 14%, border amber 40%, radius 4, padding 7 × 9, top margin 12 |

## Dev harness

`npm run dev:web` in `UI/` serves the panel at `http://localhost:5173` in an ordinary browser, with the game's modules replaced by mocks. It is for layout, state and interaction; final checks happen in the game.

- **`vite.config.ts`**: root `dev/`, React plugin, port 5173, doesn't open a browser. Aliases `cs2/api`, `cs2/ui`, `cs2/modding` to `dev/mocks/cs2-api.tsx`, `cs2-ui.tsx`, `cs2-modding.tsx`, and `mod.json` to the real file. A plugin that runs first replaces `__BUILD_TIME__` in every `.ts` and `.tsx` outside `node_modules` with `YYYY-MM-DD HH:MM (dev)` each time the file is processed, so the stamp follows hot reloads; Vite's `define` would freeze it at startup. The time is local.
- **`dev/index.html`**: `html { font-size: 1px }` so `rem` values match the game at 1080p, a dark blue-green gradient background, 12px text, a banner saying bindings are mocked, and `#root`.
- **`dev/main.tsx`**: seeds the fixture, then renders `StorytellerToolbar`. It seeds again when `bindings.ts` or the fixture hot-reloads, because re-evaluating `bindings.ts` resets the values to their fallbacks. No `StrictMode`: its double rendering differs from the game.
- **`dev/fixtures/sample-city.ts`**: exports `seedSampleCity()`, which calls `bindValue` for a small invented city: chat with coordinates, commands, a canon tree covering frontmatter, long paragraphs, same-folder and `../` links and an empty folder, two open events that match canon entries, quickstart available, Carto and Elections detected, and story settings, plus `runName`, `cartoResult` and `lastNotice` at their idle values.

### Mocks

`cs2-api.tsx` keeps a registry of bindings by `group.name`:

- `bindValue(group, name, value)` returns the existing binding after **setting it to the new value**, or creates one. In the game it is only a lookup. Tests and fixtures use this to set values.
- `useValue(binding)` subscribes with `useState` and `useEffect`.
- `trigger(group, name, ...args)` logs, and for group `CityStoryMod` acts on: `submitPrompt` (adds the user message, sets `isRunning`, and after 800 ms adds `Mock response to: "<prompt>". (In CS2 this would be the real LLM.)` and clears it), `cancelRun`, `clearMessages` (empties the messages, error, notice and token summary), `refreshGeography` (after 500 ms sets `cartoResult` to `ok:<n>`, or `failed:<n>` when `window.__cartoFails`), `foundCity` (runs `quickstart-found` for 2500 ms, then turns `quickstartAvailable` off unless `window.__foundingFails`), and `setActiveEventsEnabled` (updates the binding and sets the deadline to two minutes ahead, or 0).
- Every second, a passed deadline moves two minutes ahead unless paused. `window.__togglePaused()` flips `activeEventsPaused`, moving the deadline by the time spent paused when it ends.
- Also exports `_resetBindings()` and stubs `bindTrigger`, `bindTriggerWithArgs` and `call` (rejects).

`cs2-ui.tsx` exports `Button`, a plain `<button>` passing its props through, round and blue for `variant="floating"`. `cs2-modding.tsx` exports `ModRegistrar` as `any` and empty `findModule` and `getModule`.

## Tests

`npm test` runs Vitest once. `vitest.config.ts` uses the same aliases, the React plugin, `define: { __BUILD_TIME__: JSON.stringify("test") }`, environment `jsdom`, `globals: true`, setup file `./dev/test-setup.ts`, files `src/**/*.{test,spec}.{ts,tsx}`, and `css.modules.classNameStrategy: "non-scoped"`, so that `styles.x` gives a usable class name.

`test-setup.ts` loads `@testing-library/jest-dom/vitest`, defines an empty `ResizeObserver` when there is none, and calls `cleanup()` after each test. It must not reset the binding registry: components hold bindings created at module load, and new ones would be unknown to them.

React Testing Library needs React's development build, so tests can't use the production one.

**`frontmatter.test.ts`** (14)

| Input | Expected |
|---|---|
| `---\nname: Annika\nrole: Mayor\n---\n\n## Background\n\nText.` | Two fields; body `## Background\n\nText.` |
| No frontmatter | `{}`, body equals input |
| Opening fence only | `{}`, body equals input |
| `name  :   Annika  `, `role:Mayor` | Trimmed `Annika`, `Mayor` |
| Blank line and `  notes: …` inside the block, then `age: 51` | `name`, `role`, `age` only |
| `allies: [marcus, riverside-ass]`, `adversaries: []` | Values kept as text |
| CRLF line endings | Same as LF; body `body` |
| `""`, `null` | `{ fields: {}, body: "" }` |
| `---` in the body | Stays in the body |
| Links: repeated `magnus.md` with `erik.md` between | Two entries, first-seen order |
| Links: none | `[]` |
| Links: `../places/hayloft-steakhouse.md` | `href` as written |
| Links: `https://example.com/foo` | Included |
| Links: `""`, `null` | `[]` |

**`mapRefs.test.tsx`** (12)

| Input | Expected |
|---|---|
| `centered (820, 1140) in the NE` | `[{820, 1140}]` |
| `the SW flats (-30, -1200) off Loon Lane` | `[{-30, -1200}]` |
| `from (10, 20) to (30, 40)` | Both, in order |
| `(-4000, -3500)` twice | One |
| `(-1,500, -800)`; `(-2,050, -1,470)` | `{-1500, -800}`; `{-2050, -1470}` |
| `the mill (~(-2,180, -1,780))` | `{-2180, -1780}` |
| No pair; `""` | `[]` |
| Same input twice | Same result |
| Render two pairs with `onGoto` | Two links, text unchanged, each click passes its pair |
| Render `(-1,500, -800)`, click | `(-1500, -800)` |
| Render without coordinates | No link, text unchanged |
| Render without `onGoto` | No link, text unchanged |

**`MarkdownLite.test.tsx`** (12): a link renders as `<a>` with its text; clicking it passes the raw `href`; an external link's click does nothing; spaces around links survive; a paragraph with a link keeps its order; `**x**`, `*x*` and `` `x` `` give `strong`, `em` and `code`; coordinates are plain text without `onMapGoto`; with it, `(-4000, -3500)` is a link that passes `[-4000, -3500]` and stays in the text; ``the **mill** at (820, 1140) and the [yard](yard.md)`` gives one `strong` and two links; underscores inside words (accented letters too) stay as text while `_x_` next to punctuation italicizes; a quote keeps one line per source line, with inline formatting and `cohinline`.

**`useDrag.test.tsx`** (7), on an element at left 100, top 50, with `beginDrag({ clientX: 110, clientY: 60 }, el)`: initially `pos` null and `dragging` false; `dragging` true after `beginDrag`; `mousemove` to (130, 80) gives `{120, 70}`; `mouseup` ends the drag and keeps `pos`; a null element does nothing; a second drag from an element now at (120, 70), pointer (200, 200) to (250, 240), gives `{170, 110}`; a drag far up and left leaves `y` 0 and part of the window on screen.

**`StorytellerToolbar.test.tsx`** (7), seeding bindings before each render: closed by default with the button present; clicking opens the panel with `Ghostwriter` and `Canon`; groups start collapsed and expand on click; clicking `annika` shows `characters/annika.md` and an `h1` `Annika`; opening `marcus` keeps the first window; an empty tree shows `No canon yet`; a `secrets` key is rendered when present.

**Other files**

| File | Covers |
|---|---|
| `resolveCanonHref.test.ts` (10) | The rows of [the link table](17-panel-ui.md#file-window) |
| `scrollGeometry.test.ts` (8) | Hidden without overflow; proportional thumb; the minimum-height thumb ends exactly at the bottom; clamping; drag over the travel; presses reaching both ends |
| `dragClamp.test.ts` (4) | Each edge, and a window narrower than the strip kept |
| `wizardPhase.test.ts` (10) | The phase table and its precedence |
| `QuickstartWizard.test.tsx` (5) | Retry with entries kept after a run that didn't found; the run's error; a refused run; success without a summary; founding held back during another run |
| `panelControls.test.tsx` (7) | Refresh map outcomes (unchanged, `ok`, `failed`); the two-press clear and when it is disabled; the note row |

## Known issues

None known.
