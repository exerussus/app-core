# AppCore changelog

[English README](../README.md) | [Русская версия](../CHANGELOG.md)

AppCore release notes, from the latest version to the earliest. See the [English reference](./reference.en.md) for current usage.

## [7.6.0]

A review of arbitrary areas of the package: analytics reports, builds and uploads, view tools, localization, the console and probes, and the UI kit. Restore and apply the App page after updating.

### Please note

- **Analytics reports will show different numbers.** Different players on one device used to be merged, sessions with a wrong device clock stretched the period, and shares inside groups were counted from the wrong units. Rebuild old reports.
- `.Elements.cs` files of all controllers are rewritten once (the class no longer repeats `public`).
- A build now stops when `NavTargets`, `AppEvents`, or `AppSounds` differ from the registry or catalog (`app.generate`), or when platforms have an unverified factory or registry. An S3 upload in sync mode stops when another profile uploads a folder to the same path.
- Files git does not know make a build dirty. The version must be exactly X.Y.Z.
- In the console, `GetInt` with a number outside `int`, `1,000`, `NaN`, and infinity are command errors; `$word` goes to resolvers and only `$` is the selected target; only `\"` and `\\` are escapes inside quotes.
- `{{` and `}}` without arguments show as single braces, and `Loc.Get` returns them that way. Your own substitution needs the pattern: `string.Format(Loc.Pattern("^KEY"), …)`; `decorate` in `Text.Set` still receives the pattern.
- A mod no longer changes `plural=` and `fallback=` of a game language, even when the game's header does not state them.
- The sound exchange file is version 2; an older file is still read, but it does not offer to remove clips.

### Added

- Reports: `@prop['ab-test']` for properties with any name, `ver(@build)` to compare versions, and warnings about unknown fields, dates, and misplaced shares.
- Build steps: `BuildStepAttribute.Order` with a warning when an archive or upload comes before the files it should contain, and `BuildStepContext.OnFinished` for cleanup after any build, failed ones included.
- Dotted iOS build numbers (`1.2.17`); a personal path to `ph`.
- Keys in the UI kit: `ConfirmRequest(LocKey, …)`, `TooltipService.Show(…, LocKey)`, and `FloatingTextService.Spawn(…, LocKey)`.
- `Loc.Pattern(key)` returns a translation as written, for your own substitution.
- Drafts of the Localization, Analytics, Sounds, and Ids tabs are kept when the window closes; Undo in the Sounds and Analytics tabs.
- PRB: `PrbFile.Truncated`. An error in the log and in `app.validate` when the runner has no Panel Settings.
- `.loc` warnings: a missing base value for plural forms, `#` or an empty line among continuation lines, a package of another platform in a build, and rejected mod edits.
- Tests `DeckArgumentLimitsTests`, `DeckProbeStateTests`, `BuildToolsTests`, and `LocFormsTests`.

### Fixed

- **Reports:** joining players across ID changes, packet lines torn by an export, day and hour boundaries, funnels and retention, a filter that excluded its own denominator, event and share comparison, anonymizing inside values, and small numbers lost in exports.
- **Builds:** Android signing no longer stays in Project Settings, passwords do not appear in the process list, the Android step does not overwrite the iOS number, and the BuildInfo stamp is reverted in batch mode too; argument quoting for git, ph, and S3 on macOS and Linux. PlayFlow and Unity Play survive a one-off network failure and do not create a second game.
- **View tools:** IDs that collide by type name or with a reserved word; a repeated `app.create fragment` keeps `unmountOnHide`; `app.delete` leaves a folder that differs only in case; screen controllers with an intermediate base class; nested and non-partial controller classes.
- **Sounds, events, texts:** an exchange file no longer deletes clips it did not know about; an import into a read-only catalog is refused before anything is written; an interrupted import does not leave half the files; all characters missing from the fonts are named at once.
- **Localization:** untranslated plurals use the rule of their own language; a mod patch does not change a language header; a mod package stays a mod in Auto mode; a file that is not UTF-8 is not overwritten; usages of `^ITEM_` + id are found in interpolated strings too; the language choice is written to disk at once, and a failed write does not cancel it; keys made on the fly do not pile up for the whole session; texts of a fragment on a hidden page are not rebuilt.
- **Navigation:** a callback that throws on another thread no longer leaves the loading screen up forever.
- **Analytics:** the result of a run is no longer lost on restart when a service removes the adapter in `Destroy`.
- **UI kit:** a drag starts even when one fast move leaves the element, and a second finger does not take it over; a second finger does not turn a completed hold into a click; a tooltip does not flash in its old place and shows even when its text changes every frame; floating text does not stay enlarged or vanish after a hitch; `UiRing` returns to its defaults; a dashed line with a negative gap does not hang the repaint.
- **AppDeck:** Enter on form buttons ran the command an extra time; confirming one button disarmed another with the same title; `ExportLog`, `CopyLog`, and `ClearLog` see entries of the current frame; the console is not empty after Live Reload; Tab with values containing spaces and at a low frame rate; a form can leave an optional bool unset; large counters keep all digits; a PlayerPrefs failure does not abort a command.
- **Probes:** a refusal or a typo neither clears the memory nor stops a running probe; a throw in `Tick` after the scope closed does not break the count; arguments named `id` and `args` work. PRB: rows written on quit go to the same file, a disk failure switches to memory, and large numbers, a lost tick, and the `dropped` count are correct.

