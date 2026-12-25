using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;
using Exerussus.AppCore.Internal;
using Exerussus.AppCore.Localization;
using Exerussus.AppCore.Navigation;
using Exerussus.AppCore.Services;
using Exerussus.AppCore.Signals;
using Exerussus.AppCore.Views;
using Unity.Scripting.LifecycleManagement;

namespace Exerussus.AppCore
{
    /// <summary>
    /// Перезапуск «в самое начало»: разборка всего, что держит приложение, и бут заново со стартовой сцены —
    /// как если бы приложение запустили снова.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Процесс в плеере не перезапустить (мобильные, WebGL), поэтому перезапуск — порядок, а не магия: экран
    /// загрузки закрывает экран, вью и сервисы разбираются в обратном порядке, глобальное состояние сбрасывается,
    /// стартовая сцена грузится заново (Single — аддитивные выгружаются). Стартовая сцена — активная сцена первого
    /// бута, как в 6.x: раннер в аддитивной UI-сцене перезапускает базовую сцену, а она подгрузит UI-сцену сама.
    /// Всё долгоживущее обязано принадлежать сервису и освобождаться в его <c>Destroy</c>: в редакторе и dev-сборке
    /// пережившее перезапуск попадает в лог.
    /// </para>
    /// <para>
    /// Через перезапуск переходит только багаж (<see cref="AppCarryOver"/>) и сведения <see cref="LastRestart"/>.
    /// </para>
    /// </remarks>
    public partial class AppRunner
    {
        private readonly ListenerList<RestartInfo> _restarting = new();

        /// <summary>Перезапуск сбросил глобальное (курсор, время). Для того, что живёт через перезапуск, — консоль.</summary>
        internal static event Action GlobalsReset;

        /// <summary>Перезапуск вот-вот разберёт вью и сервисы: они ещё живы.</summary>
        internal static event Action SessionEnding;

        private CancellationTokenSource _sessionCts;
        private bool _isRestarting;
        private bool _bootSceneRequested;
        private bool _tornDown;
        private int _mainThreadId;

        // Запрос с другого потока ждёт ближайшего Update. Пишутся под замком, читаются на главном потоке.
        private readonly object _restartLock = new();
        private bool _restartQueued;
        private RestartReason _queuedReason;
        private string _queuedMessage;
        private AppCarryOver _queuedCarry;

        private AppCarryOver _carryOver;

        /// <summary>Перезапуск начался: экран уже закрыт загрузкой, разборка — следом. Последний шанс сохранить своё.</summary>
        public event Action<RestartInfo> OnRestarting
        {
            add => _restarting.Add(value);
            remove => _restarting.Remove(value);
        }

        // Бут и навигация выходят тихо и при уничтожении раннера, и при перезапуске.
        private bool IsStopping => _isDestroyed || _isRestarting;

        /// <summary>Идёт перезапуск: ввод закрыт, тики вью и сервисов остановлены.</summary>
        public bool IsRestarting => _isRestarting;

        /// <summary>Чем закончилась прошлая сессия: перезапуском — его сведения; свежий запуск — <c>null</c>.</summary>
        public RestartInfo? LastRestart { get; private set; }

        /// <summary>Багаж от прошлого перезапуска (свежий запуск — пустой). Он же в DI.</summary>
        public AppCarryOver CarryOver => _carryOver ??= new AppCarryOver();

        /// <summary>
        /// Перезапуск «в самое начало»: приветствие, логин, обновление — всё заново. Звать можно с любого потока;
        /// повторный запрос во время перезапуска склеивается с первым (багаж дописывается).
        /// </summary>
        /// <param name="message">Строка или ключ «^» — будет в <see cref="LastRestart"/> следующего бута.</param>
        /// <param name="carry">Что передать следующему буту.</param>
        public void Restart(RestartReason reason = RestartReason.User, string message = null, AppCarryOver carry = null)
        {
            if (Thread.CurrentThread.ManagedThreadId != _mainThreadId)
            {
                lock (_restartLock)
                {
                    // Раннер уже ушёл (держат ссылку на прошлую сессию) или сцена уже грузится: запрос некому выполнить.
                    if (_isDestroyed || _bootSceneRequested)
                    {
                        Debug.LogWarning($"[AppCore] Перезапуск ({reason}) с другого потока не выполнен: раннер этой сессии уже разобран.");
                        return;
                    }

                    if (_restartQueued)
                    {
                        if (carry != null) (_queuedCarry ??= new AppCarryOver()).Merge(carry);
                        return;
                    }

                    _restartQueued = true;
                    _queuedReason = reason;
                    _queuedMessage = message;
                    _queuedCarry = carry;
                }

                return;
            }

            BeginRestart(reason, message, carry);
        }

