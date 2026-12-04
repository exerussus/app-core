# AppCore reference

[English README](../README.md) · [Русская версия](./reference.ru.md)

AppCore provides the application lifecycle and view system for Unity UI Toolkit. This reference covers AppCore 6.x.

## Repository layout

| Path | Contents |
| --- | --- |
| `Runtime/AppRunner*.cs` | Boot, page navigation, popups, screens, safe area, view bindings, and the version overlay |
| `Runtime/Boot/` and `Runtime/Services/` | Bootstrap hooks, boot state, and application services |
| `Runtime/Navigation/` and `Runtime/Views/` | View IDs, navigation settings, pages, popups, fragments, and controllers |
| `Runtime/Screens/`, `Runtime/Layout/`, and `Runtime/Input/` | Loading and error overlays, frame geometry, safe-area insets, and input |
| `Runtime/Signals/`, `Runtime/Audio/`, and `Runtime/Localization/` | Application signals, sound catalogs, and localized strings |
| `Runtime/Deck/` and `Runtime/Analytics/` | AppDeck and the analytics queue |
| `Editor/` | Inspectors, generators, validation, build hooks, and editor tooling |
| `Tests/Editor/` | Edit Mode tests |

Public types follow the subsystem layout. The partial `AppRunner` files group related state and behavior by responsibility.

## Pages, popups, and screens

Pages and popups register with the runner, receive dependencies, and participate in navigation. Fragments provide replaceable content inside a page or popup. Loading, error, and critical screens are self-contained overlays. They receive their inputs through serialized fields or `Show(...)` arguments, so they can run before the dependency container is ready.

`ErrorScreen` can be dismissed. `CriticalScreen` offers a restart or quit action. `LoadingScreen.Text` resolves keys prefixed with `^` and updates when the language changes. `LoadingScreen.IsVisible` reports the requested visibility during a fade. `SetForceScreen` uses that state.

## Boot sequence

~~~text
CoveringScreen → PreBootstrap → RegisteringServices → InitializingCore
               → InitializingServices → PostBootstrap → Ready
~~~

The runner registers pages and popups in `InitializingCore`. A service can therefore open a popup during its own asynchronous initialization. Use `AppBootstrapper.PreInitialize` and `PostInitialize` to extend the boot sequence.

- `Failed` means a step threw or timed out. The runner shows the critical screen.
- `Halted` means a service intentionally stopped boot with `BootHaltException`. The initiating service supplies its own screen.
- `stepTimeoutSeconds` sets a watchdog for individual asynchronous steps. Set it to zero to disable the watchdog.

## Mounting and controller lifetime

Pages instantiate their UXML on first navigation by default. Enable `prewarmPages` to mount all pages after service initialization. The mount event still reaches service subscribers.

~~~text
PreInitialize → registration → dependency injection → Mount
→ BindElements() → Initialize() → manipulators → OnPageMounted → OnActivate
~~~

Controllers receive dependencies before mounting. Both services and `Root` are available in `Initialize()`. Use `Track(IDisposable)` for subscriptions and `MountToken` for operations tied to mounted UXML. `OnUnmount()` runs just before teardown. Pages and popups tear down when their GameObjects are destroyed. A fragment also tears down on `Unmount`, including when `unmountOnHide` is set. Use `AppRunner.LifetimeToken` for work that belongs to the runner.

Opening a popup that already sits at the top of the stack is a no-op. A request for a popup already lower in the stack is rejected with a warning.

## Project layout

AppCore resolves project assets under `Assets/App/` using `AppCorePaths`.

~~~text
Assets/App/
├── Settings/          NavigationSettings.asset, BuildInfo.asset, TextSettings.asset, build-config.json
├── Pages/<Type>/      <id>.uxml, <Type>PageController.cs, <Type>PageController.Elements.cs
├── Popups/<Type>/     <id>.uxml, <Type>PopupController.cs, generated bindings
├── Fragments/<Type>/  <id>.uxml, <Type>FragmentController.cs, generated bindings
├── Styles/            generated Navigation.uss, Tags.uss, AppStyle.uss
├── Containers/        layout templates
├── UIToolkit/         Panel Settings, text settings, AppTheme.tss
└── Generated/         NavTargets.cs, LocKeys.cs and other catalog output
~~~

