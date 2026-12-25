using System;
using Exerussus.AppCore.Layers;
using Exerussus.AppCore.Localization;
using UnityEngine;
using UnityEngine.UIElements;
using Unity.Scripting.LifecycleManagement;

namespace Exerussus.AppCore.UI
{
    /// <summary>
    /// Тултип: один экземпляр в безопасной зоне слоя <see cref="AppLayerOrder.Tooltip"/>, указатель не ловит.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Договор со вёрсткой: шаблон с <c>Label</c> по имени <c>text</c>; на корне — класс <c>ui-tooltip</c> и
    /// <c>ui-tooltip--above</c>, когда тултип встал над элементом. Позиция — под элементом, не влезает — над ним;
    /// по горизонтали прижимается к краям безопасной зоны.
    /// </para>
    /// <para>
    /// Наведение — через <see cref="Attach(VisualElement,string)"/> (манипулятор на элемент). Задержка считается
    /// в тике сервиса, а не таймером на элемент. Позиция ставится через left/top один раз на показ —
    /// translate остаётся профилю анимации.
    /// </para>
    /// </remarks>
    public sealed class TooltipService
    {
        private const string RootClass = "ui-tooltip";
        private const string AboveClass = "ui-tooltip--above";

        private enum Phase : byte { Hidden, Waiting, Measuring, Enter, Open, Exit }

        private readonly AppRunner _runner;
        private readonly TooltipSettings _settings;

        private VisualElement _safe;
        private VisualElement _root;
        private Label _label;

        private Phase _phase;
        private float _time;
        private VisualElement _anchor;
        private string _text;
        private bool _ready;
        private bool _warned;
        private bool _switch;
        private int _measureFrame;
        private Rect _placedAt;
        private int _placeFrame = -1;   // кадр, в котором сменился текст видимого тултипа: место — по новой раскладке

        public TooltipService(AppRunner runner, TooltipSettings settings)
        {
            _runner = runner;
            _settings = settings ?? new TooltipSettings();
        }

        public bool IsBusy => _ready && _phase != Phase.Hidden;
        public bool IsShown => _phase is Phase.Enter or Phase.Open;

        /// <summary>Тултип по наведению. Возвращает манипулятор: текст можно менять, снять — <c>RemoveManipulator</c>.</summary>
        public TooltipTrigger Attach(VisualElement target, string text)
        {
            var trigger = new TooltipTrigger(this) { Text = text };
            target.AddManipulator(trigger);
            return trigger;
        }

        /// <summary>Тултип по ключу локализации: перевод берётся в момент показа, смена языка подхватывается.</summary>
        public TooltipTrigger Attach(VisualElement target, LocKey text)
        {
            var trigger = new TooltipTrigger(this) { Key = text, UseKey = true };
            target.AddManipulator(trigger);
            return trigger;
        }

        /// <summary>Показать сразу, без задержки.</summary>
        public void Show(VisualElement anchor, string text) => Request(anchor, text, 0f);

        public void Show(VisualElement anchor, LocKey text) => Show(anchor, Loc.Get(text));

        public void Hide()
        {
            if (!_ready) return;
            switch (_phase)
            {
                case Phase.Waiting:
                case Phase.Measuring:
                    HideNow();
                    break;
                case Phase.Enter:
                case Phase.Open:
                {
                    // Уход с текущей видимости: скрытие посреди входа не вспыхивает полностью видимым тултипом.
                    var shown = _phase == Phase.Enter ? _settings.Enter.Progress(_time) : 1f;
                    _phase = Phase.Exit;
                    _time = _settings.Exit.TimeFor(shown);
                    break;
                }
            }
        }