## [7.5.1]

### Fixed

- The App page did not compile after Restore + Apply: the Save button on the Analytics tab (CS0407). App page 5.2.1.

## [7.5.0]

Navigation, popups, and screens survive failures in project code: a callback that throws, is cancelled, or hangs no longer leaves the application locked under the loading screen, on an empty screen, or under a popup outside the stack.

### Added

- Limits for view callbacks: `hookTimeoutSeconds` (15 s, leaving pages and popups) and `enterTimeoutSeconds` (120 s, entering under the loading screen, where a restart is offered instead of aborting). `AppRunner.InterruptTransition()`.
- Popup queue: requests made while a popup opens or closes run in order instead of being lost.
- `AppRunner.AddBackHandler` / `RemoveBackHandler`, `AppPopupController.ClosesOnBack`.
- `AppRunner.ClosePopup(id)` closes a specific popup anywhere in the stack or queue. `AppRunner.SetCursor` sets the cursor the application wants (honoured while the console is open).
- A last resort against endless loading: a loading screen that stays without movement longer than `enterTimeoutSeconds`, whoever holds it (a boot service, a forgotten `RaiseCover`), gets the critical screen with Restart on top.
- `ConfirmService.Cancel(handle)`; the confirm dialog is modal for the keyboard and gamepad and answers to Back.
- Sound: a setting to keep playing while the listener is paused.
- Tests `AppRunnerResilienceTests`, `AppSignalsTests`, `DeckCommandRegistryTests`.

### Changed

- `OnPageChanged`, `OnPagePostChanged`, `OnPopupOpened`, and `OnPopupClosed` fire after a failed callback too. `ShowFragment` logs a failed callback instead of throwing.
- An `OperationCanceledException` from project code during boot fails the step with the critical screen instead of an endless loading screen.
- Back does nothing under the loading and critical screens and closes the error screen; keyboard and gamepad input does not pass below them.
- Hardware Back does not close a popup until the application is ready (`ClosesOnBack`).
- Translating labels no longer sends `ChangeEvent`; buttons and fields behave as before.
- `SetForceScreen(false)` from an entering page releases the screen at once.
- The critical screen returns if a custom `onReboot` throws.
- The confirm dialog ignores answers within 0.25 s of opening and frees a cursor locked by the page.
- A stuck page entry no longer rejects navigation forever: after `hookTimeoutSeconds` it gives way to the requested page.
- A held loading screen is released if the page it was raised for fails to enter or build, and if the callback that raised it throws or hangs. `SetForceScreen(true)` after a boot gate popup returns the screen to boot.
- A custom `onReboot` that navigates away also releases the hold raised by the failed load.
- A `Halted` boot whose popup or error was closed shows the critical screen with the reason instead of a blank frame.
- `LocBinder.Set(literal, decorate)` with the same delegate and text is not rebuilt, as with keys: pass a new delegate when a decoration depends on its own state.
- Neither `HideCritical()` nor a custom `onReboot` removes the critical screen of a failed boot.
- `SetLoadingProgress` extends limits only with a new value; it extends the boot step limit too.
- `CloseActivePopup` from code follows the queue: when the top popup is already closing, the next one closes too. The second press of a double click and Back do not close the neighbour.
- Keyboard and gamepad do not press what an open popup covers; focus returns after a popup and a confirm dialog. Back and the keyboard do nothing under a fading loading screen. Back closes an open field dropdown instead of the popup.
- `SwitchToPage` from `OnPageChanged` runs instead of being rejected; repeating the page that is entering does not interrupt it.
- The System start language knows every Unity language code; pt finds pt-BR, zh-TW finds zh.
- Drag and hold work on the button itself and give no click afterwards.
- `LocBinder.Set` with arguments does nothing for the same values on strings without a key too.
- On mobile, losing focus (keyboard, notification shade) no longer mutes sound; while the listener is paused, new sounds are skipped instead of piling up. An application restart clears `AppSound.Muted`.
- Analytics: `app.session.start` is written once writing becomes possible (consent, adapter); repeated delivery when going to background is limited to `maxInFlight`.

