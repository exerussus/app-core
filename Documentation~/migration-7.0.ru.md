# Миграция с AppCore 6.x на 7.0

[Справка](./reference.ru.md) | [English](./migration-7.0.en.md)

7.0 — ломающий выпуск. Вью (страницы, попапы, фрагменты) и скрины перестали быть объектами сцены и стали строками
реестра `NavigationSettings.asset`; контроллеры — обычные `sealed partial`-классы; id вью — плотный индекс;
`LocBinding` — хэндл. Публичный API раннера, `NavTargets`, `AppSignals`, `Loc` и `Text.Set` сохранены. Что такое
7.0 подробно — в [справке](./reference.ru.md).

Миграцию выполняют по шагам ниже, отдельного мигратора нет. Шаги рассчитаны на исполнение ИИ-сессией в проекте.

## B0. Перед началом

- Unity 6000.7 или новее: 7.0 старые версии не поддерживает.
- Проект на AppCore **6.x с вёрсткой 4.x** (один uxml со слоями). Если остались вью на двух файлах (3.x) — сначала
  `Exerussus/App/Migrate to 4.0` на 6.4.
- Рабочее дерево git чистое; миграция — отдельная ветка проекта.
- Nexus 2.0.0-pre.19 или новее: страница App лежит в пакете AppCore, и Nexus находит её корень сам. На более старом
  Nexus — Manage → «Найти корни плагинов».

## B1. Опись до обновления пакета (на 6.x)

После обновления компоненты `AppPage`, `AppPopup`, `AppFragment`, контроллеры-MonoBehaviour и скрины станут
пропавшими скриптами, и их данные можно будет достать только из YAML. Поэтому всё собирается **до** обновления в
`Assets/App/Settings/Editor/migration-7.0.json` (файл временный):

1. `nexus app.views` и `nexus app.runner` — все вью, порядок страниц в иерархии (первая — стартовая), поля раннера.
2. Для каждой страницы — «Назад», цель «Назад», «Курсор». Для фрагмента — владелец, хост, `unmountOnHide`.
3. Скрины: объект в `loadingScreen` / `errorScreen` / `criticalScreen`, его uxml, тип контроллера, затухание. Своего
   скрина нет — в 7.0 будет стандартный.
4. Типы `bootstrapper`, `inputAdapter`, `appServiceRegistry`, **значения их полей инспектора** и `sharedObjects`.
5. **Поля инспектора каждого контроллера** (страниц, попапов, фрагментов, скринов) — из YAML сцены.
6. **Дочерние объекты вью** (камеры, 3D-превью, частицы, аудио): в 6.4 они включались вместе с вью.
7. **Код** — места, где встречаются:
   - типы и члены вью: `AppPage`, `AppPopup`, `AppFragment`, `IAppView`, `.Controller`, `CurrentPage.`,
     `new PageId(`, `new PopupId(`, `new FragmentId(`, `FromRaw(`, `.Id` у id вью;
   - скрины и обвязка раннера: `ErrorScreen`, `CriticalScreen`, `LoadingScreen`, `AppBootstrapper`, `InputAdapter`,
     `AppServiceRegistry`, `IAppManipulatorBuilder`;
   - Unity внутри контроллеров: `GetComponent`, `gameObject`, `transform`, `StartCoroutine`, `Awake`, `Start`,
     `OnEnable`, `OnDisable`, `OnDestroy`, `Update`, `LateUpdate`, `FixedUpdate`;
   - локализация: `case L.`, `L.` в атрибутах и `const`, члены строки у `L.X`, `L.X` в `?:` и `new[]`,
     `ILocTextProcessor` и `LocBinding` (особенно сравнение с `null`);
   - долгоживущее: `DontDestroyOnLoad`, `RestartBoot`.
8. **Вёрстка:** элементы, которые не `Button`, но несут класс навигации, «назад» или `signal-button`. В 6.x они не
   срабатывали, в 7.0 сработают. «Назад» на таком элементе — затемнение: срабатывает только клик по нему самому.

## B2. Обновление пакетов

