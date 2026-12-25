namespace TradingAgent.MarketData;

/// <summary>
/// Thread-safe fixed-capacity ring buffer preserving chronological order.
/// </summary>
public sealed class RingBuffer<T>
{
    private readonly T[] _buffer;
    private readonly object _lock = new();
    private int _head;
    private int _count;

    public int Capacity => _buffer.Length;

    public RingBuffer(int capacity)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _buffer = new T[capacity];
    }

    public int Count
    {
        get
        {
            lock (_lock) return _count;
        }
    }

    public void Add(T item)
    {
        lock (_lock)
        {
            if (_count < _buffer.Length)
            {
                _buffer[(_head + _count) % _buffer.Length] = item;
                _count++;
            }
            else
            {
                _buffer[_head] = item;
                _head = (_head + 1) % _buffer.Length;
            }
        }
    }

    public IReadOnlyList<T> Snapshot()
    {
        lock (_lock)
        {
            var result = new T[_count];
            for (var i = 0; i < _count; i++)
            {
                result[i] = _buffer[(_head + i) % _buffer.Length];
            }
            return result;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            Array.Clear(_buffer, 0, _buffer.Length);
            _head = 0;
            _count = 0;
        }
    }
}
