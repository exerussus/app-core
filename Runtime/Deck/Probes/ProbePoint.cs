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
        private static ProbeListener<T> _listeners;

        static ProbePoint()
        {
            ProbeRegistry.AddReset(Reset);
        }

        /// <summary>Есть ли слушатель. Для дорогих значений: проверить и только тогда строить.</summary>
        public static bool HasListeners => _listeners != null;

        [Conditional("UNITY_EDITOR"), Conditional("APPCORE_DEV"), Conditional("APPCORE_PROBES")]
        public static void Emit(in T value)
        {
            ProbeListener<T> listeners = _listeners;
            if (listeners != null) listeners(in value);
        }

        /// <summary>Подписаться (в <see cref="IProbe.Enable"/>).</summary>
        public static void Listen(ProbeListener<T> listener) => _listeners += listener;

        /// <summary>Отписаться (в <see cref="IProbe.Disable"/>).</summary>
        public static void Unlisten(ProbeListener<T> listener) => _listeners -= listener;

        private static void Reset() => _listeners = null;
    }
}
