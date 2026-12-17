# Справка по AppCore

[Русский README](./README.ru.md) | [English README](../README.md) | [Миграция с 6.x](./migration-7.0.ru.md)

UI-каркас приложения на UI Toolkit: машина загрузки, навигация по страницам, стек попапов, фрагменты,
стандартные скрины, перезапуск приложения и безопасная зона. Версия 7.0: вью — строки реестра, а не объекты
сцены; состояние раннера — плоские массивы.

## Структура

Папка = подсистема. Один публичный тип на файл, имя файла = имя типа. Неймспейс обычно повторяет папку; исключения:
`Boot` (`AppCarryOver`, `RestartReason`, `RestartInfo`) — `Exerussus.AppCore`, `Primitives` (`UiRing`, `UiShapes`) —
`Exerussus.AppCore.UI`, всё в `Deck/` — `Exerussus.AppCore.Deck`, атрибуты выпадающих списков — без неймспейса.

```
Runtime/
├── AppRunner.cs             хребет: инспектор, Awake/Update/OnDestroy, UI-слои
├── AppRunner.Boot.cs        машина загрузки и терминальные состояния
├── AppRunner.Navigation.cs  переходы между страницами
├── AppRunner.Popups.cs      стек попапов
├── AppRunner.Fragments.cs   фрагменты в хостах вью
├── AppRunner.Views.cs       монтирование вью: обход дерева, таблица действий, тик
├── AppRunner.Screens.cs     экран загрузки, ошибка, крит
├── AppRunner.Restart.cs     перезапуск приложения и проверка утечек
├── AppRunner.Layers.cs      стек слоёв
├── AppRunner.SafeArea.cs    кадр и безопасная зона
├── AppRunner.Overlay.cs     строка версии
├── AppCorePaths.cs          фиксированная раскладка Assets/App и правила имён
├── Boot/                    AppBootstrapper, BootState, BootProgress, BootHaltException, RestartReason, AppCarryOver
├── Build/                   BuildInfo
├── Navigation/              NavigationSettings (реестр), PageId, PopupId, ViewNames
├── Views/                   контроллеры вью, ViewTable, ViewRoot, слои, Bleed, AppControllers (фабрика)
├── Screens/                 ScreenHost, контроллеры скринов, ScreenNames, стандартная вёрстка Defaults/
├── Layers/                  AppLayer, порядок слоёв
├── Primitives/              UiRing, UiShapes
├── Localization/            Loc, LocBinder, LocKey, таблицы, проходы
├── Services/                IAppService, IAppServiceUpdate, IAppServiceTick, IAppGlobalReset, IAppManipulatorBuilder
├── Signals/                 AppSignals, SignalButton
├── Input/                   InputAdapter
├── Layout/                  FramePolicy, ScreenMetrics, SafeAreaInsets
├── UI/                      UI-набор (отдельная сборка, нужен LitMotion)
└── Internal/                ListenerList, BoundedStack, PageHistory
Editor/
├── Tools/                   AppRegistry, AppScreens, AppViewTools, AppValidator, AppNavigation
├── Views/                   генерация контроллеров, .Elements.cs, NavTargets, фабрики
├── Build/  Text/  Localization/  Analytics/  Audio/  Deck/  UI/
└── NexusPlugins/app         страница App для Nexus
```

## Ключевые понятия

- **Реестр** — `Assets/App/Settings/NavigationSettings.asset`, единственный источник правды о вью. Страницы,
  попапы, фрагменты и скрины — его строки, колонками: uxml, «Назад», «Курсор», владелец и хост фрагмента, классы
  действий и т.д. В сцене один объект приложения — `AppRunner`.
- **Вью** — страница, попап или фрагмент: строка реестра, вёрстка и необязательный контроллер.
- **Контроллер** — обычный класс `public sealed partial class <Type><Вид>Controller : App<Вид>Controller`, не
  MonoBehaviour. Создаётся сгенерированной фабрикой, получает `[Inject]`.
- **Id вью** — `PageId`, `PopupId`, `FragmentId`: плотный индекс, константы `NavTargets.X_Page`. Индекс живёт
  только в памяти; хранить — строковый id (`GetViewId`, `TryFindPage`).
- **Скрин** — загрузка, ошибка, крит. Скрин **никогда не касается контейнера зависимостей**: всё приходит
  аргументами, поэтому он доступен на любом этапе загрузки, в том числе когда упала сама регистрация DI.

## Машина загрузки

```
CoveringScreen → PreBootstrap → RegisteringServices → InitializingCore
               → InitializingServices → PostBootstrap → Ready
```

Плюс два терминальных состояния:

- **Failed** — шаг упал с исключением. Ядро показывает крит с перезапуском и выходом; подробности исключения —
  в редакторе и dev-сборке.
- **Halted** — сервис бросил `BootHaltException` (гейт, регион-лок). Это не ошибка: инициатор уже показал свой
  скрин, поэтому ядро аварийный оверлей не рисует.

Вью регистрируются в `InitializingCore` **до** асинхронной инициализации сервисов, чтобы сервис мог открыть
попап из своего `Initialize`. Синхронные шаги проходят цепочкой за один кадр.

`stepTimeoutSeconds` включает watchdog на асинхронный шаг: зависший `await` превращается в видимый `Failed`.
Ноль — выключено. `IAppServiceTick` тикает с регистрации сервисов в любом состоянии, `IAppServiceUpdate` — после
`Ready`.

## Монтирование вью

По умолчанию вью разворачивает uxml при первом показе; `prewarmPages` — прогрев всех страниц после инициализации
сервисов. Порядок:

```
создание контроллера (фабрика) → [Inject]
первое монтирование: CloneTree → один обход дерева (имена → слоты, хосты фрагментов, тексты) → BindElements()
→ Initialize() → проход по элементам с действиями → манипуляторы → OnPageMounted
вход: OnActivate → OnShow        уход: OnHide → [экран загрузки] → OnDeactivate
снос вёрстки: OnUnmount → отмена MountToken и подписок Track
```

Подписки из `Initialize` — в `Track(IDisposable)`, долгие операции — на `MountToken`. Токен жизни приложения —
`AppRunner.LifetimeToken` (отменяется и уничтожением раннера, и перезапуском). Контроллер, которому нужен кадр,
реализует `IViewTick`: тикают только видимые вью.

Повторный `OpenPopup` / `SwitchPopup` уже открытого попапа: наверху стека — ничего не происходит, ниже по
стеку — предупреждение и отказ.

## Действия

Декларативная навигация — классами в вёрстке: `.to-<id>__navigation`, `.open-<id>__navigation`,
`.to-back-page__navigation`, сигнал — `signal-button` (id = имя элемента) или `SignalButton`.

- **Кнопка** выполняет действие из своего `clicked`, как в 6.x: после обработчиков контроллера, одинаково для мыши,
  касания, клавиатуры и геймпада, и не зависит от всплытия клика. Кнопка проверяется по всем классам действий
  проекта — и созданная кодом в `Initialize`, и получившая класс там же.