### Fixed

- A popup opened and closed before controllers existed stayed without its controller forever; an exception in a blur handler broke the loading screen halfway; error and critical screens with a failed controller had no buttons; limits of hung popups added up to minutes; `InterruptTransition` could lock navigation; a confirm dialog opened by Back was closed by the same press.
- Hold and drag are cancelled when a screen, dialog, or popup covers the element or it is hidden; a drag gives no click.
- A popup whose `OnHide` or `OnDeactivate` threw stayed above the page outside the stack; navigation from a callback of the entering page was lost; an endless await in a service or page locked input; pages redirecting to each other froze the frame.
- A broken page or screen layout no longer leaves an empty screen.
- Localization: keys that refer to each other through passes and resolvers neither overflow the stack nor freeze the frame; one failing text does not affect the others; composed strings do not grow without a limit; key access from other threads is safe. A resolver that asks `Loc` itself does not crash the application; a layer loaded from a resolver is visible at once; a literal with arguments is not parsed on every value change; a tab kept outside the tree for long returns in the current language.
- AppDeck: cursor of a page changed while the console was open; a failing tab or `OpenChanged` subscriber does not leave the game without input; an open dropdown does not stay above the game; a scroll gesture does not press an action, and lists scroll by touch; registering hundreds of commands is no longer cubic. A button does not run another command when the registry changes under the finger; a gap in the middle of a form works; probe records in memory keep their frame time and dictionary.
- Signals: disposing a subscription removes that subscription, not the first one with the same method; signals after a cut circle are delivered.
- Analytics: `SetStore` with a failing store does not erase the queue; a player's refusal is saved even after a module fault; a temporary disk error does not disable the store. A refusal equal to the default is saved too; delivered packets are deleted from disk even after a write failure; damaged queue files are removed; a new adapter gets the packets of the previous one at once.
- Editor: an unreadable registry or catalog (merge conflict) and `build-config.json` are not overwritten with empty ones; an expired upload is a step error; cancelling a deferred build releases `app.build.wait`; a localization key that is a C# keyword compiles; saving tables is all or nothing. Save on closing the App page keeps it open if saving failed; a copy of unsaved edits before a recompile goes to `Library/AppCoreDrafts`; S3 upload in sync mode requires a non-empty version folder; a named table column does not break `.Elements.cs`; renaming a key does not take another key's constant; a sound file that is not imported is not moved to the trash; the Back class does not depend on project affixes. App page 5.2.0.

## [7.4.0]

### Added

- Build post-step **Publish to proto-host** (`proto-host-site`): a WebGL build goes out as a proto-host site through `ph site publish`. Only changed files are sent, and the release switches at once. Settings: server (a `ph` profile), site, timeout, open the site in the browser. There are no keys in it; only `ph` knows the sign-in. An interrupted publish leaves the site as it was.

## [7.3.0]

### Added

- UI platforms: desktop and phone with their own views. A platform is a name and a code assembly in `NavigationSettings`; every view has a Platform column, empty means common. A project without platforms works as before, and its generated files are unchanged.
- Ids of platform views live in `NavTargets<Platform>` inside the platform assembly (`NavTargets.<Platform>.cs` next to its asmdef), so code of another platform cannot name them.
- The runner's `platform` field: views of other platforms are not created and cannot be found by name or id; the start page is the first visible page, its own or a common one. `AppRunner.Platform`.
- Builds: views of platforms whose assemblies are not in the build lose their layout for the duration of the build, and their styles and images go with it; the registry is then restored byte for byte (`PlatformBuild`). A violation of the split, a runner without a platform, or a registry that differs from the files stops the build.
- "Platform required": no common views, exactly one platform per build.
- `app.validate` reports a platform assembly without Define Constraints, platform assemblies that reference each other, a controller outside its assembly, layout links (nested templates included), Back targets and fragment owners that cross platforms, and foreign styles, images, and element types.
- Commands `app.platforms`, `app.platform.define|remove|require|set`, `app.runner.platform`, and `app.create --platform`. The asmref in the view folder is added and removed automatically. App page 5.1.0.

