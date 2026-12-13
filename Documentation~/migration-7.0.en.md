# Migrating from AppCore 6.x to 7.0

[Reference](./reference.en.md) | [Русская версия](./migration-7.0.ru.md)

7.0 is a breaking release. Views (pages, popups, fragments) and screens are no longer scene objects; they are rows of the `NavigationSettings.asset` registry. Controllers are plain `sealed partial` classes, view IDs are dense indices, and `LocBinding` is a handle. The runner's public API, `NavTargets`, `AppSignals`, `Loc`, and `Text.Set` are preserved. See the [reference](./reference.en.md) for what 7.0 is in detail.

Follow the steps below; there is no separate migration tool. The steps are written so that an AI session in the project can carry them out.

## B0. Before you start

- Unity 6000.7 or later: 7.0 does not support older versions.
- The project runs AppCore **6.x with 4.x layouts** (one UXML with layers). If some views still use two files (3.x), run `Exerussus/App/Migrate to 4.0` on 6.4 first.
- The git working tree is clean; the migration happens on a separate branch.
- Nexus 2.0.0-pre.19 or later: the App page ships inside AppCore, and Nexus finds its root by itself. On older Nexus, use Manage → «Найти корни плагинов».

## B1. Inventory before updating the package (on 6.x)

After the update, the `AppPage`, `AppPopup`, and `AppFragment` components, MonoBehaviour controllers, and screens become missing scripts, and their data can only be read from YAML. Collect everything **before** the update into `Assets/App/Settings/Editor/migration-7.0.json` (a temporary file):

1. `nexus app.views` and `nexus app.runner`: all views, the page order in the hierarchy (the first page is the start page), runner fields.
2. For each page: Back action, Back target, cursor mode. For each fragment: owner, host, `unmountOnHide`.
3. Screens: the object in `loadingScreen` / `errorScreen` / `criticalScreen`, its UXML, controller type, fade. Without a custom screen, 7.0 uses the standard one.
4. The `bootstrapper`, `inputAdapter`, and `appServiceRegistry` types, **their inspector field values**, and `sharedObjects`.
5. **Inspector fields of every controller** (pages, popups, fragments, screens), from the scene YAML.
6. **Child objects of views** (cameras, 3D previews, particles, audio): in 6.4 they were enabled together with the view.
7. **Code** that uses:
   - view types and members: `AppPage`, `AppPopup`, `AppFragment`, `IAppView`, `.Controller`, `CurrentPage.`, `new PageId(`, `new PopupId(`, `new FragmentId(`, `FromRaw(`, `.Id` of a view ID;
   - screens and runner wiring: `ErrorScreen`, `CriticalScreen`, `LoadingScreen`, `AppBootstrapper`, `InputAdapter`, `AppServiceRegistry`, `IAppManipulatorBuilder`;
   - Unity inside controllers: `GetComponent`, `gameObject`, `transform`, `StartCoroutine`, `Awake`, `Start`, `OnEnable`, `OnDisable`, `OnDestroy`, `Update`, `LateUpdate`, `FixedUpdate`;
   - localization: `case L.`, `L.` in attributes and `const`, string members of `L.X`, `L.X` in `?:` and `new[]`, `ILocTextProcessor` and `LocBinding` (especially comparisons with `null`);
   - long-lived objects: `DontDestroyOnLoad`, `RestartBoot`.
8. **Layouts:** non-`Button` elements that carry a navigation, Back, or `signal-button` class. They did nothing in 6.x and act in 7.0. Back on such an element is a dimmer: it fires only on a click on the element itself.

## B2. Update the packages

1. Nexus: 2.0.0-pre.19 or later (the update order does not matter, because the App page is part of AppCore).
2. AppCore: `#v7.0.0` in `Packages/manifest.json`.
3. Wait for compilation, then Restore + Apply the App page. Compile errors and missing scripts in the scene are expected at this step; B4 and B5 resolve them.

## B3. The registry instead of the scene

1. `nexus app.generate`: canonical UXML, action classes and the action element count, `NavTargets`, `.Elements.cs`, the factory, standard screens.
2. Order and start page: `nexus app.order page <start> <the rest from the inventory>`.
3. Pages: `nexus app.page.set <id> --back ... --cursor ...`.
4. Fragments: `nexus app.fragment.set <id> --in page:<owner> --host <host> [--unmount-on-hide true]`.
5. Screens. A custom screen from the inventory: `nexus app.screen.set loading --uxml <path> --controller <Type> --fade <s>` (likewise `error`, `critical`), or move the layout to `Assets/App/Screens/<Kind>/<kind>.uxml` and name the controller `App.Screens.App<Kind>ScreenController`; both are picked up automatically. No custom screen: do nothing. No loading screen wanted: `app.screen.set loading --off`.
6. Runner: `nexus app.runner.set bootstrapper --type <Type>` (and `inputAdapter`, `appServiceRegistry`), then the field values from the inventory.
7. Scene: `nexus app.validate --fix` removes view and screen objects under `AppRunner`. Components whose class is no longer a MonoBehaviour are removed by editing the closed scene's YAML. Do not delete the B1.6 child objects blindly; see B5.4.
8. `nexus app.validate`: zero registry and scene errors; `nexus save`.