- **Действие получает любой элемент с классом**, не только кнопка: затемнение, карточка. Такие элементы берутся только
  из вёрстки вью (созданный кодом — только кнопка); клик и submit всплывают до корня вью, где на них два
  обработчика без замыканий на элемент. Выполненное действие останавливает событие: вью-владелец фрагмента вторым
  не срабатывает.
- **«Назад» на элементе, который не кнопка, — затемнение**: срабатывает клик только по нему самому, а не по панели
  внутри. Затемнение можно делать и родителем панели, и соседом.
- **Элемент управления забирает клик себе** — кнопки (и без фокуса), поля, переключатели, ползунки: переключатель
  внутри карточки её действие не запускает. Выделяемый текст элементом управления не считается.
- Отключённый элемент не срабатывает; во время перезапуска действия не выполняются.

## Папка Assets/App

Папка целиком принадлежит AppCore, пути — константы `AppCorePaths`:

```
Assets/App/
├── Settings/      NavigationSettings.asset (реестр), BuildInfo.asset, TextSettings.asset, build-config.json
├── Pages/<Type>/  <id>.uxml, <Type>PageController.cs (+ .Elements.cs)
├── Popups/<Type>/ <id>.uxml, <Type>PopupController.cs (+ .Elements.cs)
├── Fragments/<Type>/ <id>.uxml, <Type>FragmentController.cs (+ .Elements.cs)
├── Screens/<Вид>/ своя вёрстка скрина <вид>.uxml и App<Вид>ScreenController.cs (необязательно)
├── Styles/        Navigation.uss (генерируется), Tags.uss, AppStyle.uss
├── UIToolkit/     App Settings (PanelSettings), App Text Settings, AppTheme.tss
└── Generated/     NavTargets.cs, AppControllers.cs, LocKeys.cs
```

Канонический uxml и контроллер находятся по id сами: генератор при импорте и `nexus app.generate` проставляют
колонку uxml, классы действий и число элементов с действием, которые не кнопки (без вложенных шаблонов и содержимого
хостов фрагментов — их раннер проверяет отдельно). Колонки производные: Undo их не откатывает, расхождение с вёрсткой
валидатор считает ошибкой. Строка, собранная кодом, без счёта — раннер проверит все элементы. Контроллер `partial`: вторая
половина `.Elements.cs` держит поля всех именованных элементов и перегенерируется при каждом импорте вёрстки.
Повторяющиеся имена — ошибка валидатора. Проверка всего проекта — `nexus app.validate`.

### Контроллеры в других сборках

Фабрика `Generated/AppControllers.cs` компилируется в сборку папки `Assets/App`. Контроллер может лежать в своей
сборке, которая сама ссылается на сборку App, — например, asmref под define: админка только в редакторе и
админской сборке, автообновление только на мобильных. Тогда генератор пишет для этой сборки отдельную фабрику
`AppControllers.<Сборка>.cs` рядом с её первым (по пути) контроллером; она регистрируется через
`AppControllers.Add`, раннер опрашивает её после главной. Сборки нет в билде — нет и её фабрики, вью работает без
контроллера (наличие проверяется `Runner.TryGetController`). Так же раскладываются контроллеры скринов. Фабрики
сборок, где контроллеров не осталось, генерация удаляет; `app.validate` сверяет все файлы фабрик с реестром.

## Вёрстка: один uxml со слоями

```xml
<ui:UXML xmlns:ui="UnityEngine.UIElements" xmlns:ac="Exerussus.AppCore.Views">
    <ac:FullLayer> …фон, арт, диммер — до выреза… </ac:FullLayer>
    <ac:SafeLayer> …кнопки и текст — внутри безопасной зоны… </ac:SafeLayer>
</ui:UXML>
```

Любой слой можно опустить; вёрстка без слоёв целиком считается безопасной. Полная зона — только фон: текст и
интерактив там валидатор считает ошибкой. Фон до края у элемента безопасной зоны — `<ac:Bleed sides="Top">`.
Фрагменту слои не нужны: полноэкранность решает хост.

## Стек слоёв

`AppLayerOrder`: World 100, Hud 200, Pages 300, Popups 400, Modal 500, Notices 600, Tooltip 700, Drag 800,
Screens 900, Debug 1000. Слой — `AppLayer` с полями `Root`, `Full` (`FullLayer`) и `Safe` (`SafeLayer`). Сервис заводит свой слой через
`Runner.EnsureLayer(order, name)`, и тот встаёт в стек на своё место. `nexus ui.layers` — стек, в Play живой.

## Скрины

Три скрина ядра: загрузка, ошибка (закрываемая), крит (терминальный). Строка реестра: вёрстка, контроллер,
затухание, порог показа, минимум показа, «выключен».

1. **Ничего не делать** — редактор ставит стандартную вёрстку пакета (`Runtime/Screens/Defaults`).
2. **Перекрасить** — `nexus app.screen.scaffold loading|error|critical|all [--controller]` копирует её в
   `Assets/App/Screens/<Вид>/<вид>.uxml`; вёрстка и контроллер `App.Screens.App<Вид>ScreenController` по этому
   пути подхватываются сами, удалённые возвращают стандартные.
3. **Заменить** — своя вёрстка с именами из договора.

Договор по именам (`ScreenNames`), контроллер не обязателен: загрузка — `progress` (`UiRing` или `ProgressBar`),
`status`; ошибка — `message`, `close`; крит — `title`, `message`, `details`, `reboot`, `quit`. Имена связываются
только у своего вида: `close` на крите его не прячет. Пустые подписи заполняются встроенными строками; `details`
виден только в редакторе и dev-сборке. Фокус при показе — на «Закрыть» у ошибки (кроме ошибки под видимым
критом) и на «Перезапустить» у крита. Ошибка или крит, запрошенные до монтирования скринов, показываются сразу
после него.

Загрузка: порог показа 0,15 с (только `SetForceScreen`), минимум показа 0,4 с, прогресс бута ведёт раннер,
свой — `Runner.SetLoadingProgress(доля, статус)`, неизвестный прогресс — кольцо крутится. Переход с экраном,
начатый во время порога, поднимает экран сразу.

`await RaiseCover()` поднимает экран загрузки сразу (без порога показа) и ждёт, пока он закроет кадр; `ReleaseCover()`
снимает его (минимум показа из реестра действует). Для смены картинки внутри страницы (переход между мирами в игровой
странице): закрыть, загрузить, снять. Держит экран, как `SetForceScreen`.

`SetForceScreen(true/false)` держит экран поверх навигации. Пара «включить — выключить» поверх экрана, который уже
держал бут или переход, его не снимает — снимет владелец. Одно выключение без включения снимает и экран бута: так
из `Initialize` сервиса показывают попап-гейт (попапы ниже скринов).