The editor assigns the project's single `NavigationSettings` and `BuildInfo` assets to `AppRunner`. Register each view ID before scaffolding. The `AppPage`, `AppPopup`, and `AppFragment` inspectors derive the GameObject name, UXML path, and controller type from the selected ID. The first page under `AppRunner` is the initial page.

The generated `.Elements.cs` half of a partial controller holds typed bindings for every named element. UXML imports regenerate it. Keep names unique and put controller logic in the hand-written half. Run **Exerussus → App → Validate** to check the views and **Sync Views** to regenerate their bindings and navigation data.

## UXML layers and fragments

~~~xml
<ui:UXML xmlns:ui="UnityEngine.UIElements" xmlns:ac="Exerussus.AppCore.Views">
    <ac:FullLayer>
        <ui:VisualElement name="background" />
    </ac:FullLayer>
    <ac:SafeLayer>
        <ui:Button name="playButton" text="Play" />
    </ac:SafeLayer>
</ui:UXML>
~~~

`FullLayer` reaches the frame edges. `SafeLayer` applies safe-area insets. Either layer can be omitted. Trees without explicit layers are placed in a safe layer, and `Root.Q(...)` can query elements from both layers. Place `<ac:FragmentHost host-id="hud" />` in the owner's UXML. The fragment uses the layer of its host.

## Navigation and the safe area

Generated classes route button clicks. Use `to-<id>__navigation` for a page, `open-<id>__navigation` for a popup, and `to-back-page__navigation` for Back. Use the generated `NavTargets` IDs when calling the runner in code.

Both Back inputs close the top popup first. When no popup is open, `Previous` follows page history and `ToPage` opens the configured destination. With `None`, the UXML Back button follows page history while hardware Back stays on the page. Back pops the history once navigation starts. For example, A → B → C → Back → Back ends on A. Page settings offer `Keep`, `Lock`, and `Unlock` cursor modes.

`AppRunner` tracks mounted `SafeLayer` elements and reapplies insets when the safe area, orientation, or resolution changes. Insets are relative to the application frame. The regular frame path performs comparisons without allocating.

## Signals

`AppSignals` is a string-based bus for application wiring and module events. Use `Raise(id, arg)`, `Subscribe(id, handler)`, or `SubscribeAll` on the main thread. For UXML, a button with the `signal-button` class raises a signal named after the button. An explicit `SignalButton` can also provide an argument.

~~~xml
<ui:UXML xmlns:ui="UnityEngine.UIElements" xmlns:sig="Exerussus.AppCore.Signals">
    <sig:SignalButton signal="shop.buy" arg="gold" text="Buy" />
</ui:UXML>
~~~

## Build metadata, build steps, and text

`BuildInfo` records the version, Git hash, build profile, platform, and timestamp before a build. The editor restores the asset after the build. Configure the version overlay under **Nexus → App → Build → BuildInfo**.

Pre- and post-build extensions use `Exerussus.AppCore.Editor.Build`. A step derives from `BuildStep<TSettings>` and declares `[BuildStep(id, name, stage)]`. `BuildStepContext`, `BuildTokens`, and `IBuildStepHost` provide the build metadata, token expansion, and settings host. The pipeline discovers steps from project assemblies that reference `Exerussus.AppCore.Editor`. See [the build step contract](../Editor/Build/Pipeline/BuildSteps.cs) for the registration rules.

The Nexus App page ships inside this package (`Editor/NexusPlugins/app`, root marker `Editor/NexusPlugins/nexus-plugins.json`). Nexus 2.0.0-pre.19 and later finds it when packages change; older versions need Manage → «Найти корни плагинов». The page and the runtime always share one version.

`VersionBumper` (`Exerussus.AppCore.Editor.Build`) writes the X.Y.Z version, Android versionCode, and iOS buildNumber to every carrier at once: Project Settings, build profiles that override Player Settings, and the active settings. It re-reads them afterwards, retries once, and reports the carriers that still differ. The Build tab, `nexus app.version`, and the Android step all use it.

