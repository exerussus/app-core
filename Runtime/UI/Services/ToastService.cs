using System;
using Exerussus.AppCore.Layers;
using Exerussus.AppCore.Localization;
using UnityEngine;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.UI
{
    public enum ToastKind
    {
        Info = 0,
        Success = 1,
        Warning = 2,
        Error = 3,
    }

    /// <summary>
    /// Тосты: короткие уведомления в безопасной зоне слоя <see cref="AppLayerOrder.Notices"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Договор со вёрсткой: шаблон одного тоста, текст — <c>Label</c> с именем <c>text</c>. На корне экземпляра —
    /// класс <c>ui-toast</c> и модификатор вида (<c>ui-toast--info</c>, <c>--success</c>, <c>--warning</c>,
    /// <c>--error</c>). Стек — <c>ui-toasts</c> с модификатором якоря (<c>ui-toasts--top</c> …): его позицию,
    /// направление и прижим задаёт USS шаблона (правила есть в <c>ui.scaffold toast</c>). Облик целиком в USS проекта.
    /// </para>
    /// <para>
    /// Экземпляры создаются на прогреве по числу мест и живут в стеке постоянно (слот = экземпляр, неактивный —
    /// <c>display: none</c>). Полный стек — новый вытесняет самый старый. Видимый тост в кадре стиль не пишет;
    /// анимация — только на входе и выходе.
    /// </para>
    /// </remarks>
    public sealed class ToastService
    {
        private const string StackClass = "ui-toasts";
        private const string ItemClass = "ui-toast";

        private static readonly string[] KindClasses = { "ui-toast--info", "ui-toast--success", "ui-toast--warning", "ui-toast--error" };

        private static readonly string[] AnchorClasses =
        {
            "ui-toasts--top", "ui-toasts--bottom", "ui-toasts--top-left", "ui-toasts--top-right", "ui-toasts--bottom-left", "ui-toasts--bottom-right",
        };

        private enum Phase : byte { Enter, Visible, Exit }

        private readonly AppRunner _runner;
        private readonly ToastSettings _settings;

        private UiSlots _slots;
        private VisualElement[] _items;
        private Label[] _labels;
        private Phase[] _phase;
        private float[] _time;
        private float[] _life;
        private int[] _kind;
        private VisualElement _stack;
        private bool _ready;
        private bool _warned;

        public ToastService(AppRunner runner, ToastSettings settings)
        {
            _runner = runner;
            _settings = settings ?? new ToastSettings();
        }

        /// <summary>Показан тост: точка подписки для звука и аналитики.</summary>
        public event Action<ToastKind> Shown
        {
            add => _shown.Add(value);
            remove => _shown.Remove(value);
        }

        private readonly Internal.ListenerList<ToastKind> _shown = new();

        public bool IsBusy => _ready && _slots.ActiveCount > 0;
        public int ActiveCount => _ready ? _slots.ActiveCount : 0;

        public UiHandle Show(LocKey text, ToastKind kind = ToastKind.Info, float seconds = 0f) => Show(Loc.Get(text), kind, seconds);

        /// <summary>Показывает тост. <paramref name="seconds"/> ≤ 0 — длительность из настроек.</summary>
        public UiHandle Show(string text, ToastKind kind = ToastKind.Info, float seconds = 0f)
        {
            if (!_ready)
            {
                WarnOnce();
                return default;
            }

            if (!_slots.TryAcquire(out var slot))
            {
                ReleaseNow(_slots.Oldest);
                _slots.TryAcquire(out slot);
            }

            var item = _items[slot];
            var k = (int)kind;
            if (_kind[slot] != k)
            {
                item.RemoveFromClassList(KindClasses[_kind[slot]]);
                item.AddToClassList(KindClasses[k]);
                _kind[slot] = k;
            }

            if (_labels[slot] != null) _labels[slot].text = text;

            _phase[slot] = Phase.Enter;
            _time[slot] = 0f;
            _life[slot] = seconds > 0f ? seconds : _settings.Seconds;
            _settings.Exit.Clear(item);
            _settings.Enter.Apply(item, 0f);

            // Экземпляры живут в стеке постоянно: вставка и удаление экземпляра шаблона аллоцируют,
            // переключение display — нет. Новый — в конец колонки (у нижнего якоря колонка перевёрнута).
            item.style.display = DisplayStyle.Flex;
            item.BringToFront();

            // Хэндл — до события: подписчик может показать ещё тост и вытеснить этот.
            var handle = _slots.HandleOf(slot);
            _shown.Invoke(kind);
            return handle;
        }

        public bool IsShown(UiHandle handle) => _ready && _slots.IsAlive(handle);

        public void Hide(UiHandle handle)
        {
            if (!_ready || !_slots.IsAlive(handle)) return;
            BeginExit(handle.Index);
        }

        public void HideAll()
        {
            if (!_ready) return;
            for (var i = _slots.ActiveCount - 1; i >= 0; i--) BeginExit(_slots.ActiveAt(i));
        }

        internal void Warm()
        {
            if (_ready || _settings.Template == null) return;

            var layer = _runner.EnsureLayer(AppLayerOrder.Notices, "noticesLayer");
            var capacity = Mathf.Max(1, _settings.Capacity);

            _stack = new VisualElement { name = "ui-toasts", pickingMode = PickingMode.Ignore };
            _stack.AddToClassList(StackClass);
            // Якорь — классом: позиция, направление и прижим стека задаёт USS шаблона (.ui-toasts--top …),
            // инлайн-стиль перебил бы настройку проекта.
            _stack.AddToClassList(AnchorClasses[Mathf.Clamp((int)_settings.Anchor, 0, AnchorClasses.Length - 1)]);
            layer.Safe.Add(_stack);

            _slots = new UiSlots(capacity);
            _items = new VisualElement[capacity];
            _labels = new Label[capacity];
            _phase = new Phase[capacity];
            _time = new float[capacity];
            _life = new float[capacity];
            _kind = new int[capacity];

            for (var i = 0; i < capacity; i++)
            {
                var item = _settings.Template.Instantiate();
                item.AddToClassList(ItemClass);
                item.AddToClassList(KindClasses[0]);
                item.usageHints = UsageHints.DynamicTransform;
                if (_settings.DismissOnClick) item.RegisterCallback<ClickEvent, int>(OnClick, i);

                _items[i] = item;
                _labels[i] = item.Q<Label>("text");
                item.style.display = DisplayStyle.None;
                _stack.Add(item);

                // Стили шаблона висят на экземпляре; стек создан сервисом и вне шаблона — даём их и ему.
                if (i == 0)
                    for (var s = 0; s < item.styleSheets.count; s++) _stack.styleSheets.Add(item.styleSheets[s]);
            }

            _ready = true;
        }

        internal void Tick(float dt)
        {
            for (var i = _slots.ActiveCount - 1; i >= 0; i--)
            {
                var slot = _slots.ActiveAt(i);
                var t = _time[slot] += dt;

                switch (_phase[slot])
                {
                    case Phase.Enter:
                    {
                        var p = _settings.Enter.Progress(t);
                        _settings.Enter.Apply(_items[slot], p);
                        if (p >= 1f) { _phase[slot] = Phase.Visible; _time[slot] = 0f; }
                        break;
                    }
                    case Phase.Visible:
                        if (t >= _life[slot]) { _phase[slot] = Phase.Exit; _time[slot] = 0f; }
                        break;
                    case Phase.Exit:
                    {
                        var p = _settings.Exit.Progress(t);
                        _settings.Exit.Apply(_items[slot], 1f - p);
                        if (p >= 1f) ReleaseNow(slot);
                        break;
                    }
                }
            }
        }

        internal void Release()
        {
            if (!_ready) return;
            _stack?.RemoveFromHierarchy();
            _ready = false;
        }

        private void OnClick(ClickEvent _, int slot)
        {
            if (_slots.IsAlive(_slots.HandleOf(slot))) BeginExit(slot);
        }

        private void BeginExit(int slot)
        {
            if (_phase[slot] == Phase.Exit) return;

            // Уход с текущей видимости: закрытие посреди входа не вспыхивает полностью видимым тостом.
            var shown = _phase[slot] == Phase.Enter ? _settings.Enter.Progress(_time[slot]) : 1f;
            _phase[slot] = Phase.Exit;
            _time[slot] = _settings.Exit.TimeFor(shown);
        }

        private void ReleaseNow(int slot)
        {
            if (slot < 0) return;
            _items[slot].style.display = DisplayStyle.None;
            _slots.Release(slot);
        }

        private void WarnOnce()
        {
            if (_warned) return;
            _warned = true;
            Debug.LogWarning("[AppCore.UI] Тосты не подняты: нет шаблона в UiSettings или сервис ещё не инициализирован. Шаблон: nexus ui.scaffold toast.");
        }
    }
}
