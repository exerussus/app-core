using System.Globalization;

namespace Exerussus.AppCore.UI
{
    /// <summary>
    /// Строки чисел без аллокаций на ходовом диапазоне: счётчики, урон, «+5».
    /// </summary>
    /// <remarks>
    /// Кэш неизменяемых строк, заполняется лениво: каждое значение аллоцируется один раз за процесс.
    /// Вне диапазона — обычный <c>ToString</c>. Сессионного состояния здесь нет, только память о строках.
    /// </remarks>
    public static class UiNumbers
    {
        public const int Min = -1000;
        public const int Max = 10000;

        private static readonly string[] Plain = new string[Max - Min + 1];
        private static readonly string[] SignedCache = new string[Max - Min + 1];

        /// <summary>«42», «-7».</summary>
        public static string Get(int value)
        {
            if (value < Min || value > Max) return value.ToString(CultureInfo.InvariantCulture);
            ref var s = ref Plain[value - Min];
            return s ??= value.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>«+42», «-7», «0».</summary>
        public static string Signed(int value)
        {
            if (value < Min || value > Max) return value > 0 ? "+" + value.ToString(CultureInfo.InvariantCulture) : value.ToString(CultureInfo.InvariantCulture);
            ref var s = ref SignedCache[value - Min];
            return s ??= value > 0 ? "+" + value.ToString(CultureInfo.InvariantCulture) : value.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Короткая запись: 950, 1.2K, 34K, 5.6M, 7.8B. Аллоцирует — вызывайте при смене значения, не в кадре.
        /// </summary>
        public static string Compact(long value)
        {
            var abs = value == long.MinValue ? long.MaxValue : value < 0 ? -value : value;
            if (abs < 1000) return Get((int)value);

            string suffix;
            double scaled;
            // Границы — с учётом округления: 999 500 при формате «0» стало бы «1000K», а не «1M».
            if (abs < 999_500) { scaled = value / 1_000d; suffix = "K"; }
            else if (abs < 999_500_000) { scaled = value / 1_000_000d; suffix = "M"; }
            else { scaled = value / 1_000_000_000d; suffix = "B"; }

            var format = scaled >= 100 || scaled <= -100 ? "0" : "0.#";
            return scaled.ToString(format, CultureInfo.InvariantCulture) + suffix;
        }
    }
}
