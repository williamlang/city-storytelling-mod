# 17 — Panel UI (React)

The Ghostwriter toolbar button, the floating panel behind it, and the windows it opens. This file covers components, behaviour and text. Appearance, runtime limits, the dev harness and test setup are in [18](18-panel-styling-and-cohtml.md); the data contract is in [16](16-panel-bridge.md).

| Rebuilt file | Exports |
|---|---|
| `UI/src/index.tsx` | default `ModRegistrar` |
| `UI/src/mods/storyteller/bindings.ts` | binding handles, wire types, trigger functions |
| `UI/src/mods/storyteller/StorytellerToolbar.tsx` | `StorytellerToolbar()` |
| `…/ChatRow.tsx` | `ChatRow({ msg })` |
| `…/CommandMenu.tsx` | `CommandMenu({ commands, open, disabled, onToggle, onPick })` |
| `…/CanonBrowser.tsx` | `CanonBrowser({ tree, openPaths, onOpen, onCloseAll })` |
| `…/OpenEventsInbox.tsx` | `OpenEventsInbox({ events, onOpen })` |
| `…/FileModal.tsx` | `FileModal({ entry, path, cascadeIndex, onClose, onOpenFile? })`, `resolveCanonHref(basePath, href)` |
| `…/QuickstartWizard.tsx` | `QuickstartWizard({ onClose })`, `PillRow`, `Dropdown`, `pills`, `REGIONS`, `TONES`, `MATURITY`, `CAST` |
| `…/StorySettingsModal.tsx` | `StorySettingsModal({ onClose })` |
| `…/MarkdownLite.tsx` | `MarkdownLite`, `MarkdownLiteProps` |
| `…/mapRefs.tsx` | `extractMapRefs`, `renderTextWithMapRefs`, `MapRef` |
| `…/frontmatter.ts` | `parseFrontmatter`, `extractMarkdownLinks`, `ParsedFrontmatter`, `MarkdownLink` |
| `…/useDrag.ts`, `…/useResize.ts` | `useDrag()`, `useResize(opts)` |

`cs2/api`, `cs2/ui` and `cs2/modding` are provided by the game at runtime. Their typings in `UI/types/*.d.ts` come from the modding toolchain's UI template; copy them from there, don't write them.

## Entry point

```ts
const register: ModRegistrar = (moduleRegistry) => {
  moduleRegistry.append("GameTopLeft", StorytellerToolbar);
  console.log(`${mod.id} UI module registered.`);   // mod = ../mod.json
};
export default register;
```

`GameTopLeft` is the icon row at the top left of the screen. `src/globals.d.ts` declares `declare const __BUILD_TIME__: string;`, which the build replaces.

## bindings.ts