1. Nexus — 2.0.0-pre.19 или новее (порядок обновления пакетов не важен: страница App — часть AppCore).
2. AppCore — `#v7.0.0` в `Packages/manifest.json`.
3. Ждать компиляции, затем Restore + Apply страницы App. Ошибки компиляции и пропавшие скрипты в сцене на этом шаге
   ожидаемы — их закрывают B4 и B5.

## B3. Реестр вместо сцены

1. `nexus app.generate` — канонические uxml, классы действий и число элементов с действием, `NavTargets`,
   `.Elements.cs`, фабрика, стандартные скрины.
2. Порядок и стартовая страница: `nexus app.order page <стартовая> <остальные по описи>`.
3. Страницы: `nexus app.page.set <id> --back ... --cursor ...`.
4. Фрагменты: `nexus app.fragment.set <id> --in page:<owner> --host <host> [--unmount-on-hide true]`.
5. Скрины. Свой из описи — `nexus app.screen.set loading --uxml <path> --controller <Type> --fade <s>` (так же
   `error`, `critical`) либо вёрстка в `Assets/App/Screens/<Вид>/<вид>.uxml` и контроллер
   `App.Screens.App<Вид>ScreenController` — подхватятся сами. Своего нет — ничего не делать. Загрузка не нужна —
   `app.screen.set loading --off`.
6. Раннер: `nexus app.runner.set bootstrapper --type <Type>` (и `inputAdapter`, `appServiceRegistry`), затем значения
   их полей из описи.
7. Сцена: `nexus app.validate --fix` удаляет под `AppRunner` объекты вью и скринов. Компоненты, класс которых больше
   не MonoBehaviour, удаляются правкой YAML закрытой сцены. Дочерние объекты из B1.6 не удалять вслепую — по B5.4.
8. `nexus app.validate` — ноль ошибок реестра и сцены; `nexus save`.

## B4. Соответствия API

| 6.x | 7.0 |
| --- | --- |
| `class XPageController : AppPageController` (MonoBehaviour) | `public sealed partial class XPageController : AppPageController` |
| `AppPage`, `AppPopup`, `AppFragment` (компоненты) | нет: данные в реестре, поведение в раннере и контроллере |
| `IAppView` | `in AppViewInfo` |
| контроллер: `Page`, `Popup`, `Fragment` | `Id` (`PageId` / `PopupId` / `FragmentId`), `Runner` |
| `Page.ShowFragment(...)` | `ShowFragment(...)` контроллера |
| `GetShownFragment(...)` → `AppFragment` | → `FragmentId` (`None` — ничего) |
| `Page.Text` и т.п. | `Text` контроллера |
| `page.Root`, `FullRoot`, `SafeRoot` | те же у контроллера или `Runner.GetRoot(id)` |
| `AppRunner.CurrentPage` (`AppPage`) | `AppRunner.CurrentPage` (`PageId`) |
| `CurrentPage.PageId` | `Runner.GetViewId(CurrentPage)` |
| `page.Controller as T` | `Runner.TryGetController<T>(id, out var c)` |
| `CurrentPage.BackAction`, `CursorMode` | `Runner.GetBackAction(PageId)`, `GetCursorMode(PageId)` |
| `new PageId("x")` | `NavTargets.X_Page`; динамически — `Runner.TryFindPage("x", out var id)` |
| `PageId.Id` (`long`), `FromRaw` | нет; `Index` — только в памяти, хранить строку |
| `AppFragment.IsVisible` | `Runner.IsShown(FragmentId)` |
| класс действия на не-`Button` не срабатывал | срабатывает по клику |
| `LocBinding` — класс | `readonly struct`-хэндл с теми же членами; `binding == null` → `!binding.IsValid` |
| `[Inject] ErrorScreen` + `Show`, `Dismissed` | `Runner.ShowError(msg)`, `OnErrorDismissed` |
| `[Inject] CriticalScreen` + `Show(...)` | `Runner.ShowCritical(msg, canReboot, onReboot)` или `(msg, exception)`, выход — `CriticalQuit` |
| `LoadingScreen.IsVisible`, `.Text` | `Runner.IsLoadingScreenVisible`, `Runner.SetLoadingProgress(доля, статус)` |
| контроллеры скринов — MonoBehaviour | обычные классы; без контроллера — договор имён; отписки в `OnUnmount` |
| пауза 1 с при `withScreen` | минимум показа экрана из реестра (0,4 с) |
| `RestartBoot()` — перезагрузка сцены | `Restart(RestartReason.User)`; `RestartBoot` — краткая форма |
| свой «вечный» `DontDestroyOnLoad` | освобождать в `Destroy` сервиса или `AppRunner.IgnoreOnRestart` |
| `AppBootstrapper`, `AppServiceRegistry` — MonoBehaviour | обычные абстрактные классы, поля раннера `[SerializeReference]` |
| `InputAdapter : MonoBehaviour` с `Update` | обычный класс: опрос в `Tick()`, отписки в `Dispose()` |
| сервис с тиком до `Ready` | `IAppServiceTick` |
| `IAppManipulatorBuilder.OnBuildButtonManipulator(IAppView, Button)` | `(in AppViewInfo, Button)` |
| `L.X` — `const string` | `LocKey`: в `case`, атрибутах, `const` — `"^X"`; `L.X.Length` → `L.X.Template.Length`; в `?:` и `new[]` — `(string)L.X` |
| `AppViewTools.CreateView(..., scene)`, `SetRunnerObject` | `CreateView` без сцены, `SetRunnerField` |

