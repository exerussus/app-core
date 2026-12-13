using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.UI
{
    /// <summary>
    /// Удержание: держать, пока не заполнится. Для необратимых действий и тултипов на касаниях.
    /// </summary>
    /// <remarks>
    /// Прогресс считает <see cref="HoldService"/> в общем тике UI, пока элемент держат: между нажатиями
    /// манипулятор ничего не стоит. Сдвиг дальше <see cref="MoveTolerance"/>, отпускание раньше срока или
    /// снятие элемента с панели — <see cref="Canceled"/>. Класс <c>ui-hold--active</c> на элементе, пока держат.
    /// </remarks>
    public sealed class HoldManipulator : PointerManipulator
    {
        public const string ActiveClass = "ui-hold--active";

        private readonly HoldService _service;
        private int _pointerId = -1;
        private float _startTime;
        private Vector2 _startPosition;

        public HoldManipulator(HoldService service, float duration = 0.6f)
        {
            _service = service;
            Duration = duration;
            activators.Add(new ManipulatorActivationFilter { button = MouseButton.LeftMouse });
        }

        public float Duration { get; set; }
        public float MoveTolerance { get; set; } = 12f;

        public bool IsHolding { get; private set; }

        /// <summary>0…1 текущего удержания.</summary>
        public float Progress { get; private set; }

        public event Action<HoldManipulator> Started;
        public event Action<HoldManipulator> ProgressChanged;
        public event Action<HoldManipulator> Completed;
        public event Action<HoldManipulator> Canceled;

        protected override void RegisterCallbacksOnTarget()
        {
            target.RegisterCallback<PointerDownEvent>(OnDown);
            target.RegisterCallback<PointerMoveEvent>(OnMove);
            target.RegisterCallback<PointerUpEvent>(OnUp);
            target.RegisterCallback<PointerCaptureOutEvent>(OnCaptureOut);
            target.RegisterCallback<DetachFromPanelEvent>(OnDetach);
        }

        protected override void UnregisterCallbacksFromTarget()
        {
            target.UnregisterCallback<PointerDownEvent>(OnDown);
            target.UnregisterCallback<PointerMoveEvent>(OnMove);
            target.UnregisterCallback<PointerUpEvent>(OnUp);
            target.UnregisterCallback<PointerCaptureOutEvent>(OnCaptureOut);
            target.UnregisterCallback<DetachFromPanelEvent>(OnDetach);
            Stop(false);
        }

        /// <summary>Прервать удержание из кода: <see cref="Canceled"/>.</summary>
        public void Cancel() => Stop(true);

        private void OnDown(PointerDownEvent e)
        {
            if (IsHolding || !CanStartManipulation(e)) return;

            IsHolding = true;
            _pointerId = e.pointerId;
            _startPosition = e.position;
            _startTime = Time.unscaledTime;
            Progress = 0f;

            target.CapturePointer(_pointerId);
            target.AddToClassList(ActiveClass);
            _service?.Begin(this);
            Started?.Invoke(this);
        }

        private void OnMove(PointerMoveEvent e)
        {
            if (!IsHolding || e.pointerId != _pointerId) return;
            if (((Vector2)e.position - _startPosition).sqrMagnitude > MoveTolerance * MoveTolerance) Stop(true);
        }

        private void OnUp(PointerUpEvent e)
        {
            if (IsHolding && e.pointerId == _pointerId) Stop(true);
        }

        private void OnCaptureOut(PointerCaptureOutEvent e)
        {
            if (IsHolding) Stop(true);
        }

        // Снятый с панели элемент не получит ни отпускания, ни потери захвата — иначе удержание висело бы.
        private void OnDetach(DetachFromPanelEvent e)
        {
            if (IsHolding) Stop(true);
        }

        internal void Tick()
        {
            if (!IsHolding) return;

            Progress = Duration <= 0f ? 1f : Mathf.Clamp01((Time.unscaledTime - _startTime) / Duration);
            ProgressChanged?.Invoke(this);
            if (Progress < 1f) return;

            Finish();
            Completed?.Invoke(this);
        }

        private void Stop(bool notify)
        {
            if (!IsHolding) return;
            Finish();
            if (notify) Canceled?.Invoke(this);
        }

        private void Finish()
        {
            var id = _pointerId;
            IsHolding = false;
            _pointerId = -1;
            _service?.End(this);
            if (target == null) return;
            target.RemoveFromClassList(ActiveClass);
            if (target.HasPointerCapture(id)) target.ReleasePointer(id);
        }
    }
}