One handle per value binding, created at module load with `bindValue<T>("CityStoryMod", name, fallback)` from `cs2/api` and read with `useValue`. Export each as `<name>Binding`: `messagesBinding`, `isRunningBinding`, `tokenSummaryBinding`, `lastErrorBinding`, `availableCommandsBinding`, `canonTreeBinding`, `cartoExportingBinding`, `cartoAvailableBinding`, `electionsAvailableBinding`, `infoloomAvailableBinding`, `customChirpsAvailableBinding`, `setupNeededBinding`, `activeEventsEnabledBinding`, `nextEventAtUtcSecBinding`, `activeEventsPausedBinding`, `quickstartAvailableBinding`, `wizardDoneBinding`, `storySettingsBinding`, `openEventsBinding`. Fallbacks are the initial values in [16](16-panel-bridge.md#values-c--ui), with `false` for `setupNeeded` and `activeEventsEnabled`.

```ts
interface ChatMessage   { role: "user" | "assistant"; text: string }
interface SlashCommand  { name: string; description: string }
interface CanonEntry    { name: string; path: string; content: string }
type      CanonTree     = Record<string, CanonEntry[]>;
interface OpenEvent     { path: string; title: string; date: string; in_world_deadline: string }
interface WizardDone    { city_name: string; region: string; founded?: string; premise: string }
interface StorySettings {
  secrets_visibility: "hidden" | "shown";
  levelup_storylines: boolean;
  cast_density: "tight" | "balanced" | "sprawling";
  content_maturity: "cozy" | "pg-13" | "gritty";
  storyteller_proactivity: "on-request" | "proactive";
  git_versioning: boolean;
  integrations: string[];
}
```

Trigger functions, each calling `trigger("CityStoryMod", <same name>, …)`: `submitPrompt(prompt)`, `cancelRun()`, `clearMessages()`, `refreshGeography()`, `setActiveEventsEnabled(enabled)`, `mapGoto(x, y)` (sends one string, `` `${x},${y}` ``), `startQuickstart()`, `dismissQuickstart()`, `foundCity(configJson)`, `saveSettings(settingsJson)`, `uiLog(message)`.

## Component tree

```
StorytellerToolbar
├── Button (cs2/ui, variant="floating", aria-label="Ghostwriter") > img(icon)
├── panel                                  when open
│   ├── header: title + build stamp | gear, ×        (drag handle)
│   ├── setup banner                       when setupNeeded
│   ├── quickstart banner                  when quickstartAvailable && !setupNeeded && !wizardOpen
│   ├── map status banner                  when refreshing or just refreshed
│   ├── OpenEventsInbox                    when there are open events
│   ├── body
│   │   ├── main
│   │   │   ├── chat: ChatRow × n, error row   + ChatScrollIndicator
│   │   │   ├── prompt textarea
│   │   │   └── footer: status | active-events toggle, Refresh map, CommandMenu, Run/Cancel
│   │   └── CanonBrowser
│   └── resize handle
├── FileModal × open files
├── QuickstartWizard                       when wizardOpen
└── StorySettingsModal                     when settingsOpen
```

The file windows, wizard and settings editor are siblings of the panel, so they stay open when the panel closes. All state below lives in `StorytellerToolbar` unless noted and lasts for the game session; none is saved.

JSON bindings are parsed in `useMemo` keyed on the string. A parse failure gives an empty array or object, never an error.

## Toolbar button

Clicking toggles the panel. The icon has two pulses, never both:

- **Unseen reply**: the message count grew while the panel was closed and the last message is from the assistant. Cleared when the panel opens.
- **Quickstart**: `quickstartAvailable` and no unseen reply. Shown whether or not the panel is open.

## Panel

**Header.** Title `Ghostwriter`, followed by a small build stamp showing `__BUILD_TIME__` (tooltip `Bundle build time`), which tells a stale bundle from a fresh one. On the right, a gear (tooltip and aria-label `Story settings`) that opens the settings editor, and `×` that closes the panel. Pressing anywhere on the header except those controls starts a drag.

**Setup banner**, shown while `setupNeeded`:

> **No language model set up yet**
> Open Options → Ghostwriter, choose a provider, and paste an API key (or set up the Claude Code CLI). Prompts won’t run until a provider is configured.

**Quickstart banner**: title `New city — found its story`, buttons `Start` (calls `startQuickstart()` and opens the wizard) and `Later` (calls `dismissQuickstart()`).

**Map status banner**: a pulsing dot with `Updating spatial data…` while `refreshPending || cartoExporting`; afterwards the confirmation text in green, if set.

### Chat

- With no messages, show `Ask the ghostwriter to do something. Free-form prompts or pick a command from the menu below.`
- One `ChatRow` per message: the role (`user` / `assistant`) as a label, then the text. The text is shown exactly as received, with line breaks kept. It is **not** rendered as markdown; only coordinate pairs become links (see [Map coordinates](#map-coordinates)).
- When `lastError` is not empty, a final row labelled `error` shows it.

**Staying at the bottom.** Whenever the panel opens or the number of messages changes, set `scrollTop = scrollHeight - clientHeight` on each animation frame for 40 frames. One frame isn't enough because the game's UI lays new rows out over several frames, and stopping when `scrollHeight` stops changing gives up too early for the same reason. The subtraction matters: the runtime doesn't clamp `scrollTop`, so assigning `scrollHeight` scrolls past the end.

**Scroll indicator.** The runtime draws no scrollbar, so `ChatScrollIndicator({ scrollRef })` draws a track and thumb over the right edge.

- Hidden when `scrollHeight <= clientHeight`. Otherwise thumb height is `clientHeight / scrollHeight` as a percentage and its top is `scrollTop / (scrollHeight - clientHeight) * (100 - height%)`.
- Remeasured on the scroll event, a `ResizeObserver` on the chat, and a `MutationObserver` (`childList`, `subtree`), with all three merged into one read on the next animation frame.
- Dragging the thumb moves `scrollTop` by `dy * (scrollHeight - clientHeight) / (trackHeight - thumbHeight)`, with move and up listeners on `document` for the length of the drag.
- Pressing the track sets `scrollTop = fraction * (scrollHeight - clientHeight) - clientHeight / 2`, where `fraction` is the press position along the track.

### Prompt and footer

- Textarea, 3 rows, placeholder `Type a prompt…`, or `Running…` and disabled while a run is in flight. **Ctrl+Enter** or **Cmd+Enter** submits; plain Enter inserts a line break.
- Submitting sends the trimmed text and empties the box. It needs non-blank text and no run in flight.
- Status text: the token summary if there is one, else `Running…` or `Idle`.
- `Run` (disabled when submitting isn't possible) becomes `Cancel` during a run, which calls `cancelRun()`.

**Active-events toggle.** Calls `setActiveEventsEnabled(!enabled)`. Its label:

| State | Label |
|---|---|
| Off | `Active: off` |
| On, no deadline known | `Active: on`, or `Active: on paused` |
| On, deadline passed | `Active: on · ready`, plus ` paused` when paused |
| On, counting down | `Active: on · M:SS`, plus ` paused` when paused |

Minutes are capped at 99 and seconds have two digits. The countdown runs locally: a one-second timer re-renders while enabled and not paused, comparing `Date.now()` with `nextEventAtUtcSec * 1000`. When `activeEventsPaused` turns true, the remaining time at that moment is captured (floor 0) and shown until it turns false; later changes to the deadline are ignored during the pause.

Tooltips:
- on: `Active events on — the storyteller periodically proposes events and auto-resolves them after each snapshot. Countdown shows wall-clock until the next eligible fire; 'ready' means the deadline passed but the loop is waiting (paused, idle, or queue full). Click to disable.`
- off: `Active events off — the storyteller only runs when you invoke it manually. Click to enable autonomous events.`

**Refresh map** appears only when `cartoAvailable`. Tooltip: `Update spatial data via Carto. Locks the main thread briefly.` Label `Refresh map`, or `Updating…` while busy.

Carto blocks the game's main thread, so `cartoExporting` can go true and back to false without a frame being drawn. The button keeps its own pending state to give visible feedback:

1. On click (ignored while pending or exporting): set pending, set a minimum end time of now + 1500 ms, clear the confirmation, call `refreshGeography()`.
2. When `cartoExporting` is false and the minimum time has passed, clear pending and set the confirmation `Map data updated`.
3. Clear the confirmation after 4000 ms.
4. If pending is still set after 6000 ms, clear it without a confirmation.

### Command menu

A `Commands` button with a chevron that opens a popup above it. Not rendered when there are no commands; disabled during a run. Each entry shows `/<name>` and the description, in the order received. Picking one closes the menu and submits `/<name>` at once. A `mousedown` outside the menu closes it; the check covers the button too, so pressing it doesn't close and reopen.

The list comes from the city's command files. With the shipped template it is `/new-city` (until founded), `/session-start`, `/story-driven`, `/events-resolve`, `/session-end`, `/session-archive`.

### Open events

Label `Open events` and a wrapping row of cards. Each shows the title (also its tooltip) and, when there is a deadline, `by <deadline>`. Clicking opens the event's file. `YYYY-MM-DD` and `YYYY-MM` deadlines show as month and year, such as `by Aug 2027` (regex `^(\d{4})-(\d{2})-?\d{0,2}$`, English three-letter months); anything else, including a month outside 1 to 12, is shown as written. Renders nothing when the list is empty.

### Canon browser

Heading `Canon`. One group per key of the tree, in order, all collapsed at first. A group header is a button with a caret (`▶` closed, `▼` open), the folder name and the file count, and toggles the group. Inside, one button per file showing `name`, tooltip `path`; files with an open window are highlighted. Clicking opens the file.

- Empty tree: `No canon yet. Run /new-city to bootstrap.`, with `/new-city` as code.
- While any file window is open: a button `Close all (<n>)`, tooltip `Close every open canon file modal`.

Which groups are expanded is local state and resets when the panel closes. `secrets` is shown if it is in the tree; leaving it out is the C# side's job.

## File window

One per open path; opening a path that is already open does nothing. The header shows the path and `×`, and is the drag handle. The entry is looked up by path in the current tree, so the content follows edits on disk.

- **Position** before the first drag: `top = 100 + o`, `left = 500 + o` in rem, with `o = (cascadeIndex % 6) * 24`.
- **Missing entry**: `File no longer in canon tree — it may have been deleted or renamed.`
- **Content**: `parseFrontmatter` splits the file. If there are fields, they are listed as a definition list of key and value. The body, if any, is rendered with `MarkdownLite`, with links and coordinates active.

`resolveCanonHref(basePath, href)`:

| `href` | Result |
|---|---|
| `http://…`, `https://…` | unchanged |
| starts with `/` | leading slashes removed |
| anything else | resolved against the folder of `basePath`, honouring `.` and `..`; `..` at the root is ignored |

So `magnus.md` in `characters/erik.md` gives `characters/magnus.md`, and `../places/mill.md` gives `places/mill.md`.

## Text helpers

### Frontmatter

```ts
interface ParsedFrontmatter { fields: Record<string, string>; body: string }
function parseFrontmatter(text: string): ParsedFrontmatter
```

Match `^---\r?\n([\s\S]*?)\r?\n---\r?\n?([\s\S]*)$`. No match (including a missing closing fence) returns `{ fields: {}, body: text }` with the text untouched. Null or empty input returns `{ fields: {}, body: "" }`.

For each line of the block, after trimming its end: skip it if blank, if it starts with a space or tab, or if it has no colon. Otherwise the text before the first colon is the key and the rest the value, both trimmed; skip empty keys. Lists stay as text (`[a, b]`). The body is returned with leading whitespace removed. A `---` later in the body is ordinary content.

```ts
interface MarkdownLink { text: string; href: string }
function extractMarkdownLinks(body: string): MarkdownLink[]
```

Every `\[([^\]]+)\]\(([^)]+)\)` in order, keeping the first per `href`; external links included; `[]` for null or empty input. Nothing in the panel uses it now, but the tests cover it.

### Map coordinates

The agent writes positions as `(820, 1140)`. Pattern:

```ts
const NUM = String.raw`-?\d{1,3}(?:,\d{3})+|-?\d{1,5}`;
const COORD_RE = new RegExp(`\\((${NUM}),\\s*(${NUM})\\)`, "g");
```

The thousands form comes first because the agent sometimes writes `(-1,500, -800)`, which must read as −1500 and −800. Remove commas before `parseInt`. The regex is module-level with the `g` flag, so reset `lastIndex` to 0 at the start of each call.

```ts
interface MapRef { x: number; y: number }
function extractMapRefs(text: string): MapRef[]   // unique pairs, first-seen order; [] for empty input
function renderTextWithMapRefs(
  text: string,
  onGoto: ((x: number, y: number) => void) | undefined,
  keyBase: string
): ReactNode[]
```

`renderTextWithMapRefs` returns the text split into strings and links. Each pair becomes an `<a>` without `href`, containing the original characters, tooltip `Fly the camera to (<x>, <y>)` with the parsed numbers, calling `onGoto(x, y)` on click. Keys are `<keyBase>-c<n>`. Without `onGoto`, or with empty text, or with no match, the result is `[text]`. The rendered text content always equals the input.

### MarkdownLite

```ts
interface MarkdownLiteProps {
  children: string;
  onLinkClick?: (href: string) => void;
  onMapGoto?: (x: number, y: number) => void;
}
```

A small hand-written renderer. `react-markdown` can't be used: its dependencies stop the whole bundle from loading in the game.

Split on `\r?\n` and go line by line, first match wins:

| Block | Starts at | Output |
|---|---|---|
| Fenced code | `` ^``` `` | `<pre><code>` with the lines up to the next `` ^``` `` or the end, joined with `\n`; the info string is dropped |
| Rule | `^\s*-{3,}\s*$` | `<hr>` |
| Heading | `^(#{1,6})\s+(.*)$` | `<h1>`–`<h6>` |
| Bullets | `^\s*[-*]\s+` | `<ul>`, one `<li>` per consecutive matching line |
| Numbers | `^\s*\d+\.\s+` | `<ol>`, same; the source numbers are dropped |
| Quote | `^\s*>\s?` | `<blockquote>`, consecutive lines joined with a space |
| Blank | — | skipped |
| Paragraph | anything else | `<p>`, joined with spaces up to a blank line or a line matching ``^(#{1,6}\s|```|\s*[-*]\s|\s*\d+\.\s|>\s|---\s*$|---$)`` |

`MarkdownLite` returns a fragment of these blocks, with no wrapper element. Lines are joined as they are, untrimmed.

Every `h1`–`h6`, `p`, `li` and `blockquote` carries the attribute `cohinline=""`, without which inline children break onto their own lines in the game ([18](18-panel-styling-and-cohtml.md)). `ChatRow` puts it on its text block as well.

Inline text is tokenized left to right with

```
(\[([^\]]+)\]\(([^)]+)\))|(\*\*([^*]+)\*\*)|(\*([^*]+)\*)|(_([^_]+)_)|(`([^`]+)`)
```

giving `<a>`, `<strong>`, `<em>`, `<em>`, `<code>`. Tokens don't nest. Text between tokens goes through `renderTextWithMapRefs` with `onMapGoto`; text inside tokens doesn't. Links have no `href`; a click calls `onLinkClick` with the target as written, except for `http(s)` links (any letter case), which do nothing. Adjacent plain strings are merged into one before being handed to React, because the game's runtime can render them out of order.

Not supported: nested lists, tables, images, HTML.

## Drag and resize

```ts
function useDrag(): {
  pos: { x: number; y: number } | null;
  beginDrag: (e: React.MouseEvent, draggedEl: HTMLElement | null) => void;
  dragging: boolean;
}
function useResize(opts: { minW: number; maxW: number; minH: number; maxH: number }): {
  size: { w: number; h: number } | null;
  beginResize: (e: React.MouseEvent, resizedEl: HTMLElement | null) => void;
  resizing: boolean;
}
```

- `beginDrag` does nothing for a null element. Otherwise it records the pointer and the element's `getBoundingClientRect()` left and top, and sets `dragging`. It must use only `clientX` and `clientY` of the event; the tests pass an object with nothing else.
- While dragging, `mousemove` on `document` sets `pos` to the recorded position plus the pointer's movement; `mouseup` ends the drag and keeps `pos`. Listeners exist only during a drag. Reading the rectangle afresh each time is what makes a second drag continue from where the first ended.
- `useResize` works the same way with width and height, clamped on every move; if a maximum is below its minimum, the minimum wins. `beginResize` also calls `stopPropagation()` and `preventDefault()`.
- Use mouse events, not pointer events.

Positions are in pixels. Before the first drag or resize the style is unset and the stylesheet's default applies. The panel resizes from its lower right corner (tooltip `Drag to resize`) between 560 × 320 and the window size less 40 in each direction, setting `width`, `height` and `maxHeight`. File windows, the wizard and the settings editor can be dragged but not resized. Dragging has no limits.

## Quickstart wizard

A draggable window titled `Found your city`, initially at top 120rem, left 730rem. It collects every founding choice without calling the model, then starts one run.

### Phases

The first that applies:

| Phase | Condition |
|---|---|
| `result` | `wizardDone` parses, or the form was submitted and `quickstartAvailable` is false |
| `error` | the submitted run has started and ended, `quickstartAvailable` is still true, there is no `wizardDone`, and `lastError` is not empty |
| `generating` | the form was submitted, or `isRunning` |
| `provider` | `setupNeeded` |
| `spatial` | `cartoExporting` |
| `form` | otherwise |

"Has started" is remembered in a ref set when `isRunning` is seen true.

| Phase | Content |
|---|---|
| `provider` | `Set up a language model first` / `Open Options → Ghostwriter, choose a provider, and paste an API key (or set up the Claude Code CLI). The founding step needs a model to write your city’s story.` |
| `spatial` | Spinner, `Mapping your terrain…` / `Reading the map’s elevation, water, and roads. This takes a moment and only happens once.` |
| `generating` | Spinner, `Founding <name or "your city">…` / `Reading the spatial data, inferring the era, and writing the founding history. One moment.` |
| `result` with a summary | The city name; `<region>`, plus ` · founded <founded>` when given; the premise; `Rename your CS2 save to **<city name>** so future exports land in the right folder.` Button `Start session 1` |
| `result` without one | `<name or "Your city"> is founded` / `The founding history and premise are written. See the chat for the details.` / `Rename your CS2 save to your city’s name so future exports land in the right folder.` Button `Start session 1` |
| `error` | `Founding didn’t finish` / `Something went wrong while founding the city: <lastError>`. Buttons `Close`, `Back to form` |

`Start session 1` submits `/session-start` and closes the wizard. `Back to form` clears the submitted state and keeps the entries. `×` closes the wizard in any phase; its entries are lost.

### Form

Always visible:

| Label | Control | Options | Default |
|---|---|---|---|
| `Region` | dropdown | `North America`, `Europe`, `Asia`, `Latin America`, `Africa`, `Oceania`, `Middle East` | `North America` |
| `City name` | text, placeholder `Leave blank to let the storyteller suggest one` | | blank |
| `Narrative tone` | pills | `grounded-realist`, `dramatic`, `noir`, `hopeful`, `satirical` | `grounded-realist` |
| `Narrative focus` | two checkboxes | `Citizens & families` (`citizens`), `Civic & political` (`civic`) | both on |

Under the focus: `Both on tells the richest story; uncheck one to narrow it.` Unchecking the last one does nothing.

Behind `Advanced / optional`, a disclosure closed at first:

| Section | Label | Options (value) | Default |
|---|---|---|---|
| `Story` | `Your place in the fiction` | `Unseen chronicler` (`chronicler`), `Named character` (`character`) | `chronicler` |
| | — with `Named character` | text, placeholder `Your character's name (blank = suggested)` | blank |
| | `Real-world references` | `Fully fictional` (`fictional`), `References real world` (`real`) | `fictional` |
| | `Cast density` | `tight`, `balanced`, `sprawling` | `balanced` |
| `Settings & behavior` | `Content maturity` | `cozy`, `pg-13`, `gritty` | `pg-13` |
| | `Secrets visibility` | `Hidden` (`hidden`), `Shown` (`shown`) | `hidden` |
| | `Level-up storylines` | `On`, `Off` (bool) | on |
| | `Storyteller proactivity` | `On-request only` (`on-request`), `Proactive` (`proactive`) | `on-request` |
| | `Git versioning` | `Off`, `On` (bool) | off |
| `Mod integrations` | checkboxes | `Elections` (`elections`), `InfoLoom` (`infoloom`), `Custom Chirps` (`customchirps`) | on |

Pill labels without a value in parentheses are the value itself. Under content maturity: `Affects how explicitly detail is divulged to you — not what story gets written.`

Only detected mods get an integration checkbox. They start on, since installing the mod suggests the player wants it in the story. Above them: `Detected peer mods are on by default — uncheck to keep one out of the story.`, or with none detected `None available yet — these light up once detected and supported.` The code also supports disabled placeholders for planned integrations (label plus an issue reference); that list is empty.

Buttons: `Later` (dismisses the offer and closes) and `Found my city`, which sends:

```json
{
  "region": "Europe", "name": "Selkirk Falls", "tone": "noir",
  "focus": ["citizens", "civic"],
  "player_role": "character", "player_character_name": "Mara Vance",
  "real_world_refs": "fictional", "cast_density": "balanced",
  "content_maturity": "pg-13", "secrets_visibility": "hidden",
  "levelup_storylines": true, "storyteller_proactivity": "on-request",
  "git_versioning": false, "integrations": ["elections"]
}
```

Names are trimmed. `player_character_name` is `""` for a chronicler. `integrations` holds only mods that are both detected and checked, in the order above.

### Shared controls

- `PillRow({ value, options: { id, label }[], onPick })`: one button per option, the current one highlighted. `pills(ids)` turns strings into options with equal id and label.
- `Dropdown({ value, options: string[], onPick })`: a button with the value and a caret (`▸` closed, `▾` open) that expands a list below it; picking closes it. Never use a native `<select>`: it crashes the game's entire UI.
- Checkbox: a button with a box holding `✓` when on.

## Story settings editor

A window titled `Story settings`, with the wizard's look and position, opened from the gear. It changes preferences in `settings.json` directly, without the model.

It reads `storySettings` once when it opens, over the same defaults as in [16](16-panel-bridge.md#story-settings) (which also apply if the JSON doesn't parse), and doesn't follow later changes, so an update can't overwrite what the player is editing.

Pill rows, with the wizard's labels and options, in this order: `Content maturity` (with its hint), `Secrets visibility`, `Level-up storylines`, `Cast density`, `Storyteller proactivity`, `Git versioning`. Then `Mod integrations`, one checkbox and hint per detected mod:

| Mod | Hint |
|---|---|
| `Elections` | `On weaves your mayoral races into the story; off keeps politics soft and inferred, as if Elections weren’t running.` |
| `InfoLoom` | `On grounds trade and labor stories on InfoLoom’s real numbers; off falls back to inferring them from zone counts and demographics.` |
| `Custom Chirps` | `On posts a short in-world chirp about each new event to the in-game Chirper feed; off keeps the story to this panel.` |

None detected: `No supported peer-mod integrations are detected right now.` At the end: `Tone, region, and era shape the story itself — ask the ghostwriter in chat to change those (e.g. “switch the tone to noir”).`

Each checkbox starts from whether its id is in the saved `integrations`, detected or not. Buttons: `Cancel`, and `Save`, which sends all seven fields through `saveSettings` and closes. The saved `integrations` is every unknown id from the original list, then the known ids that are on. An undetected mod keeps its saved value, so an opt-in survives a session without the mod.

## Acceptance

The tests are listed in [18](18-panel-styling-and-cohtml.md#tests). They need these to hold in the rendered page:

- The toolbar button's accessible name is `Ghostwriter`, and with the panel open exactly one element's own text is `Ghostwriter` (the title; the build stamp is a child element).
- `Canon` is the full text of exactly one element when the panel is open and of none when it is closed.
- Group headers are buttons whose name contains the folder name; file buttons are named exactly by `name`.
- A file window shows its path as the full text of one element.

## Known issues

- **The wizard can get stuck on "Founding…".** If the run ends without an error and without founding the city, or the run is refused, none of the other phases apply. Closing and reopening the wizard recovers, without the entries.
- **The wizard shows "Founding…" for any run.** Opening it while a chat prompt or autonomous event is running shows the `generating` phase.
- **`Map data updated` can be untrue.** It appears once `cartoExporting` is false and 1.5 s have passed, including when the export failed or never started.
- **Some glyphs don't exist in the game's font.** `▶` `▼` in the canon browser and `▸` `▾` in the dropdown are of the kind that shows as an empty box there; `✓` in the checkboxes is unverified. The wizard's `Advanced` caret and the command chevron already use SVG for this reason.
- **Links written from the city root break.** A file in `characters/` linking to `places/mill.md` instead of `../places/mill.md` opens a window for `characters/places/mill.md`, which says the file is missing.
- **Underscores inside words turn into italics**, as in `one_two_three`.
- **The scroll indicator is slightly off at the extremes.** Values aren't clamped, a press on the very bottom of the track stops half a page short, and the thumb's minimum height isn't part of the drag calculation.
- **Windows can be dragged entirely off screen.** Reloading the UI is the only way back.
- **Only the chat has a scroll indicator.** The canon browser, file windows and wizard scroll with the wheel but show nothing.
- **There is no way to clear the chat** from the panel, although the trigger exists.
