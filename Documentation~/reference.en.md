# AppCore reference

[English README](../README.md) | [Русская версия](./reference.ru.md) | [Migration from 6.x](./migration-7.0.en.md)

AppCore provides the application lifecycle and view system for Unity UI Toolkit: boot, page navigation, a popup stack, fragments, standard screens, application restart, and the safe area. This reference covers AppCore 7.0: views are registry rows instead of scene objects, and the runner keeps its state in flat arrays.

## Repository layout

| Path | Contents |
| --- | --- |
| `Runtime/AppRunner*.cs` | Boot, navigation, popups, fragments, view mounting, screens, restart, layers, safe area, and the version overlay |
| `Runtime/Boot/` and `Runtime/Services/` | Bootstrap hooks, boot state, restart reason and carry-over, service interfaces |
| `Runtime/Navigation/` and `Runtime/Views/` | The view registry, view IDs, controllers, the generated controller factory, layers, and `Bleed` |
| `Runtime/Screens/` | Screen host, screen controllers, name contract, and the standard layouts in `Defaults/` |
| `Runtime/Layers/`, `Runtime/Primitives/`, `Runtime/Layout/`, `Runtime/Input/` | Layer stack, `UiRing` and `UiShapes`, frame geometry, safe-area insets, input |
| `Runtime/Signals/`, `Runtime/Audio/`, `Runtime/Localization/` | Application signals, sound catalogs, localized strings |
| `Runtime/UI/` | The UI kit (separate assembly, requires LitMotion) |
| `Runtime/Deck/` and `Runtime/Analytics/` | AppDeck and the analytics queue |
| `Editor/` | Registry sync, generators, validation, build hooks, the Nexus App page |
| `Tests/Editor/` | Edit Mode tests (`Exerussus.AppCore.Tests`) |
| `Tests/Runtime/` | Play Mode tests on a real `AppRunner` (`Exerussus.AppCore.Tests.Runtime`) |

Most namespaces follow the folder. Exceptions: `Boot` (`AppCarryOver`, `RestartReason`, `RestartInfo`) uses `Exerussus.AppCore`, `Primitives` (`UiRing`, `UiShapes`) uses `Exerussus.AppCore.UI`, everything under `Deck/` uses `Exerussus.AppCore.Deck`, and the dropdown attributes have no namespace.

## Key concepts

- **Registry.** `Assets/App/Settings/NavigationSettings.asset` is the single source of truth for views. Pages, popups, fragments, and screens are its rows, stored as columns: UXML, Back action, cursor mode, fragment owner and host, action classes, and so on. The scene holds one application object, `AppRunner`.
- **View.** A page, popup, or fragment: a registry row, a layout, and an optional controller.
- **Controller.** A plain class, `public sealed partial class <Type><Kind>Controller : App<Kind>Controller`, not a MonoBehaviour. A generated factory creates it, and it receives `[Inject]` dependencies.
- **View IDs.** `PageId`, `PopupId`, and `FragmentId` hold a dense index; use the `NavTargets.X_Page` constants. The index lives only in memory. To store a view, store its string ID (`GetViewId`, `TryFindPage`).
- **Screen.** Loading, error, or critical. A screen never touches the dependency container, so it works at any boot stage, including a failure in DI registration itself.

## Boot sequence

~~~text
CoveringScreen → PreBootstrap → RegisteringServices → InitializingCore
               → InitializingServices → PostBootstrap → Ready
~~~

Views register in `InitializingCore`, before services initialize asynchronously, so a service can open a popup from its own `Initialize`. Synchronous steps run back to back in one frame. Use `AppBootstrapper.PreInitialize` and `PostInitialize` to extend the sequence.

- `Failed` means a step threw, was cancelled by project code, or timed out. The runner shows the critical screen with restart and quit; exception details appear in the editor and development builds.
- `Halted` means a service intentionally stopped boot with `BootHaltException`. The initiating service supplies its own screen.
- `stepTimeoutSeconds` sets a watchdog for asynchronous steps. The limit applies to each service, starts over with every new `SetLoadingProgress` value, and pauses while the user is being waited for: an open popup or confirm dialog, a visible error or critical screen. The failure reason names the service. It covers the start page even without the loading screen. Zero disables it; then a step that keeps the loading screen up for longer than `enterTimeoutSeconds` without movement is not aborted, but the critical screen with Restart appears on top. `WaitUntilReadyAsync` inside a boot step waits for itself; use `OnAppReady`.
- `HideCritical()` does not remove the critical screen of a failed boot, and a custom `onReboot` brings it back: nothing can continue the load. A `Halted` boot whose own screen was dismissed, leaving only the loading screen, shows the critical screen with the reason.
- `IAppServiceTick` ticks from service registration in any boot state; `IAppServiceUpdate` ticks after `Ready`.

## Mounting and controller lifetime

A view mounts its UXML on first show by default. Enable `prewarmPages` to mount all pages after service initialization.

~~~text
controller created by the factory → [Inject]
first mount: CloneTree → one tree walk (names → slots, fragment hosts, texts) → BindElements()
→ Initialize() → action pass → manipulators → OnPageMounted
enter: OnActivate → OnShow        leave: OnHide → [loading screen] → OnDeactivate
teardown: OnUnmount → MountToken and Track subscriptions are cancelled
~~~

