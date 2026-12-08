using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace DynamicIsland
{
    /// <summary>
    /// Простой LRU-кэш: при обращении элемент перемещается в начало,
    /// при переполнении удаляется наименее недавно использованный.
    /// Используется только из UI-потока.
    /// </summary>
    internal sealed class LruCache<TKey, TValue> where TKey : notnull
    {
        private readonly int capacity;

        private readonly Dictionary<TKey, LinkedListNode<KeyValuePair<TKey, TValue>>> map = new();
        private readonly LinkedList<KeyValuePair<TKey, TValue>> order = new();

        public LruCache(int capacity)
        {
            this.capacity = capacity < 1 ? 1 : capacity;
        }

        public bool TryGet(TKey key, [MaybeNullWhen(false)] out TValue value)
        {
            if (map.TryGetValue(key, out var node))
            {
                order.Remove(node);
                order.AddFirst(node);

                value = node.Value.Value;
                return true;
            }

            value = default;
            return false;
        }

        public void Clear()
        {
            map.Clear();
            order.Clear();
        }

        public void Set(TKey key, TValue value)
        {
            if (map.TryGetValue(key, out var existing))
            {
                order.Remove(existing);
                map.Remove(key);
            }

            var node = new LinkedListNode<KeyValuePair<TKey, TValue>>(
                new KeyValuePair<TKey, TValue>(key, value));

            order.AddFirst(node);
            map[key] = node;

            while (map.Count > capacity)
            {
                var last = order.Last!;
                order.RemoveLast();
                map.Remove(last.Value.Key);
            }
        }
    }
}
