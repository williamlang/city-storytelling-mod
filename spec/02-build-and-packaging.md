# 02 — Build and packaging

Covers `CityStoryMod.csproj`, `Properties/PublishConfiguration.xml`, `tests/CityStoryMod.Tests/CityStoryMod.Tests.csproj`, the production build of `UI/`, `.vscode/tasks.json`, `.vscode/settings.json` and `.gitignore`.

Related: [18](18-panel-styling-and-cohtml.md) for the browser dev harness and UI tests, [20](20-template-commands-and-files.md) for the files embedded from `template/`.

## Identity

| Thing | Value | Notes |
|---|---|---|
| Player-facing name | `Ghostwriter` | Options sidebar, panel title, publish manifest, assembly `Product` / `AssemblyTitle` |
| Assembly, root namespace, DLL, UI module id | `CityStoryMod` | Never rename: it is also the name of the players' data folder `ModsData/CityStoryMod/` and settings folder `ModsSettings/CityStoryMod/` |
| Author | `lang14` | csproj `Authors`, `UI/mod.json` `author` |
| Paradox Mods id | `145605` | |

## Prerequisites

- Windows, with Cities: Skylines II and its Modding Toolchain (in game: Options → Modding). The toolchain sets user environment variables; the build uses `CSII_TOOLPATH` (folder holding `Mod.props` and `Mod.targets`), `CSII_MANAGEDPATH`, `CSII_USERDATAPATH` and `CSII_LOCALMODSPATH`. A shell opened before the install does not see them.
- A .NET SDK, version 8 or later. The test project is known to build and pass with SDK 10.0.
- Node.js 18 or later for the UI.

`Mod.props` fixes `OutputType=Library`, `TargetFramework=net48` and `LangVersion=9.0`, references the game's own `mscorlib.dll`, and adds the Unity Entities source generators. Do not override any of these in the csproj. Consequences for the source:

- All mod code is **C# 9**. No file-scoped namespaces, global usings, `record struct` or raw string literals. `init` and `record` need a type net48 lacks, so avoid them.
- Every system class (`GameSystemBase` or `UISystemBase`) is declared `partial`, because the generators add to it.

## `CityStoryMod.csproj`

Repo root, `Sdk="Microsoft.NET.Sdk"`, default globbing.

```xml
<PropertyGroup>
  <Configurations>Debug;Release</Configurations>
  <Authors>lang14</Authors>
  <AssemblyVersion>0.5.0.0</AssemblyVersion>
  <FileVersion>0.5.0</FileVersion>
  <Version>0.5.0</Version>
  <Product>Ghostwriter</Product>
  <AssemblyTitle>Ghostwriter</AssemblyTitle>
  <Description>An AI ghostwriter that turns your CS2 playthrough into a living narrative — named characters, civic events, and unfolding stories driven by what you build.</Description>
  <PublishConfigurationPath>Properties\PublishConfiguration.xml</PublishConfigurationPath>
</PropertyGroup>
```

`AssemblyVersion` is what snapshots report as `mod_version` (see Known issues).

Then, in this order:

1. **Exclude the tests from globbing.** `<Compile Remove="tests\**\*.cs" />`. The test project sits under the mod's root and uses packages the mod doesn't reference.
2. **Import the toolchain:**
   ```xml
   <Import Project="$([System.Environment]::GetEnvironmentVariable('CSII_TOOLPATH', 'EnvironmentVariableTarget.User'))\Mod.props" />
   <Import Project="$([System.Environment]::GetEnvironmentVariable('CSII_TOOLPATH', 'EnvironmentVariableTarget.User'))\Mod.targets" />
   ```