Управление — через раннер: `ShowError(message)` и `OnErrorDismissed`, `ShowCritical(message, canReboot, onReboot)`
и `ShowCritical(message, exception)`, `HideCritical()`, `CriticalQuit`, `SetForceScreen`, `IsLoadingScreenVisible`.
Свой `onReboot` вызывается один раз, крит перед ним прячется; «Выход» после неудачного своего перезапуска
работает. Контроллеры скринов — обычные классы: `OnMount` / `OnUnmount`, `LoadingScreenController` (`OnShow`,
`OnHide`, `OnProgress`, `OnInterrupted` — показ или скрытие перебиты, погасите свою анимацию),
`ErrorScreenController`, `CriticalScreenController`. Исключение в контроллере скрина идёт в лог: экран всё равно
показывается и прячется, ввод не блокируется.

```
nexus app.screen.set loading|error|critical [--uxml <путь>|""] [--controller <тип>|none] [--fade с] [--delay с] [--min с] [--off|--on] | --clear
nexus app.views screen
```

Контроллер по канону подключается, только если файл объявляет `App.Screens.App<Вид>ScreenController` нужного
базового типа, иначе — предупреждение в отчёте сверки. `--controller none` его не отключает, пока файл есть.
`--controller` и `--clear` в Play отказывают; сверка, пропущенная в Play, проходит при выходе из него.

## Перезапуск приложения

`Runner.Restart(reason, message, carry)` возвращает приложение «в самое начало», как если бы его запустили снова:
приветствие, логин, обновление. Причины: `User`, `Critical` (кнопка крита), `Update`, `Server`, `Custom`.

1. Запрос с любого потока; повторный во время перезапуска склеивается с первым (причина первая, багаж дописывается).
2. Бут, переходы и `LifetimeToken` отменяются сразу; ввод закрыт.
3. Ошибка и крит прячутся, мгновенно показывается экран загрузки, приходит `OnRestarting`.
4. Разборка: вью, скрины, сервисы (`Destroy` в обратном порядке), адаптер ввода.
5. Сброс глобального: `timeScale`, курсор, пауза звука, затем `IAppGlobalReset` у сервисов.
6. Стартовая сцена загружается заново в режиме Single, бут идёт с нуля. Стартовая — активная сцена первого бута, как
   в 6.x: раннер в аддитивной UI-сцене перезапускает базовую сцену, а она подгружает UI-сцену сама.

Каждый шаг изолирован: исключение в колбэке отмены, разборке или сбросе идёт в лог, сцена всё равно загружается.
Перезапуск из `PreInitialize` или `Initialize` сервиса останавливает бут на месте: следующие сервисы не
инициализируются. Пока идёт перезапуск, навигация, попапы и фрагменты молча отбрасываются.

Через перезапуск переходят только багаж `AppCarryOver` (`Set<T>`, `TryGet<T>`; ровно на один перезапуск, приходит
в DI) и `Runner.LastRestart` (причина, сообщение, номер). Перезапуск, не дошедший до загрузки сцены (раннер
уничтожен), не переходит в следующий бут. Запрос с другого потока, пришедший за время разборки, склеивается с
идущим перезапуском; запрос к уже разобранному раннеру — предупреждение в лог.

Проверка утечек — в редакторе и dev-сборке, одной строкой после бута (и после бута, ушедшего в Failed или
Halted): пережившие разборку объекты `DontDestroyOnLoad` и подписки на `AppSignals` (с `SubscribeAll`),
`Loc.Changed` и `Loc.KeysRefreshed` сверх счёта свежего запуска. Раннер просыпается раньше объектов сцены
(`DefaultExecutionOrder(-10000)`), поэтому их подписки в счёт не попадают. Намеренно долгоживущее —
`AppRunner.IgnoreOnRestart(go)`.

Договор: всё долгоживущее принадлежит сервису и освобождается в его `Destroy`. `Destroy` получает каждый
зарегистрированный сервис, и тот, чей бут не дошёл до `Initialize` (перезапуск с крита после упавшего бута):
он проверяет, что успело подняться, и ничего не сохраняет из незагруженного состояния.

```
nexus app.restart [user|critical|update|server|custom] [--message текст]     (в Play)
restart <причина> [сообщение]                                                  (консоль AppDeck)
```

## Инструменты разработчика

Пробы, отчёт об утечках после перезапуска, контроль потока и предупреждения AppCore компилируются по своему символу
`APPCORE_DEV`, а не по символам Unity (`DEVELOPMENT_BUILD` в Unity 7000 убран). В редакторе они есть всегда. В
сборку символ добавляет вкладка «Сборка» страницы App, только для этой сборки и не трогая настройки проекта:
настройка профиля «Инструменты AppCore» — «С Development» (по галочке Development, по умолчанию), «Всегда»
(релизная сборка закрытого теста), «Нет». Сборка мимо страницы App — `APPCORE_DEV` в Scripting Defines профиля
Unity. `APPCORE_PROBES` по-прежнему включает одни пробы.

Режимы «в отладочных сборках» — AppDeck, строка версии, трассировка локализации, подробности крита, экспорт
аналитики в файлы — смотрят на `AppCoreDev.IsDevBuild`: символ `APPCORE_DEV` или плеер с галочкой Development.

## UI-набор

Сборка `Exerussus.AppCore.UI` (компилируется при наличии LitMotion): тосты, окно подтверждения, тултипы,
всплывающий текст, удержания, перетаскивание, вкладки, блок ввода, `UiFx` на LitMotion. Подключение —
`new AppUiService()` в реестре сервисов и `UiSettings` в «Shared Objects» раннера; шаблоны — `nexus ui.scaffold`.
После прогрева показ тостов, окна подтверждения и анимации не аллоцируют.

## Сигналы

`AppSignals` — шина верхнего слоя: `Raise(id, arg)`, `Subscribe(id, handler)`, `SubscribeAll`. Id и аргумент —
строки; для частых вызовов — `SignalId AppSignals.Id(string)` один раз и `Raise(SignalId)`. На геймплей шина не
рассчитана. Сигнальный элемент — класс `signal-button` (id = имя элемента) или
`<sig:SignalButton signal="shop.buy" arg="gold"/>` с `xmlns:sig="Exerussus.AppCore.Signals"`.

## Строка версии и BuildInfo

`BuildInfo` штампуется перед любым билдом (версия, хэш, профиль, платформа, время) и
откатывается после. `AppRunner` рисует строку версии в углу полосы кадра — режим, угол,
прозрачность и формат настраиваются в Nexus → App → Сборка → BuildInfo.

## Шаги сборки