Новое у раннера: публичный `Back()` (в 6.x «назад» было только кнопкой в вёрстке и аппаратной кнопкой), `TopPopup`,
`IsShown`, `GetViewId`, `GetRoot`, `TryGetController`, `LayerCount` / `LayerAt` / `GetLayer`, `EnsureLayer`,
`IsRestarting`, `HideCritical`.

Без изменений: навигация и попапы раннера (`SwitchToPage`, `SwitchToPrevPage`, `OpenPopup` и т.д.), события раннера,
`NavTargets.*`, `IAppService*`, `AppSignals`, `SignalButton`, `Loc.*`, `Text.Set(...)`, `LocBinder`,
`ILocTextProcessor`, `Track`, `MountToken`, `OnUnmount`, `OnLanguageChanged`, хуки активации и фокуса.

## B5. Контроллеры

1. **Жизненный цикл Unity:** `Awake`/`Start` → `Initialize()`; `OnEnable` → `OnActivate()`; `OnDisable` →
   `OnDeactivate()`; `OnDestroy` → `OnUnmount()` (подписки — `Track`, долгое — `MountToken`); `Update` →
   `IViewTick.Tick` (только пока вью видимо); `FixedUpdate` — в сервис или игровую систему; корутины и `Invoke` →
   UniTask с `MountToken`.
2. **Поля инспектора** — в `ScriptableObject` проекта, ассет в `AppRunner.sharedObjects`, в контроллер через
   `[Inject]`.
3. **`gameObject`, `transform`, `GetComponent`** — нет: компоненты становятся сервисами или конфигами через DI;
   `Debug.Log(…, this)` — без контекста или с `Runner`.
4. **Дочерние объекты вью** остаются в сцене вне `AppRunner`; их включает код проекта (контроллер в
   `OnActivate`/`OnDeactivate` через сервис сцены или сервис по `OnPageChanged`).
5. **Чужие вью** — `Runner.TryGetController<T>(NavTargets.X_Page, out var c)`; постоянно нужное — в сервис.
6. **`.Elements.cs`** руками не править; свои `Root.Q` по именованным элементам заменить сгенерированными полями.
7. **Наследование контроллеров** заменить композицией: класс `sealed`.
8. **Несколько сцен с разными реестрами сервисов.** Реестр вью один на проект: контроллеры всех вью создаются и
   получают `[Inject]` в каждой сцене. Сервис, который регистрирует только одна сцена (админка на десктопе,
   автообновление на мобильной), через `[Inject]` уронит загрузку другой сцены — его берут из контейнера:
   `[Inject] DependenciesContainer _container;` и `_container.TryGet(out _service)` в `Initialize`.
9. **Контроллер в своей сборке** (asmref под define, сборка ссылается на сборку App) — с 7.1 генератор кладёт
   для неё отдельную фабрику `AppControllers.<Сборка>.cs`; нет сборки в билде — вью без контроллера, проверка —
   `Runner.TryGetController`.

