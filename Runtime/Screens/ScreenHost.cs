using System;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using Exerussus.AppCore.Localization;
using Exerussus.AppCore.Navigation;
using Exerussus.AppCore.UI;
using Exerussus.AppCore.Views;

namespace Exerussus.AppCore.Screens
{
    /// <summary>
    /// Один скрин в слое скринов: вёрстка из реестра или код-фолбэк, договор по именам, контроллер, показ и скрытие.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Скрин монтируется до старта бут-машины и никогда не касается DI. Его единственные входы — аргументы показа.
    /// </para>
    /// <para>
    /// Договор по именам — хост сам находит элементы и заполняет их, контроллер для этого не нужен:
    /// загрузка — <c>progress</c> (<see cref="UiRing"/> или <c>ProgressBar</c>) и <c>status</c>; ошибка —
    /// <c>message</c> и <c>close</c>; крит — <c>title</c>, <c>message</c>, <c>details</c>, <c>reboot</c> и <c>quit</c>.
    /// Все необязательны. Пустые подписи кнопок и заголовка хост заполняет встроенными строками.
    /// </para>
    /// </remarks>
    internal sealed class ScreenHost
    {
        // Неопределённый прогресс: кольцо с четвертью дуги крутится.
        private const float SpinArc = 0.25f;
        private const float SpinDegreesPerSecond = 360f;

        public readonly ScreenKind Kind;

        private readonly AppRunner _runner;
        private readonly ViewRoot _view = new();
        private readonly VisualTreeAsset _tree;
        private readonly float _fadeSeconds;
        private readonly float _showDelay;
        private readonly float _minVisible;
        private readonly AppScreenController _controller;

        private LocBinder _text;
        private bool _mounted;
        private bool _released;
        private int _transition;

        // Экран загрузки: показан ли он на деле (а не только запрошен) и с какого момента.
        private bool _displayed;
        private float _shownAt;

        // Договор по именам.
        private UiRing _ring;
        private ProgressBar _bar;
        private Label _status;
        private Label _title;
        private Label _message;
        private Label _details;
        private Button _closeButton;
        private Button _rebootButton;
        private Button _quitButton;

        // Кнопка, которой достаётся фокус крита; у ошибки это всегда «Закрыть».
        private Button _defaultButton;

        private float _progress = -1f;
        private float _spin;

        private Action _reboot;
        private Action _quit;

        // Ошибка или крит, запрошенные до монтирования: показываются сразу после него.
        private Action _pendingShow;

        // Идёт OnShow или OnHide контроллера загрузки: новый переход сообщит ему, что его перебили.
        private bool _controllerBusy;

        // Экран загрузки поднялся до конца: анимация показа закончена, кадр закрыт.
        private bool _shown;

        // Номер показа ошибки или крита: опоздавшая анимация прошлого показа новый не портит.
        private int _showNumber;

        /// <summary>Скрин появился на экране или ушёл с него.</summary>
        public Action Changed;

        /// <summary>Логическое состояние: куда скрин идёт, а не что видно во время затухания.</summary>
        public bool IsVisible { get; private set; }

        /// <summary>Смонтирован ли скрин (вёрстка в слое скринов).</summary>
        public bool IsMounted => _mounted;

        /// <summary>
        /// Экран загрузки на деле закрывает экран: запрошен и показан, а не ждёт порога. Переход с экраном поднимает
        /// его сам, если тот только ждёт.
        /// </summary>
        public bool IsCovering => IsVisible && _displayed;

        /// <summary>Экран загрузки на экране — и тогда, когда его уже просили снять, а он доигрывает минимум показа или затухание.</summary>
        public bool IsOnDisplay => _displayed;

        public ViewRoot View => _view;

        /// <summary>Закрыта ошибка (кнопка или <c>dismiss</c> контроллера).</summary>
        public Action Dismissed;

