# Ghostwriter — rebuild specification

This folder describes the Ghostwriter mod (technical name `CityStoryMod`) in enough detail to rebuild it without seeing the original source. It is written for an implementer, human or model, who has the Cities: Skylines II modding toolchain and this folder, and nothing else from the repo.

## Files

| # | File | Covers |
|---|---|---|
| 01 | [overview](01-overview.md) | What the product does, architecture, data flow, on-disk layout, threading, source map, build order |
| 02 | [build and packaging](02-build-and-packaging.md) | Project files, references, embedded resources, UI bundle, publish manifest, test project |
| 03 | [lifecycle, settings, locale](03-lifecycle-settings-locale.md) | `Mod`, `Settings`, `Locale` |
| 04 | [export system](04-export-system.md) | Export triggers and gates, export order, `clock.json`, naming and chirp request files |
| 05 | [city folder](05-city-folder.md) | Slugs, template sync, city rename, session stub, pointers, path helpers |
| 06 | [snapshot schema](06-snapshot-schema.md) | The snapshot JSON contract, field by field |
| 07 | [snapshot collectors](07-snapshot-collectors.md) | Which game components and systems each field is read from |
| 08 | [snapshot diff and helpers](08-snapshot-diff.md) | The `diff` block, retention, in-game calendar, labels |
| 09 | [peer-mod bridges](09-peer-mod-bridges.md) | Elections, InfoLoom and Custom Chirps, by reflection |
| 10 | [Carto export](10-carto-export.md) | Driving the Carto mod by reflection, the deferred run, the crash guard |
| 11 | [Carto processor](11-carto-processor.md) | Raw GeoJSON and GeoTIFF to markdown chunks |
| 12 | [raster and map image](12-raster-and-map-image.md) | TIFF reader, PNG writer, drawing, `map.png` |
| 13 | [agent runtime](13-agent-runtime.md) | Dispatcher, run routing, agent loop, tools, chat continuity, retry |
| 14 | [LLM providers](14-llm-providers.md) | Wire formats for the four API providers, the Claude Code CLI runner |
| 15 | [active events](15-active-events.md) | Autonomous story events and event resolution |
| 16 | [panel bridge](16-panel-bridge.md) | C# side of the panel: bindings, triggers, file watching, camera navigation, quickstart config |
| 17 | [panel UI](17-panel-ui.md) | React components and their behaviour |
| 18 | [panel styling and Cohtml](18-panel-styling-and-cohtml.md) | Visual design, what the game's UI runtime cannot do, dev harness, UI tests |
| 19 | [storyteller template](19-template-playbook.md) | The per-city `CLAUDE.md` that drives the agent |
| 20 | [template commands and files](20-template-commands-and-files.md) | Slash commands, canon templates, `mod-effects.md`, sample settings |

Start with 01, then follow its build order. Each file states which others it depends on.

## How to read these files

- **Self-contained.** Everything needed is in this folder. Paths such as `Storyteller/AgentLoop.cs` say where the rebuilt file goes; they are not references to look up.
- **Normative by default.** Statements in the present tense describe required behaviour. "Why" notes explain a choice that looks odd, so it isn't corrected by mistake; they add no requirements.
- **Exact where it is code-formatted.** Identifiers, file names, JSON keys, constants, binding names, regexes and quoted strings are to be reproduced character for character. Player-visible text and text sent to a model is quoted exactly. Log messages are free to vary unless a file says otherwise.
- **Signatures are fixed** where a file lists them under "Public API": other files or the tests call them. Private structure is free.
- **"Acceptance" sections** list input and expected output. They are the minimum test suite.
- **"Known issues" sections** list places where the original behaves in a way that looks unintended. Reproduce the described behaviour unless you decide to fix it; nothing else depends on the flaw unless the entry says so.

Game types (`Game.*`, `Colossal.*`) are named exactly as they appear in the game's assemblies. They are undocumented and change between game patches, so check each against the installed `Game.dll` with a decompiler before relying on it.

## What has been verified

On 2026-12-24, agents that saw only these files, not the source or its tests, rebuilt part of the mod:

| Rebuilt | Checked with | Result |
|---|---|---|
| All the C# that needs no game types: `Snapshot/`, the Carto processor, raster and guard, city folder helpers, agent tools, `HttpRetry`, `AnthropicPromptCache`, `QuickstartConfig` | The mod's own test suite | 392 of 392 pass |
| The Carto processor and raster code | Output for six real cities, compared byte for byte with the original | Identical, after one correction to how [12](12-raster-and-map-image.md) closes outlines |
| `frontmatter.ts`, `mapRefs.tsx`, `MarkdownLite.tsx`, `useDrag.ts`, `useResize.ts` | The UI test suite | 48 of 48 pass (no test covers `useResize.ts`) |

The rest was checked against the source by reading, not by rebuilding: everything that touches the game (04, 07, 09, 15, most of 03, 10 and 16), the provider wire formats (14), the panel components and styling (17, 18) and the template (19, 20). Expect to find gaps there first.

## Baseline

Mod version 0.8.0, snapshot schema v0.12, described as of 2026-12-24. That is commit `7d973bf` plus the then-uncommitted one-hour prompt cache for Anthropic (`Storyteller/AnthropicPromptCache.cs`).

When the code changes, update the matching file here in the same commit. If the two disagree, the code is right and the spec has a bug.
