# 05 — City folder

Covers `TextUtils.cs`, `PathUtils.cs`, `TemplateScaffolder.cs`, `CityRename.cs`, `LoadedCity.cs`, `SessionStub.cs` (repo root, namespace `CityStoryMod`), `Storyteller/CityPointers.cs` and `Storyteller/OpenEvents.cs` (namespace `CityStoryMod.Storyteller`).

All eight are plain C# with no game references. The test project links them ([02](02-build-and-packaging.md#test-project)), so they must stay that way: only the .NET Framework and, for `TemplateScaffolder` and `CityPointers`, Newtonsoft.Json. Where one of them needs to log, the caller passes an `Action<string>`.

Used by [04](04-export-system.md), [11](11-carto-processor.md) (`Slugify`), [14](14-llm-providers.md) (`FindExecutable`) and [16](16-panel-bridge.md) (`GetFrontmatterField`).

Text files are written as UTF-8 without a byte order mark (`File.WriteAllText`'s default).

## `TextUtils`

```csharp
public static class TextUtils
{
    public static string Slugify(string name);
    public static bool FrontmatterHasEndedRealDate(string content);
    public static string GetFrontmatterField(string content, string key);
}
```

### `Slugify`

Turns a city or district name into a folder-safe name.

- Null, empty or whitespace input returns null.
- Letters and digits (`char.IsLetterOrDigit`, so Unicode letters count) are kept, lowercased with `char.ToLowerInvariant`.
- Every run of other characters becomes one `-`. No dash at the start or end.
- If nothing is left, returns null. Callers supply their own fallback.

| Input | Output |
|---|---|
| `Halverson Crossing` | `halverson-crossing` |
| `Halverson Crossing E5` | `halverson-crossing-e5` |
| `HalversonCrossing` | `halversoncrossing` |
| `Halverson  Crossing`, `Halverson--Crossing`, `Halverson_Crossing!` | `halverson-crossing` |
| `Halverson Crossing` with a leading or trailing space | `halverson-crossing` |
| `PORTLAND` | `portland` |
| `123 Main St.` | `123-main-st` |
| `a` | `a` |
| `Café Münch` | `café-münch` |
| null, empty, spaces, `\t\n`, `!!!`, `   ---  ` | null |

### `GetFrontmatterField`

Reads one `key: value` from a markdown file's leading YAML block. It is a line scan, not a YAML parser: no nesting, lists or multi-line values.

1. Return null if `content` is null or `key` is null or empty.
2. Drop a leading byte order mark and split on `\n`. The first line that isn't blank must be a fence, a line that is exactly `---` after dropping trailing whitespace. Otherwise return null. The block runs to the next fence; without one, return null.
3. Within the block, a line matches when it starts with `<key>:` (ordinal, case-sensitive) after dropping leading whitespace. The first unindented match decides the result; without one, the first indented match does. An indented key may belong to a nested list, so it must not shadow a top-level one. The result is the rest of the line, trimmed, then unwrapped as below, or null if that leaves nothing. Trimming also removes the `\r` of Windows line endings.
4. No such line: null.

Unwrapping a value:

- If it starts with `"` or `'`, and only whitespace or a comment follows the matching closing quote, the value is what is between them, trimmed. In double quotes, `\"` does not close the value and becomes `"`.
- Otherwise cut it at the first comment and trim the end. A `#` starts a comment only when it is at the start or after whitespace, **and** at the end or before whitespace. The second condition is stricter than YAML: the agent often writes titles such as `Route #9 closes` without quotes.

### `FrontmatterHasEndedRealDate`

True when `GetFrontmatterField(content, "ended_real_date")` is not null. This is the test for a closed session: a session file is **open** until its frontmatter has a non-empty `ended_real_date`.

### Acceptance

For `GetFrontmatterField(…, "description")` unless noted:

| Content | Result |
|---|---|
| `---\ndescription: Generate story choices\n---\n\nbody` | `Generate story choices` |
| `---\n  description: indented value\n---\n` | `indented value` |
| `---\ndescription:\n---\n` | null |
| `---\ndescription: foo\nno closing fence` | null |
| `body without frontmatter` | null |
| `---\ntitle: foo\n---\n\ndescription: in the body\n` | null |
| `---\ndescription: foo\n---\n`, key `desc` or `nonexistent` | null |
| `# Notes\n\n---\n\ndescription: x\n\n---\n` (rules, not a block) | null |
| `---\na: 1\n-----\nb: 2\n---\n`, key `b` | `2` |
| Value `"open"`, `'open'`, `open  # open \| closed` or `"open" # note` | `open` |
| Value `"Bus # 9"` | `Bus # 9` |
| Value `Route #9 closes`, `Route#9`, `a --- b` or `"Mill" and "Dock"` | unchanged |
| Value `# only a comment` or `""` | null |
| Null or empty content, or null or empty key | null |

For `FrontmatterHasEndedRealDate`: true for `ended_real_date: 2026-05-21` inside the block, also when the line is indented. False when the value is missing or only spaces, the key is absent, there is only one fence or none, the key is only in the body, or the content is null or empty.

## `PathUtils`

```csharp
public static class PathUtils
{
    public static string FindExecutable(string path, string[] executableNames);
}
```

Finds an executable on a `PATH`-style string. Needed because `Process.Start` with `UseShellExecute = false` does not try extensions such as `.cmd`.

- Null or empty `path`, or null `executableNames`: null.
- Split `path` on `Path.PathSeparator`. **Directories are the outer loop, names the inner one**: a later name in an earlier directory beats an earlier name in a later directory.
- Skip blank entries, and any entry or name for which `Path.Combine` throws.
- Return the first `Path.Combine(directory, name)` that exists as a file, or null.

### Acceptance

With directories A then B on the path:

| Files | Names | Result |
|---|---|---|
| `A\claude.cmd` | `claude.cmd` | `A\claude.cmd` |
| `B\claude.cmd` | `claude.cmd` | `B\claude.cmd` |
| `A\claude.cmd`, `B\claude.exe` | `claude.cmd`, `claude.exe` | `A\claude.cmd` |
| `A\claude.exe`, `B\claude.cmd` | `claude.cmd`, `claude.exe` | `A\claude.exe` |
| none | `claude.cmd` | null |
| `A\claude.cmd`, path `;A;` | `claude.cmd` | `A\claude.cmd` |

## `TemplateScaffolder`

Keeps each city's copy of the template up to date without ever overwriting a player's edits. Runs on every export.

```csharp
public static class TemplateScaffolder
{
    public struct TemplateFile
    {
        public string RelativePath;   // relative to the city folder
        public byte[] Content;
    }

    public struct SyncResult
    {
        public int Added;
        public int Updated;
        public int Unchanged;
        public List<string> Divergent;   // never null
    }

    public static SyncResult Sync(string cityDir, IEnumerable<TemplateFile> embedded);
}
```

### Manifest

`<city folder>/.template-manifest.json` records the hash of each file as the mod last wrote it: a flat JSON object, indented, from relative path to lowercase hex SHA-256.

```json
{
  "CLAUDE.md": "d618348fb63b66ec5f8973299217cf0fa62a33da1cd6c0287c5ea94f750e3e25",
  ".claude\\commands\\session-start.md": "9f2b26e3749ca208a49c971c6de9f2b903ce7f845a883a987bc464d06a1f1b25"
}
```

Keys are `RelativePath` exactly as passed in. The mod's Windows builds pass backslashes below the first level ([02](02-build-and-packaging.md#embedded-template)). Existing cities hold keys in that form, so do not normalize them.

A file is *tracked* when the manifest has its key. Tracking is what separates "the mod wrote this and nobody touched it" from "this was already here".

### `Sync`

Throw `ArgumentException` (parameter `cityDir`) for a null or empty folder. Create the folder. Read the manifest: a missing file, or one that can't be read or isn't a valid JSON object, counts as empty, and non-string values are ignored. Then for each embedded file, with *E* the hash of its content, *M* its manifest hash and *D* the hash of the file on disk:

| On disk | Tracked | Condition | Action | Counted as | New manifest entry |
|---|---|---|---|---|---|
| No | either | | Write the file, creating folders | `Added` | E |
| Yes | either | D = E | Nothing | `Unchanged` | E |
| Yes | Yes | D = M | Overwrite: the template changed and the player didn't touch the file | `Updated` | E |
| Yes | Yes | otherwise | Leave it: the player edited it | `Divergent` | M, unchanged |
| Yes | No | otherwise | Leave it: origin unknown | `Divergent` | none |

- Paths may contain `/` or the platform separator. Convert `/` to `Path.DirectorySeparatorChar` for disk access only.
- Compare and write raw bytes.
- Write the manifest at the end of every call. It holds only files in the current embedded set: a file dropped from the template stays on disk and is no longer tracked.
- A template file the player deleted comes back on the next export.
- A divergent file is reported on every call until its content matches the embedded version, which makes it tracked and up to date again.

### Acceptance

Each row starts from an empty folder.

| Steps | Expected |
|---|---|
| Sync `CLAUDE.md`, `.claude/commands/foo.md`, `canon/INDEX.md` | `Added` 3, `Updated` 0, no divergent; files and manifest exist |
| Sync v1, then v2 | Second: `Updated` 1; disk has v2 |
| Sync v1 twice | Second: `Unchanged` 1, `Added` 0, `Updated` 0 |
| Sync v1, player edits, sync v2 | `Divergent` is exactly `CLAUDE.md`, `Updated` 0, edit kept; the same again on a third sync |
| As above, then the player writes v2 by hand, sync v2 | No divergent, `Unchanged` 1 |
| Sync v1, delete the file, sync v1 | `Added` 1, file restored |
| Sync one file, then the same file and a new one | `Added` 1 |
| File on disk without a manifest, different content, sync | `Divergent`, not touched |
| File on disk without a manifest, same content, sync, then sync v2 | First `Unchanged` 1; second `Updated` 1 |
| Manifest is `{ this is not json`, disk v1, sync another version | No exception; disk still v1 |

## `CityRename`

Moves a city's folder when the player renames the city in the game. Called through [`LoadedCity`](#loadedcity), which knows whether the previous folder is this city's. [04](04-export-system.md#city-rename) covers what happens with the outcome.

```csharp
public enum CityRenameOutcome { NotARename, Migrated, MoveFailed, TargetExists }

public struct CityRenameResult
{
    public CityRenameOutcome Outcome;
    public Exception Error;          // set only for MoveFailed
}

public static class CityRename
{
    public static CityRenameResult MigrateIfRenamed(
        string previousDir, string dir, string cityName);
}
```

`previousDir` is where the last export of this loaded game went (null on the first after a load); `dir` is where the current one will go. Never pass the folder of a city that was loaded before: it would be moved to the new city's name.

1. `NotARename` if any of these holds:
   - `previousDir` is null or empty, or no longer exists.
   - `previousDir` equals `dir`, ignoring case.
   - `cityName` is null or whitespace. That is a placeholder, not a new name.
2. `TargetExists` if `dir` exists. Neither folder is touched: a warning is better than destroying a folder of story content.
3. Otherwise `Directory.Move(previousDir, dir)`: `Migrated`, or `MoveFailed` with the exception.

### Acceptance

| Situation | Outcome |
|---|---|
| `harrow` exists, city is now `New Harrow` | `Migrated`; `harrow` is gone and its files are in `new-harrow` |
| `harrow` and `oxford` exist, city is now `Oxford` | `TargetExists`; both keep their own content |
| Same folder in different case | `NotARename` |
| `previousDir` null or empty | `NotARename` |
| `previousDir` doesn't exist | `NotARename`; `dir` isn't created |
| City name null, empty or spaces | `NotARename`; the folder stays |

## `LoadedCity`

Tracks which loaded game the mod is looking at and which folder belongs to it. One instance, `Mod.City`; `Mod.LastExportedCityDir` is its `Dir`.

```csharp
public enum CityTick { NoCity, JustLoaded, Running }

public sealed class LoadedCity
{
    public string Dir { get; }              // null until an export of this load succeeded
    public void LoadStarted();              // the game is about to replace the world
    public void LoadFinished();             // the new world is there
    public CityTick Tick(bool ready);       // once per tick
    public CityRenameResult FollowRename(string dir, string cityName);
    public void Exported(string dir);
}
```

- `Tick` returns `NoCity` while `ready` is false or a load is in progress. The first tick after that returns `JustLoaded` and sets `Dir` to null; the following ones return `Running`. `LoadStarted` also ends the current run of ticks, so a load that starts and finishes between two ticks still gives `JustLoaded`.
- `FollowRename` is `CityRename.MigrateIfRenamed(Dir, dir, cityName)`. On `Migrated` it also sets `Dir` to `dir`, so a failure later in the same export doesn't leave it naming a folder that is gone.
- `Exported` sets `Dir`.

**`Dir` never names the folder of a city loaded before.** Only an export can tell which folder a loaded save uses, so until one has succeeded the answer is null, "no city yet", which every reader has to handle. If the old folder stood in for it, the next export would see a different folder and take it for a rename, and move the previous city's story to the new city's name.

`Dir` survives leaving to the main menu, so the story folder can still be opened from Options there.

### Acceptance

"Load" is `LoadStarted`, `LoadFinished`, `Tick(true)`.

| Sequence | Expected |
|---|---|
| `Tick(false)`, `Tick(true)`, `Tick(true)` | `NoCity`, `JustLoaded`, `Running` |
| Load, `Tick(false)`, `Tick(true)` | the last is `JustLoaded` |
| Load, `Tick(true)`, `LoadStarted`, `Tick(true)`, `LoadFinished`, `Tick(true)` | `Running`, then `NoCity`, then `JustLoaded` |
| Export to `harrow`, load, export to `oxford` fails | `Dir` is null after the load and after the failure |
| The same, then the next export to `oxford` | `NotARename`; `harrow` stays; `Dir` is `oxford` |
| Export to `harrow`, then to `new-harrow` with no load between | `Migrated`; `Dir` is `new-harrow`, even if that export then fails |
| Export to `harrow`, `LoadStarted`, `LoadFinished`, `Tick(false)` | `Dir` is still `harrow` |

## `SessionStub`

Starts a storytelling session when a save is loaded, if the player opted in. The agent treats an open session file as "a session is in progress".

```csharp
public static class SessionStub
{
    // File name of the stub written, or null when the newest session is open.
    public static string EnsureOpen(string cityDir, DateTime today, Action<string> warn = null);
}

public struct NewestSession
{
    public string FileName;   // null when there are no sessions
    public int Number;        // 0 when there are no sessions
    public bool IsOpen;
    public static NewestSession Find(string sessionsDir, Action<string> warn = null);
}
```

`NewestSession.Find` is the one rule for which session is current, shared with [`CityPointers`](#citypointers) and the same as the agent's own:

1. Among the files directly in the folder (so not `sessions/archive/`), consider names matching `^S([0-9]+)-.*\.md$`, ignoring case, whose number fits an `int`. Anything else, such as `Some-notes.md`, isn't a session.
2. Take the highest number; for equal numbers, the ordinally greater name. Read only that file.
3. It is open unless `FrontmatterHasEndedRealDate`. If it can't be read, call `warn` and count it as closed. An older session that was never closed is history and changes nothing.

It throws when the folder can't be listed.

`EnsureOpen`:

1. Create `<cityDir>/sessions` if needed.
2. If the newest session is open, return null and write nothing.
3. Otherwise write `S<NN>-<yyyy-MM-dd>-open.md`, with the next number (at least two digits, starting at 01) and the date from `today` in the invariant culture, and return the file name.

Content, with `\n` line endings and the number unpadded:

```
---
session: 1
real_date: 2026-07-12
in_world_window: TBD
---

(Session in progress — populated by /session-end.)
```

There is one newline after the last line.

### Acceptance

With `today` = 2026-07-12:

| `sessions/` contains | Result |
|---|---|
| Nothing, or the folder is missing | `S01-2026-07-12-open.md` with exactly the content above, which reads back as open |
| `S02-…`, `S07-…`, `S03-…`, all closed | `S08-2026-07-12-open.md` |
| `S01-…` closed, `S02-2026-06-20-open.md` open | null; still two files |
| The stub from an earlier call | null |
| `S05-…` open, `S07-…` closed | `S08-2026-07-12-open.md` |
| `S07-…` open but locked by another program | `S08-2026-07-12-open.md`, one warning naming the file |
| `README.md`, `notes-S99.md`, `Some-notes.md` | `S01-2026-07-12-open.md` |
| Nothing, current culture `th-TH` (Buddhist calendar) | `S01-2026-07-12-open.md` |

## `CityPointers`

Finds the files whose names the agent can't know in advance, for `clock.json`. Never throws: anything missing or unreadable gives null or false.

```csharp
public static class CityPointers
{
    public static string ResolveLatestSnapshot(string cityDir);
    public static string ResolveOpenSession(string cityDir);
    public static bool ResolveBootstrapped(string cityDir);
}
```

Paths are relative to the city folder, with forward slashes, because the agent uses them from there. A null or empty `cityDir` gives null, null and false.

**`ResolveLatestSnapshot`**: among `snapshots/snapshot-*.json`, the one with the highest sort key, as `snapshots/<name>`. The key is the number after the first `-` in the name (without extension), parsed as a `long`; if it doesn't parse, the file's last write time in unix seconds. Compare as numbers, not text. For equal keys keep the first one the file system lists. No files: null.

**`ResolveOpenSession`**: `sessions/<name>` when [`NewestSession.Find`](#sessionstub) says the newest session is open, otherwise null.

**`ResolveBootstrapped`**: `bootstrapped` in `settings.json` as a boolean. A missing file, missing or null value, or invalid JSON is false. Other types convert as `JToken.Value<bool?>()` does: `"true"` and `1` are true, and text that isn't a boolean is false.

### Acceptance

| Folder contains | Call | Result |
|---|---|---|
| No `snapshots/`, or an empty one | `ResolveLatestSnapshot` | null |
| `snapshot-999999999.json`, `snapshot-1779300000.json`, `snapshot-1779200000.json` | | `snapshots/snapshot-1779300000.json` |
| `snapshot-1779300000.json`, `notes.txt`, `snapshot-backup.json.bak` | | `snapshots/snapshot-1779300000.json` |
| `snapshot-copy.json` only | | `snapshots/snapshot-copy.json` |
| No `sessions/` | `ResolveOpenSession` | null |
| `S07-2026-07-12-open.md`, open | | `sessions/S07-2026-07-12-open.md` |
| The same with an empty `ended_real_date:` | | `sessions/S07-2026-07-12-open.md` |
| `S07-…` closed | | null |
| `S05-…` open, `S07-…` closed | | null |
| `S09-…` closed, `S10-2026-07-12-open.md` open | | `sessions/S10-2026-07-12-open.md` |
| `S07-2026-07-12-open.md` open, `Some-notes.md` | | `sessions/S07-2026-07-12-open.md` |
| `archive/S99-2026-01.md` open, `S07-…` closed | | null |
| No `settings.json`; or `{ "secrets_visibility": "hidden" }`; or `{ "bootstrapped": false }`; or `{ not json` | `ResolveBootstrapped` | false |
| `{ "bootstrapped": true }` | | true |

## `OpenEvents`

```csharp
public sealed class OpenEvent
{
    public string Path, Title, Date, Deadline, Type;
    public bool IsElection { get; }   // Type is "election", ignoring case
}
public static class OpenEvents
{
    public static List<OpenEvent> Scan(string cityDir, Action<string> warn = null);
}
```

The one reader for open events. The panel's inbox ([16](16-panel-bridge.md)) and the active-events cap ([15](15-active-events.md)) both use it, so they agree on what is open.

1. Return an empty list when `cityDir` is null or empty or has no `events/` folder. If the folder can't be listed, call `warn` and return an empty list.
2. Read each `events/*.md` in full, sorted by name ignoring case, with a sharing mode that allows a writer. Skip files that can't be read. Don't read only the start: options with long criteria push the end of the frontmatter past any small limit.
3. Keep files whose `status` ([`GetFrontmatterField`](#getfrontmatterfield)) is `open`, ignoring case.
4. `Path` is `events/<file name>`. `Title` falls back to the file name without extension, the other fields to an empty string (`Deadline` reads `in_world_deadline`).
5. Sort by `Deadline` (ordinal), empty ones last. Equal deadlines keep file order, so use a stable sort.

Acceptance: `status: "open"`, `'open'`, `Open` and `open  # note` all count; `resolved`, a missing status and `status: open` in the body don't. A title `Route #9 closes` comes back whole. A `title` or `status` nested under `options` doesn't shadow the top-level one. Frontmatter longer than 4 KB is read. Deadlines `(none)`, `2026-09-01`, `2026-04-01`, `2026-09-01`, `(none)` in files `a`–`e` give `c, b, d, a, e`.
