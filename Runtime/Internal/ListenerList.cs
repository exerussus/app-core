using System;
using System.Collections.Generic;
using UnityEngine;

namespace Exerussus.AppCore.Internal
{
    /// <summary>
    /// Предел вложенных рассылок одного списка: слушатели, поднимающие событие друг через друга, уронили бы стек и приложение.
    /// На пределе обрывается весь круг, а не только самый глубокий вызов: два слушателя, замыкающих круг, иначе дали бы 2^32
    /// вызовов. Рассылка, внутри которой круг начался, продолжается.
    /// </summary>
    internal static class ListenerDepth
    {
        private const int Max = 32;

        // Список, на котором круг оборван; пока он разматывается, никто ничего не рассылает.
        private static object _cut;

        public static bool IsCut => _cut != null;

        public static bool CanEnter(object list, int dispatching)
        {
            if (_cut != null) return false;
            if (dispatching < Max) return true;
            _cut = list;
            Debug.LogError($"[AppCore] Событие поднято из собственных слушателей {Max} раз подряд — рассылка прервана.");
            return false;
        }

        public static void Exit(object list, int dispatching)
        {
            if (dispatching == 0 && ReferenceEquals(_cut, list)) _cut = null;
        }
    }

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
            if (_items.Count == 0 || !ListenerDepth.CanEnter(this, _dispatching)) return;

            _dispatching++;
            try
            {
                var count = _items.Count;
                for (var i = 0; i < count && !ListenerDepth.IsCut; i++)
                {
                    var listener = _items[i];
                    if (listener == null) continue;

                    try { listener(arg); }
                    catch (Exception e) { Debug.LogException(e); }
                }
            }
            finally
            {
                ListenerDepth.Exit(this, --_dispatching);
                if (_dispatching == 0 && _holes)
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
            if (_items.Count == 0 || !ListenerDepth.CanEnter(this, _dispatching)) return;

            _dispatching++;
            try
            {
                var count = _items.Count;
                for (var i = 0; i < count && !ListenerDepth.IsCut; i++)
                {
                    var listener = _items[i];
                    if (listener == null) continue;

                    try { listener(a, b); }
                    catch (Exception e) { Debug.LogException(e); }
                }
            }
            finally
            {
                ListenerDepth.Exit(this, --_dispatching);
                if (_dispatching == 0 && _holes)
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
            if (_items.Count == 0 || !ListenerDepth.CanEnter(this, _dispatching)) return;

            _dispatching++;
            try
            {
                var count = _items.Count;
                for (var i = 0; i < count && !ListenerDepth.IsCut; i++)
                {
                    var listener = _items[i];
                    if (listener == null) continue;

                    try { listener(); }
                    catch (Exception e) { Debug.LogException(e); }
                }
            }
            finally
            {
                ListenerDepth.Exit(this, --_dispatching);
                if (_dispatching == 0 && _holes)
                {
                    _items.RemoveAll(x => x == null);
                    _holes = false;
                }
            }
        }
    }
}
