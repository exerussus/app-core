using System;
using System.Threading;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.UIElements;
using Exerussus.DI;
using Exerussus.AppCore.Boot;
using Exerussus.AppCore.Build;
using Exerussus.AppCore.Input;
using Exerussus.AppCore.Layout;
using Exerussus.AppCore.Navigation;
using Exerussus.AppCore.Services;
using Exerussus.AppCore.Views;
using Object = UnityEngine.Object;

namespace Exerussus.AppCore
{
    /// <summary>
    /// Корневой раннер приложения — единственный объект AppCore в сцене.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Страницы, попапы, фрагменты и скрины — строки реестра (<see cref="NavigationSettings"/>), а не объекты сцены.
    /// Раннер разворачивает реестр в плоские массивы по слоту вью и держит всё состояние приложения: вёрстку,
    /// контроллеры, навигацию, стек попапов, показанные фрагменты.
    /// </para>
    /// <para>
    /// Весь API раннера — только с главного потока: события навигации и попапов вызываются там же, где идёт переход.
    /// </para>
    /// </remarks>
    [RequireComponent(typeof(PanelRenderer))]
    [DefaultExecutionOrder(-10000)]   // просыпается раньше объектов сцены: счёт подписок для проверки утечек — до них
    public partial class AppRunner : MonoBehaviour
    {
        [Tooltip("Реестр вью. Проставляется автоматически из Assets/App/Settings/NavigationSettings.asset — руками не назначается.")]
        [FormerlySerializedAs("navigationSetting")]
        [SerializeField] private NavigationSettings navigationSettings;

        [Tooltip("Информация о сборке и строка версии. Проставляется автоматически из Assets/App/Settings/BuildInfo.asset.")]
        [SerializeField] private BuildInfo buildInfo;

        [Tooltip("Реестр сервисов проекта. Необязателен: если пуст, поднимаются только внутренние сервисы.")]
        [SerializeReference] private AppServiceRegistry appServiceRegistry;

        [Tooltip("Адаптер ввода. Необязателен: если не задан, в контейнер зависимостей не регистрируется.")]
        [SerializeReference] private InputAdapter inputAdapter;

        [Tooltip("Таймаут одного асинхронного шага бута в секундах (watchdog): у сервисов — на каждый, у стартовой страницы — на OnActivate и OnShow. " +
                 "0 = выключено. По истечении — Failed с причиной «шаг завис». Сон приложения и открытый попап-гейт в срок не входят.")]
        [SerializeField] private float stepTimeoutSeconds;

        [Tooltip("Показывать ли кнопку перезапуска на критическом скрине при падении бута.")]
        [SerializeField] private bool allowRebootOnFail = true;

        [Tooltip("Прогревать вёрстку всех страниц на старте. Выключено — страница монтируется при первом переходе на неё: " +
                 "быстрее старт и меньше памяти, но первый переход чуть дороже.")]
        [SerializeField] private bool prewarmPages;

        [Tooltip("Бутстраппер проекта: PreInitialize — до регистрации сервисов, PostInitialize — после их инициализации. Можно оставить пустым.")]
        [SerializeReference] private AppBootstrapper bootstrapper;

        [Tooltip("Общие объекты, регистрируемые в контейнере зависимостей: конфиги, настройки, сервисы сцены. Необязателен.")]
        [SerializeField] private Object[] sharedObjects;

        [Tooltip("Платформа интерфейса этой сцены (имя из реестра): раннер видит только её вью и общие. Пусто — без отбора.")]
        [SerializeField] private string platform = "";

        [Tooltip("Держать интерфейс в референсной пропорции панели, когда окно шире неё: по бокам появляются поля, " +
                 "содержимое вжимается в центральную полосу. Пропорция — Reference Resolution ассета Panel Settings.")]
        [SerializeField] private bool frameToReferenceAspect = true;

        [Tooltip("Нижняя граница доли ширины, занятой кадром. Страховка от вырожденной полосы на экстремально широком окне.")]
        [SerializeField, Range(0.05f, 1f)] private float frameMinShare = 0.2f;