Use `Track(IDisposable)` for subscriptions and `MountToken` for work tied to the mounted layout. `AppRunner.LifetimeToken` is cancelled when the runner is destroyed and when the application restarts. A controller that needs a frame implements `IViewTick`; only visible views tick.

Popup requests queue: `OpenPopup`, `SwitchPopup`, and `CloseActivePopup` made while another popup opens or closes run in order right after it. `CloseActivePopup` from code means the popup that will be on top when its turn comes (a repeat in the same frame is the same request); a press inside a popup, and Back, mean the popup the user sees, so the second press of a double click does not close its neighbour. `ClosePopup(id)` closes a specific popup wherever it is. A popup cannot wait in its own `OnHide` for another popup's answer, because that one queues behind it; use the confirm dialog for a question. A page change closes every popup and discards new requests with a warning. A popup opened before controllers exist (from `AppBootstrapper.PreInitialize`) appears at once with its layout and gets its controller when it is created: the view mounts again. Opening a popup that already sits at the top of the stack is a no-op. A request for a popup lower in the stack is rejected with a warning.

### Failing and stuck callbacks

A view callback (`OnActivate`, `OnShow`, `OnHide`, `OnDeactivate`, `OnFocus`, `OnUnfocus`) never breaks a transition: an exception or a cancellation is logged, and the page or popup still completes. Exactly one page is on screen and it is `CurrentPage`; no popup outside the stack stays visible. `OnPageChanged`, `OnPopupOpened`, and `OnPopupClosed` fire after a failure too.

- **`hookTimeoutSeconds`** (15) limits the leaving page and every popup callback. When it expires, an error is logged and the transition goes on; the callback itself is not cancelled. The limit pauses while the user is being waited for: for a page, a popup with something to press; for pages and popups, the confirm dialog or a visible error. Under the loading screen it starts over with every new `SetLoadingProgress` value. After the first expired callback the remaining callbacks of the same leave (the whole popup stack and the page) get 2 s each; navigation and close also leave a running popup operation 2 s in total. Zero waits forever.
- **`enterTimeoutSeconds`** (120) limits a page entering under the loading screen. The entry is not aborted (it may be loading a world): the critical screen appears on top with Restart, and leaves by itself if the load finishes. If the project hides it while the load is still running, the count starts over. The same critical screen appears over a loading screen held by anything else (a boot step, a forgotten `RaiseCover`) that does not move. Entering without the loading screen has no limit, because the page is already visible. A navigation request made after `hookTimeoutSeconds` interrupts a stuck entry; a request from the popup that the page's `OnShow` is waiting for does so at once.
- **`Runner.InterruptTransition()`** stops waiting for every callback of the running transition, for your own Cancel button.
- A custom `onReboot` on the critical screen does not interrupt the entry, since the project may have restored the connection it waits for. If `onReboot` navigates, the stuck entry gives way.
- When a page fails to enter (an exception, an interruption, a broken layout), a held loading screen (`RaiseCover`, `SetForceScreen`) is released with it. So is a hold raised by a leaving, popup, or fragment callback that threw or hung.
- Requesting the page that is just entering does not interrupt its entry. If the user chose a custom `onReboot` over a stuck load and it requests the same page, the page enters again.
- Navigation from a callback of the entering page (`SwitchToPage(…, ignoreIfBusy: false)`) is a redirect and runs after the entry. More than 16 page changes in one frame are treated as a loop and continue one per frame.
- If a page's layout cannot be built, the previous page stays.

## Actions

Declarative navigation uses classes in the layout: `to-<id>__navigation` for a page, `open-<id>__navigation` for a popup, `to-back-page__navigation` for Back, and `signal-button` (the signal ID is the element name) or `SignalButton` for signals.

- **A button** runs its action from its own `clicked`, as in 6.x: after the controller's handlers, the same way for mouse, touch, keyboard, and gamepad, and regardless of click propagation. A button is checked against every action class in the project, including buttons created in `Initialize` and classes added there.
- **Any element with an action class gets the action**, not only buttons: a dimmer, a card. Such elements come from the view's layout only (elements created in code get actions only if they are buttons). Click and submit bubble to the view root, which has two handlers with no closure per element. A completed action stops the event, so a fragment's owner view does not fire as well.
- **Back on a non-button element is a dimmer**: it fires only when the click lands on the element itself, not on the panel inside it. The dimmer can be the panel's parent or its sibling.
- **A control keeps the click**: buttons (even without focus), fields, toggles, and sliders. A toggle inside a card does not trigger the card. Selectable text is not a control.
- A disabled element does nothing; actions are ignored during a restart.

## Project layout

AppCore resolves project assets under `Assets/App/` using `AppCorePaths`.

~~~text
Assets/App/
├── Settings/          NavigationSettings.asset (registry), BuildInfo.asset, TextSettings.asset, build-config.json
├── Pages/<Type>/      <id>.uxml, <Type>PageController.cs, <Type>PageController.Elements.cs
├── Popups/<Type>/     <id>.uxml, <Type>PopupController.cs, generated bindings
├── Fragments/<Type>/  <id>.uxml, <Type>FragmentController.cs, generated bindings
├── Screens/<Kind>/    optional custom screen <kind>.uxml and App<Kind>ScreenController.cs
├── Styles/            generated Navigation.uss, Tags.uss, AppStyle.uss
├── UIToolkit/         Panel Settings, text settings, AppTheme.tss
└── Generated/         NavTargets.cs, AppControllers.cs, LocKeys.cs
~~~