        public ScreenHost(AppRunner runner, ScreenKind kind, NavigationSettings.ScreenRow row)
        {
            _runner = runner;
            Kind = kind;
            _tree = row.Tree;

            // 0 — мгновенный показ и скрытие, без порога и без удержания.
            _fadeSeconds = Mathf.Max(0f, row.FadeSeconds);
            _showDelay = Mathf.Max(0f, row.ShowDelay);
            _minVisible = Mathf.Max(0f, row.MinVisible);

            if (string.IsNullOrEmpty(row.ControllerType)) return;

            if (!AppControllers.Any)
            {
                Debug.LogError($"[AppCore] Скрин {kind}: фабрика контроллеров не сгенерирована (nexus app.generate) — контроллер \"{row.ControllerType}\" не создан.");
                return;
            }

            try { _controller = AppControllers.CreateScreen(kind, row.ControllerType); }
            catch (Exception e) { Debug.LogException(e); }

            _controllerFailed = _controller == null;
            if (_controller == null)
            {
                Debug.LogError($"[AppCore] Скрин {kind}: контроллер \"{row.ControllerType}\" не найден фабрикой.");
                return;
            }

            if (!IsControllerOfKind(_controller, kind))
            {
                Debug.LogError($"[AppCore] Скрин {kind}: \"{row.ControllerType}\" — контроллер другого вида скрина.");
                _controller = null;
                _controllerFailed = true;
                return;
            }

            _controller.Runner = runner;
        }

        // Контроллер не создан или упал: кнопки, которые он обязан был подключить, могут быть мертвы.
        private bool _controllerFailed;

        private static bool IsControllerOfKind(AppScreenController controller, ScreenKind kind) => kind switch
        {
            ScreenKind.Loading => controller is LoadingScreenController,
            ScreenKind.Error => controller is ErrorScreenController,
            ScreenKind.Critical => controller is CriticalScreenController,
            _ => false,
        };

        /// <summary>
        /// Монтирует скрин в слой. Без вёрстки в реестре — код-фолбэк с теми же именами элементов (реестр не
        /// синхронизирован редактором — последний рубеж).
        /// </summary>
        public void Mount(VisualElement layer)
        {
            if (_mounted) return;

            var name = Kind + "Screen";
            if (_tree != null)
            {
                // Своя вёрстка не собралась (исключение элемента) — скрин всё равно обязан быть: код-фолбэк.
                try { _view.Build(name, _tree); }
                catch (Exception e)
                {
                    Debug.LogError($"[AppCore] Скрин {Kind}: вёрстка не собралась — показывается запасная. Причина ниже.");
                    Debug.LogException(e);
                }
            }

            if (!_view.IsBuilt) _view.BuildFromContent(name, BuildDimmer(), BuildFallbackContent());

            _mounted = true;
            var root = _view.Root;
            root.style.display = DisplayStyle.None;
            root.pickingMode = PickingMode.Position;   // под скрином кликать нельзя
            layer.Add(root);

            BindNames(root);

            // Стрелки и Tab ищут соседа по всей панели и увели бы фокус с кнопки ошибки на страницу под ней.
            if (Kind != ScreenKind.Loading)
                root.RegisterCallback<FocusOutEvent, ScreenHost>(static (e, host) =>
                {
                    if (!host.IsVisible || host._runner == null || e.relatedTarget is not VisualElement next || !host._runner.IsUnderScreens(next)) return;
                    host._view.Root.schedule.Execute(() => { if (host.IsVisible) host.FocusDefault(); });
                }, this);

            if (Loc.Enabled) _text = new LocBinder(_runner);

            if (_controller != null)
            {
                _controller.Attach(_view, _text);
                try { _controller.OnMount(root); }
                catch (Exception e)
                {
                    _controllerFailed = true;
                    Debug.LogException(e);
                }
            }

            // После OnMount: тексты, которые контроллер достроил кодом, тоже переводятся.
            try { _text?.BindTree(root); }
            catch (Exception e) { Debug.LogException(e); }

            var pending = _pendingShow;
            _pendingShow = null;
            pending?.Invoke();
        }

        public void Release()
        {
            if (_released) return;
            _released = true;
            _transition++;
            _pendingShow = null;

            if (_mounted && _controller != null)
            {
                try { _controller.OnUnmount(); }
                catch (Exception e) { Debug.LogException(e); }
            }

            _controller?.ReleaseText();
            _text?.Dispose();
            _text = null;
        }

