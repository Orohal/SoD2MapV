using System;
using System.Collections.Generic;

namespace SoD2MapViewer;

/// <summary>
/// WinForms-free LRU cache for recently loaded, possibly edited <see cref="MapModel"/>s.
/// Keyed by map path (case-insensitive). Max capacity (default 8) evicts the least
/// recently used entry. Used by <see cref="MapLoader"/> so switching tiles back and forth
/// does not discard in-memory edits.
/// </summary>
public sealed class MapLoadCache
{
    private readonly int _capacity;
    private readonly object _lock = new();
    private readonly Dictionary<string, LinkedListNode<CacheEntry>> _index;
    private readonly LinkedList<CacheEntry> _lru = new();

    private sealed class CacheEntry
    {
        public string Key = "";
        public MapModel? Model;
    }

    public MapLoadCache(int capacity = 8)
    {
        if (capacity < 1) capacity = 1;
        _capacity = capacity;
        _index = new Dictionary<string, LinkedListNode<CacheEntry>>(StringComparer.OrdinalIgnoreCase);
    }

    public int Capacity => _capacity;

    public int Count
    {
        get { lock (_lock) { return _index.Count; } }
    }

    public bool TryGet(string key, out MapModel? model)
    {
        model = null;
        if (string.IsNullOrWhiteSpace(key)) return false;
        lock (_lock)
        {
            if (!_index.TryGetValue(key, out var node)) return false;
            // touch
            _lru.Remove(node);
            _lru.AddLast(node);
            model = node.Value.Model;
            return true;
        }
    }

    public void Put(string key, MapModel? model)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        lock (_lock)
        {
            if (_index.TryGetValue(key, out var existing))
            {
                existing.Value.Model = model;
                _lru.Remove(existing);
                _lru.AddLast(existing);
                return;
            }
            var node = new LinkedListNode<CacheEntry>(new CacheEntry { Key = key, Model = model });
            _lru.AddLast(node);
            _index[key] = node;
            while (_index.Count > _capacity)
            {
                var oldest = _lru.First;
                if (oldest is null) break;
                _lru.RemoveFirst();
                _index.Remove(oldest.Value.Key);
            }
        }
    }

    public bool Contains(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        lock (_lock) { return _index.ContainsKey(key); }
    }

    public void Remove(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        lock (_lock)
        {
            if (_index.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                _index.Remove(key);
            }
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _lru.Clear();
            _index.Clear();
        }
    }

    public IReadOnlyList<string> KeysSnapshot()
    {
        lock (_lock)
        {
            var list = new List<string>(_index.Count);
            foreach (var n in _lru) list.Add(n.Key);
            return list;
        }
    }
}