        [Tooltip("Цвет полей по бокам кадра.")]
        [SerializeField] private Color frameBarColor = Color.black;

        /// <summary>Платформа интерфейса этой сцены; пусто — раннер работает без отбора.</summary>
        public string Platform => platform ?? string.Empty;

        private PanelRenderer _panelRenderer;
        private bool _uiCallbackRegistered;
        private bool _uiBuilt;

        /// <summary>Корень панели PanelRenderer. Проба панели для безопасной зоны.</summary>
        private VisualElement _root;

        /// <summary>Слой скринов: поверх страниц и попапов.</summary>
        private VisualElement _screensLayer;
        private VisualElement _pagesLayer;
        private VisualElement _popupsLayer;

        private DependenciesContainer _container;
        private IAppServiceTick[] _tickingServices;
        private int _tickingCount;

        private IAppService[] _services;
        private IAppServiceUpdate[] _updatableServices;
        private int _updatableCount;

        private bool _isDestroyed;
        private CancellationToken _lifetimeToken;

        /// <summary>
        /// Токен жизни раннера: отменяется при его уничтожении. Ожидания навигации и попапов идут под ним;
        /// сервисам и контроллерам годится для своих долгих операций.
        /// </summary>
        public CancellationToken LifetimeToken => _lifetimeToken;

        /// <summary>Причина, по которой конфигурация непригодна для бута. После построения панели — сразу Failed.</summary>
        private string _startupFailReason;

        /// <summary>Обработчик ошибок fire-and-forget операций: отмена при уничтожении раннера — штатный выход.</summary>
        private static readonly Action<Exception> LogFault = e =>
        {
            if (e is OperationCanceledException) return;
            Debug.LogException(e);
        };

        private void ThrowIfDestroyed() => _lifetimeToken.ThrowIfCancellationRequested();

        private void Awake()
        {
            // Токен сессии: отменяется и уничтожением раннера, и перезапуском.
            InitRestart();

            if (navigationSettings == null)
            {
                Debug.LogError($"[AppCore] Нет NavigationSettings. Ассет должен лежать в {AppCorePaths.NavigationSettingsPath} — откройте сцену в редакторе, ссылка проставится сама.", this);
                FailOnStart("нет NavigationSettings");
                return;
            }

            if (buildInfo != null)
            {
                BuildInfo.SetCurrent(buildInfo);
                if (buildInfo.LogOnStart) Debug.Log($"[AppCore] Сборка: {buildInfo.Format(buildInfo.OverlayFormat)} ({buildInfo.FullVersion})");
            }

            // Кэш расчёта статический и переживает перезагрузку сцены — пересчитываем под панель этой сцены.
            ScreenMetrics.Invalidate();

            // Скрины не зависят от реестра вью: собираются первыми, чтобы показать и ошибку самого реестра.
            CreateScreens();

            _views = ViewTable.Build(navigationSettings, platform, out var tableError);
            if (_views == null)
            {
                Debug.LogError($"[AppCore] Реестр вью непригоден: {tableError}.", this);
                FailOnStart(tableError);
                return;
            }

            if (_views.PageCount == 0)
            {
                Debug.LogError("[AppCore] В реестре нет ни одной страницы. Создайте страницу: nexus app.create page <id> --default.", this);
                _views = null;   // состояние вью не выделено: API раннера отвечает «нет», а не падает
                FailOnStart("в реестре нет ни одной страницы");
                return;
            }

            var firstPage = _views.FirstPage();
            if (firstPage < 0)
            {
                Debug.LogError($"[AppCore] У платформы \"{platform}\" нет ни одной страницы.", this);
                _views = null;
                FailOnStart($"у платформы \"{platform}\" нет ни одной страницы");
                return;
            }

            ViewNames.Attach(_views);
            AllocateViewState();
            _defaultPage = firstPage;

            _bootCts = new CancellationTokenSource();

            // Логгер обязателен: без него политика Warn при конфликте ключей молчит.
            _container = new(logger: UnityDiLogger.Instance);
            _container.Add(this);
            _container.Add(_container);
            _container.Add(CarryOver);

            if (inputAdapter != null) _container.Add(typeof(InputAdapter), inputAdapter);

            // Корень панели PanelRenderer отдаёт только колбэком — слои и старт бут-машины уезжают в OnUIReload.
            // Регистрация строго последней: до неё стоят ранние return по невалидной конфигурации.
            _panelRenderer = GetComponent<PanelRenderer>();
            CheckPanelSettings();

            // Сначала снимаем референс и подменяем настройки копией, потом строим правило кадра.
            SetupFramePanelSettings();
            ScreenMetrics.Policy = ResolveFramePolicy();

            _panelRenderer.RegisterUIReloadCallback(OnUIReload);
            _uiCallbackRegistered = true;
        }

