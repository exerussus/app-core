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

        private float _progress = -1f;
        private float _spin;

        private Action _reboot;
        private Action _quit;

        /// <summary>Логическое состояние: куда скрин идёт, а не что видно во время затухания.</summary>
        public bool IsVisible { get; private set; }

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

            var factory = AppControllers.Factory;
            if (factory == null)
            {
                Debug.LogError($"[AppCore] Скрин {kind}: фабрика контроллеров не сгенерирована (nexus app.generate) — контроллер \"{row.ControllerType}\" не создан.");
                return;
            }

            try { _controller = factory.CreateScreen(kind, row.ControllerType); }
            catch (Exception e) { Debug.LogException(e); }

            if (_controller == null)
            {
                Debug.LogError($"[AppCore] Скрин {kind}: контроллер \"{row.ControllerType}\" не найден фабрикой.");
                return;
            }

            if (!IsControllerOfKind(_controller, kind))
            {
                Debug.LogError($"[AppCore] Скрин {kind}: \"{row.ControllerType}\" — контроллер другого вида скрина.");
                _controller = null;
                return;
            }

            _controller.Runner = runner;
        }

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
            if (_tree != null) _view.Build(name, _tree);
            else _view.BuildFromContent(name, BuildDimmer(), BuildFallbackContent());

            _mounted = true;
            var root = _view.Root;
            root.style.display = DisplayStyle.None;
            root.pickingMode = PickingMode.Position;   // под скрином кликать нельзя
            layer.Add(root);

            BindNames(root);

            if (Loc.Enabled) _text = new LocBinder(_runner);

            if (_controller != null)
            {
                _controller.Attach(_view, _text);
                try { _controller.OnMount(root); }
                catch (Exception e) { Debug.LogException(e); }
            }

            // После OnMount: тексты, которые контроллер достроил кодом, тоже переводятся.
            _text?.BindTree(root);
        }

        public void Release()
        {
            if (_released) return;
            _released = true;
            _transition++;

            if (_mounted && _controller != null)
            {
                try { _controller.OnUnmount(); }
                catch (Exception e) { Debug.LogException(e); }
            }

            _text?.Dispose();
            _text = null;
        }

        /// <summary>Спрятать сразу, без событий и анимации: перезапуск укрывает экран загрузкой, а она ниже в слое.</summary>
        public void HideNow()
        {
            if (!_mounted || !IsVisible) return;
            _transition++;
            _reboot = null;
            _quit = null;
            Conceal();
        }

        // ------------------------------------------------------------------ договор по именам

        private void BindNames(VisualElement root)
        {
            var progress = root.Q(ScreenNames.Progress);
            _ring = progress as UiRing;
            _bar = progress as ProgressBar;
            if (_ring != null) _ring.usageHints |= UsageHints.DynamicTransform;

            _status = root.Q<Label>(ScreenNames.Status);
            _title = root.Q<Label>(ScreenNames.Title);
            _message = root.Q<Label>(ScreenNames.Message);
            _details = root.Q<Label>(ScreenNames.Details);
            _closeButton = root.Q<Button>(ScreenNames.Close);
            _rebootButton = root.Q<Button>(ScreenNames.Reboot);
            _quitButton = root.Q<Button>(ScreenNames.Quit);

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
            if (!_displayed)
            {
                _displayed = true;
                _shownAt = Time.unscaledTime;
            }

            root.style.display = DisplayStyle.Flex;

            if (_controller is LoadingScreenController controller)
            {
                await controller.OnShow(instant);
                return;
            }

            if (instant) root.style.opacity = 1f;
            else await FadeTo(1f, transition);
        }

        public async UniTask HideLoading()
        {
            if (!_mounted) return;

            var transition = ++_transition;

            // Логическое состояние меняется сразу: запрос показа во время затухания поднимет экран заново.
            IsVisible = false;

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

            if (_controller is LoadingScreenController controller) await controller.OnHide();
            else await FadeTo(0f, transition);

            // Пока ждали, экран снова попросили показать — новый показ главнее.
            if (_released || transition != _transition) return;
            _view.Root.style.display = DisplayStyle.None;
            _displayed = false;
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

        public void ShowError(string message)
        {
            Reveal();
            if (_message != null) Text.Set(_message, message);

            // Фокус — на «Закрыть», как у крита: клавиатура и геймпад закрывают ошибку сразу.
            _closeButton?.schedule.Execute(_closeButton.Focus);

            if (_controller is ErrorScreenController controller)
                controller.OnShow(message, Dismiss).Forget(Debug.LogException);
            else if (_message == null)
                Debug.LogError($"[AppCore] Скрин ошибки: в вёрстке нет Label «{ScreenNames.Message}» и нет контроллера — сообщение не показано: {message}");
        }

        private void Dismiss()
        {
            if (!IsVisible) return;

            if (_controller is ErrorScreenController controller) controller.OnHide().Forget(Debug.LogException);
            Conceal();

            try { Dismissed?.Invoke(); }
            catch (Exception e) { Debug.LogException(e); }
        }

        // ------------------------------------------------------------------ крит

        /// <param name="details">Текст исключения: виден только в редакторе и dev-сборке.</param>
        public void ShowCritical(string message, string details, bool canReboot, Action reboot, Action quit)
        {
            _reboot = reboot;
            _quit = quit;

            Reveal();

            if (_message != null) Text.Set(_message, message);
            if (_rebootButton != null) _rebootButton.style.display = canReboot ? DisplayStyle.Flex : DisplayStyle.None;

            if (_details != null)
            {
                var show = Debug.isDebugBuild && !string.IsNullOrEmpty(details);
                _details.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
                if (show) Text.SetRaw(_details, details);
            }

            // Фокус — на кнопку, чтобы клавиатура и геймпад работали сразу (после пересчёта стиля).
            var focus = canReboot && _rebootButton != null ? _rebootButton : _quitButton;
            focus?.schedule.Execute(focus.Focus);

            if (_controller is CriticalScreenController controller)
                controller.OnShow(message, canReboot, InvokeReboot, InvokeQuit).Forget(Debug.LogException);
            else if (_message == null)
                Debug.LogError($"[AppCore] Критический скрин: в вёрстке нет Label «{ScreenNames.Message}» и нет контроллера — сообщение не показано: {message}");
        }

        private void InvokeReboot()
        {
            var cb = _reboot;
            _reboot = null;
            _quit = null;
            cb?.Invoke();
        }

        private void InvokeQuit()
        {
            var cb = _quit;
            _reboot = null;
            _quit = null;
            cb?.Invoke();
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
        }

        private void Conceal()
        {
            _view.Root.style.display = DisplayStyle.None;
            IsVisible = false;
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
