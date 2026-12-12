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
    /// стартовая сцена грузится заново (Single — аддитивные выгружаются). Всё долгоживущее обязано принадлежать
    /// сервису и освобождаться в его <c>Destroy</c>: в редакторе и dev-сборке пережившее перезапуск попадает в лог.
    /// </para>
    /// <para>
    /// Через перезапуск переходит только багаж (<see cref="AppCarryOver"/>) и сведения <see cref="LastRestart"/>.
    /// </para>
    /// </remarks>
    public partial class AppRunner
    {
        private readonly ListenerList<RestartInfo> _restarting = new();
        private CancellationTokenSource _sessionCts;
        private bool _isRestarting;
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

            AppRestartState.RememberBootScene(gameObject.scene);
            LastRestart = AppRestartState.TakeLast(out var carry);
            _carryOver = carry ?? new AppCarryOver();

            // Подписки считаем здесь, а не сразу после разборки: прошлая сцена уже выгружена, и интерфейс мира,
            // который отписывается при снятии с панели, к этому моменту отписался.
            if (LastRestart != null) CaptureSubscriptionsAfterUnload();
        }

        private void PumpQueuedRestart()
        {
            if (!_restartQueued) return;

            RestartReason reason;
            string message;
            AppCarryOver carry;
            lock (_restartLock)
            {
                _restartQueued = false;
                reason = _queuedReason;
                message = _queuedMessage;
                carry = _queuedCarry;
                _queuedCarry = null;
            }

            BeginRestart(reason, message, carry);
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
            // загрузки рисуется.
            _bootCts?.Cancel();
            _sessionCts?.Cancel();

            RestartAsync(info).Forget(LogFault);
        }

        private async UniTask RestartAsync(RestartInfo info)
        {
            // 1. Укрыть: загрузка мгновенно, ввод закрыт её корнем. Ошибка и крит в слое выше загрузки —
            // их прячем, иначе нажатый «Перезапустить» висел бы на экране до загрузки сцены.
            _error?.HideNow();
            _critical?.HideNow();
            if (_loading != null) _loading.ShowLoading(true).Forget(LogFault);

            // 2. Сообщить — подписчики ещё живы.
            _restarting.Invoke(info);

            // Кадр, чтобы экран загрузки успел нарисоваться до разборки.
            await UniTask.NextFrame();
            if (_isDestroyed) return;

            // 3. Всё, что ждёт «времени жизни приложения», отменяется: бут, переходы, задачи сервисов.
            _sessionCts?.Cancel();
            _bootCts?.Cancel();

            CaptureLeakSnapshot();

            // 4. Разборка в обратном порядке и сброс глобального.
            Teardown();
            ResetGlobals();

            // 5. Стартовая сцена заново. Single выгружает и аддитивные.
            AppRestartState.LoadBootScene();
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
                _bootCts.Cancel();
                _bootCts.Dispose();
                _bootCts = null;
            }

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
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;

            if (_services == null) return;
            for (var i = _services.Length - 1; i >= 0; i--)
            {
                if (_services[i] is not IAppGlobalReset reset) continue;
                try { reset.ResetGlobals(); }
                catch (Exception e) { Debug.LogException(e); }
            }
        }

        // ------------------------------------------------------------------ утечки (редактор и dev-сборка)

        [System.Diagnostics.Conditional("UNITY_EDITOR"), System.Diagnostics.Conditional("DEVELOPMENT_BUILD")]
        private void CaptureLeakSnapshot() => AppRestartState.CaptureRoots();

        [System.Diagnostics.Conditional("UNITY_EDITOR"), System.Diagnostics.Conditional("DEVELOPMENT_BUILD")]
        private void CaptureSubscriptionsAfterUnload() =>
            AppRestartState.CaptureSubscriptions(AppSignals.TotalSubscribers, Loc.ChangedListenerCount);

        /// <summary>После бута, начатого перезапуском: что пережило разборку. Только редактор и dev-сборка.</summary>
        [System.Diagnostics.Conditional("UNITY_EDITOR"), System.Diagnostics.Conditional("DEVELOPMENT_BUILD")]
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
        }

        internal static void ResetForTests() => ResetStatics();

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

        public static void CaptureSubscriptions(int signals, int loc)
        {
            _signalsAfterTeardown = signals;
            _locAfterTeardown = loc;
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
                report.Append($"\n  подписок на AppSignals после выгрузки прошлой сессии: {_signalsAfterTeardown} — кто-то не отписался в OnUnmount/Destroy.");
            if (_locAfterTeardown > 0)
                report.Append($"\n  подписок на Loc.Changed после выгрузки прошлой сессии: {_locAfterTeardown}.");

            if (report.Length > 0) Debug.LogWarning($"[AppCore] Перезапуск #{info.Count} ({info.Reason}): утечки{report}");
            else Debug.Log($"[AppCore] Перезапуск #{info.Count} ({info.Reason}) чистый: ничего не пережило разборку.");

            Roots.Clear();
            _signalsAfterTeardown = -1;
            _locAfterTeardown = -1;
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
