using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.UI
{
    /// <summary>
    /// Перетаскивание с порогом: карта, предмет, ползунок, холст. Указатель захватывается только после порога —
    /// обычный клик по кнопкам внутри элемента проходит как клик.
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
        private static void ResetStatics() => Dragging.Clear();

        internal static bool AnyDragging => Dragging.Count > 0;

        /// <summary>
        /// Прервать перетаскивания, которых пользователь больше не видит: поверх встал скрин или окно, страницу сменили. Сброс на
        /// невидимом иначе сработал бы как обычный.
        /// </summary>
        internal static void CancelHidden(AppRunner runner)
        {
            for (var i = Dragging.Count - 1; i >= 0; i--)
            {
                if (i >= Dragging.Count) continue;
                var drag = Dragging[i];

                // Попап, открытый раньше, предмету не помеха: его могут везти как раз на него.
                if (drag._popupsBefore < 0) drag._popupsBefore = runner.PopupsShown;
                if (HoldManipulator.IsDisplayed(drag.target) && !runner.IsBlocked(drag.target, runner.PopupsShown != drag._popupsBefore)) continue;
                try { drag.Cancel(); }
                catch (Exception e) { Debug.LogException(e); }
            }
        }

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

            // Прошлое нажатие могло закончиться за пределами элемента до порога — отпускание туда не пришло.
            if (_pressed)
            {
                if (IsDragging) return;
                Reset();
            }

            _pressed = true;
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
                if (e.pressedButtons == 0)
                {
                    Reset();
                    return;
                }

                if ((position - StartPosition).sqrMagnitude < Threshold * Threshold) return;

                IsDragging = true;
                _popupsBefore = -1;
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
            _pressed = false;
            IsDragging = false;
            if (captured) Dragging.Remove(this);
            _pointerId = -1;
            if (captured && target != null && target.HasPointerCapture(id)) target.ReleasePointer(id);
        }
    }
}
