using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using Exerussus.AppCore.Boot;
using Exerussus.AppCore.Internal;
using Exerussus.AppCore.Services;
using Exerussus.AppCore.Views;
using Exerussus.DI;
using Unity.Scripting.LifecycleManagement;

namespace Exerussus.AppCore
{
    /// <summary>
    /// Машина загрузки: последовательность шагов, терминальные состояния и сигнал готовности.
    /// </summary>
    [NoAutoStaticsCleanup]
    public partial class AppRunner
    {
        /// <summary>Предел переходов за один тик: страховка от зацикливания.</summary>
        private const int MaxTransitionsPerTick = 16;

        /// <summary>
        /// Опрашивает флаг завершения шага и двигает машину. Шаги, завершившиеся синхронно, проходятся подряд в одном
        /// кадре: порядок тот же, лишних кадров ожидания нет. Асинхронный шаг выставит флаг позже — машина продолжит
        /// в ближайшем Update.
        /// </summary>
        private void TickBootStateMachine()
        {
            for (var guard = 0; guard < MaxTransitionsPerTick; guard++)
            {
                // Перезапуск или уничтожение посреди синхронного шага: дальше бут не идёт, даже в этом же тике.
                if (IsStopping) return;
                if (_bootState == BootState.NotStarted || _bootState == BootState.Ready
                                                       || _bootState == BootState.Failed || _bootState == BootState.Halted) return;
                if (!_bootStepCompleted) return;

                if (_bootHalted)
                {
                    // Штатный стоп: приложения не будет, но это не ошибка — оверлей ядра не нужен.
                    TransitionTo(BootState.Halted);
                    return;
                }

                if (_bootStepFailed)
                {
                    TransitionTo(BootState.Failed);
                    return;
                }

                switch (_bootState)
                {
                    case BootState.CoveringScreen: TransitionTo(BootState.PreBootstrap); break;
                    case BootState.PreBootstrap: TransitionTo(BootState.RegisteringServices); break;
                    // ВАЖНО: вью (страницы, попапы и их контроллеры) регистрируются ДО асинхронной инициализации
                    // сервисов — чтобы попапы и скрины, открываемые из Initialize сервисов, уже были в реестре.
                    case BootState.RegisteringServices: TransitionTo(BootState.InitializingCore); break;
                    case BootState.InitializingCore: TransitionTo(BootState.InitializingServices); break;
                    case BootState.InitializingServices: TransitionTo(BootState.PostBootstrap); break;
                    case BootState.PostBootstrap: TransitionTo(BootState.Ready); break;
                    default: return;
                }
            }
        }

        /// <summary>Переводит машину в указанный стэйт, сбрасывает флаги и запускает работу шага.</summary>
        private void TransitionTo(BootState state)
        {
            _bootState = state;
            _bootService = null;
            _coverStill = 0f;
            _bootStepCompleted = false;
            _bootStepFailed = false;

            ReportProgress(state);

            // Подписчик прогресса мог начать перезапуск: шаг уже не нужен.
            if (IsStopping) return;

            switch (state)
            {
                case BootState.CoveringScreen: StartCoverScreenStep(); break;
                case BootState.PreBootstrap: StartPreBootstrapStep(); break;
                case BootState.RegisteringServices: StartRegisterServicesStep(); break;
                case BootState.InitializingCore: StartInitializeCoreStep(); break;
                case BootState.InitializingServices: StartInitializeServicesStep(); break;
                case BootState.PostBootstrap: StartPostBootstrapStep(); break;
                case BootState.Ready: StartReadyStep(); break;
                case BootState.Failed: StartFailedStep(); break;
                case BootState.Halted: StartHaltedStep(); break;
            }
        }

        /// <summary>Сообщает прогресс бута подписчикам (для отрисовки на экране загрузки).</summary>
        private void ReportProgress(BootState state)
        {
            if (state < BootState.CoveringScreen || state > BootState.Ready) return;

            var normalized = (float)((int)state - (int)BootState.CoveringScreen) / (BootStepCount - 1);

            // Стандартный экран загрузки показывает прогресс бута сам.
            _loading?.SetProgress(normalized, null);

            _bootProgress.Invoke(new BootProgress(normalized, state));
        }

        private void StartCoverScreenStep()
        {
            // Первый показ — мгновенный. Без экрана шаг сразу считается выполненным.
            RunAsyncStep(token => ShowScreen(true));
        }