The built-in pre-step **Android: build number and signing** (`android-signing`) goes first in an Android profile's pipeline. It raises versionCode by 1 in every carrier and applies the keystore, alias, and both passwords from the personal `UserSettings/…/android-signing.json`, which stays out of git. Its settings can pick a keystore, create one in a popup (PKCS12, RSA 2048, through the `keytool` of Unity's JDK), and check it (`keytool -list` and `-certreq`). Other platforms skip the step.

`TextSettings` defines character sets, source scanning, and font fallbacks. Apply the settings on the Nexus **Text** tab to update panel text settings and bake atlases. The build check also bakes fonts and stops if no configured font contains a required character.

## Localization

Enable localization in `Assets/App/Settings/LocalizationSettings.asset` through **Exerussus → App → Localization Settings**. With the module disabled, `Loc.Get` returns its input and the runtime skips table loading and binding.

Use `^MENU_PLAY` in UXML or pass it to `Loc.Get`. The editor generates the `L` constants in `Assets/App/Generated/LocKeys.cs`. In code that already receives a bare key, use `GetKey`, `TryGetKey`, `FormatKey`, or `PluralKey`.

~~~text
@language en English

SCENARIO_COUNT
    en.one: {0} scenario
    en: {0} scenarios
~~~

A `.loc` entry starts at the beginning of a line. Values are indented and additional indentation continues a value on a new line. A patch uses `~` to delete a value. `#` starts a comment. Supported escapes include `\n`, `\\`, `\s`, `\~`, `\#`, and `\"`.

~~~csharp
Loc.Format("^HERO_POINTS_LEFT", ("count", 3));
Loc.Format("^SAVE_LOADED", ("name", world.Name), ("seconds", 1.25f));
Text.Set(label, "^HERO_POINTS_LEFT", ("count", left));
Loc.Plural("^SCENARIO_COUNT", scenarioCount);
~~~

Named and positional arguments share the same template. Numeric formats include `N2`, `P0`, and `0.0`. Unrecognized formats and missing arguments leave their tokens in the text. Enable `WarnUnknownTokens` for diagnostics. Use `{{` and `}}` for literal braces. The language header can specify `plural=`, and projects can register custom rules through `PluralRules.Register`.

Views translate their trees when they mount and rebuild the localized text when the language changes. Controllers expose `Text` and `OnLanguageChanged()`. Outside an AppCore view, own and dispose a `LocBinder`. An `ILocTextProcessor` can prepare subscriptions once per translation and rebuild live values when data changes. `ILocalizedElement` lets a composite element update some of its own text.

- **Passes.** Add an `ILocPass` with `Loc.AddPass(id, pass, stage, owner, source)`. `Pattern` runs before argument substitution and caches its result. `Text` runs on the rendered value. `Wants` declares the dependencies of a template. Use `Loc.RefreshPass(id, dependency)` to update affected strings and `Loc.Escape` for project or mod data inserted at the pattern stage.
- **Resolvers.** `Loc.AddResolver` supplies values for keys still missing after language fallbacks. Misses are cached. Use `Loc.RefreshResolvers()` when the source catalog changes.
- **Layers.** `Loc.AddLayer`, `AddLayerFromText`, and `AddLayerFromFile` apply patches in insertion order. Later layers take precedence. Use unique IDs, with `appcore` and `base` reserved. Mod sources are subject to key and markup restrictions. Group changes inside `Loc.Batch()` to rebuild once.
- **Diagnostics.** `Loc.History(key, lang)` records overwrites, rejections, and fallbacks when tracing is enabled. AppDeck exposes `loc.lang`, `loc.where`, `loc.history`, `loc.missing`, `loc.layers`, `loc.passes`, and `loc.reload`. Build checks compare code and UXML keys with the base catalog and installed packages.
- **Startup.** Call `Loc.OverrideEnabled(false)` before first use to disable localization for a run. The settings offer `DisableInBatchMode`. The localization cache is main-thread only.

### Module packages

Layer resolution runs from `appcore` to `base`, then module packages, then explicit layers added with `AddLayer`.

