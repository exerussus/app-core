using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.UI
{
    /// <summary>
    /// Перетаскивание с порогом: карта, предмет, ползунок, холст. Указатель захватывается только после порога —
    /// обычный клик по кнопкам внутри элемента проходит как клик. До порога палец слушает корень панели: рывок, который
    /// сразу ушёл за край элемента, перетаскивание тоже начинает.
    /// </summary>
    /// <remarks>
    /// События несут сам манипулятор: позиция, сдвиг за событие и от старта — свойствами, без аргументов-объектов.
    /// Позиции — в координатах панели. Потеря захвата (окно, системный жест) — <see cref="Canceled"/>.
    /// </remarks>
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    public sealed class DragManipulator : PointerManipulator
    {
        private int _pointerId = -1;
        private bool _pressed;
        private TrickleDown _phase;

        public DragManipulator(float threshold = 6f)
        {
            Threshold = threshold;
            activators.Add(new ManipulatorActivationFilter { button = MouseButton.LeftMouse });
        }

        /// <summary>Сдвиг до начала перетаскивания, px панели.</summary>
        public float Threshold { get; set; }

        public bool IsDragging { get; private set; }
        public Vector2 StartPosition { get; private set; }
        public Vector2 Position { get; private set; }
        public Vector2 Delta { get; private set; }
        public Vector2 Total => Position - StartPosition;
        public int PointerId => _pointerId;

        public event Action<DragManipulator> Started;
        public event Action<DragManipulator> Moved;
        public event Action<DragManipulator> Ended;
        public event Action<DragManipulator> Canceled;

        // Идущие перетаскивания: удержание на том же элементе не должно отпустить их захват.
        private static readonly List<DragManipulator> Dragging = new();

        internal static bool IsDraggingElement(VisualElement element, int pointerId)
        {
            for (var i = 0; i < Dragging.Count; i++)
                if (ReferenceEquals(Dragging[i].target, element) && Dragging[i]._pointerId == pointerId) return true;
            return false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Dragging.Clear();
            Pressed.Clear();
            _runner = null;
        }

        // Нажатые, но ещё не поехавшие: попап, вставший между нажатием и порогом, должен отменить и их.
        private static readonly List<DragManipulator> Pressed = new();
        private static AppRunner _runner;
        private static AppRunner Live => _runner != null && !_runner.IsRestarting ? _runner : null;

        internal static bool AnyDragging => Dragging.Count > 0 || Pressed.Count > 0;

        /// <summary>
        /// Прервать перетаскивания, которых пользователь больше не видит: поверх встал скрин или окно, страницу сменили. Сброс на
        /// невидимом иначе сработал бы как обычный.
        /// </summary>
        internal static void CancelHidden(AppRunner runner)
        {
            _runner = runner;
            for (var i = Pressed.Count - 1; i >= 0; i--)
            {
                var press = Pressed[i];
                if (press._popupsBefore < 0) press._popupsBefore = runner.PopupsShown;
                if (press.IsHiddenBy(runner)) press.Reset();
            }

            for (var i = Dragging.Count - 1; i >= 0; i--)
            {
                if (i >= Dragging.Count) continue;
                var drag = Dragging[i];

                // Попап, открытый раньше, предмету не помеха: его могут везти как раз на него.
                if (drag._popupsBefore < 0) drag._popupsBefore = runner.PopupsShown;
                if (!drag.IsHiddenBy(runner)) continue;
                try { drag.Cancel(); }
                catch (Exception e) { Debug.LogException(e); }
            }
        }

        private bool IsHiddenBy(AppRunner runner) =>
            !HoldManipulator.IsDisplayed(target) || runner.IsBlocked(target, _popupsBefore >= 0 && runner.PopupsShown != _popupsBefore);

        /// <summary>Прервать перетаскивание из кода: <see cref="Canceled"/> и отпустить захват.</summary>
        public void Cancel()
        {
            if (!_pressed) return;
            var wasDragging = IsDragging;
            Reset();
            if (wasDragging) Canceled?.Invoke(this);
        }

        protected override void RegisterCallbacksOnTarget()
        {
            // Clickable кнопки забирает нажатие на всплытии: на самой кнопке слушаем раньше него.
            _phase = target is Button ? TrickleDown.TrickleDown : TrickleDown.NoTrickleDown;
            target.RegisterCallback<PointerDownEvent>(OnDown, _phase);
            target.RegisterCallback<PointerMoveEvent>(OnMove, _phase);
            target.RegisterCallback<PointerUpEvent>(OnUp, _phase);
            target.RegisterCallback<ClickEvent>(SwallowClick, TrickleDown.TrickleDown);
            target.RegisterCallback<PointerCaptureOutEvent>(OnCaptureOut);
            target.RegisterCallback<PointerCancelEvent>(OnPointerCancel);
            target.RegisterCallback<DetachFromPanelEvent>(OnDetach);
        }

        protected override void UnregisterCallbacksFromTarget()
        {
            target.UnregisterCallback<PointerDownEvent>(OnDown, _phase);
            target.UnregisterCallback<PointerMoveEvent>(OnMove, _phase);
            target.UnregisterCallback<PointerUpEvent>(OnUp, _phase);
            target.UnregisterCallback<ClickEvent>(SwallowClick, TrickleDown.TrickleDown);
            target.UnregisterCallback<PointerCaptureOutEvent>(OnCaptureOut);
            target.UnregisterCallback<PointerCancelEvent>(OnPointerCancel);
            target.UnregisterCallback<DetachFromPanelEvent>(OnDetach);
            Cancel();
        }

        // Снятый с панели элемент не получит ни отпускания, ни потери захвата — иначе нажатие залипло бы.
        private void OnDetach(DetachFromPanelEvent e) => Cancel();

        private int _dropFrame = -1;
        private int _popupsBefore = -1;

        // Элемент едет под пальцем, и движок считает отпускание над ним кликом: конец перетаскивания — не клик. Приходит он
        // сразу за отпусканием; более поздний — уже новое нажатие.
        private void SwallowClick(ClickEvent e)
        {
            if (_dropFrame != Time.frameCount) return;
            _dropFrame = -1;
            e.StopImmediatePropagation();
        }

        private void OnDown(PointerDownEvent e)
        {
            _dropFrame = -1;
            if (!CanStartManipulation(e)) return;

            // Второй палец чужое нажатие не отбирает: о конце первого корень панели сообщит вовремя. Кроме случая, когда первый
            // забрал другой элемент: его отпускания мы не услышим.
            if (_pressed)
            {
                if (IsDragging || (e.pointerId != _pointerId && !IsCapturedByOther(target.panel, _pointerId))) return;
                Reset();
            }

            _pressed = true;
            _popupsBefore = Live != null ? Live.PopupsShown : -1;
            Pressed.Add(this);
            Listen(target.panel?.visualTree);
            _pointerId = e.pointerId;
            StartPosition = Position = e.position;
            Delta = Vector2.zero;
        }

        private void OnMove(PointerMoveEvent e)
        {
            if (!_pressed || e.pointerId != _pointerId) return;

            Vector2 position = e.position;

            if (!IsDragging)
            {
                // Кнопку отпустили снаружи, пока захвата не было: движение мыши без нажатия — не перетаскивание.
                if (e.pressedButtons == 0 || IsCapturedByOther(target.panel, _pointerId))
                {
                    Reset();
                    return;
                }

                if ((position - StartPosition).sqrMagnitude < Threshold * Threshold) return;

                Listen(null);
                Pressed.Remove(this);
                IsDragging = true;
                _popupsBefore = -1;   // попап, открытый по началу, — скорее всего, цель: счёт — с первого кадра после него
                Dragging.Add(this);
                target.CapturePointer(_pointerId);
                Position = position;
                Delta = Vector2.zero;
                Started?.Invoke(this);

                // Подписчик вправе отказать прямо отсюда (Cancel) или снять элемент с панели.
                if (!IsDragging) return;
            }

            Delta = position - Position;
            Position = position;
            Moved?.Invoke(this);
            e.StopPropagation();
        }

        // Корень панели до порога: движение и отпускание за краем элемента. Над самим элементом — его собственный OnMove.
        private VisualElement _root;
        private EventCallback<PointerDownEvent> _rootDown;
        private EventCallback<PointerMoveEvent> _rootMove;
        private EventCallback<PointerUpEvent> _rootUp;
        private EventCallback<PointerCancelEvent> _rootCancel;
        private EventCallback<PointerCaptureEvent> _rootCapture;

        private void Listen(VisualElement root)
        {
            if (_root != null)
            {
                _root.UnregisterCallback(_rootDown, TrickleDown.TrickleDown);
                _root.UnregisterCallback(_rootMove, TrickleDown.TrickleDown);
                _root.UnregisterCallback(_rootUp, TrickleDown.TrickleDown);
                _root.UnregisterCallback(_rootCancel, TrickleDown.TrickleDown);
                _root.UnregisterCallback(_rootCapture, TrickleDown.TrickleDown);
            }

            _root = root;
            if (root == null) return;
            root.RegisterCallback(_rootDown ??= OnRootDown, TrickleDown.TrickleDown);
            root.RegisterCallback(_rootMove ??= OnRootMove, TrickleDown.TrickleDown);
            root.RegisterCallback(_rootUp ??= OnRootUp, TrickleDown.TrickleDown);
            root.RegisterCallback(_rootCancel ??= OnPointerCancel, TrickleDown.TrickleDown);
            root.RegisterCallback(_rootCapture ??= OnRootCapture, TrickleDown.TrickleDown);
        }

        // Новое нажатие того же пальца: прежнее закончилось там, где его не было слышно (указатель держал дочерний элемент).
        private void OnRootDown(PointerDownEvent e)
        {
            if (_pressed && !IsDragging && e.pointerId == _pointerId) Reset();
        }

        private void OnRootMove(PointerMoveEvent e)
        {
            if (IsDragging || IsInside(e.target)) return;

            // Палец над чем-то другим: это мог быть попап, вставший поверх предмета после нажатия.
            if (_pressed && e.pointerId == _pointerId && (Live != null ? IsHiddenBy(Live) : !HoldManipulator.IsDisplayed(target)))
            {
                Reset();
                return;
            }

            OnMove(e);
        }

        private void OnRootUp(PointerUpEvent e)
        {
            if (_pressed && !IsDragging && e.pointerId == _pointerId) Reset();
        }

        // Указатель забрал другой элемент (прокрутка): дальше события идут только ему, отпускания мы не услышим. Дочерний
        // (удержание на маркере) может его и вернуть — тогда поедет всё.
        private void OnRootCapture(PointerCaptureEvent e)
        {
            if (_pressed && !IsDragging && e.pointerId == _pointerId && !IsInside(e.target)) Reset();
        }

        private bool IsInside(IEventHandler handler)
        {
            for (var e = handler as VisualElement; e != null; e = e.hierarchy.parent)
                if (ReferenceEquals(e, target)) return true;
            return false;
        }

        private bool IsCapturedByOther(IPanel panel, int pointerId)
        {
            var capturing = panel?.GetCapturingElement(pointerId);
            return capturing != null && !ReferenceEquals(capturing, target);
        }

        private void OnUp(PointerUpEvent e)
        {
            if (!_pressed || e.pointerId != _pointerId) return;

            var wasDragging = IsDragging;
            Position = e.position;
            Reset();

            if (!wasDragging) return;
            _dropFrame = Time.frameCount;

            // До колбэка: конец перетаскивания — не клик по кнопке, даже если подписчик упадёт.
            if (_phase == TrickleDown.TrickleDown) e.StopImmediatePropagation();
            else e.StopPropagation();
            Ended?.Invoke(this);
        }

        private void OnCaptureOut(PointerCaptureOutEvent e)
        {
            // Событие всплывает: потеря захвата дочернего элемента или другим пальцем — не наша.
            if (!IsDragging || !ReferenceEquals(e.target, target) || e.pointerId != _pointerId) return;
            Reset();
            Canceled?.Invoke(this);
        }

        private void OnPointerCancel(PointerCancelEvent e)
        {
            if (_pressed && e.pointerId == _pointerId) Cancel();
        }

        private void Reset()
        {
            var id = _pointerId;
            var captured = IsDragging;
            if (_pressed && !IsDragging) Pressed.Remove(this);
            _pressed = false;
            IsDragging = false;
            if (captured) Dragging.Remove(this);
            _pointerId = -1;
            Listen(null);
            if (captured && target != null && target.HasPointerCapture(id)) target.ReleasePointer(id);
        }
    }
}