## B4. API mapping

| 6.x | 7.0 |
| --- | --- |
| `class XPageController : AppPageController` (MonoBehaviour) | `public sealed partial class XPageController : AppPageController` |
| `AppPage`, `AppPopup`, `AppFragment` (components) | gone: data in the registry, behavior in the runner and controller |
| `IAppView` | `in AppViewInfo` |
| controller `Page`, `Popup`, `Fragment` | `Id` (`PageId` / `PopupId` / `FragmentId`), `Runner` |
| `Page.ShowFragment(...)` | the controller's `ShowFragment(...)` |
| `GetShownFragment(...)` → `AppFragment` | → `FragmentId` (`None` means nothing shown) |
| `Page.Text` and similar | the controller's `Text` |
| `page.Root`, `FullRoot`, `SafeRoot` | the same on the controller, or `Runner.GetRoot(id)` |
| `AppRunner.CurrentPage` (`AppPage`) | `AppRunner.CurrentPage` (`PageId`) |
| `CurrentPage.PageId` | `Runner.GetViewId(CurrentPage)` |
| `page.Controller as T` | `Runner.TryGetController<T>(id, out var c)` |
| `CurrentPage.BackAction`, `CursorMode` | `Runner.GetBackAction(PageId)`, `GetCursorMode(PageId)` |
| `new PageId("x")` | `NavTargets.X_Page`; dynamically `Runner.TryFindPage("x", out var id)` |
| `PageId.Id` (`long`), `FromRaw` | gone; `Index` lives in memory only, store the string ID |
| `AppFragment.IsVisible` | `Runner.IsShown(FragmentId)` |
| an action class on a non-`Button` did nothing | it acts on click |
| `LocBinding` was a class | a `readonly struct` handle with the same members; `binding == null` → `!binding.IsValid` |
| `[Inject] ErrorScreen` + `Show`, `Dismissed` | `Runner.ShowError(msg)`, `OnErrorDismissed` |
| `[Inject] CriticalScreen` + `Show(...)` | `Runner.ShowCritical(msg, canReboot, onReboot)` or `(msg, exception)`, quit via `CriticalQuit` |
| `LoadingScreen.IsVisible`, `.Text` | `Runner.IsLoadingScreenVisible`, `Runner.SetLoadingProgress(fraction, status)` |
| screen controllers were MonoBehaviours | plain classes; without a controller the name contract applies; unsubscribe in `OnUnmount` |
| a 1 s pause with `withScreen` | the screen's minimum visible time from the registry (0.4 s) |
| `RestartBoot()` reloaded the scene | `Restart(RestartReason.User)`; `RestartBoot` is its short form |
| a project's own "eternal" `DontDestroyOnLoad` | release it in a service's `Destroy`, or `AppRunner.IgnoreOnRestart` |
| `AppBootstrapper`, `AppServiceRegistry` were MonoBehaviours | plain abstract classes in `[SerializeReference]` runner fields |
| `InputAdapter : MonoBehaviour` with `Update` | a plain class: poll in `Tick()`, unsubscribe in `Dispose()` |
| a service that ticks before `Ready` | `IAppServiceTick` |
| `IAppManipulatorBuilder.OnBuildButtonManipulator(IAppView, Button)` | `(in AppViewInfo, Button)` |
| `L.X` was `const string` | `LocKey`: use `"^X"` in `case`, attributes, `const`; `L.X.Length` → `L.X.Template.Length`; `(string)L.X` in `?:` and `new[]` |
| `AppViewTools.CreateView(..., scene)`, `SetRunnerObject` | `CreateView` without a scene, `SetRunnerField` |

New on the runner: a public `Back()` (in 6.x Back was only a layout button and the hardware button), `TopPopup`, `IsShown`, `GetViewId`, `GetRoot`, `TryGetController`, `LayerCount`/`LayerAt`/`GetLayer`, `EnsureLayer`, `IsRestarting`, and `HideCritical`.

Unchanged: runner navigation and popups (`SwitchToPage`, `SwitchToPrevPage`, `OpenPopup`, and so on), runner events, `NavTargets.*`, `IAppService*`, `AppSignals`, `SignalButton`, `Loc.*`, `Text.Set(...)`, `LocBinder`, `ILocTextProcessor`, `Track`, `MountToken`, `OnUnmount`, `OnLanguageChanged`, activation and focus hooks.

## B5. Controllers