        /// <summary>Без Panel Settings движок панель не строит и колбэк корня не зовёт: бут не начнётся, экран пустой — и молча.</summary>
        private void CheckPanelSettings()
        {
            if (_panelRenderer != null && _panelRenderer.panelSettings == null)
                Debug.LogError($"[AppCore] У PanelRenderer раннера нет Panel Settings — приложение не запустится, пока ассет не назначен. Обычно это {AppCorePaths.PanelSettingsPath}.", this);
        }

        /// <summary>
        /// Конфигурация непригодна для бута. Ошибка уже в логе; машину не запускаем, но панель поднимаем — чтобы
        /// вместо пустого экрана показать критический скрин (или аварийный оверлей) с причиной.
        /// </summary>
        private void FailOnStart(string reason)
        {
            _startupFailReason = reason;

            // Экран загрузки не нужен: показывать будем только ошибку.
            _loading?.Release();
            _loading = null;

            ScreenMetrics.Invalidate();
            ScreenMetrics.Policy = FramePolicy.Disabled;

            _panelRenderer = GetComponent<PanelRenderer>();
            if (_panelRenderer == null) return;
            CheckPanelSettings();

            _panelRenderer.RegisterUIReloadCallback(OnUIReload);
            _uiCallbackRegistered = true;
        }

        private FramePolicy ResolveFramePolicy()
        {
            if (!frameToReferenceAspect) return FramePolicy.Disabled;
            if (_referenceResolution.x <= 0 || _referenceResolution.y <= 0) return FramePolicy.Disabled;

            return new FramePolicy((float)_referenceResolution.x / _referenceResolution.y, frameMinShare);
        }

        /// <summary>Корень панели готов. Строим ровно один раз — повторные вызовы (LiveReload) отсекаются.</summary>
        private void OnUIReload(PanelRenderer renderer, VisualElement root, int version)
        {
            if (_uiBuilt || IsStopping || _tornDown || root == null) return;
            _uiBuilt = true;

            // Сбой сборки слоёв не должен оставить пустой экран: бут уходит в Failed, оверлей ложится прямо на корень.
            try { SetupUiLayers(root); }
            catch (Exception e)
            {
                Debug.LogException(e, this);
                _bootFailDetails = e.ToString();
                _startupFailReason ??= "сборка слоёв интерфейса: " + e.Message;
            }

            var overlay = _pendingOverlay;
            _pendingOverlay = null;
            overlay?.Invoke();

            if (_startupFailReason != null)
            {
                _bootFailReason = _startupFailReason;
                TransitionTo(BootState.Failed);
                return;
            }

            TransitionTo(BootState.CoveringScreen);
        }

        private static VisualElement CreateLayer(string name)
        {
            var layer = new VisualElement { name = name };
            layer.style.position = Position.Absolute;
            layer.style.left = 0;
            layer.style.right = 0;
            layer.style.top = 0;
            layer.style.bottom = 0;
            layer.style.flexGrow = 1;
            layer.pickingMode = PickingMode.Ignore;
            return layer;
        }

