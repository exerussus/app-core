namespace Exerussus.AppCore.UI
{
    /// <summary>
    /// Раздача слотов фиксированной ёмкости: свободные — стеком, занятые — плотным списком для прохода и
    /// связным списком по возрасту для вытеснения.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Основа всех сервисов: состояние элементов лежит в параллельных массивах по индексу слота,
    /// а тик проходит только по занятым. Захват и освобождение — O(1), без аллокаций.
    /// </para>
    /// <para>
    /// Проход с освобождением ведите с конца (<c>for (i = ActiveCount - 1; i &gt;= 0; i--)</c>):
    /// освобождение переносит последний занятый на место текущего, а он уже пройден.
    /// </para>
    /// </remarks>
    public sealed class UiSlots
    {
        private readonly int[] _versions;
        private readonly int[] _free;
        private readonly int[] _active;
        private readonly int[] _activePos;
        private readonly int[] _older;
        private readonly int[] _newer;
        private int _oldest = -1;
        private int _newest = -1;
        private int _freeCount;
        private int _activeCount;

        public UiSlots(int capacity)
        {
            if (capacity < 1) capacity = 1;
            _versions = new int[capacity];
            _free = new int[capacity];
            _active = new int[capacity];
            _activePos = new int[capacity];
            _older = new int[capacity];
            _newer = new int[capacity];

            // Сначала выдаются младшие слоты.
            for (var i = 0; i < capacity; i++)
            {
                _versions[i] = 1;
                _activePos[i] = -1;
                _free[capacity - 1 - i] = i;
            }

            _freeCount = capacity;
        }

        public int Capacity => _versions.Length;
        public int ActiveCount => _activeCount;
        public bool IsFull => _freeCount == 0;

        /// <summary>Слот занятого элемента по позиции в плотном списке.</summary>
        public int ActiveAt(int position) => _active[position];

        /// <summary>Самый старый из занятых — кандидат на вытеснение, когда мест нет.</summary>
        public int Oldest => _oldest;

        public bool TryAcquire(out int slot)
        {
            if (_freeCount == 0)
            {
                slot = -1;
                return false;
            }

            slot = _free[--_freeCount];
            _activePos[slot] = _activeCount;
            _active[_activeCount++] = slot;

            // Новый — в хвост списка по возрасту.
            _older[slot] = _newest;
            _newer[slot] = -1;
            if (_newest >= 0) _newer[_newest] = slot;
            else _oldest = slot;
            _newest = slot;
            return true;
        }

        public void Release(int slot)
        {
            var pos = _activePos[slot];
            if (pos < 0) return;

            // Плотный список — перестановкой последнего на место освобождённого; возраст держит связный список.
            var last = --_activeCount;
            var moved = _active[last];
            _active[pos] = moved;
            _activePos[moved] = pos;

            var older = _older[slot];
            var newer = _newer[slot];
            if (older >= 0) _newer[older] = newer; else _oldest = newer;
            if (newer >= 0) _older[newer] = older; else _newest = older;

            _activePos[slot] = -1;
            _versions[slot]++;
            if (_versions[slot] == 0) _versions[slot] = 1;
            _free[_freeCount++] = slot;
        }

        public UiHandle HandleOf(int slot) => new(slot, _versions[slot]);

        public bool IsAlive(UiHandle handle) =>
            handle.Index >= 0 && handle.Index < _versions.Length &&
            _versions[handle.Index] == handle.Version && _activePos[handle.Index] >= 0;
    }
}
