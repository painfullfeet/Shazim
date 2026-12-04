using Shazim.Core.Models;

namespace Shazim.Core.Player;

public enum RepeatMode { Off, All, One }

/// <summary>
/// The list of tracks the bottom player goes through: order, shuffle and repeat.
/// Pure logic (no audio), so it can be tested on its own.
/// </summary>
public sealed class PlayQueue
{
    private readonly List<Track> _items = new();
    private List<int> _order = new();   // indices into _items, in play order
    private int _pos = -1;              // position in _order
    private bool _shuffle;
    private readonly Random _random;

    public PlayQueue(Random? random = null) => _random = random ?? new Random();

    public IReadOnlyList<Track> Items => _items;
    public int Count => _items.Count;
    public RepeatMode Repeat { get; set; }

    public Track? Current => _pos >= 0 && _pos < _order.Count ? _items[_order[_pos]] : null;

    /// <summary>Tracks still to come, in play order (for the queue panel).</summary>
    public IReadOnlyList<Track> Upcoming => _pos < 0 ? Array.Empty<Track>() : _order.Skip(_pos + 1).Select(i => _items[i]).ToList();

    public bool Shuffle
    {
        get => _shuffle;
        set
        {
            if (_shuffle == value) return;
            _shuffle = value;
            int? current = _pos >= 0 && _pos < _order.Count ? _order[_pos] : null;
            BuildOrder(current);
        }
    }

    /// <summary>Replaces the queue and starts at <paramref name="start"/>.</summary>
    public Track? Set(IEnumerable<Track> tracks, int start = 0)
    {
        _items.Clear();
        _items.AddRange(tracks);
        if (_items.Count == 0) { _order = new(); _pos = -1; return null; }
        start = Math.Clamp(start, 0, _items.Count - 1);
        BuildOrder(start);
        return Current;
    }

    /// <summary>Adds a track at the end (or starts the queue with it if empty).</summary>
    public void Enqueue(Track track)
    {
        _items.Add(track);
        int index = _items.Count - 1;
        if (_pos < 0) { _order = new() { index }; _pos = 0; return; }
        if (_shuffle && _pos + 1 < _order.Count) _order.Insert(_random.Next(_pos + 1, _order.Count + 1), index);
        else _order.Add(index);
    }

    /// <summary>
    /// Goes to the next track. <paramref name="auto"/> is true when the previous one ended by itself:
    /// "repeat one" then replays it. Returns null at the end of the queue (repeat off).
    /// </summary>
    public Track? Next(bool auto = false)
    {
        if (_order.Count == 0) return null;
        if (auto && Repeat == RepeatMode.One) return Current;
        if (_pos + 1 < _order.Count) { _pos++; return Current; }
        if (Repeat == RepeatMode.Off) return null;
        if (_shuffle) BuildOrder(null);
        _pos = 0;
        return Current;
    }

    public bool HasNext => _order.Count > 0 && (_pos + 1 < _order.Count || Repeat != RepeatMode.Off);
    public bool HasPrevious => _pos > 0 || (Repeat == RepeatMode.All && _order.Count > 1);

    public Track? Previous()
    {
        if (_order.Count == 0) return null;
        if (_pos > 0) _pos--;
        else if (Repeat == RepeatMode.All) _pos = _order.Count - 1;
        return Current;
    }

    /// <summary>Jumps to a track already in the queue.</summary>
    public Track? JumpTo(Track track)
    {
        int index = _items.FindIndex(t => t.Id == track.Id);
        if (index < 0) return null;
        _pos = _order.IndexOf(index);
        return Current;
    }

    /// <summary>Updates a track's data (e.g. after a like) without changing the order.</summary>
    public void Refresh(Track track)
    {
        for (int i = 0; i < _items.Count; i++)
            if (_items[i].Id == track.Id) _items[i] = track;
    }

    private void BuildOrder(int? first)
    {
        var order = Enumerable.Range(0, _items.Count).ToList();
        if (_shuffle)
        {
            for (int i = order.Count - 1; i > 0; i--)
            {
                int j = _random.Next(i + 1);
                (order[i], order[j]) = (order[j], order[i]);
            }
            if (first is { } f)
            {
                order.Remove(f);
                order.Insert(0, f);
            }
            _order = order;
            _pos = order.Count > 0 ? 0 : -1;
        }
        else
        {
            _order = order;
            _pos = first ?? (order.Count > 0 ? 0 : -1);
        }
    }
}