        /// <summary>Создаёт и монтирует UI-слои. Синхронная подготовка до старта машины.</summary>
        private void SetupUiLayers(VisualElement root)
        {
            _root = root;

            // Общий контейнер слоёв. Только он двигается под кадр; страницы и попапы растянуты на 100%.
            // Смещение границами, а не padding: слои внутри абсолютные.
            _contentRoot = CreateLayer("contentRoot");
            root.Add(_contentRoot);

            // Порядок слоёв задаёт реестр, а не порядок вызовов Add и BringToFront.
            CreateStandardLayers();

            // Поля кадра — снаружи contentRoot и после него: поверх всего, клик в поле не проваливается в мир.
            _frameMaskLeft = CreateFrameMask("frameMaskLeft", left: true);
            _frameMaskRight = CreateFrameMask("frameMaskRight", left: false);
            root.Add(_frameMaskLeft);
            root.Add(_frameMaskRight);

            SetupVersionOverlay();
            MountScreens();
            SetupCoverGate(root);
        }

        private VisualElement CreateFrameMask(string name, bool left)
        {
            var mask = new VisualElement { name = name };
            mask.style.position = Position.Absolute;
            mask.style.top = 0;
            mask.style.bottom = 0;
            if (left) mask.style.left = 0;
            else mask.style.right = 0;
            mask.style.width = 0;
            mask.style.backgroundColor = frameBarColor;
            mask.style.display = DisplayStyle.None;
            return mask;
        }

        private void OnDestroy()
        {
            _isDestroyed = true;

            if (_uiCallbackRegistered)
            {
                _uiCallbackRegistered = false;
                if (_panelRenderer != null) _panelRenderer.UnregisterUIReloadCallback(OnUIReload);
            }

            ReleaseFramePanelSettings();

            // Перезапуск, не дошедший до загрузки сцены, не переходит в следующий бут.
            if (_isRestarting && !_bootSceneRequested) AppRestartState.Abandon();

            // Запрос с другого потока, которому некому достаться: раннер уходит не перезапуском.
            if (!_isRestarting && _restartQueued)
                Debug.LogWarning("[AppCore] Раннер уничтожен с неисполненным запросом перезапуска с другого потока.");

            // Токен сессии отменяется явно и до разборки: порядок destroyCancellationToken относительно OnDestroy не
            // гарантирован, а отпущенные разборкой ожидания не должны доиграть переход.
            CancelSafely(_sessionCts);

            // Перезапуск уже разобрал всё заранее — второй раз не разбираем.
            Teardown();
            _sessionCts?.Dispose();
            _sessionCts = null;
        }

        private void Update()
        {
            PumpQueuedRestart();

            // Кадр и безопасная зона нужны и экрану загрузки, и критическому скрину — ещё до готовности.
            TickScreenMetrics();
            _loading?.Tick(Time.unscaledDeltaTime);

            // Перезапуск: всё разобрано, живёт только экран загрузки до смены сцены.
            if (_isRestarting) return;

            FlushArmedButton();
            TickHooks(Time.unscaledDeltaTime);
            TickBootWatch(Time.unscaledDeltaTime);
            TickCover(Time.unscaledDeltaTime);
            TickHalted();
            TickBootStateMachine();

            if (inputAdapter != null)
            {
                try { inputAdapter.Tick(); }
                catch (Exception e) { Debug.LogException(e); }
            }

            // Вью тикают, пока видимы, — независимо от стадии бута (попапы гейтов, стартовая страница).
            if (_tickCount > 0) TickViews(Time.deltaTime);

            // Ранний тик — с регистрации сервисов и в любом состоянии бута: оверлеи бута и экранов отказа.
            for (var i = 0; i < _tickingCount; i++)
            {
                try { _tickingServices[i].Tick(); }
                catch (Exception e) { Debug.LogException(e); }
            }

            // Остальные сервисы тикают только после полной инициализации.
            if (_bootState != BootState.Ready) return;

            for (var i = 0; i < _updatableCount; i++)
            {
                try { _updatableServices[i].Update(); }
                catch (Exception e) { Debug.LogException(e); }
            }
        }
    }
}
