using System;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.Deck
{
    /// <summary>
    /// Число метрики в надпись без аллокаций. Своего <c>SetText(double)</c> у движка нет, а float хранит семь цифр: счётчик
    /// в сотни миллионов показывал бы чужие последние цифры.
    /// </summary>
    internal static class DeckNumber
    {
        private const double FloatExact = 1_000_000d;

        public static void Set(TextElement element, double value, string format)
        {
            // Малые — как float: источник обычно float, и у double из него появились бы лишние знаки (0.1 → 0.10000000149).
            if (Math.Abs(value) < FloatExact || double.IsNaN(value) || double.IsInfinity(value))
            {
                element.SetText((float)value, format);
                return;
            }

            Span<char> buffer = stackalloc char[64];
            if (value.TryFormat(buffer, out int written, format.AsSpan())) element.SetText((ReadOnlySpan<char>)buffer.Slice(0, written));
            else element.text = value.ToString(format);
        }
    }
}
