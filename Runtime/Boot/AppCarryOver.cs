using System;
using System.Collections.Generic;

namespace Exerussus.AppCore
{
    /// <summary>
    /// Багаж перезапуска: значения, которые переживают ровно один перезапуск (выбранный язык, токен для мягкого
    /// перезапуска без повторного логина). Следующий бут кладёт его в DI — сервисы берут <c>[Inject] AppCarryOver</c>.
    /// </summary>
    /// <remarks>
    /// Ключ — тип значения: свои данные проект складывает своей структурой. Свежий запуск получает пустой багаж.
    /// </remarks>
    public sealed class AppCarryOver
    {
        private readonly Dictionary<Type, object> _items = new();

        public int Count => _items.Count;

        public AppCarryOver Set<T>(T value)
        {
            _items[typeof(T)] = value;
            return this;
        }

        public bool TryGet<T>(out T value)
        {
            if (_items.TryGetValue(typeof(T), out var boxed) && boxed is T typed)
            {
                value = typed;
                return true;
            }

            value = default;
            return false;
        }

        public bool Has<T>() => _items.ContainsKey(typeof(T));

        public bool Remove<T>() => _items.Remove(typeof(T));

        /// <summary>Значения другого багажа поверх своих (склейка двух запросов перезапуска).</summary>
        internal void Merge(AppCarryOver other)
        {
            if (other == null || ReferenceEquals(other, this)) return;
            foreach (var pair in other._items) _items[pair.Key] = pair.Value;
        }
    }
}
