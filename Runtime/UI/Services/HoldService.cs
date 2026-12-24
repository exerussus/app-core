using System.Collections.Generic;
using UnityEngine;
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

                // Упавший подписчик одного удержания не останавливает остальные.
                var hold = _active[i];
                try { hold.Tick(); }
                catch (System.Exception e)
                {
                    Debug.LogException(e);
                    hold.Cancel();
                }
            }
        }

        /// <summary>Прервать удержания того, что закрыл скрин, окно подтверждения или попап.</summary>
        internal void CancelBlocked(AppRunner runner)
        {
            for (var i = _active.Count - 1; i >= 0; i--)
            {
                if (i >= _active.Count || !runner.IsBlocked(_active[i].target)) continue;
                try { _active[i].Cancel(); }
                catch (System.Exception e) { Debug.LogException(e); }
            }
        }

        internal void CancelAll()
        {
            for (var i = _active.Count - 1; i >= 0; i--)
            {
                if (i >= _active.Count) continue;
                try { _active[i].Cancel(); }
                catch (System.Exception e) { Debug.LogException(e); }
            }
        }

        internal void Release()
        {
            CancelAll();
            _active.Clear();
        }
    }
}
