using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using Exerussus.AppCore.Boot;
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
            _bootStepCompleted = false;
            _bootStepFailed = false;

            ReportProgress(state);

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

            if (OnBootProgress == null) return;
            try { OnBootProgress.Invoke(new BootProgress(normalized, state)); }
            catch (Exception e) { Debug.LogException(e); }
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
                    try { await service.Initialize(token); }
                    catch (OperationCanceledException) { throw; }
                    catch (BootHaltException) { throw; }
                    catch (Exception e) { throw new Exception($"{service.GetType().Name}.Initialize: {e.Message}", e); }
                }

                foreach (var service in _services)
                {
                    token.ThrowIfCancellationRequested();
                    try { await service.PostInitialize(token); }
                    catch (OperationCanceledException) { throw; }
                    catch (BootHaltException) { throw; }
                    catch (Exception e) { throw new Exception($"{service.GetType().Name}.PostInitialize: {e.Message}", e); }
                }
            }, "инициализация сервисов");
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
                if (prewarmPages)
                    for (var slot = 0; slot < _views.PageCount; slot++)
                        if (!_views.Excluded[slot]) MountPage(slot);

                await NavigateTo(_defaultPage);
                if (IsStopping) return;

                // Стартовая страница могла не открыться (нет вёрстки — ошибка уже в логе).
                if (_currentPage < 0)
                    throw new Exception($"страница \"{_views.Ids[_defaultPage]}\" не открылась");

                IsAppReady = true;
                _readySource.TrySetResult();

                try { OnAppReady?.Invoke(_container); }
                catch (Exception e) { Debug.LogException(e); }

                ReportRestartLeaks();
            }
            catch (OperationCanceledException)
            {
                // Приложение выгружается — тихий выход.
            }
            catch (Exception e)
            {
                if (IsStopping) return;
                Debug.LogException(e);
                _bootFailReason = "стартовая навигация: " + e.Message;
                _bootFailDetails = e.ToString();
                TransitionTo(BootState.Failed);
            }
        }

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
                    // Watchdog: гонка шага против таймаута. Зависший await превращается в видимый Failed.
                    // Шаг получает свой связанный токен: по таймауту он отменяется. После успеха токен не трогаем —
                    // сервис вправе держать его как токен жизни, он отменится вместе с _bootCts.
                    var stepCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    using var timerCts = CancellationTokenSource.CreateLinkedTokenSource(token);

                    // Realtime: watchdog обязан срабатывать и при timeScale = 0.
                    var finished = await UniTask.WhenAny(
                        stepFactory(stepCts.Token),
                        UniTask.Delay(TimeSpan.FromSeconds(stepTimeoutSeconds), DelayType.Realtime, cancellationToken: timerCts.Token));

                    if (finished != 0)
                    {
                        stepCts.Cancel();
                        throw new TimeoutException($"шаг завис дольше {stepTimeoutSeconds:0.#}с");
                    }

                    timerCts.Cancel();
                }
                else
                {
                    await stepFactory(token);
                }

                if (IsStopping) return;
                _bootStepCompleted = true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested || IsStopping)
            {
                // OnDestroy или перезапуск отменили шаги — тихий выход. Отмена по иной причине — ошибка шага ниже.
            }
            catch (BootHaltException e)
            {
                if (IsStopping) return;
                HaltBoot(e.Message);
            }
            catch (Exception e)
            {
                if (IsStopping) return;
                FailBootStep(stepName ?? _bootState.ToString(), e);
            }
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
            _tickingCount = _tickingServices.Length;
            _appManipulatorBuilders = builders.ToArray();

            // AddByRuntimeType: резолв нужен по конкретному типу сервиса, а не по IAppService.
            foreach (var service in _services) _container.AddByRuntimeType(service);
            foreach (var service in _services) _container.Provide(service);
            foreach (var service in _services) service.OnInject(_container);
            foreach (var service in _services) _container.Inject(service);
            foreach (var service in _services) service.PreInitialize();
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

            ShowBootError(reason);

            try { OnBootFailed?.Invoke(reason); }
            catch (Exception e) { Debug.LogException(e); }

            // Бут после перезапуска упал — что пережило разборку, всё равно в лог.
            ReportRestartLeaks();
        }

        /// <summary>Терминальное состояние штатной остановки. Аварийный оверлей ядра не показывается.</summary>
        private void StartHaltedStep()
        {
            Debug.Log($"[BOOT] Загрузка остановлена штатно: {_bootHaltReason}");
            _readySource.TrySetCanceled();
            ReportRestartLeaks();
        }

        /// <summary>
        /// Фолбэк-оверлей на слое скринов — виден, даже когда критического скрина нет или его показ упал. Собирается
        /// кодом сознательно: последний рубеж не зависит от uxml, стилей, страниц и контейнера.
        /// </summary>
        private void ShowBootErrorOverlay(string message)
        {
            _screensLayer.Q("bootErrorOverlay")?.RemoveFromHierarchy();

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

            // Без кнопки оверлей — тупик там, где у приложения нет своего выхода (WebGL в чужом приложении).
            var quit = CriticalQuit;
            if (quit != null)
            {
                var close = new Button(() =>
                {
                    try { quit(); }
                    catch (Exception e) { Debug.LogException(e); }
                }) { text = Localization.LocBuiltin.Resolve(Localization.LocBuiltin.Close) };
                close.style.marginTop = 32;
                close.style.fontSize = 20;
                close.style.paddingLeft = 32;
                close.style.paddingRight = 32;
                close.style.paddingTop = 12;
                close.style.paddingBottom = 12;
                overlay.Add(close);
            }

            _screensLayer.Add(overlay);
            overlay.BringToFront();
        }


        /// <summary>
        /// Ожидание полной готовности приложения (бут завершён, стартовая навигация выполнена). Если приложение уже
        /// готово — завершается сразу; при падении, остановке или уничтожении — отменой.
        /// </summary>
        public UniTask WaitUntilReadyAsync(CancellationToken token = default)
        {
            if (IsAppReady) return UniTask.CompletedTask;
            if (_isDestroyed) return UniTask.FromCanceled(token);
            return _readySource.Task.AttachExternalCancellation(token);
        }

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

        /// <summary>Приложение полностью готово (после стартовой навигации). Безопасная точка для отложенных попапов.</summary>
        public event Action<DependenciesContainer> OnAppReady;

        /// <summary>Бут упал терминально. Аргумент — причина. Показан критический скрин.</summary>
        public event Action<string> OnBootFailed;

        /// <summary>Прогресс бута для экрана загрузки: 0..1 и стадия.</summary>
        public event Action<BootProgress> OnBootProgress;
    }
}