        /// <summary>Спрятать сразу, без событий и анимации: перезапуск укрывает экран загрузкой, а она ниже в слое.</summary>
        public void HideNow()
        {
            _pendingShow = null;   // показ, отложенный до монтирования, тоже отменён
            if (!_mounted || !IsVisible) return;
            _transition++;
            _reboot = null;
            _quit = null;
            Conceal();
        }

        // ------------------------------------------------------------------ договор по именам

        // Имена договора — только своего вида: «close» на крите не прячет его, «title» на ошибке не заполняется.
        private void BindNames(VisualElement root)
        {
            switch (Kind)
            {
                case ScreenKind.Loading:
                {
                    var progress = root.Q(ScreenNames.Progress);
                    _ring = progress as UiRing;
                    _bar = progress as ProgressBar;
                    if (_ring != null) _ring.usageHints |= UsageHints.DynamicTransform;
                    _status = root.Q<Label>(ScreenNames.Status);
                    break;
                }
                case ScreenKind.Error:
                    _message = root.Q<Label>(ScreenNames.Message);
                    _closeButton = root.Q<Button>(ScreenNames.Close);
                    break;
                case ScreenKind.Critical:
                    _title = root.Q<Label>(ScreenNames.Title);
                    _message = root.Q<Label>(ScreenNames.Message);
                    _details = root.Q<Label>(ScreenNames.Details);
                    _rebootButton = root.Q<Button>(ScreenNames.Reboot);
                    _quitButton = root.Q<Button>(ScreenNames.Quit);
                    break;
            }

            // Пустые подписи — встроенными строками: стандартная вёрстка их не задаёт, своя может задать.
            Caption(_title, LocBuiltin.CriticalError);
            Caption(_closeButton, LocBuiltin.Close);
            Caption(_rebootButton, LocBuiltin.Restart);
            Caption(_quitButton, LocBuiltin.Quit);

            if (_closeButton != null) _closeButton.clicked += Dismiss;
            if (_rebootButton != null) _rebootButton.clicked += InvokeReboot;
            if (_quitButton != null) _quitButton.clicked += InvokeQuit;

            if (_status != null) _status.style.display = DisplayStyle.None;
            if (_details != null) _details.style.display = DisplayStyle.None;
        }

        private static void Caption(TextElement element, string key)
        {
            if (element != null && string.IsNullOrEmpty(element.text)) element.text = LocBuiltin.Text(key);
        }

        // ------------------------------------------------------------------ экран загрузки

        /// <summary>
        /// Показ. <paramref name="instant"/> — первый показ на буте, без анимации. <paramref name="deferred"/> —
        /// показ только если загрузка дольше порога из реестра (долгая загрузка проекта); экран, который закрывает
        /// смену страниц, порогом не откладывается.
        /// </summary>
        public async UniTask ShowLoading(bool instant, bool deferred = false)
        {
            if (!_mounted) return;

            var transition = ++_transition;   // прерывает идущее затухание или ожидание
            InterruptController();

            // Флаг поднимаем до анимации: параллельный запрос навигации должен увидеть экран видимым.
            var wasVisible = IsVisible;
            IsVisible = true;

            if (!wasVisible) SetProgressCore(-1f, null);

            if (!_displayed && deferred && !instant && _showDelay > 0f)
            {
                var until = Time.unscaledTime + _showDelay;
                while (Time.unscaledTime < until)
                {
                    await UniTask.NextFrame();
                    if (_released || transition != _transition) return;   // скрыли раньше порога — экрана не было
                }
            }

            // Наверх не поднимаем: порядок в слое задан монтированием (загрузка < ошибка < крит).
            var root = _view.Root;
            root.style.display = DisplayStyle.Flex;
            var appeared = !_displayed;
            _displayed = true;
            if (appeared) _shownAt = Time.unscaledTime;
            if (appeared || !wasVisible) RaiseChanged();   // и поверх затухания: фокус за это время мог вернуться странице

            if (_controller is LoadingScreenController controller)
            {
                // Упавший или зависший OnShow не оставляет экран прозрачным: прозрачный корень ловил бы клики невидимкой.
                _controllerBusy = true;
                UniTask task;
                try { task = controller.OnShow(instant); }
                catch (Exception e) { task = UniTask.FromException(e); }

                var ok = await WaitController(task, transition, "OnShow");
                if (_released || transition != _transition) return;
                _controllerBusy = false;
                if (!ok) root.style.opacity = 1f;
            }
            else if (instant) root.style.opacity = 1f;
            else
            {
                await FadeTo(1f, transition);
                if (_released || transition != _transition) return;
            }

            _shown = true;
        }