        private void StartPreBootstrapStep()
        {
            if (bootstrapper == null)
            {
                _bootStepCompleted = true;
                return;
            }

            RunAsyncStep(token => bootstrapper.PreInitialize(_container, token));
        }

        private void StartRegisterServicesStep()
        {
            // Синхронный шаг: только DI-регистрация и инъекции. Вью ещё нет.
            try
            {
                RegisterServicesSync();
                _bootStepCompleted = true;
            }
            catch (Exception e)
            {
                FailBootStep("регистрация сервисов", e);
            }
        }

        private void StartInitializeCoreStep()
        {
            // Синхронный шаг: контроллеры вью и их инъекции. Идёт ДО async-инициализации сервисов.
            try
            {
                InitializeCoreSync();
                _bootStepCompleted = true;
                AttachEarlyPopups();
            }
            catch (BootHaltException e)
            {
                HaltBoot(e.Message);
            }
            catch (Exception e)
            {
                FailBootStep("инициализация вью", e);
            }
        }

        /// <summary>
        /// Асинхронная инициализация сервисов. Идёт после регистрации вью: сервисы уже могут открывать попапы и
        /// показывать скрины. Имя упавшего сервиса попадает в причину; <see cref="BootHaltException"/> — штатный стоп.
        /// </summary>
        private void StartInitializeServicesStep()
        {
            RunAsyncStep(async token =>
            {
                foreach (var service in _services)
                {
                    // Перезапуск между сервисами: следующий уже не инициализируется.
                    token.ThrowIfCancellationRequested();
                    EnterService(service, "Initialize");
                    try { await service.Initialize(token); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (BootHaltException) { throw; }
                    catch (Exception e) { throw new Exception($"{service.GetType().Name}.Initialize: {e.Message}", e); }

                    // Сервис мог закончить на чужом потоке (колбэк SDK): следующий обязан начаться на главном.
                    await UniTask.SwitchToMainThread(token);
                }

                foreach (var service in _services)
                {
                    token.ThrowIfCancellationRequested();
                    EnterService(service, "PostInitialize");
                    try { await service.PostInitialize(token); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (BootHaltException) { throw; }
                    catch (Exception e) { throw new Exception($"{service.GetType().Name}.PostInitialize: {e.Message}", e); }

                    // Сервис мог закончить на чужом потоке (колбэк SDK): следующий обязан начаться на главном.
                    await UniTask.SwitchToMainThread(token);
                }

                _bootService = null;
            }, "инициализация сервисов");
        }

        // Чей колбэк идёт: в сообщении о зависшем шаге стек виновника не покажет.
        private string _bootService;

        private void EnterService(IAppService service, string phase)
        {
            _bootService = $"{service.GetType().Name}.{phase}";
            _stepElapsed = 0f;   // срок шага — на каждый сервис, а не на всех вместе
            _coverStill = 0f;
        }

        private void StartPostBootstrapStep()
        {
            if (bootstrapper == null)
            {
                _bootStepCompleted = true;
                return;
            }

            RunAsyncStep(token => bootstrapper.PostInitialize(_container, token));
        }

        private void StartReadyStep()
        {
            // Финальный стэйт: стартовая навигация → сигнал готовности. Попапы, отложенные на время бута,
            // открываются подписчиками ПОСЛЕ сигнала — стартовая навигация их уже не закроет.
            FinishBootAsync().Forget();
        }

        /// <summary>
        /// Завершение бута: стартовая навигация на страницу по умолчанию → <see cref="IsAppReady"/> и
        /// <see cref="OnAppReady"/>. Падение самой навигации уводит машину в Failed.
        /// </summary>
        private async UniTaskVoid FinishBootAsync()
        {
            try
            {
                // Прогрев — здесь, а не в InitializingCore: сервисы уже подписаны на OnPageMounted.
                if (prewarmPages) await PrewarmPages();

                await NavigateTo(_defaultPage);
                if (IsStopping) return;

                // Штатный стоп из стартовой страницы: её скрин уже на экране, крит поверх не нужен.
                if (_enterFault is BootHaltException halt)
                {
                    _bootHaltReason = halt.Message;
                    TransitionTo(BootState.Halted);
                    return;
                }

                // Стартовая страница могла не открыться (нет вёрстки — ошибка уже в логе).
                if (_currentPage < 0)
                    throw new Exception($"страница \"{_views.Ids[_defaultPage]}\" не открылась");

                // Навигация колбэки изолирует, но приложение, чья первая страница не вошла, готовым не считается.
                if (_enterFault != null)
                {
                    FailStart(_enterFault);
                    return;
                }

                IsAppReady = true;
                _readySource.TrySetResult();

                // Ждавший готовности мог сразу начать перезапуск.
                if (IsStopping) return;
                _appReady.Invoke(_container);

                ReportRestartLeaks();
            }
            catch (OperationCanceledException) when (IsStopping)
            {
                // Приложение выгружается — тихий выход. Отмена по иной причине — сбой ниже: иначе бут остался бы
                // между Ready и готовностью навсегда.
            }
            catch (Exception e)
            {
                if (IsStopping) return;
                Debug.LogException(e);
                FailStart(e);
            }
        }

        private void FailStart(Exception e)
        {
            _bootFailReason = "стартовая навигация: " + e.Message;
            _bootFailDetails = e.ToString();
            TransitionTo(BootState.Failed);
        }

        /// <summary>Прогрев страниц частями: одним куском он подвесил бы кадр на всё время монтирования.</summary>
        private async UniTask PrewarmPages()
        {
            var started = Time.realtimeSinceStartup;
            for (var slot = 0; slot < _views.PageCount; slot++)
            {
                if (_views.Excluded[slot]) continue;
                MountPage(slot);
                if (Time.realtimeSinceStartup - started < PrewarmBudgetSeconds) continue;

                await UniTask.NextFrame(_lifetimeToken);
                started = Time.realtimeSinceStartup;
            }
        }

        private const float PrewarmBudgetSeconds = 0.008f;

        /// <summary>
        /// Запускает асинхронный шаг; по завершении выставляет флаг шага. Шаг, завершившийся синхронно, выставляет
        /// флаг сразу — тогда машина пройдёт следующий шаг в этом же кадре.
        /// </summary>
        private void RunAsyncStep(Func<CancellationToken, UniTask> stepFactory, string stepName = null)
        {
            RunAsyncStepInternal(stepFactory, stepName).Forget();
        }

        private async UniTaskVoid RunAsyncStepInternal(Func<CancellationToken, UniTask> stepFactory, string stepName)
        {
            var token = _bootCts.Token;
            try
            {
                if (stepTimeoutSeconds > 0f)
                {
                    // Watchdog: гонка шага против срока. Зависший await превращается в видимый Failed.
                    // Шаг получает свой связанный токен: по таймауту он отменяется. После успеха токен не трогаем —
                    // сервис вправе держать его как токен жизни, он отменится вместе с _bootCts.
                    var stepCts = CancellationTokenSource.CreateLinkedTokenSource(token);

                    // Срок считает Update (TickBootWatch): сон приложения и ответ пользователя попапу-гейту в него не входят.
                    var expired = new UniTaskCompletionSource();
                    _stepExpired = expired;
                    _stepElapsed = 0f;

                    int finished;
                    try { finished = await UniTask.WhenAny(stepFactory(stepCts.Token), expired.Task); }
                    finally { if (ReferenceEquals(_stepExpired, expired)) _stepExpired = null; }

                    if (finished != 0)
                    {
                        CancelSafely(stepCts);
                        throw new TimeoutException($"{(_bootService != null ? _bootService + ": " : "")}шаг завис дольше {stepTimeoutSeconds:0.#}с");
                    }
                }
                else
                {
                    await stepFactory(token);
                }

                await UniTask.SwitchToMainThread();
                if (IsStopping) return;
                _bootStepCompleted = true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested || IsStopping)
            {
                // OnDestroy или перезапуск отменили шаги — тихий выход. Отмена по иной причине — ошибка шага ниже.
            }
            catch (BootHaltException e)
            {
                await UniTask.SwitchToMainThread();
                if (IsStopping) return;
                HaltBoot(e.Message);
            }
            catch (Exception e)
            {
                await UniTask.SwitchToMainThread();
                if (IsStopping) return;
                FailBootStep(stepName ?? _bootState.ToString(), e);
            }
        }

        private UniTaskCompletionSource _stepExpired;
        private float _stepElapsed;

        /// <summary>
        /// Кадр: срок шага бута. Считается кадрами с потолком на кадр — фон и подвисание не в счёт; пока открыт попап-гейт или
        /// окно подтверждения, показана ошибка или крит сервиса, шаг ждёт пользователя, а не завис.
        /// </summary>
        private void TickBootWatch(float unscaledDeltaTime)
        {
            if (_stepExpired == null || AwaitsUser(ViewKind.Page) || IsErrorVisible || IsCriticalVisible) return;

            _stepElapsed += Mathf.Min(unscaledDeltaTime, MaxWatchStep);
            if (_stepElapsed < stepTimeoutSeconds) return;

            var expired = _stepExpired;
            _stepExpired = null;
            expired.TrySetResult();
        }

        /// <summary>
        /// Синхронная регистрация сервисов в DI: shared-объекты, сборка списка сервисов, инъекции и синхронный
        /// <see cref="IAppService.PreInitialize"/>. Скринов в контейнере нет: управление ими — через раннер.
        /// </summary>
        private void RegisterServicesSync()
        {
            if (sharedObjects is { Length: > 0 })
            {
                // AddByRuntimeType: поле объявлено как Object[], Add<T> сложил бы всё в один ключ.
                foreach (var sharedObject in sharedObjects)
                    if (sharedObject != null) _container.AddByRuntimeType(sharedObject);
            }

            var internalServices = InternalServiceRegistry.GetAllServices();
            var externalServices = appServiceRegistry?.GetAllServices();
            var externalCount = externalServices?.Length ?? 0;

            _services = new IAppService[internalServices.Length + externalCount];
            Array.Copy(internalServices, _services, internalServices.Length);
            if (externalCount > 0) Array.Copy(externalServices, 0, _services, internalServices.Length, externalCount);

            var updatable = new List<IAppServiceUpdate>();
            var ticking = new List<IAppServiceTick>();
            var builders = new List<IAppManipulatorBuilder>();
            foreach (var service in _services)
            {
                if (service is IAppServiceUpdate u) updatable.Add(u);
                if (service is IAppServiceTick t) ticking.Add(t);
                if (service is IAppManipulatorBuilder b) builders.Add(b);
            }

            _updatableServices = updatable.ToArray();
            _updatableCount = _updatableServices.Length;
            _tickingServices = ticking.ToArray();
            _tickingCount = 0;
            _appManipulatorBuilders = builders.ToArray();

            // AddByRuntimeType: резолв нужен по конкретному типу сервиса, а не по IAppService.
            foreach (var service in _services) _container.AddByRuntimeType(service);
            foreach (var service in _services) _container.Provide(service);
            foreach (var service in _services) service.OnInject(_container);
            foreach (var service in _services) _container.Inject(service);
            foreach (var service in _services)
            {
                service.PreInitialize();

                // Тикают только прошедшие PreInitialize: сервис без инъекций сыпал бы исключениями каждый кадр крита.
                if (service is IAppServiceTick) _tickingCount++;
            }
        }

        /// <summary>
        /// Синхронная инициализация вью: контроллеры из сгенерированной фабрики и их инъекции. Вёрстки ещё нет —
        /// она появится при монтировании, тогда же вызовется Initialize контроллера.
        /// </summary>
        private void InitializeCoreSync()
        {
            CreateControllers();

            for (var slot = 0; slot < _views.Count; slot++)
            {
                var controller = _controllers[slot];
                if (controller != null) _container.Inject(controller);
            }
        }

        /// <summary>Единая точка провала шага: лог, причина и флаги. Машина уйдёт в Failed в ближайшем тике.</summary>
        private void FailBootStep(string stepName, Exception e)
        {
            Debug.LogException(e);
            _bootFailReason = $"{stepName}: {e.Message}";
            _bootFailDetails = e.ToString();
            _bootStepFailed = true;
            _bootStepCompleted = true;
        }

        /// <summary>Штатная остановка бута по запросу сервиса. Не ошибка: скрин инициатора уже на экране.</summary>
        private void HaltBoot(string reason)
        {
            _bootHaltReason = reason;
            _bootHalted = true;
            _bootStepCompleted = true;
        }

        /// <summary>Терминальное состояние ошибки: лог, критический скрин и <see cref="OnBootFailed"/>.</summary>
        private void StartFailedStep()
        {
            var reason = string.IsNullOrEmpty(_bootFailReason) ? "Неизвестная ошибка загрузки" : _bootFailReason;
            Debug.LogError($"[BOOT] Загрузка остановлена: {reason}");

            _readySource.TrySetCanceled();
            if (IsStopping) return;   // ждавший готовности начал перезапуск — крит закрыл бы его загрузку

            ShowBootError(reason);
            _bootFailed.Invoke(reason);

            // Бут после перезапуска упал — что пережило разборку, всё равно в лог.
            ReportRestartLeaks();
        }

        /// <summary>Терминальное состояние штатной остановки. Аварийный оверлей ядра не показывается.</summary>
        private void StartHaltedStep()
        {
            Debug.Log($"[BOOT] Загрузка остановлена штатно: {_bootHaltReason}");
            _readySource.TrySetCanceled();
            ReportRestartLeaks();

            // Гейт уже показали и закрыли до остановки: на экране может не остаться ничего.
            _haltScreenSeen = _gateSeen;
            _haltBlankSince = Time.unscaledTime;

            // Попап инициатора ниже экрана загрузки: дальше грузить нечего, и держать его закрытым незачем.
            if (_popupCount > 0 && IsScreenVisible) HideScreen().Forget(LogFault);
        }

        private bool _haltScreenSeen;
        private bool _haltLowered;
        private float _haltBlankSince;
        private const float HaltBlankSeconds = 1f;

        /// <summary>
        /// Остановленный бут показывает скрин инициатора. Закрыли его (ошибка закрываема), а под ним только экран загрузки —
        /// крутиться ему незачем: причину и выход показывает крит. Своя вёрстка проекта и страница без экрана не трогаются.
        /// </summary>
        private void TickHalted()
        {
            if (_bootState != BootState.Halted) return;
            if (IsErrorVisible || IsCriticalVisible || _modal != null || _popupCount > 0 || _isChangingPopup)
            {
                _haltScreenSeen = true;
                _haltBlankSince = Time.unscaledTime;

                // Попап открыли уже после остановки (или он менялся в её момент) — он тоже ниже экрана загрузки.
                if (_popupCount == 0) _haltLowered = false;
                else if (!_haltLowered && IsScreenCovering)
                {
                    _haltLowered = true;
                    HideScreen().Forget(LogFault);
                }

                return;
            }

            // Ни страницы, ни экрана загрузки: пустой кадр — такой же тупик. Следующий попап проект вправе открыть чуть позже.
            if (!_haltScreenSeen) return;
            if (!IsScreenCovering)
            {
                if (_currentPage >= 0 || Time.unscaledTime - _haltBlankSince < HaltBlankSeconds) return;

                // Форма проекта в своём слое (EnsureLayer) — не пустой кадр. Проверяется раз в секунду.
                _haltBlankSince = Time.unscaledTime;
                if (HasUsableControl(_root)) return;
            }

            _haltScreenSeen = false;
            ShowBootError(string.IsNullOrEmpty(_bootHaltReason) ? "Загрузка остановлена" : _bootHaltReason);
        }

        private VisualElement _bootOverlay;
        private Action _pendingOverlay;

        /// <summary>
        /// Фолбэк-оверлей на слое скринов — виден, даже когда критического скрина нет или его показ упал. Собирается
        /// кодом сознательно: последний рубеж не зависит от uxml, стилей, страниц и контейнера. Кнопки — те же, что у
        /// крита: оверлей без них — тупик.
        /// </summary>
        private void ShowBootErrorOverlay(string message, bool canReboot, Action reboot)
        {
            // Панель ещё не поднята — покажется вместе с ней. Слои не собрались — ложится прямо на корень.
            var parent = _screensLayer ?? _root;
            if (parent == null)
            {
                _pendingOverlay = () => ShowBootErrorOverlay(message, canReboot, reboot);
                return;
            }

            HideBootErrorOverlay();

            var overlay = new VisualElement { name = "bootErrorOverlay" };
            overlay.style.position = Position.Absolute;
            overlay.style.left = 0;
            overlay.style.right = 0;
            overlay.style.top = 0;
            overlay.style.bottom = 0;
            overlay.style.backgroundColor = new Color(0f, 0f, 0f, 0.85f);
            overlay.style.justifyContent = Justify.Center;
            overlay.style.alignItems = Align.Center;
            overlay.pickingMode = PickingMode.Position;

            var label = new Label($"{Localization.LocBuiltin.Resolve(Localization.LocBuiltin.CriticalError)}\n{Localization.Loc.Get(message)}");
            label.style.color = Color.white;
            label.style.fontSize = 20;
            label.style.unityTextAlign = TextAnchor.MiddleCenter;
            label.style.whiteSpace = WhiteSpace.Normal;
            label.style.maxWidth = Length.Percent(80);
            overlay.Add(label);

            Button first = null;
            if (canReboot && reboot != null) first = OverlayButton(overlay, Localization.LocBuiltin.Restart, reboot);
            var quit = QuitFor(canReboot);
            if (quit != null)
            {
                var button = OverlayButton(overlay, Localization.LocBuiltin.Quit, quit);
                first ??= button;
            }

            parent.Add(overlay);
            overlay.BringToFront();
            _bootOverlay = overlay;
            RefreshCover();
            first?.schedule.Execute(first.Focus);
        }

        private static Button OverlayButton(VisualElement overlay, string caption, Action action)
        {
            var button = new Button(() =>
            {
                try { action(); }
                catch (Exception e) { Debug.LogException(e); }
            }) { text = Localization.LocBuiltin.Resolve(caption) };
            button.style.marginTop = 32;
            button.style.fontSize = 20;
            button.style.paddingLeft = 32;
            button.style.paddingRight = 32;
            button.style.paddingTop = 12;
            button.style.paddingBottom = 12;
            overlay.Add(button);
            return button;
        }

        private void HideBootErrorOverlay()
        {
            _pendingOverlay = null;
            if (_bootOverlay == null) return;
            _bootOverlay.RemoveFromHierarchy();
            _bootOverlay = null;
            RefreshCover();
        }

        /// <summary>
        /// Ожидание полной готовности приложения (бут завершён, стартовая навигация выполнена). Если приложение уже
        /// готово — завершается сразу; при падении, остановке или уничтожении — отменой.
        /// </summary>
        public UniTask WaitUntilReadyAsync(CancellationToken token = default)
        {
            // Перезапуск и разборка: готовой эта сессия уже не будет.
            if (IsStopping || _tornDown) return UniTask.FromCanceled(token);
            if (IsAppReady) return UniTask.CompletedTask;
            _readyAwaited = true;

            if (_insideEnterHook)
                Debug.LogError("[AppCore] WaitUntilReadyAsync из OnActivate или OnShow стартовой страницы ждёт саму себя: готовность наступает " +
                               "после них. Уйти на другую страницу отсюда — SwitchToPage(id, ignoreIfBusy: false).", this);

            return _readySource.Task.AttachExternalCancellation(token);
        }

        // Готовности ждут ещё во время бута: если шаг завис, вероятная причина — он ждёт её сам.
        private bool _readyAwaited;

        private const int BootStepCount = (int)BootState.Ready - (int)BootState.CoveringScreen + 1;

        private BootState _bootState = BootState.NotStarted;
        private bool _bootStepCompleted;
        private bool _bootStepFailed;
        private string _bootFailReason;
        private string _bootFailDetails;
        private bool _bootHalted;
        private string _bootHaltReason;
        private CancellationTokenSource _bootCts;

        /// <summary>Полностью ли готово приложение: бут завершён, стартовая навигация выполнена.</summary>
        public bool IsAppReady { get; private set; }

        private readonly UniTaskCompletionSource _readySource = new();

        private readonly ListenerList<DependenciesContainer> _appReady = new();
        private readonly ListenerList<string> _bootFailed = new();
        private readonly ListenerList<BootProgress> _bootProgress = new();

        /// <summary>
        /// Приложение полностью готово (после стартовой навигации). Безопасная точка для отложенных попапов. Упавший
        /// подписчик не мешает остальным.
        /// </summary>
        public event Action<DependenciesContainer> OnAppReady
        {
            add => _appReady.Add(value);
            remove => _appReady.Remove(value);
        }

        /// <summary>Бут упал терминально. Аргумент — причина. Показан критический скрин.</summary>
        public event Action<string> OnBootFailed
        {
            add => _bootFailed.Add(value);
            remove => _bootFailed.Remove(value);
        }

        /// <summary>Прогресс бута для экрана загрузки: 0..1 и стадия.</summary>
        public event Action<BootProgress> OnBootProgress
        {
            add => _bootProgress.Add(value);
            remove => _bootProgress.Remove(value);
        }
    }
}
