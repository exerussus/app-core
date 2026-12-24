using System.Diagnostics;
using Unity.Scripting.LifecycleManagement;

namespace Exerussus.AppCore.Deck
{
    /// <summary>Слушатель точки пробы. Значение — только на время вызова.</summary>
    public delegate void ProbeListener<T>(in T value);

    /// <summary>
    /// Точка пробы: данные, которых игра не публикует, но которые нужны пробе. Игра зовёт
    /// <see cref="Emit"/>; пока никто не слушает — это одна проверка на null, а в релизе вызова нет вовсе
    /// (вместе с вычислением аргумента).
    /// </summary>
    /// <remarks>
    /// Статический слот — принятое исключение из правил статики: только отладка, в релизе вызовов нет,
    /// проба снимает слушателя в <see cref="IProbe.Disable"/>, а запуск игры очищает слоты.
    /// Только главный поток. Значение собирайте дёшево: строится оно до проверки слушателя.
    /// </remarks>
    [NoAutoStaticsCleanup]
    public static class ProbePoint<T>
    {
        private static ProbeListener<T>[] _listeners = System.Array.Empty<ProbeListener<T>>();

        static ProbePoint()
        {
            ProbeRegistry.AddReset(Reset);
        }

        /// <summary>Есть ли слушатель. Для дорогих значений: проверить и только тогда строить.</summary>
        public static bool HasListeners => _listeners.Length > 0;

        [Conditional("UNITY_EDITOR"), Conditional("APPCORE_DEV"), Conditional("APPCORE_PROBES")]
        public static void Emit(in T value)
        {
            // Массив заменяется при изменении: снять слушателя из него самого безопасно.
            ProbeListener<T>[] listeners = _listeners;
            for (var i = 0; i < listeners.Length; i++)
            {
                try { listeners[i](in value); }
                catch (System.Exception e)
                {
                    // Сбой пробы не вправе оборвать игровой метод, который её накормил. Упавший слушатель снят.
                    Unlisten(listeners[i]);
                    AppDeck.Print($"Проба: слушатель {typeof(T).Name} упал и снят: {e.GetType().Name}: {e.Message}", DeckLogType.Error, e.ToString());
                }
            }
        }

        /// <summary>Подписаться (в <see cref="IProbe.Enable"/>).</summary>
        public static void Listen(ProbeListener<T> listener)
        {
            if (listener == null) return;
            var next = new ProbeListener<T>[_listeners.Length + 1];
            System.Array.Copy(_listeners, next, _listeners.Length);
            next[_listeners.Length] = listener;
            _listeners = next;
        }

        /// <summary>Отписаться (в <see cref="IProbe.Disable"/>).</summary>
        public static void Unlisten(ProbeListener<T> listener)
        {
            int index = System.Array.LastIndexOf(_listeners, listener);
            if (listener == null || index < 0) return;
            var next = new ProbeListener<T>[_listeners.Length - 1];
            System.Array.Copy(_listeners, 0, next, 0, index);
            System.Array.Copy(_listeners, index + 1, next, index, next.Length - index);
            _listeners = next;
        }

        private static void Reset() => _listeners = System.Array.Empty<ProbeListener<T>>();
    }
}