1. **Unity lifecycle:** `Awake`/`Start` → `Initialize()`; `OnEnable` → `OnActivate()`; `OnDisable` → `OnDeactivate()`; `OnDestroy` → `OnUnmount()` (subscriptions through `Track`, long work on `MountToken`); `Update` → `IViewTick.Tick` (only while the view is visible); `FixedUpdate` moves to a service or game system; coroutines and `Invoke` → UniTask with `MountToken`.
2. **Inspector fields** move to a project `ScriptableObject` placed in `AppRunner.sharedObjects` and injected with `[Inject]`.
3. **`gameObject`, `transform`, `GetComponent`** are gone: components become services or configs through DI; `Debug.Log(…, this)` drops the context or uses `Runner`.
4. **View child objects** stay in the scene outside `AppRunner`; project code enables them (the controller in `OnActivate`/`OnDeactivate` through a scene service, or a service on `OnPageChanged`).
5. **Other views:** `Runner.TryGetController<T>(NavTargets.X_Page, out var c)`; anything needed constantly belongs in a service.
6. **`.Elements.cs`** is generated; replace your own `Root.Q` calls for named elements with the generated fields.
7. **Controller inheritance** becomes composition: the class is `sealed`.
8. **Several scenes with different service registries.** There is one view registry per project, so controllers of every view are created and receive `[Inject]` in every scene. A service that only one scene registers (an admin panel on desktop, self-update on mobile) breaks the boot of the other scene if injected; take it from the container instead: `[Inject] DependenciesContainer _container;` and `_container.TryGet(out _service)` in `Initialize`.
9. **A controller in its own assembly** (an asmref under a define, the assembly references the App assembly): since 7.1 the generator writes a separate factory `AppControllers.<Assembly>.cs` for it. If the assembly is not in the build, the view has no controller; check with `Runner.TryGetController`.

## B6. Other code

- **Screens:** custom controllers become plain classes, fades use LitMotion or UniTask, and `OnMount` subscriptions are released in `OnUnmount`. If a controller existed only to show the message, name the elements by the contract and remove it. A custom minimum visible time in the loading controller is no longer needed: the registry holds it.
- **Non-button elements with an action class** (B1.8): keep the intended ones and remove stray classes. Such an element must come from the layout, not from code.
- **Text processors:** the signatures are the same; `binding == null` → `!binding.IsValid`.
- **Elements detached and reattached by code:** plain text is already in the current language; if the element was detached for more than 300 frames, its binding may have been pruned, so set the text again on reattach.
- **Bootstrapper, input adapter, service registry:** plain classes; poll keys in `Tick()` and unsubscribe in `Dispose()`.
- **Long-lived objects** (`DontDestroyOnLoad`, static subscriptions) are released in the owning service's `Destroy`; otherwise a restart reports them as leaks. Intentionally eternal objects use `IgnoreOnRestart`; global settings use `IAppGlobalReset`.
- **A game world started by a service** stops in that service's `Destroy`, not in a scene object's `OnDestroy`: on restart, services are torn down before the scene unloads, while world panels are released with the scene.
- **Saves and networking:** store view IDs as strings. The old `long` is FNV-1a 64 of the ID string with the sign bit cleared.
- **Manipulators:** signatures per the table; tell views apart by `view.Kind` and `view.ViewId`.

## B7. Verification

1. `nexus refresh`: zero errors and no CS0618.
2. `nexus app.validate`: zero errors.
3. Play Mode: open every page (`app.open page`) and popup (`app.open popup`), take a screenshot of each, and check console errors since the start of the run.
4. Restart: `app.restart` from the menu and from inside the game, then `logs --grep Перезапуск`; expect a clean report or deliberately marked objects.
5. By hand: start page, hardware and layout Back, cursor modes, fragments, the loading screen on `withScreen` transitions, error and critical screens (including keyboard dismissal), the B1.8 action elements, live processor values, a language change on a visible and a hidden page.
6. Development build (Build tab, Development checkbox, so the build gets `APPCORE_DEV`): launch, `restart` from the AppDeck console, the leak report in the player log. The project's probe assembly uses `defineConstraints: UNITY_EDITOR || APPCORE_DEV || APPCORE_PROBES`, without `DEVELOPMENT_BUILD`.
7. Delete `migration-7.0.json` and commit to the migration branch.

## B8. Checklist

- [ ] The B1 inventory was collected before the package update.
- [ ] Nexus is 2.0.0-pre.19 or later; the App page was restored and applied.
- [ ] Registry: page order, Back, cursor, fragments, and screens match the inventory.
- [ ] No view objects or missing scripts under `AppRunner`; runner fields are filled.
- [ ] Controllers are `sealed partial`, without MonoBehaviour, `gameObject`, `transform`, or coroutines.
- [ ] Inspector fields live in a `ScriptableObject` through `sharedObjects` and `[Inject]`.
- [ ] View child objects are controlled by project code.
- [ ] View ID indices are never stored outside memory.
- [ ] `L.X` in constant contexts is fixed; processors do not compare `LocBinding` with `null`.
- [ ] Non-button action elements act only where intended.
- [ ] Restart is clean from the menu and from inside the game, in the editor and in a development build.
- [ ] `nexus refresh` and `nexus app.validate` are clean.
