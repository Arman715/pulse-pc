using System.Diagnostics;

namespace PulsePC.Services;

/// <summary>
/// Общий снимок запущенных процессов: номер, имя, занятая память. Поиск игры и список «что занимает память» спрашивали
/// Windows каждый сам, каждые несколько секунд (разбор Михаила, P-10). Снимок живёт до секунды и не держит процессы открытыми.
/// </summary>
public static class ProcessSnapshot
{
    public readonly record struct Proc(int Id, string Name, long Memory);

    private static readonly object gate = new();
    private static Proc[] last = Array.Empty<Proc>();
    private static DateTime lastAt = DateTime.MinValue;

    /// <summary>Процессы не старше maxAgeMs (по умолчанию 1 с).</summary>
    public static IReadOnlyList<Proc> Get(int maxAgeMs = 1000)
    {
        lock (gate)
        {
            if ((DateTime.UtcNow - lastAt).TotalMilliseconds < maxAgeMs) return last;
            var list = new List<Proc>(400);
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    try { list.Add(new Proc(p.Id, p.ProcessName, p.WorkingSet64)); }
                    catch { }      // процесс успел завершиться
                }
            }
            last = list.ToArray();
            lastAt = DateTime.UtcNow;
            return last;
        }
    }
}