Контракт пре-/пост-процессов пайплайна сборки (Nexus → App → Сборка) — в
`Exerussus.AppCore.Editor.Build`: `BuildStep<TSettings>` с `[BuildStep(id, name, stage)]`,
`BuildStepContext`, `BuildTokens`, `IBuildStepHost` (UI настроек в стиле окна, личные файлы
в UserSettings). Пайплайн находит шаги во всех сборках проекта, так что свой шаг может
лежать в любом пакете со ссылкой на `Exerussus.AppCore.Editor`: нет пакета — нет шага.
Подробности и правила — в шапке `Editor/Build/Pipeline/BuildSteps.cs`.

Страница App для Nexus лежит в самом пакете: `Editor/NexusPlugins/app`, корень помечен
`Editor/NexusPlugins/nexus-plugins.json`. Nexus 2.0.0-pre.19+ находит его сам при смене пакетов, старее —
Manage → «Найти корни плагинов». Страница и runtime всегда одной версии.

Версия игры — `VersionBumper` (`Exerussus.AppCore.Editor.Build`): X.Y.Z, Android versionCode и iOS buildNumber
пишутся во все носители сразу — Project Settings, профили сборки с переопределением Player Settings и активные
настройки — и перечитываются; не сошлось — второй проход и предупреждение с именами носителей. Им пользуются
кнопки вкладки «Сборка», `nexus app.version` и шаг Android.

Встроенный пре-шаг **«Android: номер сборки и подпись»** (`android-signing`, ставится первым в пайплайне
Android-профиля): поднимает versionCode на 1 во всех носителях и подставляет keystore, алиас и оба пароля из личного
`UserSettings/…/android-signing.json` (в git не попадают). В настройках шага — «Выбрать», «Создать» (окно нового
keystore: PKCS12, RSA 2048, `keytool` из JDK Unity) и «Проверить» (`keytool -list` и `-certreq`: файл, пароль,
алиас, пароль алиаса). На других платформах шаг пропускается.

## Текст

`TextSettings` описывает наборы символов (кириллица и т.д.), сканирование исходников и цепочку
шрифтов. «Применить» в Nexus → App → Text прописывает настройки текста панели и допекает атласы;
перед билдом то же делается само, а символ вне всех шрифтов останавливает сборку.

## Локализация

Включается галочкой в `Assets/App/Settings/LocalizationSettings.asset` (меню Exerussus/App/Localization
Settings). Пока она снята, локализации нет вовсе: таблица не грузится, вёрстка не обходится, патчи не
принимаются, `Loc.Get` возвращает строку как есть.

- Ключ — строка с `^`: `text="^MENU_PLAY"` в uxml, `Loc.Get("^MENU_PLAY")` или `L.MENU_PLAY` в коде.
  Константы `L` генерируются в `Assets/App/Generated/LocKeys.cs` при каждом изменении таблицы.
- Таблица — один файл `.loc` (обычно `Assets/App/Localization/base.loc`), формат строковый:

  ```
  @language ru Русский plural=ru
  @language en English

  SCENARIO_COUNT
      ru.one: {0} сценарий
      ru.few: {0} сценария
      ru: {0} сценариев
      en.one: {0} scenario
      en: {0} scenarios
  ```

  Ключ — с начала строки, значения — с отступом; глубже — продолжение (перевод строки). `~` — удаление
  (в патче), `#` — комментарий, экранирование `\n \\ \s \~ \# \"`. Подробно — `LocFormat`.
- Аргументы: позиционные `{0}` и именованные `{count}` в одной строке.

  ```csharp
  Loc.Format("^HERO_POINTS_LEFT", ("count", 3));                    // без упаковки чисел (1–3 аргумента)
  Loc.Format("^SAVE_LOADED", ("name", world.Name), ("seconds", 1.25f));
  Text.Set(label, "^HERO_POINTS_LEFT", ("count", left));             // тот же count — повтор ничего не стоит
  ```

  Формат — после двоеточия, только из белого списка: стандартный (`N2`, `P0`, `F1` — буква и до двух
  цифр) или из `0 # . , % ‰ ; E e + -` и цифр (`0.0`, `#,##0`). Всё остальное в скобках — незнакомый токен
  и остаётся в строке как есть, даже если аргумент с таким именем передан: `{max:damage}`,
  `{max:ShieldGuardCost:a}` принадлежат проекту. Токен без аргумента остаётся без исключения и без лога
  (`WarnUnknownTokens` — предупреждать). `{имя|…}` зарезервировано под окончания внутри строки.
  `{{` и `}}` — буквальные скобки. Шаблон разбирается раз и кэшируется.
- Ключ без `^` (из скриптов, по сети): `Loc.GetKey("greet.friend")`, `TryGetKey`, `FormatKey`,
  `PluralKey` — тот же кэш, без склейки строк.
- Проходы (`ILocPass`) — доработка строки по ключу после перевода, подключаются как слои:
  `Loc.AddPass(id, pass, stage, owner, source)`, `RemovePass(es)`. Стадия `Pattern` — по шаблону до
  аргументов, результат кэшируется (род, подсветка, стиль речи); `Text` — по готовой строке на каждый
  показ (живые значения). `Wants` раз на шаблон сообщает зависимости строки; состояние сменилось —
  `Loc.RefreshPass(id)` или точечно `RefreshPass(id, "gold")`: пересобираются только строки с этой
  зависимостью, биндеры обновляют только их. Данные игрока и мода на стадии `Pattern` — через
  `Loc.Escape`. Проход мода (`LocSource.Mod`) подчиняется правилам слоёв модов (защищённые ключи,
  разметка). Упавший проход пропускается, лог — раз на ключ.
- Резолверы (`Loc.AddResolver`) — текст для ключа, которого нет ни в одном слое ни на одном языке
  (после фолбэков, до заглушки): `item.<id>.name` из каталога. Промахи кэшируются;
  `Loc.RefreshResolvers()` — после загрузки каталога.
- Выключить на запуск (сервер, тесты): `Loc.OverrideEnabled(false)` до первого обращения или
  `DisableInBatchMode` в настройках.
- `Loc` — только главный поток: кэш переводов не потокобезопасен. В редакторе и development-сборке вызов с
  другого потока — ошибка в лог.
- Окончания: `Loc.Plural("^SCENARIO_COUNT", n)`; правило языка — `plural=` в заголовке или по коду
  (`ru`, `pl`, `cs`, `en`, `fr`, `none`, своё — `PluralRules.Register`).
- Страницы, попапы, фрагменты и скрины переводят свою вёрстку сами при монтировании и пересобирают
  её на смене языка; скрытые вью — один раз при показе. Строки из кода — `Text.Set(label, "^KEY", args)` в
  контроллере (тот же шаблон и те же значения — ничего не стоит); свои подсчёты — в `OnLanguageChanged()`. Вне
  AppCore — свой `LocBinder` (его обязательно `Dispose`).