        /// <summary>Перезапуск по просьбе пользователя (как кнопка «Перезапустить» критического скрина).</summary>
        public void RestartBoot() => Restart(RestartReason.User);

        /// <summary>
        /// Объект, который проект намеренно держит через перезапуск (<c>DontDestroyOnLoad</c>): проверка утечек его
        /// не называет.
        /// </summary>
        public static void IgnoreOnRestart(GameObject gameObject) => AppRestartState.Ignore(gameObject);

        private void InitRestart()
        {
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            _sessionCts = CancellationTokenSource.CreateLinkedTokenSource(destroyCancellationToken);
            _lifetimeToken = _sessionCts.Token;

            AppRestartState.RememberBootScene(SceneManager.GetActiveScene());
            LastRestart = AppRestartState.TakeLast(out var carry);
            _carryOver = carry ?? new AppCarryOver();

            // Подписки считаем здесь, а не сразу после разборки: прошлая сцена уже выгружена, и интерфейс мира,
            // который отписывается при снятии с панели, к этому моменту отписался. Свежий запуск даёт базу: с ней
            // сравнивается счёт после перезапуска (раннер просыпается первым — DefaultExecutionOrder).
            CaptureSubscriptions(LastRestart == null);
        }

        private void PumpQueuedRestart()
        {
            if (!_restartQueued) return;
            if (TakeQueuedRestart(out var reason, out var message, out var carry)) BeginRestart(reason, message, carry);
        }

        private bool TakeQueuedRestart(out RestartReason reason, out string message, out AppCarryOver carry)
        {
            lock (_restartLock)
            {
                reason = _queuedReason;
                message = _queuedMessage;
                carry = _queuedCarry;
                var queued = _restartQueued;
                _restartQueued = false;
                _queuedCarry = null;
                return queued;
            }
        }

        private void BeginRestart(RestartReason reason, string message, AppCarryOver carry)
        {
            if (_isDestroyed) return;

            if (_isRestarting)
            {
                AppRestartState.MergeCarry(carry);
                return;
            }

            _isRestarting = true;
            var info = AppRestartState.Begin(reason, message, carry);
            Debug.Log($"[AppCore] Перезапуск: {info}");

            // Бут и переходы останавливаются сразу: иначе бут успел бы дойти до готовности, пока экран
            // загрузки рисуется. Бросивший колбэк отмены не останавливает перезапуск: токен отменён и так.
            CancelSafely(_bootCts);
            CancelSafely(_sessionCts);

            RestartAsync(info).Forget(LogFault);
        }

        private static void CancelSafely(CancellationTokenSource cts)
        {
            if (cts == null) return;
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
            catch (Exception e) { Debug.LogException(e); }
        }

        private async UniTask RestartAsync(RestartInfo info)
        {
            // Каждый шаг изолирован: исключение в любом не должно оставить приложение навсегда «в перезапуске».
            // 1. Укрыть: загрузка мгновенно, ввод закрыт её корнем. Ошибка и крит в слое выше загрузки —
            // их прячем, иначе нажатый «Перезапустить» висел бы на экране до загрузки сцены.
            try
            {
                _error?.HideNow();
                HideCriticalNow();
                if (_loading != null) _loading.ShowLoading(true).Forget(LogFault);
            }
            catch (Exception e) { Debug.LogException(e); }

            // 2. Сообщить — подписчики ещё живы.
            _restarting.Invoke(info);

            // Кадр, чтобы экран загрузки успел нарисоваться до разборки.
            await UniTask.NextFrame();
            if (_isDestroyed)
            {
                // Раннер ушёл раньше, чем сцена загрузилась: следующий бут — не перезапуск.
                AppRestartState.Abandon();
                return;
            }

            // 3. Всё, что ждёт «времени жизни приложения», отменяется: бут, переходы, задачи сервисов.
            CancelSafely(_sessionCts);
            CancelSafely(_bootCts);

            try { CaptureLeakSnapshot(); }
            catch (Exception e) { Debug.LogException(e); }

            // Аналитика: незаконченный прогон закроется, пока адаптер ещё назначен.
            try { SessionEnding?.Invoke(); }
            catch (Exception e) { Debug.LogException(e); }

            // 4. Разборка в обратном порядке и сброс глобального.
            try { Teardown(); }
            catch (Exception e) { Debug.LogException(e); }

            try { ResetGlobals(); }
            catch (Exception e) { Debug.LogException(e); }

            // Запрос с другого потока, пришедший за время разборки, — тот же перезапуск: багаж дописывается.
            lock (_restartLock) _bootSceneRequested = true;
            if (TakeQueuedRestart(out _, out _, out var queuedCarry)) AppRestartState.MergeCarry(queuedCarry);

            // 5. Стартовая сцена заново. Single выгружает и аддитивные.
            AppRestartState.LoadBootScene();

            // Смена сцены раннер не выгрузит, если проект держит его в DontDestroyOnLoad: старая панель с экраном загрузки осталась
            // бы поверх новой навсегда.
            if (gameObject.scene.name != "DontDestroyOnLoad") return;
            Debug.LogError("[AppCore] AppRunner лежит в DontDestroyOnLoad: перезапуск рассчитан на объект сцены. Прежний раннер уничтожен.", this);
            Destroy(gameObject);
        }