## B6. Прочий код

- **Скрины:** свои контроллеры — обычные классы, затухание на LitMotion или UniTask, подписки из `OnMount` снимаются
  в `OnUnmount`. Если контроллер был нужен только ради сообщения — назвать элементы по договору и убрать его. Свой
  минимум показа в контроллере загрузки не нужен: его держит реестр.
- **Элементы с классом действия, которые не кнопки** (B1.8): задуманное оставить, лишний класс убрать. Такой элемент
  должен быть в вёрстке, а не создаваться кодом.
- **Процессоры строк:** сигнатуры те же; `binding == null` → `!binding.IsValid`.
- **Элементы, снятые с панели и возвращённые кодом:** обычный текст уже на текущем языке; если элемент был снят дольше
  300 кадров, его привязку могли убрать — при возвращении поставить текст заново.
- **Бутстраппер, адаптер ввода, реестр сервисов** — обычные классы; опрос клавиш — в `Tick()`, отписки — в `Dispose()`.
- **Долгоживущее** (`DontDestroyOnLoad`, статические подписки) освобождать в `Destroy` сервиса-владельца, иначе
  перезапуск назовёт это утечкой. Намеренно вечное — `IgnoreOnRestart`; глобальные настройки — `IAppGlobalReset`.
- **Игровой мир**, который запускает сервис, останавливать в `Destroy` этого сервиса, а не в `OnDestroy` объекта
  сцены: при перезапуске сервисы разбираются до выгрузки сцены, а панели мира освобождаются вместе со сценой.
- **Сохранения и сеть:** id вью хранить строкой. Старый `long` — FNV-1a 64 по строке id со сброшенным знаковым битом.
- **Манипуляторы:** сигнатуры по таблице; вью различать по `view.Kind` и `view.ViewId`.

## B7. Проверка

1. `nexus refresh` — ноль ошибок и CS0618.
2. `nexus app.validate` — ноль ошибок.
3. Play: пройти все страницы (`app.open page`) и попапы (`app.open popup`), снимок на каждом, ошибки консоли с начала
   прогона.
4. Перезапуск: `app.restart` с меню и изнутри игры, `logs --grep Перезапуск` — «чистый» или осознанно отмеченные
   объекты.
5. Вручную: стартовая страница, «назад» с аппаратной кнопки и из вёрстки, курсор, фрагменты, экран загрузки на
   переходах `withScreen`, ошибка и крит (и их закрытие с клавиатуры), элементы с действием из B1.8, тексты с живыми
   значениями процессора, смена языка на открытой и на скрытой странице.
6. Отладочная сборка (вкладка «Сборка», галочка Development — в сборку входит `APPCORE_DEV`): запуск, `restart` из
   консоли AppDeck, отчёт об утечках в логе плеера. Сборка проб проекта — `defineConstraints:
   UNITY_EDITOR || APPCORE_DEV || APPCORE_PROBES`, без `DEVELOPMENT_BUILD`.
7. Удалить `migration-7.0.json`, коммит в ветку миграции.

## B8. Чек-лист

- [ ] Опись B1 собрана до обновления пакета.
- [ ] Nexus 2.0.0-pre.19 или новее; страница App — Restore + Apply.
- [ ] Реестр: порядок страниц, «Назад», «Курсор», фрагменты, скрины — по описи.
- [ ] Под `AppRunner` нет объектов вью и пропавших скриптов; поля раннера заполнены.
- [ ] Контроллеры — `sealed partial`, без MonoBehaviour, `gameObject`, `transform`, корутин.
- [ ] Поля инспектора — в `ScriptableObject` через `sharedObjects` и `[Inject]`.
- [ ] Дочерние объекты вью управляются кодом проекта.
- [ ] Индекс id вью нигде не хранится вне памяти.
- [ ] `L.X` в константных контекстах поправлены; процессоры не сравнивают `LocBinding` с `null`.
- [ ] Элементы с классом действия, которые не кнопки, срабатывают только там, где задумано.
- [ ] Перезапуск чистый с меню и изнутри игры, в редакторе и в dev-сборке.
- [ ] `nexus refresh` и `nexus app.validate` чистые.