- `LocBinder` хранит привязки плоско: запись текста — структура в массиве, редкое (аргументы, оформление, разбор
  процессора) — отдельно и только у тех, кому нужно. Обычные тексты на смене языка пересобираются все, в том
  числе снятые с панели; снятые и не возвращённые дольше 300 кадров записи убираются (вернув такой элемент, текст
  ставят заново). Срок идёт с ухода с панели, а у обычных текстов — с первой уборки, заставшей их снятыми: элемент,
  вынутый на миг (пул шаблонов, вкладки), не теряется. На прицепление к панели подписан текст, на данные которого
  подписан процессор, и текст, изменившийся вне панели: он соберётся при возвращении.
- `ILocTextProcessor` дорабатывает строку после перевода (живые значения проекта): `Prepare` — раз на
  перевод (разбор, подписки через `LocBinding.Track`), `Build` — на изменение данных (склейка, после
  `LocBinding.Invalidate`). `LocBinding` — лёгкий хэндл (`readonly struct`, `IEquatable`): хранить можно, класть в
  списки и словари без упаковки; после отвязки элемента он устаревает (`IsValid`) и молча ничего не делает. Изменения собираются в одну очередь на биндер за кадр,
  неизменившийся видимый текст не пересобирается, `Suspend/Resume` — для скрытых деревьев. `ILocalizedElement` —
  составной элемент, который пересобирает часть текстов сам.
- `L.X` — `LocKey`: `Loc.Get(L.X)` — прямой индекс; неявно приводится к строке `"^X"` (в `case`, атрибутах и
  `const` — литерал `"^X"`). `Loc.Get("^X")` — сначала кэш по ссылке на строку, затем словарь.
- `ILocValueCatalog` (редактор) — каталог живых значений проекта для конструктора строк в Nexus:
  список значений, форматы, построение токена и предпросмотр.
- Патчи: `Loc.AddLayer(id, table, source, owner)`, `AddLayerFromText`, `AddLayerFromFile`. Порядок
  добавления = порядок применения (позже — главнее), приоритетов нет; id задаёт вызывающий и обязан быть
  уникальным (`appcore` и `base` заняты). Моду по умолчанию нельзя удалять ключи, трогать защищённые
  ключи и (по настройке) ставить теги разметки. `Loc.Batch()` — пачка слоёв одной пересборкой.
- История: `Loc.History(key, lang)` — кто поставил, заменил, удалил, что отклонено и почему, откуда
  фолбэк. Пишется по настройке Trace (Off / Editor / DevelopmentBuilds / Always). То же в AppDeck
  (`loc.lang`, `loc.where`, `loc.history`, `loc.missing`, `loc.layers`, `loc.passes`, `loc.reload`) и в Nexus → App →
  Локализация → Патчи.
- Перед сборкой ключи кода и вёрстки сверяются с таблицами (база и пакеты; Build Check: Off / Warn / Fail).

### Пакеты модулей

Пакет — `.loc` модуля (пака, мода, фичи) поверх базовой таблицы. Слои идут так: `appcore` → `base` →
пакеты → слои `AddLayer`.

- **В редакторе** пакеты находит каталог (`LocPackageCatalog`): маски из настроек (`Package Masks`,
  `Package Excludes`: `Assets/**/Localization/*.loc`, `Assets/StreamingAssets/Core/*/phrases/*.loc`; `**` — любые
  папки, `*` — часть имени) или провайдер проекта — класс `ILocPackageProvider` в редакторской сборке
  (свой порядок, моды вне проекта — только чтение, свои id); есть провайдер — маски не используются. По каталогу
  работают константы `L`, проверка перед сборкой, проверка символов шрифта и Nexus → App → Локализация.
- **В игре** — по `Package Loading`. `Auto`: AppCore кладёт пакеты сам — каталог запекается в настройки
  (импорт `.loc`, перед сборкой; ассет — ссылкой, файл в StreamingAssets — путём, читается с диска; на Android и
  WebGL пакеты из StreamingAssets так не прочитать). `Project`: свой загрузчик отдаёт пакеты одним вызовом —
  прежние пакеты владельца заменяются одной пересборкой:

  ```csharp
  var list = new List<LocPackage>();
  foreach (var pack in packsInLoadOrder)
      list.Add(LocPackage.FromFile("pack:" + pack.Id, pack.LocPath, pack.IsMod ? LocSource.Mod : LocSource.Project));
  Loc.SetPackages(this, list);      // ClearPackages(this) — снять
  ```

  Порядок списка — порядок применения (поздний главнее); группы разных владельцев — в порядке первой выдачи.
  Пустой список снимает пакеты владельца, но место группы остаётся за ним; освобождает место только
  `ClearPackages`. Авто-пакет с id, занятым другим слоем или пакетом, пропускается с предупреждением.
  `LocPackage.FromFile/FromText` по умолчанию читают нестрого (`LocFormat.ParseLenient`): строка с ошибкой
  отбрасывается, остальное принимается. Пакет из файла `Loc.Reload` перечитывает сам (горячая перезагрузка).
- **Рабочая копия** (`LocWorkspace`, редактор) — все таблицы каталога одной сводкой, как их сведёт игра. Правка
  ложится в файл, откуда пришло действующее значение слота (пакет только для чтения — перекрытием в записываемый
  файл после него), новый ключ — в выбранный пакет, снятое значение снимается во всех записываемых файлах;
  `RenameKey`, `DeleteKey`, `MoveKey`, `CreatePackage`. `Save` пишет только изменённые файлы; файл, изменённый на
  диске после чтения, — конфликт, ничего не пишется.
- **Употребления** (`LocUsages`) — «^KEY», константы `L.X` (ключ с точками `ui.save.count` → `L.ui_save_count`)
  и ключи без «^» по шаблонам из настроек (`Usage Patterns`: регулярка с группой `(?<key>…)`, расширения, папки,
  как переименовывать) и провайдерам `ILocUsageProvider`. `Scan` — все ключи одним обходом, `PlanRename` /
  `ApplyRename` — замена в употреблениях с сохранением BOM и переводов строк (файлы не в UTF-8 не трогаются).
  «^KEY» в YAML ассетов, префабов и сцен засчитывается только как значение поля целиком; комментарии C# не
  просматриваются. Встроенные правила смотрят в `Assets/` и во встроенные пакеты `Packages/<папка>/` с
  таблицами. Префикс из кода (строка на «.», «_» или «-» в конце) засчитывается, только если с него начинается
  известный ключ. «Употреблён / неизвестен / не употреблён» — единые правила `LocUsageIndex.IsUsed` /
  `Unknown` / `Unused` для сверки, проверки перед сборкой и Nexus; прерванный поиск помечен `Complete = false`.
- **Поле выбора ключа**: `[LocKey]` на string-поле (`[LocKey("greet.", caret: false)]` — префикс, хранить без «^»)
  или `LocKeyField` в своих редакторах — текст вместо ключа, поиск по тексту и ключу, новый ключ сразу в пакете.

## Навигация «назад»

Семантика одна на оба входа — аппаратную кнопку (`InputAdapter.OnBackPressed`) и кнопку
в вёрстке с классом `to-back-page__navigation`:

1. открыт попап — закрывается верхний попап;
2. иначе поле страницы «Назад»: `Previous` — возврат по стеку, `ToPage` — переход на цель;
3. `None` — кнопка в вёрстке возвращает по стеку, аппаратная не делает ничего.

Возврат по стеку снимает запись и не кладёт текущую страницу обратно: A→B→C→назад→назад приводит на A.
«Назад», отброшенный из-за идущего перехода, запись не теряет.

Курсор при входе на страницу — поле «Курсор» (`Keep` / `Lock` / `Unlock`).

Последний пункт намеренный: «назад» — осознанное свойство экрана, иначе системная кнопка
начала бы выкидывать пользователя с корневых страниц.

## Безопасная зона

Отступы выреза получает слой `SafeLayer` каждого вью и каждого слоя стека. `AppRunner` держит реестр слоёв и
переприменяет отступы только когда реально изменились безопасная зона, ориентация или
разрешение: в обычном кадре это несколько сравнений структур и выход, без аллокаций.

## Инструменты (без окон)

`AppViewTools`, `AppRegistry`, `AppScreens` и `AppNavigation` (сборка `Exerussus.AppCore.Editor`) делают то же, что
страница App в Nexus, но без диалогов — для автоматизации. CLI Nexus (все команды идемпотентны):

```
nexus app.views [page|popup|fragment|screen]          реестр со всеми колонками, контроллеры, скрины
nexus app.create page <id> [--controller] [--default] [--back none|previous|page:<id>] [--cursor keep|lock|unlock]
nexus app.create popup <id> [--controller]
nexus app.create fragment <id> --in <kind>:<id> [--host <host>] [--unmount-on-hide] [--controller]
nexus app.page.set <id> [--back ...] [--cursor ...] [--default]
nexus app.fragment.set <id> [--in <kind>:<id>] [--host <host>] [--unmount-on-hide true|false]
nexus app.order page <id> [<id> ...]                  порядок страниц (первая — стартовая)
nexus app.screen.set ... | app.screen.scaffold ...    скрины (см. «Скрины»)
nexus app.restart [причина] [--message текст]         перезапуск (в Play)
nexus app.delete popup shop [--strip-classes] [--keep-files] [--keep-id]
nexus app.uxml page settings | app.controller page settings
nexus app.generate | app.validate [--fix]
nexus app.runner | app.runner.create | app.runner.set bootstrapper|inputAdapter|appServiceRegistry --type <Type>
nexus ui.scaffold <toast|confirm|tooltip|floating-text|all> [--force] [--save] | ui.layers    (нужен LitMotion)
nexus app.deck "analytics.status" | app.deck --list
```

Команда, поменявшая код (`NavTargets`, фабрика, контроллер), ждёт компиляции и печатает её итог. `app.screen.scaffold`,
`ui.scaffold` и `app.validate --fix` в Play отказывают.

## AppDeck

Панель приложения поверх всего — консоль, быстрые действия, метрики. Отдельная сборка
`Exerussus.AppCore.Deck`: ядро о ней не знает, проект подключает её ссылкой в asmdef.

- **Запуск.** Поднимается сама до первой сцены, если `AppDeckSettings.asset` (создаётся в
  `Assets/App/Settings` и кладётся в Preloaded Assets) разрешает: `Off` / `DevelopmentBuilds` / `Always`.
  Регистрация работает всегда — это просто данные. `Exerussus/App/AppDeck Settings` — открыть ассет.
- **Клавиши.** `` ` `` — открыть/закрыть, Shift + `` ` `` — шторка / весь экран, Esc — закрыть подсказки,
  потом окно.
- **Цель и аргументы извне.** AppDeck не знает, как выбирают сущности: проект сам ставит цель
  (`AppDeck.SetTarget`), подставляет токен в строку (`AppDeck.InsertArgument("#42")`) и разрешает токены
  резолвером (`AppDeck.RegisterTargetResolver`). `AppDeck.IsOverWindow(pos)` — клик пришёлся на окно, не на мир.
- **Ввод игры.** `AppDeck.BlocksInput` (открыто или закрылось этим же Esc), `AppDeck.IsTyping`,
  событие `AppDeck.OpenChanged`. Пока окно открыто, курсор свободен.
- **Копирование лога.** «Копировать» в тулбаре консоли — всё, что прошло фильтр и поиск: шапка (приложение,
  версия, платформа), строки `[чч:мм:сс] Тип сообщение ×N`, стеки предупреждений и ошибок. «Копировать запись» в
  панели деталей — выбранная запись со стеком. Команда `log.copy [all|errors]`, из кода `AppDeck.CopyLog()` /
  `AppDeck.ExportLog()`. На WebGL — в буфер браузера (`navigator.clipboard`, запасной путь — `execCommand`).
- **Именованные аргументы.** После позиционных — `имя=значение`, как в Python: `give sword count=3`,
  `say text="a b; c"`. Позиционный после именованного и один аргумент дважды — ошибка; слово с «=», чьё имя
  не совпало ни с одним аргументом, — обычное значение.
- **Из кода.** `AppDeck.Execute` / `ExecuteCaptured` — только с главного потока: с другого команда не
  выполняется (в редакторе и dev-сборке — ошибка в лог). Хвостовой аргумент, целиком взятый в кавычки,
  раскрывается: `echo "a; b"` печатает `a; b`.

```csharp
// команда
AppDeck.Command("give")
    .Summary("Выдать предмет")
    .Args("item:string@item count:int=1")
    .AsAction("Выдать", "cheat, items")          // ещё и кнопкой во вкладке Actions
    .Run(ctx => Give(ctx.GetString("item"), ctx.GetInt("count")))
    .Register(owner);

AppDeck.Register("god", "on:bool=true", "Бессмертие", ctx => SetGod(ctx.GetBool(0)), owner);
AppDeck.RegisterSuggestions("item", itemIds, owner);          // подсказки для @item
AppDeck.AddAction("Золото +100", "give gold 100", "cheat", owner);
var kills = AppDeck.AddCounter("game.kills", "Game", track: true, owner: owner);
AppDeck.Count(kills);                                         // горячий путь: без аллокаций
AppDeck.AddGauge("game.agents", () => agents.Count, "Game", format: "F0", owner: owner);
AppDeck.RegisterTargetResolver(ResolveHero, owner);           // «me», «#42», имя → цель для target
AppDeck.UnregisterAll(owner);                                 // снять всё разом
```

Регистрируйте не раньше `BeforeSceneLoad`: на `SubsystemRegistration` реестры сбрасываются.

## Пробы

Проба — переключаемый отладочный режим: подробные логи, рисование, мок за интерфейсом, бот на своём герое,
метрики мира. Включается и выключается только командой `probe`. Выключенная проба ничего не стоит: нет тика,
подписок, подмен и буферов.

