using System.Runtime.CompilerServices;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.Views
{
    /// <summary>
    /// Именованные элементы одного вью — окно в общий плоский массив элементов раннера. Заполняется одним обходом
    /// дерева при монтировании; порядок — <c>ElementNames</c> контроллера.
    /// </summary>
    public readonly struct ViewElements
    {
        private readonly VisualElement[] _items;
        private readonly int _offset;

        /// <summary>Сколько элементов у вью.</summary>
        public readonly int Count;

        internal ViewElements(VisualElement[] items, int offset, int count)
        {
            _items = items;
            _offset = offset;
            Count = count;
        }

        /// <summary>Элемент по номеру в <c>ElementNames</c>. <c>null</c> — элемента нет в вёрстке или он другого типа.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T Get<T>(int index) where T : VisualElement =>
            index >= 0 && index < Count ? _items[_offset + index] as T : null;
    }
}