        /// <summary>
        /// Ждёт, пока экран загрузки закроет кадр, кто бы его ни поднимал. Выходит и тогда, когда экран прячут.
        /// </summary>
        public async UniTask WaitShown()
        {
            var limit = _runner != null ? _runner.HookTimeout : 0f;
            if (limit > 0f) limit += _showDelay + _fadeSeconds + 1f;   // срок показа плюс всё, что он вправе занять сам
            var elapsed = 0f;
            while (_mounted && !_released && IsVisible && !_shown)
            {
                await UniTask.NextFrame();
                elapsed += Mathf.Min(Time.unscaledDeltaTime, AppRunner.MaxWatchStep);
                if (limit <= 0f || elapsed < limit || _shown || !IsVisible) continue;

                // Показ оборвался, и закончить его некому: переход ждал бы вечно под невидимым экраном.
                Debug.LogError($"[AppCore] Экран загрузки не поднялся за {limit:0.#}с — показан без анимации.");
                _transition++;
                InterruptController();
                _view.Root.style.display = DisplayStyle.Flex;
                _view.Root.style.opacity = 1f;
                if (!_displayed) _shownAt = Time.unscaledTime;
                _displayed = true;
                _shown = true;
                RaiseChanged();
            }
        }

        // Подписчик снимает и возвращает фокус, а это код проекта: показ скрина обязан дойти до конца и без него.
        private void RaiseChanged()
        {
            try { Changed?.Invoke(); }
            catch (Exception e) { Debug.LogException(e); }
        }

        /// <summary>
        /// Ждёт анимацию контроллера, но не дольше срока и не дольше, чем переход остаётся в силе: перебитый или
        /// зависший <c>OnShow</c>/<c>OnHide</c> не держит навигацию. <c>false</c> — упал или не дождались.
        /// </summary>
        private async UniTask<bool> WaitController(UniTask task, int transition, string name)
        {
            if (task.Status != UniTaskStatus.Pending)
            {
                try
                {
                    task.GetAwaiter().GetResult();
                    return true;
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    return false;
                }
            }

            var wait = new ControllerWait();
            wait.Watch(task).Forget();

            var limit = _runner != null ? _runner.HookTimeout : 0f;
            var elapsed = 0f;
            while (!wait.Done)
            {
                await UniTask.NextFrame();
                if (_released || transition != _transition) return false;

                elapsed += Mathf.Min(Time.unscaledDeltaTime, AppRunner.MaxWatchStep);
                if (limit <= 0f || elapsed < limit || wait.Done) continue;

                Debug.LogError($"[AppCore] Экран загрузки: {_controller.GetType().Name}.{name} не завершился за {limit:0.#}с — переход продолжен без него.");
                InterruptController();   // опоздавший твин не должен довести прозрачность до своего
                return false;
            }

            return !wait.Failed;
        }

        private sealed class ControllerWait
        {
            public volatile bool Done;
            public bool Failed;

            public async UniTaskVoid Watch(UniTask task)
            {
                try { await task; }
                catch (Exception e)
                {
                    Failed = true;
                    Debug.LogException(e);
                }

                Done = true;
            }
        }

        // Переход перебивает анимацию контроллера: он гасит свою (твин скрытия иначе довёл бы прозрачность до нуля).
        private void InterruptController()
        {
            if (!_controllerBusy) return;
            _controllerBusy = false;
            if (_controller is not LoadingScreenController controller) return;

            try { controller.OnInterrupted(); }
            catch (Exception e) { Debug.LogException(e); }
        }