- **Контракт.** `IProbe`: `Id` (`combat.hits`), `Purpose` (одна строка), `Signature` (как у команд),
  `Enable(CommandContext args)` / `Disable()`. Кадр — через `IProbeTick.Tick()` (LateUpdate), только пока
  включена. Конструктор дешёвый, всё берётся в `Enable` и возвращается в `Disable`.
- **Где живут.** Отдельная сборка `<Game>.Probes` с
  `defineConstraints: UNITY_EDITOR || APPCORE_DEV || APPCORE_PROBES`. `[Probe]` / `[Probe("battle")]` —
  AppCore находит тип один раз при старте и создаёт конструктором без параметров.
- **Скоупы.** Игра отмечает, где она: `Probes.Enter("battle", owner)`, `Probes.Exit(owner)`. Проба со скоупом
  есть, только пока он открыт; закрытие выключает её. Разово — `Probes.Register(probe, owner, scope)` и
  `Probes.Unregister(owner)`. Эти вызовы и `ProbePoint<T>.Emit` помечены `[Conditional]` на те же символы —
  в релизе их нет.
- **Память.** Включённая проба и её аргументы запоминаются: при новом входе в скоуп она включается снова (в
  пределах запуска; в редакторе и dev-сборке — и между запусками).
- **Точки пробы.** `ProbePoint<T>.Emit(in value)` — данные, которых игра не публикует. Без слушателя — одна
  проверка; проба подписывается `Listen` в `Enable` и снимается `Unlisten` в `Disable`.
- **Сеть.** `Probes.TickSource = () => tick` — строки кадров PRB несут и тик.

```
probe                      список: on / off / wait (ждёт скоуп) / - (скоуп закрыт)
probe combat.hits          переключить
probe combat.hits on|off
probe ai.bot me aggr=0.7   включить с аргументами (включена — перезапуск)
probe combat.*             маска (on|off — явно)
probe off                  выключить всё и забыть
probe dump | probe copy    путь к файлу (или записи в консоль) | записи в буфер обмена
```

```csharp
[Probe("battle")]
sealed class HitsProbe : ProbeBase
{
    ProbeRecord _hit;
    public override string Id => "combat.hits";
    public override string Purpose => "Удары и урон";

    public override void Enable(CommandContext args)
    {
        _hit = ProbeLog.Define(this, "hit", "src dst dmg.2 crit");
        ProbePoint<HitEvent>.Listen(OnHit);
    }

    public override void Disable() => ProbePoint<HitEvent>.Unlisten(OnHit);

    void OnHit(in HitEvent e) => _hit.Row().Int(e.Src).Int(e.Dst).Float(e.Damage).Bool(e.Crit).End();
}
```

### PRB — записи проб

Пробы пишут только через `ProbeLog`: схема записи один раз, дальше только значения.

- **Где.** Редактор — `Probes/` в корне проекта рядом с `Assets` (AppCore создаёт её с `.gitignore` «*», как
  только в проекте появляются пробы). Сборка — `Probes/` рядом с исполняемым файлом (macOS — рядом с `.app`),
  если туда можно писать, иначе `persistentDataPath/Probes`. WebGL — память (предел `ProbeLog.MemoryLimit`),
  вывод в консоль одной записью по `probe dump` и когда выключилась последняя проба.
- **Файл.** Один на запуск: `<yyyyMMdd-HHmmss>.prb`. Открывается при первой строке; на диск — порциями из
  фонового потока.

```
#prb 1 app=jopa v=0.4.2 plat=WindowsEditor run=20261201-0205
@a ai.bot:act act arg              схема: тег, проба:запись, колонки (.n — знаков после точки)
@b combat.hits:hit src dst dmg.2 crit
>1 16                              кадр: Δкадров Δмс [Δтик]; строки кадра — без времени
$1=fireball                        словарь: дальше $1
a cast $1
b 7 12 34.5 1                      1/0, - пропуск, \s пробел
! bot lost target                  свободная строка (ProbeLog.Note)
>=812 13520                        абсолютный кадр (после обрезки памяти)
```

- **Запись.** `ProbeLog.Define(probe, "hit", "src dst dmg.2 crit")` → `ProbeRecord`;
  `record.Row().Int(..).Float(..).Bool(..).Text(..).Sym(..).Missing().End()` — без аллокаций (`Sym` — первый
  раз). Дробные — с точностью колонки (по умолчанию 3), без хвостовых нулей.
- **Чтение.** `PrbFile.Load(path)` / `Parse(text)`: строки с абсолютными кадром, мс и тиком; `ResolveTags`,
  `Select(tags, where, tail)`, `ToPrb`, `ToJson`, `ToCsv`, `Stats`. Агенту — Nexus:
  `nexus probe.read [last|<файл>] [--tag hit] [--where dst=12] [--tail 200] [--stats] [--json|--csv]`.

## Аналитика

Отдельная сборка `Exerussus.AppCore.Analytics`. Модуль **собирает** события, складывает их в пакеты, держит очередь
и отдаёт пакеты адаптеру. **Куда и как отправлять** — не его дело: сеть, формат на проводе, сжатие, endpoint,
авторизация и сервер-приёмник пишет проект в своём адаптере (`IAnalyticsAdapter`). Модуль не знает ни о сервере,
ни о конкретной игре.

### Включение

- По умолчанию модуль **выключен** (`enabled = false`, `collectByDefault = false`). Включение — решение проекта:
  Nexus → App → Аналитика → «Включить» (ассет `Assets/App/Settings/AnalyticsSettings.asset`).
- Выключенный модуль ничего не создаёт: нет объектов, буферов, подписок, обращений к PlayerPrefs; сгенерированный
  `Raise` выходит на первой проверке без аллокаций.
- Согласие игрока: `AppAnalytics.SetCollecting(bool)` (хранится в PlayerPrefs, можно звать до старта модуля и
  каждый кадр). `discardQueueOnDisable` — отказ стирает ещё не доставленные пакеты.

### События

События описываются в каталоге (Nexus → Аналитика), из него генерируется `Assets/App/Generated/AppEvents.cs`:

```csharp
AppEvents.Game.Run.Start.Raise(scenarioId);           // горячий путь: без аллокаций, кроме своих строк
AppAnalytics.BeginRun(scenarioId);                    // прогон (партия): пакет не смешивает прогоны
AppAnalytics.EndRun("Win");                           // результат → @result в отчёте
AppAnalytics.SetGameClock(() => api.CurrentGameTime); // игровое время (поле g); часы обязаны быть безопасными
AppAnalytics.SetProperty("ab", "B");                  // сегмент отчёта @prop.ab; передавайте закэшированные строки
```

Свойства: до 16 штук, имя до 32 символов, значение до 128, все вместе — до 1024 символов; `null` — убрать.

### Профиль игрока