The canonical UXML and controller are found by ID. On import and on `nexus app.generate`, the editor fills the UXML column, the action classes, and the count of non-button elements that carry an action (nested templates and fragment host contents are excluded, because the runner checks them separately). These columns are derived: Undo does not roll them back, and the validator reports a mismatch with the layout. A row built in code has no count, so the runner checks every element. The generated `.Elements.cs` half of a controller holds typed bindings for every named element and is regenerated on each UXML import. Keep names unique. Run `nexus app.validate` to check the project.

### Controllers in other assemblies

The `Generated/AppControllers.cs` factory compiles into the assembly of the `Assets/App` folder. A controller can live in its own assembly that references the App assembly, for example an asmref under a define (an admin panel only in the editor and admin builds, self-update only on mobile). For such an assembly the generator writes a separate factory, `AppControllers.<Assembly>.cs`, next to the first of its controllers by path. It registers through `AppControllers.Add`, and the runner asks it after the main factory. If the assembly is not in the build, neither is its factory, and the view works without a controller (check with `Runner.TryGetController`). Screen controllers are placed the same way. Generation deletes factories of assemblies that no longer have controllers, and `app.validate` checks every factory file against the registry.

### UI platforms

When desktop and phone have different screens, split them into platforms. A platform is a name and a code assembly that references the App assembly and is gated by its own define (`UNITY_EDITOR || MY_MOBILE`): the editor has both, a build has the one its profile defines. The asmdef must be in `Assets`. Declare it with `app.platform.define`, assign views with `app.platform.set`, set the scene with `app.runner.platform`, and forbid common views with `app.platform.require on`.

- **Code.** Ids of platform views are in the assembly's `NavTargets<Platform>` class, common ones in `NavTargets`. The controller lives in the platform assembly or in one that references it. Commands add and remove the asmref in the view folder; `app.platform.define` with another assembly moves the code of all views of the platform there.
- **Play.** A runner with a platform does not create foreign controllers and finds foreign views neither by name nor by id. It starts with the first page it can see, its own or a common one. A runner without a platform sees everything, which is for the editor only: `app.validate` reports it and a build with such a runner is refused. When a platform is required, it does not start in the editor either.
- **Builds.** A platform is in the build if its assembly is (by the active profile; `extraScriptingDefines` are not considered). The layouts of the others are removed from the registry for the duration of the build; view numbers do not shift. A copy of the registry stays in `Library/AppCore` and is restored after the build, after a failed build, on editor exit, or on the next editor start. A registry that differs from the files is not built; run `app.generate`.
- **Checks** run in `app.validate` and before every build. A file belongs to a platform if it is in the folder of its view or in a folder compiled into its assembly or into one on top of it; everything else is common. Layouts are checked together with nested templates: files, element types, and navigation classes. Files loaded by address, from Resources, or through Preloaded Assets (clips of `SoundSettings`) are not checked; for a `.loc` package of another platform the build prints a warning, because the package list is common. Addressables bundles are built apart from the player and the registry is not stripped for them, so keep the runner scene and `NavigationSettings` out of bundles.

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

`FullLayer` reaches the frame edges and holds backgrounds only; the validator reports text and controls placed there. `SafeLayer` applies safe-area insets. Either layer can be omitted; a tree without layers is fully safe. `<ac:Bleed sides="Top">` extends a safe element's background to the physical edge. Place `<ac:FragmentHost host-id="hud" />` in the owner's UXML; the fragment uses its host's layer.

## Layer stack

`AppLayerOrder`: World 100, Hud 200, Pages 300, Popups 400, Modal 500, Notices 600, Tooltip 700, Drag 800, Screens 900, Debug 1000. A layer is an `AppLayer` with the fields `Root`, `Full` (a `FullLayer`), and `Safe` (a `SafeLayer`). A service creates its own layer with `Runner.EnsureLayer(order, name)`, and the layer takes its place in the stack. `nexus ui.layers` prints the stack, live in Play Mode.

## Screens

The core has three screens: loading, error (dismissible), and critical (terminal). A registry row holds the layout, controller, fade, show delay, minimum visible time, and an off switch.

1. **Do nothing.** The editor assigns the package's standard layout (`Runtime/Screens/Defaults`).
2. **Restyle.** `nexus app.screen.scaffold loading|error|critical|all [--controller]` copies it to `Assets/App/Screens/<Kind>/<kind>.uxml`. A layout and an `App.Screens.App<Kind>ScreenController` at that path are picked up automatically; deleting them restores the standard ones.
3. **Replace.** Use your own layout with the contract names.

Name contract (`ScreenNames`), no controller required: loading uses `progress` (`UiRing` or `ProgressBar`) and `status`; error uses `message` and `close`; critical uses `title`, `message`, `details`, `reboot`, and `quit`. Names bind only for their own screen kind: `close` on the critical screen does not hide it. Empty captions get built-in strings, and `details` is shown only in the editor and development builds. On show, focus goes to Close on the error screen (unless a visible critical screen covers it) and to Restart on the critical screen. An error or critical screen requested before the screens mount appears right after they do.