        internal void Request(VisualElement anchor, string text, float delay)
        {
            if (!_ready)
            {
                WarnOnce();
                return;
            }

            var sameAnchor = ReferenceEquals(_anchor, anchor);
            var sameText = string.Equals(_text, text, StringComparison.Ordinal);
            _anchor = anchor;
            _text = text;

            // Тот же запрос каждый кадр ничего не начинает заново; якорь уехал — тултип едет за ним.
            if (_phase is Phase.Enter or Phase.Open && sameAnchor && sameText)
            {
                if (anchor?.panel != null && anchor.worldBound != _placedAt) Place();
                return;
            }

            // Раскладку уже ждём: меняется то, что покажем. Ожидание не продлевается, иначе текст, новый в каждом кадре, не
            // показался бы никогда; под его размер тултип встанет кадром позже.
            if (_phase == Phase.Measuring && anchor?.panel != null)
            {
                if (!sameText) Retext();
                return;
            }

            // Тот же якорь, новый текст: видимый тултип не прячется — подвинется на месте, когда готова раскладка.
            if (_phase is Phase.Enter or Phase.Open && sameAnchor && anchor?.panel != null)
            {
                Retext();
                return;
            }

            // Уже на экране или только что уходит — переставляем без задержки и без повторного входа: при переходе
            // между соседями Leave старого приходит раньше Enter нового, и тултип в этот момент уже в Exit.
            if (_phase is Phase.Enter or Phase.Open or Phase.Exit)
            {
                BeginMeasure(true);
                return;
            }

            _phase = Phase.Waiting;
            _time = delay;
        }

        private void Retext()
        {
            if (_label != null) _label.text = _text ?? string.Empty;
            if (_placeFrame < 0) _placeFrame = Time.frameCount;
        }

        internal void Cancel(VisualElement anchor)
        {
            if (_anchor == anchor) Hide();
        }

        internal float Delay => _settings.Delay;

        internal void Warm()
        {
            if (_ready || _settings.Template == null) return;

            _safe = _runner.EnsureLayer(AppLayerOrder.Tooltip, "tooltipLayer").Safe;
            _root = _settings.Template.Instantiate();
            _root.AddToClassList(RootClass);
            _root.style.position = Position.Absolute;
            _root.usageHints = UsageHints.DynamicTransform;
            _label = _root.Q<Label>("text");

            // Тултип не должен перехватывать указатель — иначе он сам снимет наведение с элемента.
            _root.pickingMode = PickingMode.Ignore;
            foreach (var child in _root.Query<VisualElement>().Build()) child.pickingMode = PickingMode.Ignore;

            _root.style.display = DisplayStyle.None;
            _safe.Add(_root);
            _ready = true;
        }

        internal void Tick(float dt)
        {
            if (_placeFrame >= 0 && Time.frameCount > _placeFrame && _phase is Phase.Enter or Phase.Open)
            {
                _placeFrame = -1;
                if (_anchor?.panel != null) Place();
            }

            switch (_phase)
            {
                case Phase.Open:
                    // Якорь сняли или спрятали вместе с его страницей: тултип, показанный из кода, иначе висел бы дальше.
                    if (!IsAnchorShown()) Hide();
                    break;

                case Phase.Waiting:
                    _time -= dt;
                    if (_time <= 0f) BeginMeasure(false);
                    break;

                case Phase.Measuring:
                    // Раскладка с новым текстом готова только в следующем кадре: запрос мог прийти в этом же кадре
                    // до тика сервиса (из тика вью, из обработчика события).
                    if (Time.frameCount <= _measureFrame) break;
                    Place();
                    _root.style.visibility = StyleKeyword.Null;
                    _phase = _switch ? Phase.Open : Phase.Enter;
                    _time = 0f;
                    break;

                case Phase.Enter:
                {
                    _time += dt;
                    var p = _settings.Enter.Progress(_time);
                    _settings.Enter.Apply(_root, p);
                    if (p >= 1f) _phase = Phase.Open;
                    break;
                }

                case Phase.Exit:
                {
                    _time += dt;
                    var p = _settings.Exit.Progress(_time);
                    _settings.Exit.Apply(_root, 1f - p);
                    if (p >= 1f) HideNow();
                    break;
                }
            }
        }

        private bool IsAnchorShown()
        {
            if (_anchor == null || _anchor.panel == null) return false;
            for (var e = _anchor; e != null; e = e.hierarchy.parent)
                if (e.resolvedStyle.display == DisplayStyle.None) return false;
            return true;
        }

        internal void Release()
        {
            if (!_ready) return;
            _root?.RemoveFromHierarchy();
            _anchor = null;
            _ready = false;
        }