        public async UniTask HideLoading()
        {
            if (!_mounted) return;

            var transition = ++_transition;
            InterruptController();

            // Логическое состояние меняется сразу: запрос показа во время затухания поднимет экран заново.
            IsVisible = false;
            _shown = false;

            // Порог ещё не прошёл — экран так и не появился.
            if (!_displayed)
            {
                _view.Root.style.display = DisplayStyle.None;
                return;
            }

            // Показанный экран держится не меньше времени из реестра: быстрая загрузка без этого мелькает.
            var until = _shownAt + _minVisible;
            while (Time.unscaledTime < until)
            {
                await UniTask.NextFrame();
                if (_released || transition != _transition) return;
            }

            if (_controller is LoadingScreenController controller)
            {
                // Упавший или зависший OnHide всё равно снимает экран: иначе корень остался бы на экране и забирал ввод.
                _controllerBusy = true;
                UniTask task;
                try { task = controller.OnHide(); }
                catch (Exception e) { task = UniTask.FromException(e); }

                await WaitController(task, transition, "OnHide");
                if (transition == _transition) _controllerBusy = false;
            }
            else await FadeTo(0f, transition);

            // Пока ждали, экран снова попросили показать — новый показ главнее.
            if (_released || transition != _transition) return;
            _view.Root.style.display = DisplayStyle.None;
            _displayed = false;
            RaiseChanged();
        }

        /// <summary>Прогресс загрузки: 0..1, меньше нуля — неизвестен (кольцо крутится). Статус — строка или ключ «^».</summary>
        public void SetProgress(float progress, string status)
        {
            if (!_mounted) return;
            SetProgressCore(progress, status);
        }

        private void SetProgressCore(float progress, string status)
        {
            _progress = progress < 0f ? -1f : Mathf.Clamp01(progress);

            if (_ring != null)
            {
                if (_progress < 0f) _ring.value = SpinArc;
                else
                {
                    _ring.value = _progress;
                    _spin = 0f;
                    _ring.style.rotate = StyleKeyword.Null;
                }
            }

            if (_bar != null) _bar.value = _progress < 0f ? 0f : _progress * (_bar.highValue - _bar.lowValue) + _bar.lowValue;

            if (_status != null)
            {
                var has = !string.IsNullOrEmpty(status);
                _status.style.display = has ? DisplayStyle.Flex : DisplayStyle.None;
                if (has) Text.Set(_status, status);
            }

            if (_controller is LoadingScreenController controller)
            {
                try { controller.OnProgress(_progress, status); }
                catch (Exception e) { Debug.LogException(e); }
            }
        }

        /// <summary>Кадр: крутит кольцо неизвестного прогресса, пока экран на виду. Без аллокаций.</summary>
        public void Tick(float unscaledDeltaTime)
        {
            if (!_displayed || _ring == null || _progress >= 0f) return;

            _spin = (_spin + SpinDegreesPerSecond * unscaledDeltaTime) % 360f;
            _ring.style.rotate = new Rotate(_spin);
        }

        // Затухание прерывается сменой номера перехода, а не токеном: без CancellationTokenSource на каждый показ.
        private async UniTask FadeTo(float target, int transition)
        {
            var root = _view.Root;
            var start = root.style.opacity.value;
            var elapsed = 0f;

            while (elapsed < _fadeSeconds)
            {
                elapsed += Time.unscaledDeltaTime;   // экран загрузки обязан жить при timeScale = 0
                root.style.opacity = Mathf.Lerp(start, target, elapsed / _fadeSeconds);

                await UniTask.NextFrame();

                // Перебили новым показом или скрытием либо раннер уничтожен — тихо выходим.
                if (_released || transition != _transition) return;
            }

            root.style.opacity = target;
        }

        // ------------------------------------------------------------------ ошибка

