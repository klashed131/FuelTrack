using System.Collections.Concurrent;

namespace FuelTrack.Server.Services;

/// <summary>
/// v0.17.29 (asked 28 Dec 2026, "system is very slow"): scores of the whole team are worked out from every day, trip and job
/// of the period, which takes seconds. The same answer is kept for 2 minutes (30 minutes for a period that has ended),
/// so opening My performance, Drivers, Tarahum AI or the leaderboard one after another does not work it all out again.
/// </summary>
public static class PerfCache
{
    private static readonly ConcurrentDictionary<string, (DateTime until, object value)> Items = new();
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new();

    public static async Task<T> GetAsync<T>(string kind, DateOnly f, DateOnly t, Func<Task<T>> make)
    {
        var key = $"{kind}:{f:yyyyMMdd}:{t:yyyyMMdd}";
        if (Items.TryGetValue(key, out var hit) && hit.until > DateTime.UtcNow) return (T)hit.value;
        var gate = Locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();   // two screens asking at once: the second waits for the first answer instead of doing it again
        try
        {
            if (Items.TryGetValue(key, out hit) && hit.until > DateTime.UtcNow) return (T)hit.value;
            var v = await make();
            var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
            Items[key] = (DateTime.UtcNow.Add(t < today ? TimeSpan.FromMinutes(30) : TimeSpan.FromMinutes(2)), v!);
            if (Items.Count > 300) foreach (var k in Items.Where(x => x.Value.until < DateTime.UtcNow).Select(x => x.Key).ToList()) Items.TryRemove(k, out _);
            return v;
        }
        finally { gate.Release(); }
    }

    public static void Clear() => Items.Clear();
}