        private void BeginMeasure(bool visible)
        {
            if (_anchor == null || _anchor.panel == null)
            {
                HideNow();
                return;
            }

            if (_label != null) _label.text = _text ?? string.Empty;
            _root.style.display = DisplayStyle.Flex;
            _settings.Exit.Clear(_root);

            // Перестановка видимого тултипа — без нового входа; новый показ — из скрытого состояния.
            _switch = visible;
            _settings.Enter.Apply(_root, visible ? 1f : 0f);
            // До готовой раскладки не виден: иначе кадр новый текст стоял бы на старом месте.
            _root.style.visibility = Visibility.Hidden;
            _placeFrame = -1;
            _measureFrame = Time.frameCount;
            _phase = Phase.Measuring;
        }

        private void Place()
        {
            var size = _root.layout.size;
            var area = _safe.layout.size;
            var bounds = _placedAt = _anchor.worldBound;
            var min = _safe.WorldToLocal(bounds.min);
            var max = _safe.WorldToLocal(bounds.max);
            var gap = _settings.Gap;

            var x = (min.x + max.x - size.x) * 0.5f;
            var y = max.y + gap;
            var above = y + size.y > area.y && min.y - gap - size.y >= 0f;
            if (above) y = min.y - gap - size.y;

            x = Mathf.Clamp(x, 0f, Mathf.Max(0f, area.x - size.x));
            y = Mathf.Clamp(y, 0f, Mathf.Max(0f, area.y - size.y));

            _root.style.left = x;
            _root.style.top = y;
            _root.EnableInClassList(AboveClass, above);
        }

        private void HideNow()
        {
            _phase = Phase.Hidden;
            _anchor = null;
            _text = null;
            _placeFrame = -1;
            if (_root == null) return;
            _root.style.display = DisplayStyle.None;
            _root.style.visibility = StyleKeyword.Null;
        }

        private void WarnOnce()
        {
            if (_warned) return;
            _warned = true;
            Debug.LogWarning("[AppCore.UI] Тултипы не подняты: нет шаблона в UiSettings или сервис ещё не инициализирован. Шаблон: nexus ui.scaffold tooltip.");
        }
    }

    /// <summary>Наведение на элемент → тултип после задержки; уход или нажатие — скрыть.</summary>
    [NoAutoStaticsCleanup]
    public sealed class TooltipTrigger : Manipulator
    {
        private readonly TooltipService _service;

        public string Text;
        public LocKey Key;
        public bool UseKey;

        public TooltipTrigger(TooltipService service) => _service = service;

        // Один экземпляр делегата на тип: снять подписку можно только тем же делегатом, что и ставили.
        private static readonly EventCallback<PointerEnterEvent, TooltipTrigger> EnterCallback = static (_, t) => t.OnEnter();
        private static readonly EventCallback<PointerLeaveEvent, TooltipTrigger> LeaveCallback = static (_, t) => t._service.Cancel(t.target);
        private static readonly EventCallback<PointerDownEvent, TooltipTrigger> DownCallback = static (_, t) => t._service.Cancel(t.target);
        private static readonly EventCallback<DetachFromPanelEvent, TooltipTrigger> DetachCallback = static (_, t) => t._service.Cancel(t.target);

        protected override void RegisterCallbacksOnTarget()
        {
            target.RegisterCallback(EnterCallback, this);
            target.RegisterCallback(LeaveCallback, this);
            // Кнопка гасит нажатие на всплытии: слушаем раньше неё.
            target.RegisterCallback(DownCallback, this, TrickleDown.TrickleDown);
            target.RegisterCallback(DetachCallback, this);
        }

        protected override void UnregisterCallbacksFromTarget()
        {
            target.UnregisterCallback(EnterCallback);
            target.UnregisterCallback(LeaveCallback);
            target.UnregisterCallback(DownCallback, TrickleDown.TrickleDown);
            target.UnregisterCallback(DetachCallback);
            _service.Cancel(target);
        }

        private void OnEnter()
        {
            var text = UseKey ? Loc.Get(Key) : Text;
            if (string.IsNullOrEmpty(text)) return;
            _service.Request(target, text, _service.Delay);
        }
    }
}