## [7.2.0]

### Added

- `AppRunner.RaiseCover()` puts the loading screen up at once (no show delay) and returns when it covers the frame; `ReleaseCover()` takes it down. For swapping what a page shows (a world change inside the game page): cover, load, release.

## [7.1.0]

### Added

- Controllers in other assemblies. The generator groups view and screen controllers by the assembly of their files (`CompilationPipeline.GetAssemblyNameFromScriptPath`, asmrefs included): the assembly of the `Generated` folder goes into the main factory as before, and every other assembly gets its own `AppControllers.<Assembly>.cs` next to its first controller. Previously a controller in an assembly that itself references the App assembly (an asmref under a define) caused CS0234 in the generated factory.
- `AppControllers.Add` registers an assembly factory that is asked after the main one; registering the same type again replaces the entry. `Register` still sets the main factory.
- If an assembly is not in the build, neither is its factory, and the view works without a controller.
- Generation deletes factories of assemblies that no longer have controllers; `app.validate` and the "generated code matches the registry" check cover every factory file.

## [7.0.1]

### Changed

- AppCore developer tools (probes, the post-restart leak report, thread checks, warnings) compile under AppCore's own `APPCORE_DEV` symbol instead of `DEVELOPMENT_BUILD`, which Unity 7000 removed, so that code no longer compiled into development builds. The tools are always present in the editor; the App page Build tab adds the symbol to a build (profile setting «Инструменты AppCore»: with Development, always, never), and builds made outside it use the Unity build profile's Scripting Defines. Project probe assemblies use `UNITY_EDITOR || APPCORE_DEV || APPCORE_PROBES`.
- The "development builds" modes (AppDeck, the version overlay, localization tracing, critical screen details, analytics file export) follow `AppCoreDev.IsDevBuild`: the `APPCORE_DEV` symbol or a player built with the Development checkbox.
- App page 5.0.2.

### Fixed

- Build warnings: probe discovery uses `CurrentAssemblies.GetLoadedAssemblies` instead of `AppDomain.GetAssemblies` (UAC0005); unused fields `AppAnalytics._defaultAdapter` and `AppSound._warned` outside developer code (CS0414).
- Unity statics analyzer warnings (UAL0010, UAL0013) when entering Play mode without domain reload: types with static members are marked `[NoAutoStaticsCleanup]`, since AppCore resets its own state on `SubsystemRegistration`. The App page is deployed into the project, so its warnings showed up everywhere.

## [7.0.0]

7.0 is a breaking release. See [Migrating from 6.x](./migration-7.0.en.md).

### Changed (breaking)

- The minimum Unity version is 6000.7.
- Views and screens are rows of the `NavigationSettings.asset` registry, not scene objects: the `AppPage`, `AppPopup`, `AppFragment`, `AppScreen`, `LoadingScreen`, `ErrorScreen`, and `CriticalScreen` components are gone. The scene holds one `AppRunner`; the start page is the first one in the registry.
- Controllers are plain `sealed partial` classes, not MonoBehaviours, created by the generated factory `Assets/App/Generated/AppControllers.cs`. The `Page`, `Popup`, and `Fragment` members are replaced by `Id` and `Runner`.
- `PageId`, `PopupId`, and `FragmentId` hold a dense index (`Index`) instead of a hash: `Id`, `FromRaw`, and the string constructor are gone; look up strings with `TryFindPage`, `TryFindPopup`, `TryFindFragment`. `CurrentPage` is a `PageId`.
- `AppBootstrapper`, `InputAdapter`, and `AppServiceRegistry` are plain abstract classes in `[SerializeReference]` runner fields. `IAppView` is replaced by `in AppViewInfo` in `IAppManipulatorBuilder`.
- Screens are controlled through the runner: `ShowError`, `ShowCritical(message, canReboot, onReboot)` and `ShowCritical(message, exception)`, `SetLoadingProgress`, `IsLoadingScreenVisible`. `ErrorScreen` and `CriticalScreen` are no longer in DI.
- `L.X` constants are `LocKey` with an implicit conversion to string; constant contexts (`case`, attributes, `const`) need the literal `"^X"`.
- `LocBinding` is a `readonly struct` handle (same members plus `IsValid`).
- `RestartBoot()` is a short form of `Restart(RestartReason.User)` instead of a scene reload. The 1 s pause on transitions with a screen is gone; the screen stays for the registry's minimum visible time.