3. **References**, each with `<Private>False</Private>` so nothing the game ships is copied to the output. They resolve through the search path `Mod.props` adds:

   | Reference | Needed for |
   |---|---|
   | `Game` | ECS components, systems, `IMod`, `ModSetting` |
   | `Colossal.Core` | `IDictionarySource`, `IDictionaryEntryError` |
   | `Colossal.Logging` | `ILog`, `LogManager` |
   | `Colossal.IO.AssetDatabase` | `AssetDatabase`, `FileLocation` |
   | `Colossal.PSI.Common` | `Colossal.PSI.Environment.EnvPath` |
   | `Colossal.Localization` | `LocalizationManager` |
   | `Colossal.UI`, `Colossal.UI.Binding` | Panel bindings |
   | `Newtonsoft.Json` | All JSON. The game ships it; no package reference |
   | `UnityEngine.CoreModule` | |
   | `UnityEngine.InputLegacyModule` | `UnityEngine.Input` (split out of CoreModule in Unity 2022) |
   | `Unity.Entities`, `Unity.Collections`, `Unity.Mathematics`, `Unity.Burst` | ECS |
   | `System.Net.Http` | Provider HTTP calls |

   The original also references `UnityEngine.ScreenCaptureModule` and `UnityEngine.ImageConversionModule`. No code uses them; they can be left out.
4. **Link the toolchain files** for IDE visibility: `<None Include="$(ModPropsFile)" Link="Properties\Mod.props" />` and the same for `$(ModTargetsFile)` as `Properties\Mod.targets`.
5. **Embed the template** (next section).
6. **Restore the UI bundle** (section after that).

### Embedded template

```xml
<ItemGroup>
  <EmbeddedResource Include="template\**\*.*">
    <LogicalName>template/%(RecursiveDir)%(Filename)%(Extension)</LogicalName>
  </EmbeddedResource>
</ItemGroup>
```

Embedding avoids depending on the toolchain's handling of loose content files. `LogicalName` keeps each file's path in its resource name, so the export system can strip the `template/` prefix and write the rest to disk.

`%(RecursiveDir)` uses backslashes on Windows. The resulting names mix separators, and this is the shipped format:

```
template/CLAUDE.md
template/settings.sample.json
template/mod-effects.md
template/.gitignore
template/canon\INDEX.md
template/.claude\settings.json
template/.claude\commands\session-start.md
```

The part after `template/` is also the key in every existing city's `.template-manifest.json` ([05](05-city-folder.md)), so changing the separator would make those cities lose track of their files.

### `RestoreUIBundle`

The toolchain's `DeployWIP` target deletes `Mods\CityStoryMod\` and copies the C# output there, which removes the web bundle that webpack writes to the same folder. This target rebuilds it:

```xml
<Target Name="RestoreUIBundle" AfterTargets="DeployWIP" Condition="'$(NeedBuild)' == 'true'">
  <Message Importance="high" Text="Restoring UI bundle: npm run build (UI/)" />
  <Exec Command="npm run build"
        WorkingDirectory="$(MSBuildProjectDirectory)\UI"
        ContinueOnError="true"
        IgnoreExitCode="false" />
</Target>
```

`NeedBuild` is set by `Mod.targets`, and is false for a metadata-only publish. `ContinueOnError` lets the C# build succeed on a machine without Node, with the failure visible in the output.

## Deployment