- По умолчанию id генерируется сам: `player_<guid>` в PlayerPrefs. `AppAnalytics.NewProfile()` — начать новый.
- `AppAnalytics.SetProfileId(id)` — свой id, например из авторизации. Нужен там, где PlayerPrefs ненадёжны
  (WebGL в WebView: IndexedDB чистится вместе с данными страницы) и когда игрок один на нескольких устройствах.
  1–64 печатных символа без кавычек и «\»; неверный id отклоняется с предупреждением. Можно звать до старта модуля.
  Смена id закрывает текущий пакет и пишет событие `app.profile.new` со старым id.

### Пакет

`AnalyticsPacket`: `Id` (`<сессия>-<номер>`, стабильный), `Content` (UTF-8 JSONL: первая строка — заголовок с
профилем, сессией, прогоном, билдом, платформой, схемой и свойствами `p.*`, дальше по событию на строку),
`EventCount` (-1 — пакет поднят из очереди прошлого запуска), `Attempt`.

Пакет может прийти **дважды** (доставлен, но подтверждение не успело) — получатель отбрасывает дубли по `Id`.
Если формат на проводе нужен другой (бинарный, сжатый, батч из нескольких пакетов) — его делает адаптер из
`Content`, модуль формат не навязывает.

### Адаптер: контракт

```csharp
public interface IAnalyticsAdapter
{
    void Deliver(AnalyticsPacket packet);        // отдать пакет
    void OnFlush(AnalyticsFlushReason reason);   // последний шанс: RunEnd, Pause, Quit, ProfileChanged, Manual
}

AppAnalytics.SetAdapter(new MyAdapter());
```

- На каждый `Deliver` — **ровно один** ответ: `AppAnalytics.Complete(id)` (доставлен — удалить) или
  `AppAnalytics.Fail(id, retryAfterSeconds)` (повторить; без параметра — нарастающая пауза `retryBase…retryMax`).
  Ответить можно сразу или позже. Нет ответа дольше `deliveryLease` — пакет вернётся в очередь сам, поздний
  `Fail` по нему игнорируется. Если пакет к тому времени выдан снова, ответ старой попытки отсекает
  `Fail(id, attempt, retryAfter)` с `Attempt`, запомненным в `Deliver`.
- Одновременно у адаптера не больше `maxInFlight` пакетов.
- Всё вызывается на главном потоке; `Complete`/`Fail` тоже звать с главного.
- Соединение восстановилось — `AppAnalytics.RetryNow()`: отправить ждущие пакеты сейчас, без пауз повторов.
- На `Pause` и `Quit` модуль сначала отдаёт адаптеру все закрытые пакеты (мимо пауз и `maxInFlight`), потом
  зовёт `OnFlush`: к этому моменту адаптер уже держит последний пакет и может, например, отправить его через
  `navigator.sendBeacon`. На WebGL `Pause` приходит по скрытию вкладки (`visibilitychange`), не по фокусу.
- Сохранить и отправить — один адаптер с двумя шагами, а не два адаптера.
- Адаптер не назначен: в редакторе и development-сборке пакеты пишутся файлами
  (`persistentDataPath/AppAnalytics/Export`, `exportToFilesByDefault`); в релизе пакеты копятся в очереди
  (под её лимиты), пока проект не назначит адаптер; в лёгком режиме без адаптера события не пишутся вовсе.

**WebGL.** С «Exception Support: Explicitly Thrown Exceptions Only» `catch` ловит только явный `throw`: обращение
к null или выход за границы массива в адаптере роняет страницу, и защита модуля этого не перехватит. Адаптер,
игровые часы и `IAnalyticsStore` обязаны быть безопасными сами — проверять ссылки и длины, а не ловить.

```csharp
sealed class SocketAdapter : IAnalyticsAdapter
{
    public void Deliver(AnalyticsPacket p)
    {
        var link = Link;                        // может отсутствовать — проверить, а не ловить
        if (link == null || !link.IsConnected) { AppAnalytics.Fail(p.Id, 10); return; }
        link.Send(p.Id, p.Content, ok => { if (ok) AppAnalytics.Complete(p.Id); else AppAnalytics.Fail(p.Id); });
    }

    public void OnFlush(AnalyticsFlushReason reason) { }
}

// соединение появилось:
AppAnalytics.RetryNow();
```

### Память и надёжность

- Буфер пакета выделяется лениво, на первом событии, и не растёт (`maxPacketKilobytes`, 4–512 КБ).
- **Лёгкий режим** — на WebGL всегда, на других платформах по `leanMode`: очередь только в памяти
  (по умолчанию 4 пакета / 256 КБ, потолок 64 пакета / 4 МБ), без диска и экспорта. Сверх лимита выбрасываются
  самые старые пакеты.
- Полный режим: очередь на диске (`maxQueuedPackets`, `maxQueuedKilobytes`, потолок 64 МБ); диск отказал — дальше
  только память. Своё хранилище пишет на диск в фоне, по порядку вызовов; на выходе и при остановке модуль ждёт
  записи до 3 с. При старте лишнее сверх лимитов отбрасывается по размеру файлов, без чтения. Лимиты очереди с
  диском считаются в байтах UTF-8.
- Значения настроек ограничиваются потолками в коде: ошибка в ассете не раздует память.
- Любая ошибка внутри модуля выключает его до конца сессии: игра не падает и не зависает, данные этой сессии
  могут потеряться — это осознанный выбор.

### Отчёт

Отчёт строится в редакторе по выгруженным пакетам (каталог представлений —
`Assets/App/Settings/Editor/AnalyticsReport.json`, только редактор): Nexus → App → Аналитика или
`nexus analytics.*` (см. README Nexus).

### Обновление

Страница App лежит в пакете AppCore и всегда одной версии с ним, порядок обновления пакетов не важен. Nexus
2.0.0-pre.19 и новее находит корень плагинов сам при смене пакетов; на более старом — Manage → «Найти корни
плагинов». После обновления — Restore + Apply для страницы App.

## Тесты пакета

Подключаются только в проекте, где пакет указан в `testables` файла `Packages/manifest.json` (и установлен Unity
Test Framework); в остальные проекты и в сборки не попадают.

- **Edit Mode** — сборка `Exerussus.AppCore.Tests`: локализация, биндер (хэндлы, переиспользование записей,
  повторный вход), скрины (договор имён, кнопки, показ до монтирования), сведения и багаж перезапуска, разбор вёрстки
  генератором, аналитика, звук, AppDeck.
- **Play Mode** — сборка `Exerussus.AppCore.Tests.Runtime`: настоящий `AppRunner` со своим реестром, вёрсткой и
  фабрикой контроллеров. Фрагменты (хосты, перенос, `unmountOnHide`, показ из `Initialize`), стек попапов, навигация
  «назад» с аппаратной кнопки; действия из вёрстки настоящими событиями — кнопка (порядок с обработчиком
  контроллера), кнопка из кода, карточка, элемент управления в ней, затемнение; кнопки скринов ошибки и крита.
  Сам перезапуск сюда не входит: он перезагружает сцену.