### Added

- Standard loading, error, and critical screens in the package (`Runtime/Screens/Defaults`), a name contract (`ScreenNames`), replacement by path under `Assets/App/Screens/<Kind>/`, show delay and minimum visible time, a progress ring. `nexus app.screen.set`, `app.screen.scaffold`, `app.views screen`.
- Application restart: `Runner.Restart(reason, message, carry)`, `RestartReason`, `RestartInfo`, `LastRestart`, `AppCarryOver` (in DI), `OnRestarting`, `IAppGlobalReset`, `IgnoreOnRestart`, and a leak check in the editor and development builds. `nexus app.restart` and the AppDeck `restart` command.
- Class-based actions on any layout element, not only buttons: a dimmer (Back fires only on a click on the dimmer itself) or a card; a control keeps the click. A button runs its action from its own `clicked`, as in 6.x, and is checked against every action class in the project.
- Runner: `Back()`, `TopPopup`, `IsShown`, `GetBackAction`, `GetCursorMode`, `GetViewId`, `GetRoot`, `TryGetController`, `LayerCount`/`LayerAt`/`GetLayer`, `IsRestarting`, `HideCritical()`.
- `LoadingScreenController.OnInterrupted`: a show or hide was superseded by a new transition.
- `LocBinding` implements `IEquatable<LocBinding>`.
- A layer stack (`AppLayerOrder`, `AppLayer`, `EnsureLayer`), `Bleed`, `nexus ui.layers`.
- The `Exerussus.AppCore.UI` kit: toasts, confirm, tooltips, floating text, holds, drag, tabs, `UiFx`; `UiRing` and `UiShapes` live in the core. `nexus ui.scaffold`.
- `IAppServiceTick` ticks from service registration in any boot state. `IViewTick` ticks visible views.
- `AppSignals.Id(string)` and `SignalId` overloads.
- Validator: generated files against the registry, layout zones, the screen name contract, action columns against the layout, `IAppValidatorCheck`.
- `AppRunner` wakes before scene objects (`DefaultExecutionOrder(-10000)`).

### Improved

- Boot steps run back to back in one frame (152 → 4 ms on the test project), mounting walks the tree once and delegates actions to the view root (binding overhead −60…87%), runner events and signals do not allocate.
- Localization: interned keys, allocation-free language changes after the first round, hidden views rebuild when shown, flat `LocBinder` bindings (1.7 to 5 times less mount garbage), `Loc.Get` by string through a reference cache.

### Removed

- View inspectors, `ViewBinding`, `SceneReload`, `NavigationLink`, `ViewText`, `Exerussus/App/Migrate to 4.0`, `--no-scene` in the CLI, and `AppCorePaths.LoadingScreenPath` (the loading screen is a registry screen).

### Added: App page and build