        /// <param name="focus">Фокус на «Закрыть». Нет, если ошибку перекрывает крит: фокус ушёл бы на невидимую кнопку.</param>
        public void ShowError(string message, bool focus = true)
        {
            if (!_mounted)
            {
                _pendingShow = () => ShowError(message, focus);
                return;
            }

            Reveal();
            if (_message != null) Text.Set(_message, message);

            // Фокус — на «Закрыть», как у крита: клавиатура и геймпад закрывают ошибку сразу.
            if (focus) _closeButton?.schedule.Execute(_closeButton.Focus);

            if (_controller is ErrorScreenController controller)
            {
                UniTask task;
                // Своё закрытие — этому показу: таймер прошлой ошибки не закроет следующую, ещё не прочитанную.
                var show = _showNumber;
                try { task = controller.OnShow(message, () => { if (show == _showNumber) Dismiss(); }); }
                catch (Exception e) { task = UniTask.FromException(e); }
                WatchShow(task, _showNumber, message).Forget();
            }
            else if (_message == null)
                Debug.LogError($"[AppCore] Скрин ошибки: в вёрстке нет Label «{ScreenNames.Message}» и нет контроллера — сообщение не показано: {message}");

            if (_controller == null || _controllerFailed) EnsureExit(message);
        }

        // ------------------------------------------------------------------ выход, когда свои кнопки не работают

        private VisualElement _exit;
        private Label _exitMessage;

        /// <summary>
        /// На ошибке и крите обязана быть живая кнопка. Контроллер, который вяжет свои, упал, или в вёрстке нет ни одной по
        /// договору имён — поверх скрина встаёт запасная полоса с сообщением и кнопками из кода: иначе это тупик.
        /// </summary>
        private void EnsureExit(string message)
        {
            var close = Kind == ScreenKind.Error;
            if (close ? IsUsable(_closeButton) : IsUsable(_rebootButton) || IsUsable(_quitButton))
            {
                if (_exit != null) _exit.style.display = DisplayStyle.None;
                return;
            }

            _exit?.RemoveFromHierarchy();
            _exit = new VisualElement { name = "app-screen-exit" };
            _exit.style.position = Position.Absolute;
            _exit.style.left = 0;
            _exit.style.right = 0;
            _exit.style.bottom = 0;
            _exit.style.paddingTop = 16;
            _exit.style.paddingBottom = 32;
            _exit.style.alignItems = Align.Center;
            _exit.style.backgroundColor = new Color(0.06f, 0.07f, 0.09f, 0.95f);

            _exitMessage = new Label();
            _exitMessage.style.color = Color.white;
            _exitMessage.style.whiteSpace = WhiteSpace.Normal;
            _exitMessage.style.unityTextAlign = TextAnchor.MiddleCenter;
            _exit.Add(_exitMessage);
            Text.Set(_exitMessage, message);

            Button first;
            if (close) first = AddExit(LocBuiltin.Close, Dismiss);
            else
            {
                first = _allowReboot ? AddExit(LocBuiltin.Restart, InvokeReboot) : null;
                if (_quit != null) { var quit = AddExit(LocBuiltin.Quit, InvokeQuit); first ??= quit; }
            }

            _view.Root.Add(_exit);
            _view.Root.style.opacity = 1f;
            if (first == null) return;
            if (close) _exitButton = first;
            else _defaultButton = first;
            first.schedule.Execute(first.Focus);
        }

        private Button _exitButton;
        private bool _allowReboot;

        private Button AddExit(string caption, Action action)
        {
            var button = new Button(action) { text = LocBuiltin.Text(caption) };
            button.style.marginTop = 12;
            _exit.Add(button);
            return button;
        }

        private static bool IsUsable(Button button)
        {
            if (button == null || !button.enabledInHierarchy) return false;
            for (VisualElement e = button; e != null; e = e.hierarchy.parent)
                if (e.style.display == DisplayStyle.None) return false;
            return true;
        }

