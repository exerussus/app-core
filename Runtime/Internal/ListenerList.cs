using System;
using System.Collections.Generic;
using UnityEngine;

namespace Exerussus.AppCore.Internal
{
    /// <summary>
    /// Список слушателей события без <c>GetInvocationList</c>: вызов не аллоцирует, упавший слушатель не мешает
    /// остальным. Подписка и отписка во время рассылки безопасны: отписанный больше не вызывается, новый — со
    /// следующей рассылки.
    /// </summary>
    internal sealed class ListenerList<T>
    {
        private readonly List<Action<T>> _items = new();
        private int _dispatching;
        private bool _holes;

        public bool IsEmpty => _items.Count == 0;

        public void Add(Action<T> listener)
        {
            if (listener == null) return;

            // Комбинированный делегат раскладываем: отписка по одному слушателю должна работать как у event.
            var list = listener.GetInvocationList();
            for (var i = 0; i < list.Length; i++) _items.Add((Action<T>)list[i]);
        }

        public void Remove(Action<T> listener)
        {
            if (listener == null) return;

            var list = listener.GetInvocationList();
            for (var l = list.Length - 1; l >= 0; l--)
            {
                // Как у делегатов: снимается последняя подписка того же обработчика.
                for (var i = _items.Count - 1; i >= 0; i--)
                {
                    if (_items[i] == null || !_items[i].Equals(list[l])) continue;

                    if (_dispatching > 0)
                    {
                        _items[i] = null;
                        _holes = true;
                    }
                    else
                    {
                        _items.RemoveAt(i);
                    }

                    break;
                }
            }
        }

        public void Invoke(T arg)
        {
            if (_items.Count == 0) return;

            _dispatching++;
            try
            {
                var count = _items.Count;
                for (var i = 0; i < count; i++)
                {
                    var listener = _items[i];
                    if (listener == null) continue;

                    try { listener(arg); }
                    catch (Exception e) { Debug.LogException(e); }
                }
            }
            finally
            {
                if (--_dispatching == 0 && _holes)
                {
                    _items.RemoveAll(x => x == null);
                    _holes = false;
                }
            }
        }

        public void Clear()
        {
            if (_dispatching > 0)
            {
                for (var i = 0; i < _items.Count; i++) _items[i] = null;
                _holes = true;
                return;
            }

            _items.Clear();
        }
    }
    /// <summary>Тот же список для событий с двумя аргументами.</summary>
    internal sealed class ListenerList<T1, T2>
    {
        private readonly List<Action<T1, T2>> _items = new();
        private int _dispatching;
        private bool _holes;

        public void Add(Action<T1, T2> listener)
        {
            if (listener == null) return;
            var list = listener.GetInvocationList();
            for (var i = 0; i < list.Length; i++) _items.Add((Action<T1, T2>)list[i]);
        }

        public void Remove(Action<T1, T2> listener)
        {
            if (listener == null) return;

            var list = listener.GetInvocationList();
            for (var l = list.Length - 1; l >= 0; l--)
            {
                for (var i = _items.Count - 1; i >= 0; i--)
                {
                    if (_items[i] == null || !_items[i].Equals(list[l])) continue;

                    if (_dispatching > 0)
                    {
                        _items[i] = null;
                        _holes = true;
                    }
                    else
                    {
                        _items.RemoveAt(i);
                    }

                    break;
                }
            }
        }

        public void Invoke(T1 a, T2 b)
        {
            if (_items.Count == 0) return;

            _dispatching++;
            try
            {
                var count = _items.Count;
                for (var i = 0; i < count; i++)
                {
                    var listener = _items[i];
                    if (listener == null) continue;

                    try { listener(a, b); }
                    catch (Exception e) { Debug.LogException(e); }
                }
            }
            finally
            {
                if (--_dispatching == 0 && _holes)
                {
                    _items.RemoveAll(x => x == null);
                    _holes = false;
                }
            }
        }
    }

    /// <summary>Тот же список для событий без аргументов.</summary>
    internal sealed class ListenerList
    {
        private readonly List<Action> _items = new();
        private int _dispatching;
        private bool _holes;

        public void Add(Action listener)
        {
            if (listener == null) return;
            var list = listener.GetInvocationList();
            for (var i = 0; i < list.Length; i++) _items.Add((Action)list[i]);
        }

        public void Remove(Action listener)
        {
            if (listener == null) return;

            var list = listener.GetInvocationList();
            for (var l = list.Length - 1; l >= 0; l--)
            {
                for (var i = _items.Count - 1; i >= 0; i--)
                {
                    if (_items[i] == null || !_items[i].Equals(list[l])) continue;

                    if (_dispatching > 0)
                    {
                        _items[i] = null;
                        _holes = true;
                    }
                    else
                    {
                        _items.RemoveAt(i);
                    }

                    break;
                }
            }
        }

        public bool IsEmpty => _items.Count == 0;

        /// <summary>Живых слушателей (без дыр, оставленных отпиской во время рассылки).</summary>
        public int Count
        {
            get
            {
                var count = 0;
                for (var i = 0; i < _items.Count; i++) if (_items[i] != null) count++;
                return count;
            }
        }

        public void Clear()
        {
            if (_dispatching > 0)
            {
                for (var i = 0; i < _items.Count; i++) _items[i] = null;
                _holes = true;
                return;
            }

            _items.Clear();
        }

        public void Invoke()
        {
            if (_items.Count == 0) return;

            _dispatching++;
            try
            {
                var count = _items.Count;
                for (var i = 0; i < count; i++)
                {
                    var listener = _items[i];
                    if (listener == null) continue;

                    try { listener(); }
                    catch (Exception e) { Debug.LogException(e); }
                }
            }
            finally
            {
                if (--_dispatching == 0 && _holes)
                {
                    _items.RemoveAll(x => x == null);
                    _holes = false;
                }
            }
        }
    }
}
