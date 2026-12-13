using System;
using System.Runtime.CompilerServices;

namespace Exerussus.AppCore.Navigation
{
    /// <summary>
    /// Идентификатор страницы: плотный индекс в реестре вью (<see cref="NavigationSettings"/>), а не хэш.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 0 — <see cref="None"/>; страница с позицией i в реестре имеет индекс i + 1. Сравнение — одно сравнение
    /// <c>ushort</c>, обращение к состоянию раннера — по индексу массива.
    /// </para>
    /// <para>
    /// Индекс живёт только в памяти одной сборки: порядок реестра может измениться. В сохранения, на сервер
    /// и в сеть пишется строковый id (<c>AppRunner.GetViewId</c>), обратно — <c>AppRunner.TryFindPage</c>.
    /// Значения создаёт сгенерированный <c>NavTargets</c>; руками индекс не собирается.
    /// </para>
    /// </remarks>
    public readonly struct PageId : IEquatable<PageId>
    {
        /// <summary>Индекс в реестре + 1. 0 — пусто.</summary>
        public readonly ushort Index;

        /// <summary>Для сгенерированного кода (<c>NavTargets</c>) и раннера.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public PageId(int index) => Index = (ushort)index;

        public static readonly PageId None = default;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsEmpty() => Index == 0;

        /// <summary>Позиция в реестре (0..n-1). Для пустого id — -1.</summary>
        internal int Position
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Index - 1;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(PageId other) => Index == other.Index;

        public override bool Equals(object obj) => obj is PageId other && Index == other.Index;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override int GetHashCode() => Index;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator ==(PageId a, PageId b) => a.Index == b.Index;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator !=(PageId a, PageId b) => a.Index != b.Index;

        public override string ToString()
        {
            if (Index == 0) return "PageId.None";
            var name = ViewNames.Get(Views.ViewKind.Page, Index - 1);
            return name != null ? $"PageId(\"{name}\")" : $"PageId(#{Index})";
        }
    }
}
