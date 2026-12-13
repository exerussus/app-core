using System.Collections.Generic;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.UI
{
    /// <summary>
    /// Удержания: прогресс всех нажатых <see cref="HoldManipulator"/> считается одним проходом в тике
    /// <see cref="AppUiService"/>, без запланированной задачи на элемент.
    /// </summary>
    /// <remarks>
    /// В списке только те, кого держат сейчас: без нажатий тик сервиса ничего не стоит. Подключение —
    /// <c>Holds.Attach(button, 0.8f)</c>, снять — <c>RemoveManipulator</c>.
    /// </remarks>
    public sealed class HoldService
    {
        private readonly List<HoldManipulator> _active = new(8);

        public bool IsBusy => _active.Count > 0;

        /// <summary>Подключает удержание к элементу и возвращает манипулятор (события, прогресс).</summary>
        public HoldManipulator Attach(VisualElement target, float duration = 0.6f)
        {
            var hold = new HoldManipulator(this, duration);
            target.AddManipulator(hold);
            return hold;
        }

        internal void Begin(HoldManipulator hold)
        {
            if (!_active.Contains(hold)) _active.Add(hold);
        }

        internal void End(HoldManipulator hold) => _active.Remove(hold);

        internal void Tick()
        {
            // С конца: завершение удержания убирает его из списка.
            for (var i = _active.Count - 1; i >= 0; i--)
            {
                if (i >= _active.Count) continue;
                _active[i].Tick();
            }
        }

        internal void Release()
        {
            for (var i = _active.Count - 1; i >= 0; i--)
                if (i < _active.Count) _active[i].Cancel();
            _active.Clear();
        }
    }
}
