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
        private float _elapsed;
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
            // Clickable кнопки гасит нажатие на всплытии раньше нас, поэтому на самой кнопке слушаем раньше него. У остальных —
            // на всплытии: нажатие по кнопке внутри элемента принадлежит ей, а не удержанию родителя.
            _downPhase = target is Button ? TrickleDown.TrickleDown : TrickleDown.NoTrickleDown;
            target.RegisterCallback<PointerDownEvent>(OnDown, _downPhase);
            target.RegisterCallback<PointerUpEvent>(SwallowUp, TrickleDown.TrickleDown);
            target.RegisterCallback<ClickEvent>(SwallowClick, TrickleDown.TrickleDown);
            target.RegisterCallback<PointerMoveEvent>(OnMove);
            target.RegisterCallback<PointerUpEvent>(OnUp);
            target.RegisterCallback<PointerCaptureOutEvent>(OnCaptureOut);
            target.RegisterCallback<DetachFromPanelEvent>(OnDetach);
        }

        protected override void UnregisterCallbacksFromTarget()
        {
            target.UnregisterCallback<PointerDownEvent>(OnDown, _downPhase);
            target.UnregisterCallback<PointerUpEvent>(SwallowUp, TrickleDown.TrickleDown);
            target.UnregisterCallback<ClickEvent>(SwallowClick, TrickleDown.TrickleDown);
            target.UnregisterCallback<PointerMoveEvent>(OnMove);
            target.UnregisterCallback<PointerUpEvent>(OnUp);
            target.UnregisterCallback<PointerCaptureOutEvent>(OnCaptureOut);
            target.UnregisterCallback<DetachFromPanelEvent>(OnDetach);
            Stop(false);
        }

        /// <summary>Прервать удержание из кода: <see cref="Canceled"/>.</summary>
        public void Cancel() => Stop(true);

        private TrickleDown _downPhase;
        private int _completedPointers;   // бит — указатель, чьё удержание завершено, а палец ещё не отпущен
        private int _swallowFrame = -1;

        private static int BitOf(int pointerId) => 1 << (pointerId & 31);

        // Захват снят, но движок сообщит об этом кнопке только со следующим событием указателя. Палец не двигался — это само
        // отпускание, и кнопка приняла бы его за клик.
        private void SwallowUp(PointerUpEvent e)
        {
            if ((_completedPointers & BitOf(e.pointerId)) == 0) return;
            _completedPointers &= ~BitOf(e.pointerId);
            _swallowFrame = Time.frameCount;

            // Удержал и потащил: отпускание — конец перетаскивания, оно само погасит клик.
            if (target is not Button || DragManipulator.IsDraggingElement(target, e.pointerId)) return;
            e.StopImmediatePropagation();
        }

        private void SwallowClick(ClickEvent e)
        {
            // Клик движок шлёт сразу за отпусканием: более поздний — уже новое нажатие (хотя бы кнопки внутри элемента).
            if (_swallowFrame != Time.frameCount) return;
            _swallowFrame = -1;
            e.StopImmediatePropagation();
        }

        private void OnDown(PointerDownEvent e)
        {
            // Второй палец защиту первого не снимает: тот ещё на элементе, и его отпускание — не клик.
            _completedPointers &= ~BitOf(e.pointerId);
            _swallowFrame = -1;
            if (IsHolding || !CanStartManipulation(e)) return;

            IsHolding = true;
            _pointerId = e.pointerId;
            _startPosition = e.position;
            _elapsed = 0f;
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
            // Событие всплывает: потеря захвата дочернего элемента или другим пальцем — не наша.
            if (IsHolding && ReferenceEquals(e.target, target) && e.pointerId == _pointerId) Stop(true);
        }

        // Снятый с панели элемент не получит ни отпускания, ни потери захвата — иначе удержание висело бы.
        private void OnDetach(DetachFromPanelEvent e)
        {
            if (IsHolding) Stop(true);
        }

        internal void Tick()
        {
            if (!IsHolding) return;

            // Захват перехватили (кнопка внутри, прокрутка), а сообщение об этом не пришло: пальца на элементе уже может не быть.
            if (!target.HasPointerCapture(_pointerId))
            {
                Stop(true);
                return;
            }

            // Элемент спрятали или выключили (сменилась страница): удержание, которого не видно, не должно сработать.
            if (!target.enabledInHierarchy || !IsDisplayed(target))
            {
                Stop(true);
                return;
            }

            // Элемент уже тащат: это другой жест.
            if (DragManipulator.IsDraggingElement(target, _pointerId))
            {
                Stop(true);
                return;
            }

            // Шаг кадра ограничен: подвисание — не удержание, палец за это время мог уйти.
            _elapsed += Mathf.Min(Time.unscaledDeltaTime, MaxStep);
            Progress = Duration <= 0f ? 1f : Mathf.Clamp01(_elapsed / Duration);
            ProgressChanged?.Invoke(this);

            // Обработчик прогресса мог сам прервать удержание.
            if (!IsHolding || Progress < 1f) return;

            _completedPointers |= BitOf(_pointerId);
            Finish(true);
            Completed?.Invoke(this);
        }

        private void Stop(bool notify)
        {
            if (!IsHolding) return;
            Finish();
            if (notify) Canceled?.Invoke(this);
        }

        private const float MaxStep = 0.1f;

        internal static bool IsDisplayed(VisualElement element)
        {
            for (var e = element; e != null; e = e.hierarchy.parent)
                if (e.resolvedStyle.display == DisplayStyle.None) return false;
            return true;
        }

        private void Finish(bool completed = false)
        {
            var id = _pointerId;
            IsHolding = false;
            _pointerId = -1;
            _service?.End(this);
            if (target == null) return;
            target.RemoveFromClassList(ActiveClass);

            // Захват у элемента один на всех. Идёт перетаскивание этого же элемента — захват его. У кнопки — её Clickable:
            // прерванное удержание остаётся обычным нажатием, а завершённое нажатие отменяет — иначе за удержанием пришёл
            // бы ещё и клик.
            if (DragManipulator.IsDraggingElement(target, id) || (target is Button && !completed)) return;
            if (target.HasPointerCapture(id)) target.ReleasePointer(id);
        }
    }
}