`LocPackageCatalog` discovers editor packages through **Package Masks** and **Package Excludes**. A project can provide `ILocPackageProvider` to control discovery and ordering. The editor uses the combined catalog for generated keys, build validation, font baking, and Nexus.

In **Auto** mode, AppCore bakes the package list into settings. Assets are stored as references, while files in `StreamingAssets` are read by path on platforms with file access. Use **Project** loading for packs that your own loader resolves, including `StreamingAssets` packs on Android and WebGL.

~~~csharp
var packages = new List<LocPackage>();
foreach (var pack in packsInLoadOrder)
    packages.Add(LocPackage.FromFile("pack:" + pack.Id, pack.LocPath, pack.IsMod ? LocSource.Mod : LocSource.Project));

Loc.SetPackages(this, packages);
~~~

`SetPackages` updates one owner's group in a single rebuild. Later packages in a list take precedence. Passing an empty list keeps the group's place. `ClearPackages(owner)` removes the group and releases that place. `LocPackage.FromFile` and `FromText` default to lenient parsing, and `Loc.Reload` reloads file-backed packages. An auto-loaded package with a conflicting ID is skipped with a warning.

`LocWorkspace` provides a merged editor view. Edits target the source file or a writable override, and `Save` detects files changed on disk since loading. `LocUsages` indexes caret keys, `L.X` constants, and project patterns with a named `key` group. `PlanRename` and `ApplyRename` preserve UTF-8 BOMs and line endings. `LocUsageIndex` reports used, unknown, and unused keys and marks cancelled scans as incomplete. Use `[LocKey]` or `LocKeyField` to pick keys by text or ID in editor fields.

## Editor tools and Nexus CLI

The [AppViewTools](../Editor/Tools/AppViewTools.cs) and `AppNavigation` APIs expose the same operations as the App inspectors and the Nexus App page. With that page deployed and its CLI enabled, use commands such as:

~~~sh
nexus app.views
nexus app.create page main_menu --controller --default
nexus app.create popup shop --controller
nexus app.create fragment hud --in game --host hud-slot
nexus app.page.set settings --back previous --cursor unlock
nexus app.generate
nexus app.validate
nexus app.runner
nexus app.deck --list
~~~

Commands that generate C# wait for compilation. New controllers attach after domain reload. Pass `--save` or run `nexus save` to save scene changes. Use `nexus help` in the target project for the available options.

## Sound

`Exerussus.AppCore.Audio` provides the sound catalog at `Assets/App/Settings/SoundSettings.asset`. The Nexus App sound tab manages keys such as `UI.Effects.Click`, defaults, variants, volume, pitch, cooldowns, and mixer groups. Generated sound IDs live in `Assets/App/Generated/AppSounds.cs`. Use `AppSound.Play(id)` for an ID or `AppSound.Get(key)` for a reusable handle. Volume and mute controls apply to active voices. `Reload()` preserves the master volume.

## AppDeck

`Exerussus.AppCore.Deck` provides an overlay console, action panel, and metrics. Configure activation in **Exerussus → App → AppDeck Settings** with `Off`, `DevelopmentBuilds`, or `Always`. The settings asset is stored under `Assets/App/Settings` and included in Preloaded Assets.

- Use the grave-accent key to toggle the window, Shift plus that key to switch layouts, and Esc to close suggestions or the window.
- `AppDeck.BlocksInput`, `IsTyping`, and `OpenChanged` help coordinate game input. Projects provide their own target selection with `SetTarget` and `RegisterTargetResolver`.
- The console's copy action exports entries matching filters and search, including timestamps and available stacks. Use `log.copy [all|errors]`, `AppDeck.CopyLog()`, or `AppDeck.ExportLog()`. WebGL copies to the browser clipboard.
- Named arguments follow positional ones, Python-style: `give sword count=3`, `say text="a b; c"`. A positional argument after a named one, or the same argument twice, is an error; a word with `=` whose name matches no argument stays a plain value.
- Register at `BeforeSceneLoad` or later. `Execute` and `ExecuteCaptured` run on the main thread. A trailing argument entirely in quotes is unwrapped.

