namespace PulsePC.Services;

/// <summary>
/// Ячейки «последнее значение» по каналам (ползунки, разбор B1): новое значение канала заменяет прежнее, очереди нет.
/// Каналы отдаются по очереди появления: частый канал не заслоняет остальные. Потокобезопасна: кладут потоки сокетов,
/// забирает поток применения.
/// </summary>
public sealed class LatestCell<T>
{
    private readonly object gate = new();
    private readonly Dictionary<string, (T V, long Seq)> cells = new();
    private readonly Queue<string> order = new();

    /// <summary>Положить значение канала; прежнее, ещё не забранное, пропадает.</summary>
    public void Put(string ch, T v, long seq)
    {
        lock (gate)
        {
            if (!cells.ContainsKey(ch)) order.Enqueue(ch);
            cells[ch] = (v, seq);
        }
    }

    /// <summary>
    /// Вернуть забранное значение, если за это время по каналу не пришло нового (поток применения решил подождать).
    /// false — пришло новое, возвращать нечего.
    /// </summary>
    internal bool PutBack(string ch, T v, long seq)
    {
        lock (gate)
        {
            if (cells.ContainsKey(ch)) return false;
            order.Enqueue(ch);
            cells[ch] = (v, seq);
            return true;
        }
    }

    /// <summary>Забрать значение какого-нибудь канала. false — ячейки пусты.</summary>
    public bool TryTake(out string ch, out T v, out long seq)
    {
        lock (gate)
        {
            while (order.Count > 0)
            {
                ch = order.Dequeue();
                if (!cells.Remove(ch, out var cell)) continue;
                v = cell.V; seq = cell.Seq;
                return true;
            }
        }
        ch = null; v = default; seq = 0;
        return false;
    }
}