- The Nexus App page now ships in the package: `Editor/NexusPlugins/app` (app plugin 5.0.1) with the root marker `Editor/NexusPlugins/nexus-plugins.json`. The page and the runtime always share one version, and the "update Nexus first, then AppCore" rule no longer applies. Nexus 2.0.0-pre.19 and later finds the root when packages change; on older versions use Manage → «Найти корни плагинов», then Restore + Apply for App. The page copy deployed in a project goes stale when AppCore updates and may not compile against the new runtime, so restore and apply the App page after every package update; the plugin version is bumped with every page change, and Nexus reports the mismatch.
- Build pre-step **Android: build number and signing** (`android-signing`): versionCode +1 in every carrier, plus the keystore, alias, and passwords from the personal `UserSettings/…/android-signing.json`. Its settings pick, create (a popup: PKCS12, RSA 2048, `keytool` from Unity's JDK), and check the key. Other platforms skip it.
- Public `VersionBumper` in `Exerussus.AppCore.Editor.Build`, moved from the App page: version X.Y.Z and build numbers in every carrier. Adds `IncrementAndroidCode()`, `Differences()`, and `BuildNumbersMode.IncrementAndroid`; write results carry the build numbers and an `InSync` flag.
- `nexus app.version` prints build numbers and accepts `--sync` and `--build-numbers` / `--no-build-numbers`. After writing, it re-reads the carriers and exits with 1 if they still differ.

### Fixed

- Carriers drifted apart and the align button had to be pressed again and again: a profile without an iOS buildNumber had no `iPhone` entry, the write skipped it silently, and the carrier never matched. The entry is now added. Writes also go through the static `PlayerSettings` for the active settings and are verified by re-reading, with one retry.

## [6.4.0]

### Added

- Probes: switchable debug modes driven by the `probe` command (list, toggle, masks, arguments, `off`, `dump`, `copy`). Adds `IProbe`, `IProbeTick`, `ProbeBase`, `[Probe(scope)]` discovery, `Probes.Enter/Exit` scopes, `Probes.Register/Unregister`, remembered state, and `ProbePoint<T>`. Game-side calls are `[Conditional]` on UNITY_EDITOR, DEVELOPMENT_BUILD, and APPCORE_PROBES. Disabled probes cost nothing.
- PRB, a compact record format for probes: `ProbeLog.Define`, allocation-free rows, one file per run in `Probes/` (project root with `.gitignore` in the editor, next to the executable or in `persistentDataPath` in builds), and in-memory records printed to the console on WebGL. `PrbFile` reads, filters, and converts to PRB, JSON, or CSV.
- AppDeck: named `name=value` arguments after positional ones; `name="a b"` keeps spaces.

## [6.3.1]

### Added

- AppDeck can copy the filtered console log or a single entry. Exported logs include build information, timestamps, repeat counts, and available warning and error stacks.
- Added `log.copy [all|errors]`, `AppDeck.ExportLog(problemsOnly)`, and `AppDeck.CopyLog(problemsOnly)`. WebGL uses the browser clipboard.

### Fixed

- Console toolbar buttons now use text labels that render with the configured fonts. The search field shrinks on narrow screens.
- Copying the log includes every matching entry and its metadata.

## [6.3.0]

### Added

- Page, popup, and fragment controllers expose `Track(IDisposable)`, `MountToken`, and `OnUnmount()`. `AppRunner.LifetimeToken` covers the runner's lifetime.
- `LoadingScreen.Text` resolves caret-prefixed localization keys.
- Shared localization usage rules through `LocUsageIndex`, key normalization through `LocUsages.NormalizeKey`, and separate rename planning and application.
- `FileAnalyticsStore.WaitIdle` and an attempt-aware `AppAnalytics.Fail(id, attempt, retryAfter)` overload.

### Changed

- Built-in `APPCORE_*` keys are excluded from unused-key reports.
- AppDeck unwraps a fully quoted trailing argument.
- The analytics file store writes in order on a background thread. Shutdown can wait up to three seconds for pending writes. Persistent queue limits use UTF-8 bytes.

### Fixed

- Popup operations share the mount and unmount paths. Duplicate opens are handled by stack position, and page navigation waits for popup operations to finish.
- Back navigation consumes history when a transition starts. Startup and loading-screen timers use unscaled time and cancel on runner teardown.
- Event subscribers are isolated from each other's exceptions. The navigator releases its subscriptions, and navigation and screen-metrics state resets when Domain Reload is disabled.
- Loading screen visibility follows the latest show or hide request. Moving a fragment to another host deactivates its previous presentation.
- Navigation to a view without UXML keeps the current page and reports the error. Missing startup configuration shows the critical screen. Restart also works for scenes outside Build Settings.
- AppSound cleans up after Play Mode, retains the master volume across reloads, and honors focus-based pausing.
- Localization preserves package-owner ordering, ignores conflicting auto-loaded packages, and invalidates caches when passes change inside a batch.
- Localization usage scans report cancelled or unreadable files, distinguish whole YAML values and known prefixes, and skip C# comments and binary assets. Ambiguous identifiers are left alone during rename.
- Analytics replaces queue files atomically, bounds the disk queue before loading, and ignores late failures.
- AppDeck does not split an action form's quoted semicolon into a new command. Execution requires the main thread, and captured output resets between runs.

### Removed

- The internal AppRunner main-thread dispatcher and the unused `SwitchWithFakeLoading` method.

## [6.2.0]

- Added localization packages through `LocPackage`, `SetPackages`, `ClearPackages`, and `PackagesOf`. Package layers sit between the base table and explicit overrides. File-backed packages support reload.
- Added lenient parsing, package masks and exclusions, auto-loading or project-owned loading, and configurable usage patterns.
- Added `LocPackageCatalog` and `ILocPackageProvider`, the merged `LocWorkspace`, usage indexing and rename tools, and the `[LocKey]` editor picker.
- Generated keys, font checks, and build validation include module packages. Usage scans map `L.X` constants back to dotted keys.

## [6.1.1]

- Added `AppRunner.IsChangingPage` and a `CriticalQuit` callback for critical screens and boot fallback overlays.
- Fixed popup markup teardown, including popups without controllers. A new emergency overlay replaces the previous one.

## [6.1.0]

- Added editor APIs for creating, deleting, and inspecting views, generating controllers, configuring pages, and managing the runner and its scene objects.
- `AppNavigation` manages view IDs and generates the same navigation files as the Nexus App page.
- Added `AppDeck.ExecuteCaptured` and `AppDeck.ListCommands()`.

## [6.0.1]

- Documented analytics enablement, generated events, player profiles, packet formats, adapters, WebGL, memory limits, and the Nexus upgrade order.

## [6.0.0]

### Breaking changes

- New analytics settings disable the module and collection by default. Existing serialized settings keep their values.
- WebGL always uses the lean in-memory queue. Delivery now runs on a hidden component rather than a global player-loop hook.
- Waiting packets count toward queue limits. In-flight delivery is bounded separately. A storage error switches the module to memory.

### Added

- Added `SetProfileId(id)` and `RetryNow()`, WebGL adapter guidance, and analytics Edit Mode tests.

### Fixed

- Analytics handles storage failures and invalid settings safely, avoids redundant PlayerPrefs writes, and preserves the build hash in packet headers.
- Pause and quit deliver queued packets before the flush callback. WebGL reacts to page visibility. Browser listeners are removed on shutdown.
- File export uses an invariant date format. The runtime avoids relying on implicit exceptions in WebGL builds.

## [5.0.0]

### Breaking changes

- Analytics reports now use editor-only views in `Assets/App/Settings/Editor/AnalyticsReport.json`. The editor migrates the previous event-role settings when available.
- Run labels, outcomes, and the primary interval come from project configuration. Focus events were removed, while mobile and WebGL lifecycle handling still closes packets.

### Added

- Report views cover counts, intervals, funnels, breakdowns, distributions, outcomes, timelines, ratios, conversions, time series, activity, retention, progression, heatmaps, correlation, transitions, state, and resource flow.
- Views support bindings from event keys, filters, computed fields, dimensions, period comparison, export profiles, and shared catalog metadata.
- Added `AppAnalytics.SetProperty(name, value)` and precomputed aggregates and timeline data in HTML reports.

## [4.8.2]

- HTML reports track the main interval in the overview and per-tag tables. Added interval-duration and time-share cards, catalog labels, and more compact daily and funnel charts.

## [4.8.1]

- Fixed reading concatenated JSONL, decimal formatting for semicolon-delimited CSV, collisions with reserved CSV column names, and anonymization of profile fields.
- Fixed HTML sorting, malformed page links, and timeline rendering when game time is invalid.

## [4.8.0]

- Added editor analytics reports with event roles, named intervals, session and run summaries, funnels, profile anonymization, filtering, and packet and event deduplication.
- Added standalone HTML, CSV ZIP, JSON, and combined JSONL export. Run headers now include `runStart` for placement within a session.

## [4.7.1]

- Hardened analytics against adapter reentrancy, storage exceptions, invalid retry delays, oversized numeric values, and malformed JSON field names.
- Packet buffers allocate lazily. Startup enforces queue limits and clears temporary files. Play Mode shutdown cleans up even with Domain Reload disabled.
- Added WebGL page-visibility handling and corrected generated event naming, documentation, and catalog sorting.

## [4.7.0]

- Introduced the analytics module, typed event catalog, generated `AppEvents`, player profiles and consent, session and run APIs, and game-time tracking.
- Added JSONL packet delivery with disk persistence or lean memory mode, delivery leases, retries, and a project adapter interface.
- Added analytics and profile commands in AppDeck plus editor catalog validation and build integration.

## [4.6.0]

- Added the optional AppCore audio module with hierarchical sound keys, defaults, variants, pitch and volume controls, cooldowns, mixer groups, and pooled voices.
- Added generated sound IDs, clip conventions, catalog validation and preview tools, Nexus integration, and sound tests.

## [4.5.0]

- Added named formatting arguments and cached templates with a numeric format allowlist. Unknown tokens stay available to project processors. Generic overloads format numbers without boxing.
- Added `ILocPass` pattern and text stages, dependency refresh, missing-key resolvers, bare-key APIs, and startup or batch-mode localization overrides.
- AppDeck can list localization passes and resolved missing keys. Added localization Edit Mode tests.
- Missing positional arguments preserve just their own tokens. Caret-prefixed and bare keys use the same cache.

## [4.4.0]

- Added localization with the `.loc` format, editor importing, language and plural rules, fallbacks, and runtime patch layers with mod restrictions.
- Added localized UI bindings, live text processors, layer tracing, AppDeck inspection commands, generated keys, and build-time key checks.
- Font baking scans localization tables for required characters.

## [4.3.1]

- Fixed controller attachment for declarations such as `public sealed partial class`. An already compiled controller with generated fields can be attached without rewriting files.

## [4.3.0]

- Exposed the build-step contract so assemblies can contribute steps to the Nexus build pipeline.
- Added completed-step IDs and lookup of the last artifact by extension.

## [4.2.4]

- AppDeck console entry details scroll and allow text selection, so long output and stack traces are readable.

## [4.2.3]

- AppDeck settings are added to the active build profile's Preloaded Assets. Development builds report missing settings.

## [4.2.2]

- The version overlay, AppDeck controls, and pinned metrics now respect the safe area.

## [4.2.1]

- Added `AppDeck.PickAt(screenPosition)` for custom cursors and `HardwareCursorHidden` for projects that draw their own pointer.
- Fixed action-form target fields and suggestions, the initial target label, and a runtime cursor warning.

## [4.2.0]

- Added external argument insertion, project-defined target resolvers, and hit testing through `AppDeck.IsOverWindow`.
- Removed the built-in physics target picker and its settings. Projects own their target selection.

## [4.1.1]

- AppDeck writes its Preloaded Assets registration immediately.

## [4.1.0]

- Introduced AppDeck with Console, Actions, Metrics, and a pinned metrics HUD. The overlay offers drawer and full-screen modes.
- Added typed command signatures, suggestions, history, filtered logs, action forms, gauges, counters, and trends. Activation is controlled by `AppDeckSettings`.

## [4.0.0]

### Breaking changes

- Moved project configuration under `Assets/App` and standardized paths through `AppCorePaths`. Use **Exerussus → App → Migrate to 4.0** to migrate open scenes.
- View IDs now determine the object, controller, and UXML. A single UXML uses `FullLayer` and `SafeLayer`. The editor generates typed bindings and fragment IDs.
- Replaced legacy Back and cursor hooks with page settings, simplified view manipulators, and removed the old pipeline based on USS sound tags, payloads, and external signals.

### Added

- Added `AppSignals` and `SignalButton`, build stamping and a version overlay, font baking and validation, and editor tools for validating and syncing views.

## [3.0.0]

### Breaking changes

- Raised the Unity requirement to 6.5 and moved from `UIDocument` to `PanelRenderer`. Transfer panel settings, source asset, and sorting when migrating a scene.
- This release used separate `fullTree` and `safeTree` slots. Replace old named safe-area containers and change `IAppView.Root` references to `VisualElement`. Override `BuildFallbackBackdrop` and `BuildFallbackContent` for custom screens.
- Frame cropping now shares a content root and uses the panel's reference aspect ratio. Runtime changes use a copy of Panel Settings. Disable `frameToReferenceAspect` if the project needs the full width.

### Added

- Added replaceable `AppFragment` content, `FragmentHost`, typed fragment IDs, and optional teardown on hide.
- Added versioned safe-area and frame metrics, reference-aspect bars, and the optional `ScreenFrameCamera`.

## [2.1.2]

- Named page, popup, and fallback screen roots for the UI Toolkit Debugger.
- Changed page-root picking so its empty wrapper no longer blocks world-space input. Popups retain their modal behavior.

## [2.1.1]

- Fixed a stale local variable in the main-thread queue drain that prevented 2.1.0 from compiling.

## [2.1.0]

- Added optional page prewarming. Lazy mounting remains the default, and mount events reach initialized services.
- Fixed popup-aware Back handling, view initialization order, popup controller dependency injection, and duplicate navigation entries and ID diagnostics.
- Optimized navigation enumeration and reused the main-thread queue drain buffer.

## [2.0.1]

- Fixed first-mount popup manipulators and removed the dependency between button navigation and UI sound configuration.
- Fixed view sound overrides and per-button payload cleanup.
- Loading-screen fades now use unscaled time. Removed noisy runtime logs.

## [2.0.0]

- Reorganized subsystems and renamed the assemblies to `Exerussus.AppCore` and `Exerussus.AppCore.Editor`.
- Renamed IDs, service registries, navigation settings, and related types. Updated boot progress to expose `BootState` and preserved serialized runner field mappings.
- Fixed player builds that included editor-only code, qualified the external signal call, and split `AppRunner` into partial files.
