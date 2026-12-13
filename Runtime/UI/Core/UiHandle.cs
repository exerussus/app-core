using System;

namespace Exerussus.AppCore.UI
{
    /// <summary>
    /// Хэндл показанного элемента: тоста, подтверждения, всплывающего текста. Индекс слота плюс версия.
    /// </summary>
    /// <remarks>
    /// Сервис отдаёт хэндл, а не объект: хранение, пулы и порядок внутри меняются свободно, а устаревший
    /// хэндл (элемент уже ушёл и слот занят другим) безопасно ничего не делает. <c>default</c> — пустой.
    /// </remarks>
    public readonly struct UiHandle : IEquatable<UiHandle>
    {
        public readonly int Index;
        public readonly int Version;

        public UiHandle(int index, int version)
        {
            Index = index;
            Version = version;
        }

        public bool IsEmpty => Version == 0;

        public bool Equals(UiHandle other) => Index == other.Index && Version == other.Version;
        public override bool Equals(object obj) => obj is UiHandle other && Equals(other);
        public override int GetHashCode() => (Index * 397) ^ Version;
        public static bool operator ==(UiHandle a, UiHandle b) => a.Equals(b);
        public static bool operator !=(UiHandle a, UiHandle b) => !a.Equals(b);
    }
}