Loading: a 0.15 s show delay (for `SetForceScreen` only), a 0.4 s minimum visible time, boot progress driven by the runner, `Runner.SetLoadingProgress(fraction, status)` for project loads, and a spinning ring for unknown progress. A transition with a screen that starts during the delay shows the screen at once.

`await RaiseCover()` puts the loading screen up at once (no show delay) and waits until it covers the frame; `ReleaseCover()` takes it down (the minimum visible time still applies). Use it to swap what a page shows (a world change inside the game page): cover, load, release. It holds the screen like `SetForceScreen`.

`SetForceScreen(true/false)` keeps the screen up over navigation. A true/false pair over a screen already held by boot or a transition does not remove it; its owner does. A single false without a true removes the boot screen too, which is how a service shows a gate popup from `Initialize` (popups sit below screens). A true after it returns the screen to boot, which takes it down (use `RaiseCover` to hold it past the start). If it is not returned and the next service hangs, the blank frame gets the critical screen too. The hold is one for everyone: someone else's false releases yours too.

Control screens through the runner: `ShowError(message)` and `OnErrorDismissed`, `ShowCritical(message, canReboot, onReboot)` and `ShowCritical(message, exception)`, `HideCritical()`, `CriticalQuit`, `SetForceScreen`, `IsLoadingScreenVisible`. While a screen is on display (a fading loading screen included), keyboard, gamepad, and Back do not reach what is under it, and focus returns afterwards; the error and critical screens free the cursor, and the page cursor applies when they close. Keyboard and gamepad also do not press what an open popup covers. Set your own cursor with `Runner.SetCursor`: direct writes to `Cursor` are not seen while the console is open. An error or critical screen without a single working button (a failed controller, a layout without the contract names) gets a fallback bar with buttons. If the critical layout is off or cannot be built, a plain screen built in code replaces it. A custom `onReboot` runs once, and the critical screen hides before it; if `onReboot` throws, the critical screen comes back; Quit still works if the custom restart fails. Screen controllers are plain classes: `OnMount`/`OnUnmount`, `LoadingScreenController` (`OnShow`, `OnHide`, `OnProgress`, and `OnInterrupted` when a show or hide is superseded, so you can stop your animation), `ErrorScreenController`, and `CriticalScreenController`. An exception in a screen controller is logged; the screen still shows and hides, and input is not blocked.

The canonical controller is connected only if its file declares `App.Screens.App<Kind>ScreenController` with the right base type; otherwise the sync report warns. `--controller none` does not disable it while the file exists. `--controller` and `--clear` refuse to run in Play Mode, and a sync skipped in Play Mode runs on exit.

## Application restart