A build deploys to `%LOCALAPPDATA%\..\LocalLow\Colossal Order\Cities Skylines II\Mods\CityStoryMod\` (`LocalLow`, not `Local`). A complete deployment contains:

```
CityStoryMod.dll  CityStoryMod.pdb
CityStoryMod_win_x86_64.dll  CityStoryMod_win_x86_64.pdb      (Burst output, from the toolchain's post processor)
CityStoryMod_linux_x86_64.so  CityStoryMod_mac_x86_64.bundle
CityStoryMod.mjs  CityStoryMod.mjs.LICENSE.txt  CityStoryMod.css  images/      (webpack)
```

Logs go to `...\Cities Skylines II\Logs\CityStoryMod.log`. Failures while the game loads mods or bindings may only appear in `Logs\Modding.log`.

### Dev loop

There is no hot reload. The game memory-maps the DLL and locks it until it exits, and deployment then fails with `MSB3231: Access to the path '...' is denied`. So: edit → quit the game → `dotnet build` → relaunch → load a save. UI changes also need a game restart, because the game's UI runtime caches the bundle.

## UI production build

`UI/` starts from the toolchain's UI mod template (`npx create-csii-ui-mod`, shipped in the game's `Cities2_Data\Content\Game\.ModdingToolchain\npx-create-csii-ui-mod`). Take these from that template unchanged:

- `types/*.d.ts`: typings for `cs2/*` and `cohtml/cohtml`. `npx create-csii-ui-mod update` refreshes them after a game update.
- `tools/css-presence.js`: exports `CSSPresencePlugin`, a webpack plugin that rewrites the first `export {` in every emitted `.mjs` to `const hasCSS = <true|false>; export { hasCSS, `. The game reads `hasCSS` to decide whether to load the `.css` file.

### `UI/mod.json`

```json
{ "id": "CityStoryMod", "author": "lang14", "version": "0.0.1", "dependencies": [] }
```

`id` must equal the DLL name: it names the bundle and picks the deploy folder.

### `UI/package.json`

`name` `citystorymod-ui`, `private` true, `main` `build/index.js`, `types` `build/index.d.ts`, `engines.node` `>=18`.

| Script | Command |
|---|---|
| `build` | `webpack` |
| `dev` | `webpack --watch` |
| `dev:web` | `vite` |
| `test` | `vitest run` |
| `test:watch` | `vitest` |

Dependencies: `classnames` 2.3.2, `react` 18.3.1, `react-dom` 18.3.1.

Dev dependencies for the build: `@types/react` 18.0.26, `@types/react-dom` 18.0.9, `css-loader` 6.7.2, `mini-css-extract-plugin` 2.7.0, `sass` ^1.69.5, `sass-loader` 13.2.0, `style-loader` ^3.3.3, `swc-loader` 0.2.3, `terser-webpack-plugin` ^5.3.10, `ts-loader` ^9.5.1, `tsconfig-paths-webpack-plugin` ^4.1.0, `typescript` 4.8.4, `webpack` 5.97.1, `webpack-cli` 4.10.0.

Dev dependencies for the harness and tests: `@testing-library/jest-dom` ^6.9.1, `@testing-library/react` ^16.3.2, `@testing-library/user-event` ^14.6.1, `@vitejs/plugin-react` ^4.7.0, `jsdom` ^29.1.1, `vite` ^5.4.21, `vitest` ^2.1.9.

TypeScript stays at 4.8: the stock `cs2/*` typings contain `export export`, which newer compilers may reject. `.vscode/settings.json` points `typescript.tsdk` at `UI/node_modules/typescript/lib` for the same reason.

### `UI/tsconfig.json`

`jsx` `react-jsx`, `target` and `module` `ESNext`, `moduleResolution` `Node`, and `isolatedModules`, `strict`, `esModuleInterop`, `forceConsistentCasingInFileNames`, `skipLibCheck`, `resolveJsonModule` all true; `typeRoots` `["./types"]`. `exclude`: `dev`, `node_modules`, `build`, and `**/*.test.ts`, `**/*.test.tsx`, `**/*.spec.ts`, `**/*.spec.tsx`.

`src/globals.d.ts` declares `declare const __BUILD_TIME__: string;`.

### `UI/webpack.config.js`

The template's config with three changes, marked ★.

- Requires `CSII_USERDATAPATH`; throws `CSII_USERDATAPATH environment variable is not set, ensure the CSII Modding Toolchain is installed correctly` when it is missing.
- `mode` `production`, `stats` `none`, entry `{ [mod.id]: "./src/index.tsx" }`.
- Output path `<CSII_USERDATAPATH>\Mods\<mod.id>`, `library.type` `module`, `experiments.outputModule` true, `publicPath` `coui://ui-mods/`.
- `externalsType` `window`, with `react` → `React`, `react-dom` → `ReactDOM`, and `cs2/modding`, `cs2/api`, `cs2/bindings`, `cs2/l10n`, `cs2/ui`, `cs2/input`, `cs2/utils`, `cohtml/cohtml` mapped to their own names. The game supplies all of these.
- `.tsx?` through `ts-loader`. ★ `exclude` is `[/node_modules/, /\.(test|spec)\.tsx?$/, /[\\/]dev[\\/]/]`, so tests and the harness are not type-checked by the production build.
- `.s?css` under `src` through `MiniCssExtractPlugin.loader`, then `css-loader` (`url: true`, `importLoaders: 1`, `modules: { auto: true, exportLocalsConvention: "camelCase", localIdentName: "[local]_[hash:base64:3]" }`), then `sass-loader`.
- Images (`png`, `jpg`, `jpeg`, `gif`, `svg`) as `asset/resource`, named `images/[name][ext][query]`.
- `resolve`: extensions `.tsx`, `.ts`, `.js`; modules `node_modules` and `src`; alias `mod.json` → `UI/mod.json`.
- Minimized with `TerserPlugin`, with an `extractComments.banner` giving id, author, version and dependencies.
- Plugins: `MiniCssExtractPlugin`, `CSSPresencePlugin`, ★ `DefinePlugin({ __BUILD_TIME__: JSON.stringify(BUILD_TIME) })`, and an inline plugin that prints the stats, `🔨 Built CityStoryMod  (build: <BUILD_TIME>)` (★ the build time; `Updated` after the first run) and the output folder.
- ★ `BUILD_TIME` is the local time as `yyyy-MM-dd HH:mm`, for example `2026-12-24 13:50`: the date shifted by `getTimezoneOffset()`, then `toISOString().slice(0, 16)` with the `T` replaced by a space. The panel shows it so a stale cached bundle can be spotted.

## Publish manifest

`Properties/PublishConfiguration.xml`, root `<Publish>`. Simple fields are elements with a `Value` attribute.

| Element | Value |
|---|---|
| `ModId` | `145605`. Assigned on first publish; leave it out for a new mod |
| `DisplayName` | `Ghostwriter` |
| `ShortDescription` | `An AI ghostwriter that turns your CS2 playthrough into a living narrative — named characters, civic events, and unfolding stories driven by what you build.` |
| `LongDescription` | Element text, below |
| `Tag` | `Code Mod` |
| `Thumbnail` | `Properties/Thumbnail.png` (128 × 128 RGBA PNG) |
| `AccessLevel` | `Public` |
| `ModVersion` | `0.8.0` |
| `GameVersion` | `1.7.*` |
| `Dependency` | `<Dependency Id="87428" />`: Carto, which the store then installs alongside |
| `ExternalLink` | `Type="github" Url="https://github.com/williamlang/city-storytelling-mod"` |
| `ExternalLink` | `Type="discord" Url="https://discord.com/channels/1024242828114673724/1513346547717378209/1513346547717378209"` |
| `ChangeLog` | Element text, markdown. Holds **only the version being published**; earlier entries are removed on each bump |

The website is linked from the description because `ExternalLink` has no type for it. The publisher accepts `discord`, `github`, `youtube`, `twitch`, `twitter`, `x`, `paypal`, `patreon`, `buymeacoffee`, `kofi`, `crowdin`, `gitlab`, `gofundme` and `bluesky`, and silently drops anything else.

`LongDescription`, verbatim (markdown, XML-escaped):

```xml
  <LongDescription>
**Ghostwriter** is a Cities: Skylines II mod that quietly writes the story of your city in the background while you play. As you build, an LLM-driven agent observes your city's state — population, districts, buildings, pollution, churn, climate, road network, named civic buildings, all of it — and writes the story that explains it. Named characters who plausibly drive its decisions. Civic events as they happen. Ongoing narrative threads that grow with your playthrough. You stay the city's builder; the ghostwriter writes in your voice.

The mod has three halves running together: a C# **sensor** that exports rich ECS state to JSON snapshots, a per-city **storytelling workspace** the agent reasons against, and an **in-game React panel** for talking to the ghostwriter without alt-tabbing CS2.

See it in action at **[williamlang.github.io/city-storytelling-mod](https://williamlang.github.io/city-storytelling-mod/)**.

## What you'll need

A way for the mod to talk to a language model. Several options — pick what fits your setup:

* **Anthropic API** (default): pay-per-use, paste a key from console.anthropic.com. Roughly $0.05 – $0.50 per typical play session at Opus prices; less with Sonnet.
* **Claude Code CLI**: uses your existing Claude Code subscription, flat-rate, no per-session bill. Install Claude Code, log in once, switch the provider in Options.
* **OpenAI** or **Gemini**: pay-per-use, paste your key.
* **Ollama** (local): free, runs entirely on your machine. Install Ollama, pull a model, point Options at localhost.

## How to use it

1. Subscribe to Ghostwriter (Carto auto-installs alongside as a spatial-data peer dependency).
2. Restart CS2, then enable Ghostwriter in the mods list.
3. Open **Options → Ghostwriter**, pick your provider, paste your key (or set up Claude Code), and confirm a model id.
4. Start a new city. Play for a minute. The mod auto-exports a snapshot every 5 minutes (configurable).
5. Click the **Ghostwriter toolbar icon** (top-left of the in-game UI). Run the **/new-city** slash command — the agent reads your fresh city's state and writes its founding canon: premise, era, founding characters.
6. From there, chat freely. Ask the agent who lives where, what just happened in a district, or use **/session-start** and **/session-end** to keep a per-session playthrough log.

## What you'll get

Stories live as plain Markdown files at `LocalLow\Colossal Order\Cities Skylines II\ModsData\CityStoryMod\&lt;your-city&gt;\` — a folder of **canon**, **characters**, **companies**, **places**, **factions**, **events**, **sessions**, **stories**, and **secrets** that grows as your city does. There's an **Open story folder** button in Options if you want to read or back them up directly. The agent treats player-renamed buildings as canon links and weaves them into the world.

## Plays well with

Ghostwriter connects to a few peer mods if you have them — no setup required. Run the **[Elections](https://mods.paradoxplaza.com/mods/146816/Windows)** mod and the ghostwriter reads your city's real mayoral races: candidates become named characters, parties become factions, and campaigns, scandals, and results become civic events in your story. Run **[InfoLoom](https://mods.paradoxplaza.com/mods/91433/Windows)** and it grounds the economy and demographics in hard numbers — what your city imports and exports, and unemployment and age structure by education level — instead of guessing them. Run **[Custom Chirps](https://mods.paradoxplaza.com/mods/121812/Windows)** and the story surfaces *in-game*: each new civic event also posts a short in-character chirp to your Chirper feed — a councilor going public, a developer floating a plan, the city news desk — so you see the story moving while you build, not only when you open the panel. All three are entirely optional — on by default when installed, and switchable off per city when you found it (or later in the city's settings).

## A note on what the model sees

The ghostwriter reads your city's snapshot JSON and any canon files inside its own folder. It does NOT read other saves, other mods' data, or anything outside that folder. If you're using a hosted provider (Anthropic / OpenAI / Gemini), that data is sent to their servers per their terms of service. **Ollama runs entirely on your machine** — pick it if you want full local-only.

## Open source

Ghostwriter is MIT-licensed. Source, issue tracker, and developer docs at github.com/williamlang/city-storytelling-mod.
  </LongDescription>
```

### Publishing

`.vscode/tasks.json` defines four tasks:

| Label | Command |
|---|---|
| `Build (Release)` | `dotnet build CityStoryMod.csproj -c Release -nologo` |
| `Build UI (webpack)` | `npm run build` in `UI/` |
| `Publish new version (Paradox Mods)` | `dotnet build CityStoryMod.csproj -c Release -t:Publish -p:ModPublisherCommand=NewVersion -nologo` |
| `Update published metadata (Paradox Mods)` | the same with `ModPublisherCommand=Update`. Changes the store page only: no new build is uploaded or deployed |

The very first publish uses `ModPublisherCommand=Publish`. Publishing needs the game closed and a Paradox account already signed in inside the game. For a new version, first raise `ModVersion` and rewrite `ChangeLog`. Subscribers update on their next launch and there is no rollback.

## Test project

`tests/CityStoryMod.Tests/CityStoryMod.Tests.csproj`: `net48`, `LangVersion` `latest`, `Nullable` `disable`, `IsPackable` false, root namespace `CityStoryMod.Tests`.

It imports no toolchain files and references no `Game`, `Colossal.*` or `Unity.*` assembly, so it runs without the game. Code under test is compiled in by link, not through a project reference:

```xml
<Compile Include="..\..\TextUtils.cs" Link="LinkedSources\TextUtils.cs" />
```

Linked files, which must therefore compile with only the .NET Framework, `System.Net.Http` and Newtonsoft.Json:

- Root: `TextUtils.cs`, `PathUtils.cs`, `TemplateScaffolder.cs`, `SessionStub.cs`, `CityRename.cs`
- `Storyteller/`: `CartoProcessor.cs`, `PngWriter.cs`, `Raster.cs`, `GeoTiffReader.cs`, `MapCoords.cs`, `QuickstartConfig.cs`, `CityPointers.cs`, `CartoExportGuard.cs`, `Conversation.cs`, `HttpRetry.cs`, `ToolExecutor.cs`, `ToolSchemas.cs`, `ToolTurn.cs`, `AnthropicPromptCache.cs`, `ResponseParsing.cs`, `CommandPrompt.cs`, `RunSlot.cs`, `RunResult.cs`, `RunError.cs`, `SessionSlot.cs`, `ClaudeChat.cs`, `ClaudeStream.cs`, `ChildProcess.cs`, `OpenEvents.cs`, `ChatEpoch.cs`, `CitySettings.cs`
- `Systems/`: `ActiveEventsCadence.cs`, and from `Collectors/` `BudgetBlock.cs`, `DemographicsTally.cs`, `TradePrice.cs`
- `Snapshot/*.cs`, all of them

Reference: `System.Net.Http`. Packages: `Newtonsoft.Json` 13.0.3, `Microsoft.NET.Test.Sdk` 17.10.0, `xunit` 2.9.0, `xunit.runner.visualstudio` 2.8.2, `FluentAssertions` 6.12.0.

Run with `dotnet test tests/CityStoryMod.Tests/CityStoryMod.Tests.csproj`. Name the project: the repo root holds the mod's own csproj and no solution file.

Game-coupled code (the systems, collectors, bridges, provider conversations) has no automated tests and is checked in the game. When a helper inside a `GameSystemBase` class is worth testing, move it to its own game-free file and link it here.

## `.gitignore`

`bin/`, `obj/`, `Library/`, `Temp/`, `/.claude/` and `/.dev/` (root only, because `template/.claude/` ships), `.vs/`, `.vscode/*` except `settings.json`, `tasks.json`, `launch.json` and `extensions.json`, `*.user`, `*.userosscache`, `*.suo`, `*.log`, `*.binlog`. `UI/.gitignore` adds `node_modules/`, `build/`, `dist/`, `.vite/`, `*.log`, `.DS_Store`.

## Known issues

- **Assembly version is stale.** The csproj says `0.5.0` while the published version is `0.8.0`. Nothing keeps them in step, so snapshots report `mod_version` `"0.5.0.0"`.
