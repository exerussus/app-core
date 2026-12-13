using System;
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
    public sealed class DragManipulator : PointerManipulator
    {
        private int _pointerId = -1;
        private bool _pressed;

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
            target.RegisterCallback<PointerDownEvent>(OnDown);
            target.RegisterCallback<PointerMoveEvent>(OnMove);
            target.RegisterCallback<PointerUpEvent>(OnUp);
            target.RegisterCallback<PointerCaptureOutEvent>(OnCaptureOut);
            target.RegisterCallback<PointerCancelEvent>(OnPointerCancel);
            target.RegisterCallback<DetachFromPanelEvent>(OnDetach);
        }

        protected override void UnregisterCallbacksFromTarget()
        {
            target.UnregisterCallback<PointerDownEvent>(OnDown);
            target.UnregisterCallback<PointerMoveEvent>(OnMove);
            target.UnregisterCallback<PointerUpEvent>(OnUp);
            target.UnregisterCallback<PointerCaptureOutEvent>(OnCaptureOut);
            target.UnregisterCallback<PointerCancelEvent>(OnPointerCancel);
            target.UnregisterCallback<DetachFromPanelEvent>(OnDetach);
            Cancel();
        }

        // Снятый с панели элемент не получит ни отпускания, ни потери захвата — иначе нажатие залипло бы.
        private void OnDetach(DetachFromPanelEvent e) => Cancel();

        private void OnDown(PointerDownEvent e)
        {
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
                target.CapturePointer(_pointerId);
                Position = position;
                Delta = Vector2.zero;
                Started?.Invoke(this);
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
            Ended?.Invoke(this);
            e.StopPropagation();
        }

        private void OnCaptureOut(PointerCaptureOutEvent e)
        {
            if (!IsDragging) return;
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
            _pointerId = -1;
            if (captured && target != null && target.HasPointerCapture(id)) target.ReleasePointer(id);
        }
    }
}
