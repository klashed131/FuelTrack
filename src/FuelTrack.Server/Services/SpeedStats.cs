using System.Collections.Concurrent;

namespace FuelTrack.Server.Services;

/// <summary>v0.17.29: how long each screen's answer takes (since the service started), for the Problems page "Speed check".</summary>
public static class SpeedStats
{
    private sealed class Row { public long Count, TotalMs, MaxMs, Slow; public DateTime LastUtc; }
    private static readonly ConcurrentDictionary<string, Row> Rows = new();
    public static readonly DateTime Since = DateTime.UtcNow;

    public static void Add(string path, long ms)
    {
        if (Rows.Count > 600 && !Rows.ContainsKey(path)) return;
        var r = Rows.GetOrAdd(path, _ => new Row());
        lock (r) { r.Count++; r.TotalMs += ms; if (ms > r.MaxMs) r.MaxMs = ms; if (ms > 2000) r.Slow++; r.LastUtc = DateTime.UtcNow; }
    }

    public static object Top(int n = 25) => new
    {
        since = Since,
        rows = Rows.Select(x => { lock (x.Value) return new { path = x.Key, count = x.Value.Count, avgMs = x.Value.Count == 0 ? 0 : x.Value.TotalMs / x.Value.Count, maxMs = x.Value.MaxMs, slow = x.Value.Slow }; })
            .OrderByDescending(x => x.avgMs * Math.Min(x.count, 20)).Take(n).ToList(),
    };

    public static void Clear() => Rows.Clear();
}