        /// <summary>
        /// Разборка: вью, скрины, сервисы в обратном порядке, ввод. Зовётся перезапуском заранее и из
        /// <c>OnDestroy</c>; выполняется один раз.
        /// </summary>
        private void Teardown()
        {
            if (_tornDown) return;
            _tornDown = true;

            if (_bootCts != null)
            {
                CancelSafely(_bootCts);
                _bootCts.Dispose();
                _bootCts = null;
            }

            // Ожидания колбэков, срок шага и перехватчики «назад» — этой сессии.
            _stepExpired?.TrySetCanceled();
            _stepExpired = null;
            DropHooks();
            _backHandlers.Clear();
            _armedButton = null;

            // Снимаем ожидающих готовности, если бут не дошёл до Ready.
            if (!IsAppReady) _readySource.TrySetCanceled();

            // Вёрстка сносится раньше сервисов: подписки контроллеров на сервисы гасятся первыми.
            ReleaseAllViews();
            ReleaseScreens();

            // Teardown в обратном порядке инициализации.
            if (_services != null)
                for (var i = _services.Length - 1; i >= 0; i--)
                {
                    try { _services[i].Destroy(); }
                    catch (Exception e) { Debug.LogException(e); }
                }

            if (inputAdapter != null)
            {
                try { inputAdapter.Dispose(); }
                catch (Exception e) { Debug.LogException(e); }
            }

            if (_views != null) ViewNames.Detach(_views);
        }

        /// <summary>Глобальное, что переживает перезагрузку сцены: время, курсор, звук — и своё у сервисов.</summary>
        private void ResetGlobals()
        {
            Time.timeScale = 1f;
            AudioListener.pause = false;
            AppCursor.Set(CursorLockMode.None, true);

            try { Localization.Loc.AbandonBatches(); }
            catch (Exception e) { Debug.LogException(e); }

            // Консоль живёт через перезапуск и помнит курсор, который вернёт при закрытии, — он уже чужой.
            try { GlobalsReset?.Invoke(); }
            catch (Exception e) { Debug.LogException(e); }

            if (_services == null) return;
            for (var i = _services.Length - 1; i >= 0; i--)
            {
                if (_services[i] is not IAppGlobalReset reset) continue;
                try { reset.ResetGlobals(); }
                catch (Exception e) { Debug.LogException(e); }
            }
        }

        // ------------------------------------------------------------------ утечки (редактор и dev-сборка)

        [System.Diagnostics.Conditional("UNITY_EDITOR"), System.Diagnostics.Conditional("APPCORE_DEV")]
        private void CaptureLeakSnapshot() => AppRestartState.CaptureRoots();

        [System.Diagnostics.Conditional("UNITY_EDITOR"), System.Diagnostics.Conditional("APPCORE_DEV")]
        private void CaptureSubscriptions(bool baseline) =>
            AppRestartState.CaptureSubscriptions(baseline, AppSignals.TotalSubscribers, Loc.ChangedListenerCount,
                                                 Loc.KeysRefreshedListenerCount);

