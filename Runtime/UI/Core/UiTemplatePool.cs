using UnityEngine;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.UI
{
    /// <summary>
    /// Пул экземпляров шаблона для кода проекта: карточки, строки, ячейки.
    /// </summary>
    /// <remarks>
    /// Прогрев — заранее (<see cref="Warm"/>), дальше <see cref="Rent"/> и <see cref="Return"/> сами не аллоцируют.
    /// Пул пуст — создаётся новый экземпляр и счётчик <see cref="Misses"/> растёт: это сигнал поднять ёмкость.
    /// Возврат вынимает элемент из дерева; состояние элемента пул не сбрасывает — это дело владельца.
    /// Вставка экземпляра со стилями в дерево и вынимание из него стоят в UI Toolkit около 46 Б: для того, что
    /// показывается часто (каждый кадр, десятки раз в секунду), держите экземпляры в дереве и переключайте
    /// <c>display</c>, как сервисы набора. Пул — для списков, которые пересобираются редко.
    /// </remarks>
    public sealed class UiTemplatePool
    {
        private readonly VisualTreeAsset _template;
        private VisualElement[] _free;
        private int _count;

        public UiTemplatePool(VisualTreeAsset template, int warm = 0)
        {
            _template = template;
            _free = new VisualElement[Mathf.Max(4, warm)];
            Warm(warm);
        }

        public int Available => _count;
        public int Created { get; private set; }
        public int Misses { get; private set; }

        public void Warm(int count)
        {
            while (_count < count) Push(Create());
        }

        public VisualElement Rent()
        {
            if (_count > 0)
            {
                var e = _free[--_count];
                _free[_count] = null;
                return e;
            }

            Misses++;
            return Create();
        }

        public void Return(VisualElement element)
        {
            if (element == null) return;
            if (IsReturnedTwice(element)) return;
            element.RemoveFromHierarchy();
            Push(element);
        }

        // Второй возврат того же элемента отдал бы один экземпляр двум владельцам. Проверка — только в редакторе и dev-сборке.
        private bool IsReturnedTwice(VisualElement element)
        {
#if UNITY_EDITOR || APPCORE_DEV
            for (var i = 0; i < _count; i++)
            {
                if (!ReferenceEquals(_free[i], element)) continue;
                Debug.LogError("[AppCore.UI] Элемент возвращён в пул дважды — второй возврат пропущен.");
                return true;
            }
#endif
            return false;
        }

        private void Push(VisualElement element)
        {
            if (_count == _free.Length) System.Array.Resize(ref _free, _free.Length * 2);
            _free[_count++] = element;
        }

        private VisualElement Create()
        {
            Created++;
            return _template != null ? _template.Instantiate() : new VisualElement();
        }
    }
}