        // Упавший OnShow не оставляет скрин прозрачным: он ловил бы весь ввод невидимкой.
        private async UniTaskVoid WatchShow(UniTask task, int number, string message)
        {
            if (task.Status == UniTaskStatus.Pending) RevealStuck(number, message).Forget();
            try { await task; }
            catch (Exception e)
            {
                Debug.LogException(e);
                await UniTask.SwitchToMainThread();   // упасть мог на чужом потоке
                if (_released || !IsVisible || number != _showNumber) return;
                _view.Root.style.opacity = 1f;
                EnsureExit(message);
            }
        }

        // И зависший: анимация, чьё событие не пришло, оставила бы на весь экран невидимый модальный скрин.
        private async UniTaskVoid RevealStuck(int number, string message)
        {
            var limit = _runner != null ? _runner.HookTimeout : 0f;
            if (limit <= 0f) return;

            var elapsed = 0f;
            while (elapsed < limit)
            {
                await UniTask.NextFrame();
                if (_released || !IsVisible || number != _showNumber) return;
                elapsed += Mathf.Min(Time.unscaledDeltaTime, AppRunner.MaxWatchStep);
            }

            if (_view.Root.resolvedStyle.opacity >= 0.99f) return;
            _view.Root.style.opacity = 1f;
            EnsureExit(message);
        }

        // Ошибка закрывается сразу, OnHide никто не ждёт. Если за это время показали новую, твин прошлого закрытия мог
        // довести прозрачность до нуля уже на ней.
        private async UniTaskVoid WatchHide(UniTask task, int number)
        {
            try { await task; }
            catch (Exception e) { Debug.LogException(e); }
            await UniTask.SwitchToMainThread();
            if (!_released && IsVisible && number != _showNumber) _view.Root.style.opacity = 1f;
        }

        /// <summary>Закрывает ошибку: кнопка, контроллер или «Назад».</summary>
        public void Dismiss()
        {
            if (!IsVisible) return;

            // Закрыта ещё до OnHide: он вправе показать следующую ошибку или сам позвать dismiss.
            var number = _showNumber;
            IsVisible = false;

            // Упавший OnHide ошибку всё равно закрывает.
            if (_controller is ErrorScreenController controller)
            {
                UniTask task;
                try { task = controller.OnHide(); }
                catch (Exception e) { task = UniTask.FromException(e); }
                WatchHide(task, number).Forget();
            }

            if (number == _showNumber) Conceal();

            try { Dismissed?.Invoke(); }
            catch (Exception e) { Debug.LogException(e); }
        }

        // ------------------------------------------------------------------ крит

        /// <param name="details">Текст исключения: виден только в редакторе и dev-сборке.</param>
        public void ShowCritical(string message, string details, bool canReboot, Action reboot, Action quit)
        {
            if (!_mounted)
            {
                _pendingShow = () => ShowCritical(message, details, canReboot, reboot, quit);
                return;
            }

            _reboot = reboot;
            _quit = quit;
            _allowReboot = canReboot;

            Reveal();

            if (_message != null) Text.Set(_message, message);
            if (_rebootButton != null) _rebootButton.style.display = canReboot ? DisplayStyle.Flex : DisplayStyle.None;
            if (_quitButton != null) _quitButton.style.display = quit != null ? DisplayStyle.Flex : DisplayStyle.None;

            if (_details != null)
            {
                var show = AppCoreDev.IsDevBuild && !string.IsNullOrEmpty(details);
                _details.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
                if (show) Text.SetRaw(_details, details);
            }

            // Фокус — на кнопку, чтобы клавиатура и геймпад работали сразу (после пересчёта стиля).
            _defaultButton = canReboot && _rebootButton != null ? _rebootButton : _quitButton;
            _defaultButton?.schedule.Execute(_defaultButton.Focus);

            if (_controller is CriticalScreenController controller)
            {
                UniTask task;
                try { task = controller.OnShow(message, canReboot, InvokeReboot, InvokeQuit); }
                catch (Exception e) { task = UniTask.FromException(e); }
                WatchShow(task, _showNumber, message).Forget();
            }
            else if (_message == null)
                Debug.LogError($"[AppCore] Критический скрин: в вёрстке нет Label «{ScreenNames.Message}» и нет контроллера — сообщение не показано: {message}");

            if (_controller == null || _controllerFailed) EnsureExit(message);
        }