        /// <summary>После бута, начатого перезапуском: что пережило разборку. Только редактор и dev-сборка.</summary>
        [System.Diagnostics.Conditional("UNITY_EDITOR"), System.Diagnostics.Conditional("APPCORE_DEV")]
        private void ReportRestartLeaks()
        {
            if (LastRestart == null) return;
            AppRestartState.Report(LastRestart.Value);
        }
    }

    /// <summary>
    /// Что переживает перезапуск: стартовая сцена, багаж, сведения о причине и снимок для проверки утечек.
    /// Закрытая статика — раннер уничтожается вместе со сценой; багаж забирается ровно один раз.
    /// </summary>
    [NoAutoStaticsCleanup]
    internal static class AppRestartState
    {
        private static string _bootScenePath;
        private static int _bootSceneIndex = -1;

        private static bool _pending;
        private static RestartInfo _pendingInfo;
        private static AppCarryOver _pendingCarry;
        private static int _count;

        // Проверка утечек.
        private static readonly HashSet<EntityId> Ignored = new();
        private static readonly List<(EntityId id, string name)> Roots = new();
        private static readonly List<GameObject> RootBuffer = new();
        private static int _signalsAfterTeardown = -1;
        private static int _locAfterTeardown = -1;
        private static int _keysAfterTeardown = -1;

        // Подписки свежего запуска в ту же точку (Awake раннера): что держится с самого начала, утечкой не считается.
        private static int _signalsBase;
        private static int _locBase;
        private static int _keysBase;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _bootScenePath = null;
            _bootSceneIndex = -1;
            _pending = false;
            _pendingInfo = default;
            _pendingCarry = null;
            _count = 0;
            Ignored.Clear();
            Roots.Clear();
            _signalsAfterTeardown = -1;
            _locAfterTeardown = -1;
            _keysAfterTeardown = -1;
            _signalsBase = 0;
            _locBase = 0;
            _keysBase = 0;
        }

        internal static void ResetForTests() => ResetStatics();

        /// <summary>Перезапуск не дошёл до загрузки сцены (раннер уничтожен): сведения и багаж не переходят.</summary>
        public static void Abandon()
        {
            _pending = false;
            _pendingCarry = null;
            Roots.Clear();
        }

        public static void RememberBootScene(Scene scene)
        {
            if (_bootSceneIndex >= 0 || !string.IsNullOrEmpty(_bootScenePath)) return;
            _bootSceneIndex = scene.buildIndex;
            _bootScenePath = scene.path;
        }

        public static RestartInfo Begin(RestartReason reason, string message, AppCarryOver carry)
        {
            _count++;
            _pending = true;
            _pendingInfo = new RestartInfo(reason, message, _count);
            _pendingCarry = carry ?? new AppCarryOver();
            return _pendingInfo;
        }

        public static void MergeCarry(AppCarryOver carry)
        {
            if (carry == null) return;
            (_pendingCarry ??= new AppCarryOver()).Merge(carry);
        }

        /// <summary>Сведения прошлого перезапуска и его багаж — забираются один раз.</summary>
        public static RestartInfo? TakeLast(out AppCarryOver carry)
        {
            carry = null;
            if (!_pending) return null;

            _pending = false;
            carry = _pendingCarry;
            _pendingCarry = null;
            return _pendingInfo;
        }

        public static void LoadBootScene()
        {
            if (_bootSceneIndex >= 0)
            {
                SceneManager.LoadScene(_bootSceneIndex, LoadSceneMode.Single);
                return;
            }

            // Сцена из бандла, который к перезапуску выгрузили: LoadScene только написал бы в лог, и экран загрузки остался
            // бы навсегда.
#if !UNITY_EDITOR
            if (!string.IsNullOrEmpty(_bootScenePath) && !Application.CanStreamedLevelBeLoaded(_bootScenePath)
                                                      && SceneManager.sceneCountInBuildSettings > 0)
            {
                Debug.LogError($"[AppCore] Перезапуск: стартовая сцена \"{_bootScenePath}\" недоступна — грузится первая сцена Build Settings.");
                SceneManager.LoadScene(0, LoadSceneMode.Single);
                return;
            }
#endif

            if (!string.IsNullOrEmpty(_bootScenePath))
            {
#if UNITY_EDITOR
                // Сцена вне Build Settings — в редакторе грузится по пути.
                UnityEditor.SceneManagement.EditorSceneManager.LoadSceneInPlayMode(_bootScenePath, new LoadSceneParameters(LoadSceneMode.Single));
#else
                SceneManager.LoadScene(_bootScenePath, LoadSceneMode.Single);
#endif
                return;
            }

            // Сцена не сохранена (Untitled): загрузить её заново нельзя.
            if (SceneManager.sceneCountInBuildSettings == 0)
            {
                Debug.LogError("[AppCore] Перезапуск: стартовая сцена не сохранена, а Build Settings пусты — загружать нечего.");
                return;
            }

            Debug.LogError("[AppCore] Перезапуск: стартовая сцена не сохранена — грузится первая сцена Build Settings.");
            SceneManager.LoadScene(0, LoadSceneMode.Single);
        }