~~~csharp
AppDeck.Command("select")
    .Summary("Select an item")
    .Args("item:string@item")
    .AsAction("Select item", "items")
    .Run(ctx => SelectItem(ctx.GetString("item")))
    .Register(owner);

AppDeck.RegisterSuggestions("item", itemIds, owner);
var selected = AppDeck.AddCounter("ui.selections", "UI", track: true, owner: owner);
AppDeck.Count(selected);
AppDeck.UnregisterAll(owner);
~~~

## Probes

A probe is a switchable debug mode: verbose logs, drawing, a mock behind an interface, a bot driving the local hero, world metrics. Probes are toggled only with the `probe` console command. A disabled probe costs nothing: no tick, subscriptions, swaps, or buffers.

- **Contract.** `IProbe`: `Id` (`combat.hits`), `Purpose` (one line), `Signature` (command syntax), `Enable(CommandContext args)` and `Disable()`. Per-frame work goes through `IProbeTick.Tick()` (LateUpdate) only while enabled. `ProbeBase` covers probes without arguments.
- **Assembly.** Keep probes in `<Game>.Probes` with `defineConstraints: UNITY_EDITOR || DEVELOPMENT_BUILD || APPCORE_PROBES`. Types marked `[Probe]` or `[Probe("battle")]` are discovered once at startup and created with a parameterless constructor.
- **Scopes.** The game marks where it is with `Probes.Enter("battle", owner)` and `Probes.Exit(owner)`. A scoped probe exists only while its scope is open; closing the scope disables it. `Probes.Register(probe, owner, scope)` and `Probes.Unregister(owner)` handle one-off probes. These calls and `ProbePoint<T>.Emit` are `[Conditional]` on the same symbols, so release builds drop them.
- **Memory.** Enabled probes and their arguments are remembered and re-enabled when the scope opens again, within a run and, in the editor and development builds, across runs.
- **Probe points.** `ProbePoint<T>.Emit(in value)` publishes data the game does not otherwise expose. Without listeners it is a null check. Probes call `Listen` in `Enable` and `Unlisten` in `Disable`.
- **Network tick.** Set `Probes.TickSource` to add the tick to PRB frame lines.

~~~
probe                      list: on / off / wait (scope closed, remembered) / - (scope closed)
probe combat.hits          toggle
probe combat.hits on|off
probe ai.bot me aggr=0.7   enable with arguments (restarts if enabled)
probe combat.*             mask (on|off explicitly)
probe off                  disable everything and forget
probe dump | probe copy    file path (or records into the console) | records to the clipboard
~~~

### PRB probe records

Probes write only through `ProbeLog`: a record schema once, then values.

- **Location.** Editor: `Probes/` at the project root next to `Assets`; AppCore creates it with a `*` `.gitignore` once the project has probes. Builds: `Probes/` next to the executable (next to the `.app` on macOS) when writable, otherwise `persistentDataPath/Probes`. WebGL keeps records in memory (`ProbeLog.MemoryLimit`) and prints them to the console on `probe dump` and when the last probe turns off.
- **File.** One per run, `<yyyyMMdd-HHmmss>.prb`, opened on the first row and written in chunks by a background thread.
- **Format.** `#prb 1 …` header; `@<tag> <probe>:<record> <col> <col.2>` schema (`.n` is decimal places); `>Δframes Δms [Δtick]` frame line only when a new frame writes, `>=` for an absolute frame; `$n=text` dictionary; rows `<tag> v v v` with `1`/`0`, `-` for missing, `\s` for a space; `! text` for free lines.
- **Writing.** `ProbeLog.Define(probe, "hit", "src dst dmg.2 crit")` returns a `ProbeRecord`; `record.Row().Int(..).Float(..).Bool(..).Text(..).Sym(..).Missing().End()` writes without allocations (except the first `Sym` of a string).
- **Reading.** `PrbFile.Load(path)` or `Parse(text)` restores absolute frame, ms, and tick; `ResolveTags`, `Select(tags, where, tail)`, `ToPrb`, `ToJson`, `ToCsv`, and `Stats` filter and convert. Agents use `nexus probe.read [last|<file>] [--tag hit] [--where dst=12] [--tail 200] [--stats] [--json|--csv]`.

## Analytics

