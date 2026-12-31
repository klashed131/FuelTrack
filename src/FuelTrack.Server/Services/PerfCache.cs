using System.Collections.Concurrent;
using FuelTrack.Server.Controllers;

namespace FuelTrack.Server.Services;

/// <summary>
/// v0.17.29 (asked 28 Dec 2026, "system is very slow"): scores of the whole team are worked out from every day, trip and job
/// of the period, which takes seconds. v0.17.86 (asked 31 Dec 2026, "should be immediate"): the scores of this month and last
/// month are kept ready in the background (worked out again every minute), so Drivers, Helpers, Supervisors, My performance
/// and Tarahum AI open at once. A change (a new item, a place worked out) only marks the scores to be refreshed - the last
/// answer is still shown meanwhile instead of making the screen wait.
/// </summary>
public static class PerfCache
{
    private static readonly ConcurrentDictionary<string, (DateTime until, DateTime made, object value)> Items = new();
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new();
    /// <summary>Periods the background keeps ready (an older answer of these is shown while the new one is made).</summary>
    internal static readonly ConcurrentDictionary<string, byte> Warm = new();

    static string Key(string kind, DateOnly f, DateOnly t) => $"{kind}:{f:yyyyMMdd}:{t:yyyyMMdd}";

    public static async Task<T> GetAsync<T>(string kind, DateOnly f, DateOnly t, Func<Task<T>> make, bool force = false)
    {
        var key = Key(kind, f, t);
        if (!force && Items.TryGetValue(key, out var hit))
        {
            if (hit.until > DateTime.UtcNow) return (T)hit.value;
            if (Warm.ContainsKey(key) && hit.made > DateTime.UtcNow.AddHours(-1)) return (T)hit.value;   // the background brings the new one
        }
        var gate = Locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();   // two screens asking at once: the second waits for the first answer instead of doing it again
        try
        {
            if (!force && Items.TryGetValue(key, out hit) && hit.until > DateTime.UtcNow) return (T)hit.value;
            var v = await make();
            var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
            Items[key] = (DateTime.UtcNow.Add(t < today ? TimeSpan.FromMinutes(30) : TimeSpan.FromMinutes(2)), DateTime.UtcNow, v!);
            if (Items.Count > 300) foreach (var k in Items.Where(x => x.Value.until < DateTime.UtcNow.AddHours(-1)).Select(x => x.Key).ToList()) Items.TryRemove(k, out _);
            return v;
        }
        finally { gate.Release(); }
    }

    /// <summary>Something changed: the scores are refreshed, but the last answer is kept until the new one is ready.</summary>
    public static void Clear()
    {
        foreach (var k in Items.Keys.ToList())
            if (Items.TryGetValue(k, out var v)) Items[k] = (DateTime.MinValue, v.made, v.value);
    }

    /// <summary>v0.17.86: a change made by a person on screen (a rating): the scores are worked out again on the next look.</summary>
    public static void Drop() => Items.Clear();

    /// <summary>Marks a period to be kept ready.</summary>
    internal static void KeepReady(string kind, DateOnly f, DateOnly t) => Warm[Key(kind, f, t)] = 1;
    internal static bool Fresh(string kind, DateOnly f, DateOnly t) => Items.TryGetValue(Key(kind, f, t), out var v) && v.until > DateTime.UtcNow;
}

/// <summary>v0.17.86: works out this month's and last month's scores in the background, every minute.</summary>
public class PerfWarmer(IServiceScopeFactory scopes, ILogger<PerfWarmer> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await Task.Delay(TimeSpan.FromSeconds(45), stop);
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
                var m0 = new DateOnly(today.Year, today.Month, 1);
                var periods = new List<(DateOnly, DateOnly)> { (m0, today), (m0, m0.AddMonths(1).AddDays(-1)), (m0.AddMonths(-1), m0.AddDays(-1)) };
                foreach (var (f, t) in periods)
                {
                    foreach (var kind in new[] { "drivers", "helpers", "supervisors", "department" }) PerfCache.KeepReady(kind, f, t);
                    using var scope = scopes.CreateScope();
                    var sp = scope.ServiceProvider;
                    var ins = ActivatorUtilities.CreateInstance<FleetInsightsController>(sp);
                    var perf = ActivatorUtilities.CreateInstance<PerformanceController>(sp);
                    if (!PerfCache.Fresh("drivers", f, t)) await ins.AllAsync(f, t, stop, force: true);
                    if (!PerfCache.Fresh("helpers", f, t)) await ins.HelpersAsync(f, t, stop, force: true);
                    if (!PerfCache.Fresh("supervisors", f, t)) await perf.SupervisorsAsync(f, t, stop, force: true);
                }
            }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogWarning(ex, "Keeping the scores ready"); }
            await Task.Delay(TimeSpan.FromSeconds(60), stop);
        }
    }
}