        // ------------------------------------------------------------------ утечки

        public static void Ignore(GameObject gameObject)
        {
            if (gameObject != null) Ignored.Add(gameObject.GetEntityId());
        }

        public static void CaptureRoots()
        {
            Roots.Clear();
            if (!TryGetPersistentRoots(RootBuffer)) return;

            for (var i = 0; i < RootBuffer.Count; i++)
                if (RootBuffer[i] != null) Roots.Add((RootBuffer[i].GetEntityId(), RootBuffer[i].name));
            RootBuffer.Clear();
        }

        public static void CaptureSubscriptions(bool baseline, int signals, int loc, int keys)
        {
            if (baseline)
            {
                _signalsBase = signals;
                _locBase = loc;
                _keysBase = keys;
                return;
            }

            _signalsAfterTeardown = signals - _signalsBase;
            _locAfterTeardown = loc - _locBase;
            _keysAfterTeardown = keys - _keysBase;
        }

        public static void Report(RestartInfo info)
        {
            var survivors = new List<string>();
            if (TryGetPersistentRoots(RootBuffer))
            {
                var before = new HashSet<EntityId>();
                for (var i = 0; i < Roots.Count; i++) before.Add(Roots[i].id);

                for (var i = 0; i < RootBuffer.Count; i++)
                {
                    var go = RootBuffer[i];
                    if (go == null) continue;
                    var id = go.GetEntityId();
                    if (!before.Contains(id) || Ignored.Contains(id) || IsInfrastructure(go)) continue;
                    survivors.Add(go.name);
                }

                RootBuffer.Clear();
            }

            var report = new StringBuilder();
            if (survivors.Count > 0)
                report.Append($"\n  пережили перезапуск (DontDestroyOnLoad): {string.Join(", ", survivors)}. " +
                              "Освободите их в Destroy сервиса-владельца или отметьте AppRunner.IgnoreOnRestart.");
            if (_signalsAfterTeardown > 0)
                report.Append($"\n  подписок на AppSignals сверх свежего запуска: {_signalsAfterTeardown} — кто-то не отписался в OnUnmount/Destroy.");
            if (_locAfterTeardown > 0)
                report.Append($"\n  подписок на Loc.Changed сверх свежего запуска: {_locAfterTeardown}.");
            if (_keysAfterTeardown > 0)
                report.Append($"\n  подписок на Loc.KeysRefreshed сверх свежего запуска: {_keysAfterTeardown}.");

            if (report.Length > 0) Debug.LogWarning($"[AppCore] Перезапуск #{info.Count} ({info.Reason}): утечки{report}");
            else Debug.Log($"[AppCore] Перезапуск #{info.Count} ({info.Reason}) чистый: ничего не пережило разборку.");

            Roots.Clear();
            _signalsAfterTeardown = -1;
            _locAfterTeardown = -1;
            _keysAfterTeardown = -1;
        }

        // Служебные объекты движка и инструментов: скрытые и заведомо долгоживущие.
        private static bool IsInfrastructure(GameObject go) =>
            go.hideFlags != HideFlags.None || go.name == "[Debug Updater]" || go.name == "[DOTween]";

        // Корни сцены DontDestroyOnLoad: её не найти по имени — достаём через временный объект.
        private static bool TryGetPersistentRoots(List<GameObject> buffer)
        {
            buffer.Clear();
            var probe = new GameObject("AppCoreRestartProbe") { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(probe);
            var scene = probe.scene;
            UnityEngine.Object.DestroyImmediate(probe);

            if (!scene.IsValid() || !scene.isLoaded) return false;
            scene.GetRootGameObjects(buffer);
            return true;
        }
    }
}