`Runner.Restart(reason, message, carry)` takes the application back to the very beginning, as if it had been launched again: welcome, login, update. Reasons are `User`, `Critical` (the critical screen's button), `Update`, `Server`, and `Custom`.

1. Call it from any thread; a second request during a restart merges with the first (the first reason wins, carry-over is added).
2. Boot, navigation, and `LifetimeToken` are cancelled at once; input is closed.
3. Error and critical screens hide, the loading screen appears instantly, and `OnRestarting` fires.
4. Teardown: views, screens, services (`Destroy` in reverse order), the input adapter.
5. Globals reset: `timeScale`, cursor, audio pause, `AppSound.Muted`, then `IAppGlobalReset` on services.
6. The boot scene loads again in Single mode, and boot starts from scratch. The boot scene is the active scene of the first boot, as in 6.x: a runner in an additive UI scene restarts the base scene, which loads the UI scene again.

Each step is isolated: an exception in a cancellation callback, teardown, or the globals reset is logged, and the scene still loads. A restart from a service's `PreInitialize` or `Initialize` stops boot where it is, so later services are not initialized. While a restart runs, navigation, popups, and fragments are silently ignored.

Only the `AppCarryOver` bag (`Set<T>`, `TryGet<T>`; one restart only, delivered through DI) and `Runner.LastRestart` (reason, message, number) survive. A restart that never reaches the scene load (the runner is destroyed) does not carry into the next boot. A request from another thread that arrives during teardown merges with the running restart; a request to a runner that is already torn down logs a warning.

Leak checks run in the editor and development builds and print one line after boot (also after a boot that ends in Failed or Halted): `DontDestroyOnLoad` objects that survived teardown, and subscriptions to `AppSignals` (including `SubscribeAll`), `Loc.Changed`, and `Loc.KeysRefreshed` above the fresh-launch count. The runner wakes before scene objects (`DefaultExecutionOrder(-10000)`), so their subscriptions are not counted. Mark intentionally long-lived objects with `AppRunner.IgnoreOnRestart(go)`.

Everything long-lived belongs to a service and is released in its `Destroy`. Every registered service receives `Destroy`, including one whose boot never reached `Initialize` (a restart from the critical screen after a failed boot), so `Destroy` checks what actually started and saves nothing from an unloaded state.

## Developer tools

Probes, the post-restart leak report, thread checks, and AppCore warnings compile under AppCore's own `APPCORE_DEV` symbol rather than Unity symbols (`DEVELOPMENT_BUILD` is gone in Unity 7000). They are always present in the editor. The Build tab of the App page adds the symbol to a build, for that build only and without changing project settings. The profile setting «Инструменты AppCore» offers «С Development» (follows the Development checkbox, the default), «Всегда» (a release build for a closed test), and «Нет». For builds made outside the App page, add `APPCORE_DEV` to the Unity build profile's Scripting Defines. `APPCORE_PROBES` still enables probes only.

The "development builds" modes (AppDeck, the version overlay, localization tracing, critical screen details, analytics file export) check `AppCoreDev.IsDevBuild`: the `APPCORE_DEV` symbol or a player built with the Development checkbox.

## UI kit

The `Exerussus.AppCore.UI` assembly compiles when LitMotion is present: toasts, a confirm dialog, tooltips, floating text, holds, drag, tabs, an input gate, and `UiFx` on LitMotion. Add `new AppUiService()` to the service registry and `UiSettings` to the runner's Shared Objects; scaffold templates with `nexus ui.scaffold`. After warm-up, toasts, the confirm dialog, and animations do not allocate.

The confirm dialog is modal for the keyboard and gamepad as well: input does not pass below it, the cursor is free while it is open, and Back answers "no". A press within 0.25 s of opening is not an answer, because it is the second click of whatever opened the dialog. `Cancel(handle)` withdraws a request. A throwing answer or subscriber does not stop the queue. Texts are ready strings or keys: `new ConfirmRequest(L.ASK, L.ASK_BODY, L.YES, L.NO)`, `toasts.Show(L.SAVED)`, `floating.Spawn(pos, L.BONUS)`; the question can be a ready string too: `new ConfirmRequest(L.ASK, Loc.Format(L.ASK_BODY, …), L.YES)`. A string like `"^KEY"` passed as plain text is not translated. A hold also works on a button: a short press is a normal click, and a completed hold gives no click. A drag (`DragManipulator`) starts past its threshold even when one fast move leaves the element, and a second finger does not take over a press that has begun.

## Navigation and the safe area

Use the generated `NavTargets` IDs when calling the runner in code. An open field dropdown closes first. Under a loading, error, or critical screen Back belongs to that screen, then to the confirm dialog. Handlers added with `Runner.AddBackHandler(Func<bool>)` come next, last to first; returning `true` takes the press. Both Back inputs then close the top popup; hardware Back asks `AppPopupController.ClosesOnBack`, so a gate popup stays while the application is not ready. When no popup is open, `Previous` follows page history and `ToPage` opens the configured destination. With `None`, the UXML Back button follows page history while hardware Back stays on the page. Back pops the history once navigation starts: A → B → C → Back → Back ends on A. Page settings offer `Keep`, `Lock`, and `Unlock` cursor modes; `Lock` waits until popups opened by the page's `OnShow` close.

`AppRunner` tracks the `SafeLayer` of every view and stack layer and reapplies insets when the safe area, orientation, or resolution changes. The regular frame path performs comparisons without allocating.

## Signals

`AppSignals` is a string-based bus for application wiring and module events. Use `Raise(id, arg)`, `Subscribe(id, handler)`, or `SubscribeAll` on the main thread; signals that raise each other in a loop are cut off at 64 nested calls with an error in the log; for frequent calls, intern once with `AppSignals.Id(string)` and use `Raise(SignalId)`. In UXML, an element with the `signal-button` class raises a signal named after the element. An explicit `SignalButton` can also provide an argument.

~~~xml
<ui:UXML xmlns:ui="UnityEngine.UIElements" xmlns:sig="Exerussus.AppCore.Signals">
    <sig:SignalButton signal="shop.buy" arg="gold" text="Buy" />
</ui:UXML>
~~~

## Build metadata, build steps, and text

`BuildInfo` records the version, Git hash, build profile, platform, and timestamp before a build. The editor restores the asset after the build. Configure the version overlay under **Nexus → App → Build → BuildInfo**.

Pre- and post-build extensions use `Exerussus.AppCore.Editor.Build`. A step derives from `BuildStep<TSettings>` and declares `[BuildStep(id, name, stage)]`. `BuildStepContext`, `BuildTokens`, and `IBuildStepHost` provide the build metadata, token expansion, and settings host. The pipeline discovers steps from project assemblies that reference `Exerussus.AppCore.Editor`. See [the build step contract](../Editor/Build/Pipeline/BuildSteps.cs) for the registration rules. `Order` on the attribute (`OrderFiles`, `OrderArchive`, `OrderPublish`) is the step's place among its neighbours: an archive placed before the files it should contain, or an upload before the archive, gives a warning.

A build with uncommitted changes is marked dirty, and files git does not know yet count as changes. The git state is read before the pre-steps, so their own edits do not make a build dirty. An S3 upload in sync mode stops with an error when another profile uploads a folder to the same path or inside it, because one would delete the files of the other. Where the neighbour's path is not known for certain (the current platform pipeline, `{date}`), it is a warning.

The Nexus App page ships inside this package (`Editor/NexusPlugins/app`, root marker `Editor/NexusPlugins/nexus-plugins.json`). Nexus 2.0.0-pre.19 and later finds it when packages change; older versions need Manage → «Найти корни плагинов». The page and the runtime always share one version.

`VersionBumper` (`Exerussus.AppCore.Editor.Build`) writes the X.Y.Z version, Android versionCode, and iOS buildNumber to every carrier at once: Project Settings, build profiles that override Player Settings, and the active settings. It re-reads them afterwards, retries once, and reports the carriers that still differ. The Build tab, `nexus app.version`, and the Android step all use it. The version must be exactly X.Y.Z. An iOS build number may be dotted (`1.2.17`): it is compared by parts and its last part grows; the Android step leaves it alone.

The built-in pre-step **Android: build number and signing** (`android-signing`) goes first in an Android profile's pipeline. It raises versionCode by 1 in every carrier and applies the keystore, alias, and both passwords from the personal `UserSettings/…/android-signing.json`, which stays out of git. Its settings can pick a keystore, create one in a popup (PKCS12, RSA 2048, through the `keytool` of Unity's JDK), and check it (`keytool -list` and `-certreq`). Other platforms skip the step. After the build, even a failed one, the previous signing values return to Project Settings, so a personal keystore path does not reach the shared file.