        /// <summary>Фокус — на кнопку скрина: клавиатура и геймпад пришли без фокуса.</summary>
        public bool FocusDefault()
        {
            var button = Kind == ScreenKind.Error ? IsUsable(_closeButton) ? _closeButton : _exitButton : _defaultButton;
            if (button == null || !button.canGrabFocus) return false;
            try { button.Focus(); }
            catch (Exception e) { Debug.LogException(e); }
            return true;
        }

        // Перезапуск — один раз (двойное нажатие), но «Выход» остаётся: свой перезапуск проекта мог не удаться.
        private void InvokeReboot()
        {
            var cb = _reboot;
            _reboot = null;
            cb?.Invoke();
        }

        private void InvokeQuit()
        {
            // Выход может не состояться (WebGL, wantsToQuit, отказ в диалоге проекта): кнопки остаются живыми, повторное
            // нажатие безвредно.
            try { _quit?.Invoke(); }
            catch (Exception e) { Debug.LogException(e); }
        }

        // ------------------------------------------------------------------ общее

        private LocBinder Text => _text ?? LocBinder.Passthrough;

        private void Reveal()
        {
            var root = _view.Root;
            root.style.display = DisplayStyle.Flex;
            // Порядок в слое задан монтированием: загрузка < ошибка < крит. Поднимать наверх нельзя —
            // ошибка, показанная после крита, закрыла бы его.
            IsVisible = true;
            _showNumber++;
            RaiseChanged();
        }

        private void Conceal()
        {
            _view.Root.style.display = DisplayStyle.None;
            IsVisible = false;
            RaiseChanged();
        }

        // ------------------------------------------------------------------ код-фолбэк

        // Последний рубеж, если реестр не синхронизирован: те же имена, что у стандартной вёрстки.
        private static VisualElement BuildDimmer()
        {
            var dim = new VisualElement { name = "screen-dimmer" };
            dim.style.flexGrow = 1;
            dim.style.backgroundColor = new Color(0.06f, 0.07f, 0.09f, 0.9f);
            return dim;
        }

        private VisualElement BuildFallbackContent()
        {
            var box = new VisualElement { name = "content" };
            box.style.flexGrow = 1;
            box.style.justifyContent = Justify.Center;
            box.style.alignItems = Align.Center;

            if (Kind == ScreenKind.Loading)
            {
                var ring = new UiRing { name = ScreenNames.Progress };
                ring.style.width = 56;
                ring.style.height = 56;
                box.Add(ring);
                box.Add(FallbackLabel(ScreenNames.Status, 16, 16));
                return box;
            }

            if (Kind == ScreenKind.Critical) box.Add(FallbackLabel(ScreenNames.Title, 22, 0));
            box.Add(FallbackLabel(ScreenNames.Message, 18, 12));
            if (Kind == ScreenKind.Critical) box.Add(FallbackLabel(ScreenNames.Details, 12, 12));

            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.justifyContent = Justify.Center;
            row.style.marginTop = 16;

            if (Kind == ScreenKind.Error)
            {
                row.Add(FallbackButton(ScreenNames.Close));
            }
            else
            {
                row.Add(FallbackButton(ScreenNames.Reboot));
                row.Add(FallbackButton(ScreenNames.Quit));
            }

            box.Add(row);
            return box;
        }

        private static Label FallbackLabel(string name, int size, int top)
        {
            var label = new Label(string.Empty) { name = name };
            label.style.color = Color.white;
            label.style.fontSize = size;
            label.style.marginTop = top;
            label.style.unityTextAlign = TextAnchor.MiddleCenter;
            label.style.whiteSpace = WhiteSpace.Normal;
            label.style.maxWidth = Length.Percent(80);
            return label;
        }

        private static Button FallbackButton(string name)
        {
            var btn = new Button { name = name };
            btn.style.minWidth = 140;
            btn.style.height = 44;
            btn.style.marginLeft = 6;
            btn.style.marginRight = 6;
            return btn;
        }
    }
}