`Exerussus.AppCore.Analytics` records events, queues packets, and delivers them to the project's `IAnalyticsAdapter`. The project supplies the endpoint, authentication, and transport.

### Enablement and consent

New settings disable the module and collection by default. Use **Nexus → App → Analytics** to enable the module. `AppAnalytics.SetCollecting(bool)` sets player consent, persists it in PlayerPrefs, and can be called before the module starts. `discardQueueOnDisable` controls whether opting out discards queued packets. Disabled analytics exits before allocating buffers.

### Events and profiles

The analytics catalog generates `Assets/App/Generated/AppEvents.cs`. Use the typed event APIs and group events into runs as needed.

~~~csharp
AppEvents.Game.Run.Start.Raise(scenarioId);
AppAnalytics.BeginRun(scenarioId);
AppAnalytics.SetGameClock(() => api.CurrentGameTime);
AppAnalytics.SetProperty("ab", "B");
AppAnalytics.EndRun("Win");
~~~

Properties appear under `p.*` in packet headers. The module accepts up to 16 properties, names up to 32 characters, values up to 128 characters, and 1,024 characters in total. Assign `null` to remove one.

By default the player profile ID is a generated `player_<guid>` in PlayerPrefs. Use `NewProfile()` to replace it or `SetProfileId(id)` to supply an application ID. IDs must be 1–64 printable characters without quotes or backslashes. A profile change closes the current packet and records `app.profile.new` under the old ID.

### Packets and adapters

An `AnalyticsPacket` has a stable `Id`, UTF-8 JSON Lines `Content`, `EventCount`, and `Attempt`. A header records profile, session, run, build, platform, schema, and properties. The remaining lines contain events. `EventCount = -1` indicates a packet restored from disk. Receivers should deduplicate by `Id` because an unacknowledged packet can be delivered again.

~~~csharp
public interface IAnalyticsAdapter
{
    void Deliver(AnalyticsPacket packet);
    void OnFlush(AnalyticsFlushReason reason);
}

AppAnalytics.SetAdapter(new MyAdapter());
~~~

Respond once to each delivery through `AppAnalytics.Complete(id)` or `Fail(id, retryAfterSeconds)`, on the main thread. Use the attempt-aware failure overload with `packet.Attempt` to discard failures from an earlier delivery. On lease expiry the module queues the packet again. `maxInFlight` limits normal concurrent delivery. `RetryNow()` bypasses the retry delay for waiting packets when connectivity returns.

On pause and quit, the module delivers all closed packets before `OnFlush`. On WebGL, hiding the page triggers pause via `visibilitychange`. With **Explicitly Thrown Exceptions Only**, guard input and array accesses in adapters, game clocks, and custom stores. Implicit exceptions can terminate the page.

### Queue, memory, and reports

The packet buffer is allocated on the first event and stays within `maxPacketKilobytes` (4–512 KB). Lean mode uses memory only and is always enabled on WebGL. On other platforms, the full mode can persist the queue with `maxQueuedPackets` and `maxQueuedKilobytes`. Persistent limits use UTF-8 bytes. Excess packets are dropped from the oldest end, and storage errors fall back to memory. The built-in file store writes in order in the background, and shutdown can wait up to three seconds for pending writes.

In the editor or a development build, an unconfigured adapter can export to `persistentDataPath/AppAnalytics/Export`. Report views are configured in `Assets/App/Settings/Editor/AnalyticsReport.json` and available through **Nexus → App → Analytics** or `nexus analytics.*`. When updating both packages, update Nexus first or update them together if the App page requires a newer AppCore version. Restore and apply the App page after a Nexus update.

## Editor tests

1. Install Unity Test Framework in the consuming project.
2. Add the package name to the top-level `testables` array in the project's `Packages/manifest.json`. Keep any other packages already present in the array.
3. Open **Test Runner**, select **Edit Mode**, and run the `Exerussus.AppCore.Tests` assembly.

Add the following property to the existing manifest:

~~~json
{
  "testables": [
    "com.exerussus.app-core"
  ]
}
~~~

The [test suite](../Tests/Editor) covers page history, view lifetime, localization, analytics, and sound.