The built-in post-step **Publish to proto-host** (`proto-host-site`) goes after `version.json` and runs `ph -s <server> site publish <site> <folder>` for a WebGL build. It needs `ph` (on PATH, in a usual install folder, or at the path in the step's personal settings) and proto-host 1.0.0-alpha.6 or later, which serves Unity's compressed files with the right headers. Turn Decompression Fallback off; with Name Files As Hashes the browser keeps build files for a year. Assign a domain once with `ph site domain <site> <domain>`; the step warns when there is none. `ph site rollback <site>` brings the previous release back.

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

Named and positional arguments share the same template. Numeric formats include `N2`, `P0`, and `0.0`. Unrecognized formats and missing arguments leave their tokens in the text. Enable `WarnUnknownTokens` for diagnostics. Use `{{` and `}}` for literal braces; they show as single braces even in a string without arguments. For your own substitution take the pattern, `string.Format(Loc.Pattern("^KEY"), …)`; the decoration in `Text.Set(label, "^KEY", decorate)` receives the pattern too. The language header can specify `plural=`, and projects can register custom rules through `PluralRules.Register`. For an untranslated string the plural form follows the rule of the language whose text is shown. The base value (without a form suffix) is required, and `loc.check` warns when it is missing.

Views translate their trees when they mount and rebuild the localized text when the language changes; hidden views rebuild once when shown. Controllers expose `Text` (a repeated `Set` with the same template and values costs nothing) and `OnLanguageChanged()`. Outside an AppCore view, own and dispose a `LocBinder`.

`LocBinder` stores bindings flat: one struct per text in an array, with arguments, decoration, and processor state kept separately only where needed. Plain texts are rebuilt on a language change even while detached from the panel; entries detached for more than 300 frames are pruned, and an element that returns to the panel is bound again by itself unless its text was changed meanwhile. The time counts from detaching, or for plain texts from the first cleanup that finds them detached, so an element removed for a moment (a template pool, tabs) is kept. A text whose data a processor subscribed to listens for panel attach and detach, as does a text that changed while detached, so it rebuilds when it returns.

An `ILocTextProcessor` prepares a translation once (parsing, subscriptions through `LocBinding.Track`) and rebuilds live values when data changes (after `LocBinding.Invalidate`). `LocBinding` is a lightweight `readonly struct` handle that implements `IEquatable`: you can keep it and use it in lists and dictionaries without boxing, and once its element is unbound it becomes stale (`IsValid`) and does nothing. `ILocalizedElement` lets a composite element update some of its own text.

`L.X` constants are `LocKey`: `Loc.Get(L.X)` is a direct index, and the key converts implicitly to the string `"^X"` (use the literal `"^X"` in `case` labels, attributes, and `const`). `Loc.Get("^X")` checks a reference cache before the dictionary.

- **Passes.** Add an `ILocPass` with `Loc.AddPass(id, pass, stage, owner, source)`. `Pattern` runs before argument substitution and caches its result. `Text` runs on the rendered value. `Wants` declares the dependencies of a template. Use `Loc.RefreshPass(id, dependency)` to update affected strings and `Loc.Escape` for project or mod data inserted at the pattern stage.
- **Resolvers.** `Loc.AddResolver` supplies values for keys still missing after language fallbacks. Misses are cached. Use `Loc.RefreshResolvers()` when the source catalog changes.
- **Layers.** `Loc.AddLayer`, `AddLayerFromText`, and `AddLayerFromFile` apply patches in insertion order. Later layers take precedence. Use unique IDs, with `appcore` and `base` reserved. `source` defaults to `Mod`, so a project's own patch should pass `LocSource.Project`. Mod sources are subject to key and markup restrictions, and rejected edits give one warning per layer. Group changes inside `Loc.Batch()` to rebuild once.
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

`AppViewTools`, `AppRegistry`, `AppScreens`, and `AppNavigation` in `Exerussus.AppCore.Editor` do what the Nexus App page does, without dialogs, for automation. Repeating `create`, `set`, `define`, `scaffold`, or `generate` in the Nexus CLI breaks and resets nothing; a repeated `app.runner.create` or `app.delete` reports that the runner already exists or the view is gone and exits with code 1:

~~~text
nexus app.views [page|popup|fragment|screen]          registry with all columns, controllers, screens
nexus app.create page <id> [--controller] [--default] [--back none|previous|page:<id>] [--cursor keep|lock|unlock] [--platform <name>|none]
nexus app.create popup <id> [--controller] [--platform <name>|none]
nexus app.create fragment <id> --in <kind>:<id> [--host <host>] [--unmount-on-hide] [--controller]
nexus app.page.set <id> [--back ...] [--cursor ...] [--default]
nexus app.fragment.set <id> [--in <kind>:<id>] [--host <host>] [--unmount-on-hide true|false]
nexus app.order page <id> [<id> ...]                  page order (the start page is the first one the runner can see)
nexus app.platforms                                             UI platforms and what goes into the build
nexus app.platform.define <name> --assembly <asmdef>            declare a platform and its assembly
nexus app.platform.set <kind> <id> --platform <name>|none       platform of a view
nexus app.platform.require on|off   |   app.platform.remove <name>   |   app.runner.platform <name>|none [--save]
nexus app.screen.set loading|error|critical [--uxml <path>|""] [--controller <type>|none] [--fade s] [--delay s] [--min s] [--off|--on] | --clear
nexus app.screen.scaffold loading|error|critical|all [--controller] [--force]
nexus app.restart [user|critical|update|server|custom] [--message text]     (Play Mode)
nexus app.delete popup shop [--strip-classes] [--keep-files] [--keep-id]
nexus app.uxml page settings | app.controller page settings
nexus app.generate | app.validate [--fix]
nexus app.runner | app.runner.create | app.runner.set bootstrapper|inputAdapter|appServiceRegistry --type <Type>
nexus ui.scaffold <toast|confirm|tooltip|floating-text|all> [--force] [--save] | ui.layers    (requires LitMotion)
nexus app.deck "analytics.status" | app.deck --list
~~~

A command that changes code (`NavTargets`, the factory, a controller) waits for compilation and prints the result. `app.screen.scaffold`, `ui.scaffold`, and `app.validate --fix` refuse to run in Play Mode.

In action class names (`.to-<id>__navigation`) the id is lower case even if the registry has capitals.

## Sound

`Exerussus.AppCore.Audio` provides the sound catalog at `Assets/App/Settings/SoundSettings.asset`. The Nexus App sound tab manages keys such as `UI.Effects.Click`, defaults, variants, volume, pitch, cooldowns, and mixer groups. Generated sound IDs live in `Assets/App/Generated/AppSounds.cs`. Use `AppSound.Play(id)` for an ID or `AppSound.Get(key)` for a reusable handle. Volume and mute controls apply to active voices. `Reload()` preserves the master volume.

## AppDeck

`Exerussus.AppCore.Deck` provides an overlay console, action panel, and metrics. Configure activation in **Exerussus → App → AppDeck Settings** with `Off`, `DevelopmentBuilds`, or `Always`. The settings asset is stored under `Assets/App/Settings` and included in Preloaded Assets.

- Use the grave-accent key to toggle the window, Shift plus that key to switch layouts, and Esc to close suggestions or the window.
- `AppDeck.BlocksInput`, `IsTyping`, and `OpenChanged` help coordinate game input. Projects provide their own target selection with `SetTarget` and `RegisterTargetResolver`.
- The console's copy action exports entries matching filters and search, including timestamps and available stacks. Use `log.copy [all|errors]`, `AppDeck.CopyLog()`, or `AppDeck.ExportLog()`. WebGL copies to the browser clipboard.
- Named arguments follow positional ones, Python-style: `give sword count=3`, `say text="a b; c"`. A positional argument after a named one, or the same argument twice, is an error; a word with `=` whose name matches no argument stays a plain value.
- An integer outside `int` read with `GetInt`, `1,000`, `NaN`, and infinity are command errors rather than some other number. Inside quotes only `\"` and `\\` are escapes, so `"C:\My Games"` stays a path. `$` is the selected target; `$word` is an ordinary token for resolvers.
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
- **Assembly.** Keep probes in `<Game>.Probes` with `defineConstraints: UNITY_EDITOR || APPCORE_DEV || APPCORE_PROBES`. Types marked `[Probe]` or `[Probe("battle")]` are discovered once at startup by reflection and created with a parameterless constructor. If a build with probes uses a Managed Stripping Level above Minimal, mark the class `[UnityEngine.Scripting.Preserve]`.
- **Scopes.** The game marks where it is with `Probes.Enter("battle", owner)` and `Probes.Exit(owner)`. A scoped probe exists only while its scope is open; closing the scope disables it. `Probes.Register(probe, owner, scope)` and `Probes.Unregister(owner)` handle one-off probes. These calls and `ProbePoint<T>.Emit` are `[Conditional]` on the same symbols, so release builds drop them.
- **Memory.** Enabled probes and their arguments are remembered and re-enabled when the scope opens again, within a run and, in the editor and development builds, across runs. A refusal (`args.Error`: no hero or target) does not clear the memory: the probe tries again on the next scope entry, target selection, or resolver registration. A probe that throws in `Enable` or `Tick` is forgotten. A typo in arguments does not stop a running probe.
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
- **File.** One per run, `<yyyyMMdd-HHmmss>.prb`, opened on the first row and written in chunks by a background thread. Rows written while the application quits (from a service's `Destroy`) go to the same file. If the disk fails, recording continues in memory.
- **Format.** `#prb 1 …` header; `@<tag> <probe>:<record> <col> <col.2>` schema (`.n` is decimal places); `>Δframes Δms [Δtick]` frame line only when a new frame writes, `>=` for an absolute frame; `$n=text` dictionary; rows `<tag> v v v` with `1`/`0`, `-` for missing, `\s` for a space; `! text` for free lines.
- **Writing.** `ProbeLog.Define(probe, "hit", "src dst dmg.2 crit")` returns a `ProbeRecord`; `record.Row().Int(..).Float(..).Bool(..).Text(..).Sym(..).Missing().End()` writes without allocations (except the first `Sym` of a string).
- **Reading.** `PrbFile.Load(path)` or `Parse(text)` restores absolute frame, ms, and tick; `ResolveTags`, `Select(tags, where, tail)`, `Dropped` (rows pushed out of memory), `Truncated` (the file ends in the middle of its last row), `ToPrb`, `ToJson`, `ToCsv`, and `Stats` filter and convert. Agents use `nexus probe.read [last|<file>] [--tag hit] [--where dst=12] [--tail 200] [--stats] [--json|--csv]`.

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

By default the player profile ID is a generated `player_<guid>` in PlayerPrefs. Use `NewProfile()` to replace it or `SetProfileId(id)` to supply an application ID. IDs must be 1–64 printable characters without quotes or backslashes. A profile change closes the current packet and records `app.profile.new` under the new ID, with the old one in its `previous` field.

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

Respond once to each delivery through `AppAnalytics.Complete(id)` or `Fail(id, retryAfterSeconds)`, on the main thread. The retry delay grows (`retryBase…retryMax`), and the parameter can only extend it: a retry comes no earlier than the larger of the two. Use the attempt-aware failure overload with `packet.Attempt` to discard failures from an earlier delivery. On lease expiry the module queues the packet again. `maxInFlight` limits normal concurrent delivery. `RetryNow()` bypasses the retry delay for waiting packets when connectivity returns.

On pause and quit, the module delivers all new closed packets before `OnFlush`; packets already waiting for a retry are limited to `maxInFlight` per flush while the store works. `SetStore` may be called after start: packets of earlier runs go to the front of the queue, and a store that rejects a packet is refused while the previous one stays intact. Refusing collection with `discardQueueOnDisable` clears the queue even when the refusal came before start. On WebGL, hiding the page triggers pause via `visibilitychange`. With **Explicitly Thrown Exceptions Only**, guard input and array accesses in adapters, game clocks, and custom stores. Implicit exceptions can terminate the page.

### Queue, memory, and reports

The packet buffer is allocated on the first event and stays within `maxPacketKilobytes` (4–512 KB). Lean mode uses memory only and is always enabled on WebGL. On other platforms, the full mode can persist the queue with `maxQueuedPackets` and `maxQueuedKilobytes`. Persistent limits use UTF-8 bytes. The whole queue is also kept in memory (in UTF-16, up to twice its size) and is read before the first scene, so a large `maxQueuedKilobytes` costs that on every launch. An application restart closes an unfinished run with the result `restart` as soon as a service removes the adapter, or after teardown; set your own result earlier with `EndRun` in `Destroy`. Excess packets are dropped from the oldest end, and storage errors fall back to memory. The built-in file store writes in order in the background, and shutdown can wait up to three seconds for pending writes.

In the editor or a development build, an unconfigured adapter can export to `persistentDataPath/AppAnalytics/Export`. Report views are configured in `Assets/App/Settings/Editor/AnalyticsReport.json` and available through **Nexus → App → Analytics** or `nexus analytics.*`. Reports join players by `previous` only for generated IDs (`player_…`). Sessions with an impossible device date (in the future or before 2015) stay in the report without a date. A handful of sessions more than a year before the rest does not stretch the time axis: daily views start with the main data, and the early ones show when you set a period. Warnings mention both. Use `@prop['ab-test']` for a property whose name is not letters and digits, and `ver(@build) >= ver('1.10')` to compare builds as versions. The App page ships inside the AppCore package and always matches its version, so the update order of the two packages does not matter. Nexus 2.0.0-pre.19 and later finds the plugin root when packages change; on older versions use Manage → «Найти корни плагинов». After an update, restore and apply the App page.

## Editor tests

1. Install Unity Test Framework in the consuming project.
2. Add the package name to the top-level `testables` array in the project's `Packages/manifest.json`. Keep any other packages already present in the array.
3. Open **Test Runner**. In **Edit Mode**, run the `Exerussus.AppCore.Tests` assembly. In **Play Mode**, run `Exerussus.AppCore.Tests.Runtime`: it starts a real `AppRunner` with its own registry and layouts and checks fragments, the popup stack, Back navigation, layout actions driven by real UI Toolkit events (button order relative to the controller's handler, a button created in code, a card, a control inside it, a dimmer), and the error and critical screen buttons. Neither assembly compiles into projects that do not list the package in `testables`, and neither ships in builds.

Add the following property to the existing manifest:

~~~json
{
  "testables": [
    "com.exerussus.app-core"
  ]
}
~~~

The [Edit Mode suite](../Tests/Editor) covers localization, the binder (handles, slot reuse, re-entry), screens (name contract, buttons, showing before mount), restart info and carry-over, the registry's layout parser, analytics, sound, and AppDeck. The [Play Mode suite](../Tests/Runtime) is described above. The restart itself is not covered: it reloads the scene.
