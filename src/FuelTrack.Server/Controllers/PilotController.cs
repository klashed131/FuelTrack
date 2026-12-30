// v0.17.66 (asked by Faraz Moula, 30 Dec 2026): pilot mode for Tarahum Logistics and Tarahum BMS together.
//   The super user switches it on and picks the pilot users. Everything a pilot user does while it is on (and every BMS handover
//   made by a BMS pilot user) is noted; switching it off (typed REMOVE) takes all of it back - added records removed, changed
//   records put back - after a JSON copy of what is removed is saved. Real work by everyone else is never touched.
//   (c) 2026 Faraz Moula. All rights reserved.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Data;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services
{
    public static class PilotState
    {
        public const string KeyOn = "Pilot.On", KeySince = "Pilot.Since", KeyUsers = "Pilot.Users";
        public static volatile bool On;
        public static DateTime? Since;
        public static HashSet<Guid> Users = new();
        private static readonly AsyncLocal<bool> Current = new();
        /// <summary>True while the request being answered belongs to pilot mode.</summary>
        public static bool Active { get => On && Current.Value; set => Current.Value = value; }
        public static readonly JsonSerializerOptions Json = new() { ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles };

        public static async Task LoadAsync(AppDbContext db, CancellationToken ct = default)
        {
            var rows = await db.AppSettings.AsNoTracking().Where(x => x.Key.StartsWith("Pilot.")).ToDictionaryAsync(x => x.Key, x => x.Value, ct);
            On = rows.GetValueOrDefault(KeyOn) == "1";
            Since = DateTime.TryParse(rows.GetValueOrDefault(KeySince), null, System.Globalization.DateTimeStyles.RoundtripKind, out var d) ? d : null;
            Users = (rows.GetValueOrDefault(KeyUsers) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).ToHashSet();
        }
    }
}

namespace FuelTrack.Server.Controllers
{
    [ApiController]
    public class PilotController(AppDbContext db, AuditService audit) : ControllerBase
    {
        async Task Set(string k, string v, CancellationToken ct)
        {
            var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == k, ct);
            if (row is null) db.AppSettings.Add(new AppSetting { Key = k, Value = v }); else row.Value = v;
        }

        async Task<object> StateAsync(Guid? me, CancellationToken ct) => new
        {
            on = PilotState.On, since = PilotState.Since, me = me is Guid g && PilotState.On && PilotState.Users.Contains(g),
            users = PilotState.Users, changes = PilotState.On ? await db.PilotChanges.CountAsync(ct) : 0,
        };

        [HttpGet("api/pilot")]
        [Authorize]
        public async Task<IActionResult> Get(CancellationToken ct) => Ok(await StateAsync(User.UserId(), ct));

        public record OnIn(List<Guid>? Users);

        [HttpPost("api/pilot/on")]
        [Authorize]
        public async Task<IActionResult> TurnOn([FromBody] OnIn r, CancellationToken ct)
        {
            if (!User.IsSuper()) return Forbid();
            var users = (r.Users ?? new()).Distinct().ToList();
            if (!users.Contains(User.UserId())) users.Add(User.UserId());
            PilotState.Active = false;
            await Set(PilotState.KeyUsers, string.Join(",", users), ct);
            if (!PilotState.On) { await Set(PilotState.KeySince, DateTime.UtcNow.ToString("o"), ct); await Set(PilotState.KeyOn, "1", ct); }
            audit.Log(User.UserId(), "PilotOn", "Pilot", null, $"Pilot mode on for {users.Count} user(s)");
            await db.SaveChangesAsync(ct);
            await PilotState.LoadAsync(db, ct);
            return Ok(await StateAsync(User.UserId(), ct));
        }

        public record OffIn(string? Confirm);

        [HttpPost("api/pilot/off")]
        [Authorize]
        public async Task<IActionResult> TurnOff([FromBody] OffIn r, CancellationToken ct)
        {
            if (!User.IsSuper()) return Forbid();
            if (!string.Equals(r.Confirm?.Trim(), "REMOVE", StringComparison.Ordinal)) return BadRequest(new { message = "Type REMOVE to switch pilot mode off and remove the pilot work." });
            var n = await RemoveAsync(User.UserId(), ct);
            return Ok(new { ok = true, removed = n });
        }

        /// <summary>Takes back every pilot change (newest first) and switches pilot mode off.</summary>
        async Task<int> RemoveAsync(Guid? actor, CancellationToken ct)
        {
            PilotState.Active = false;
            var changes = await db.PilotChanges.OrderByDescending(x => x.CreatedUtc).ToListAsync(ct);
            // a copy of everything removed, first
            var dir = Path.Combine(AppContext.BaseDirectory, "data", "backups", "pilot");
            Directory.CreateDirectory(dir);
            var copy = new List<object>();
            var types = typeof(Entity).Assembly.GetTypes().Where(t => typeof(Entity).IsAssignableFrom(t) && !t.IsAbstract).ToDictionary(t => t.FullName ?? t.Name);
            var done = 0;
            foreach (var c in changes)
            {
                if (!types.TryGetValue(c.TypeName, out var type)) continue;
                try
                {
                    var current = await db.FindAsync(type, new object[] { c.EntityId }, ct);
                    if (c.Kind == "Added")
                    {
                        if (current is not null) { copy.Add(new { c.TypeName, c.EntityId, removed = current }); db.Remove(current); done++; }
                    }
                    else if (c.Json is not null && JsonSerializer.Deserialize(c.Json, type, PilotState.Json) is object old)
                    {
                        if (current is null) { db.Add(old); done++; }            // deleted in pilot mode: put back
                        else
                        {
                            foreach (var p in type.GetProperties().Where(p => p.CanRead && p.CanWrite && p.Name != nameof(Entity.Id)
                                         && (p.PropertyType.IsValueType || p.PropertyType == typeof(string) || p.PropertyType == typeof(byte[]))))
                                p.SetValue(current, p.GetValue(old));
                            done++;
                        }
                    }
                    await db.SaveChangesAsync(ct);
                }
                catch (Exception ex)
                {
                    copy.Add(new { c.TypeName, c.EntityId, c.Kind, problem = ex.Message });
                    foreach (var e in db.ChangeTracker.Entries().ToList()) e.State = EntityState.Detached;
                }
            }
            await System.IO.File.WriteAllTextAsync(Path.Combine(dir, $"pilot-removed-{DateTime.UtcNow:yyyyMMdd-HHmmss}.json"), JsonSerializer.Serialize(copy, PilotState.Json), ct);
            db.PilotChanges.RemoveRange(await db.PilotChanges.ToListAsync(ct));
            await Set(PilotState.KeyOn, "0", ct);
            audit.Log(actor, "PilotOff", "Pilot", null, $"Pilot mode off: {done} pilot change(s) taken back");
            await db.SaveChangesAsync(ct);
            await PilotState.LoadAsync(db, ct);
            PerfCache.Clear();
            return done;
        }

        // ---- Tarahum BMS switches pilot mode too (same link key as the ID reading)
        static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s.Trim())));
        async Task<bool> KeyOk(CancellationToken ct)
        {
            var given = Request.Headers["X-Nexus-Key"].ToString();
            var stored = (await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == "Nexus.BmsKeyHash", ct))?.Value;
            return stored is not null && given.Length >= 10 && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(given)), Encoding.ASCII.GetBytes(stored));
        }

        [HttpGet("api/nexus/pilot")]
        [AllowAnonymous]
        public async Task<IActionResult> NexusGet(CancellationToken ct) => await KeyOk(ct) ? Ok(new { on = PilotState.On, since = PilotState.Since }) : Unauthorized();

        [HttpPost("api/nexus/pilot/on")]
        [AllowAnonymous]
        public async Task<IActionResult> NexusOn(CancellationToken ct)
        {
            if (!await KeyOk(ct)) return Unauthorized();
            PilotState.Active = false;
            if (!PilotState.On) { await Set(PilotState.KeySince, DateTime.UtcNow.ToString("o"), ct); await Set(PilotState.KeyOn, "1", ct); audit.Log(null, "PilotOn", "Pilot", null, "Pilot mode switched on from Tarahum BMS"); await db.SaveChangesAsync(ct); await PilotState.LoadAsync(db, ct); }
            return Ok(new { on = true });
        }

        [HttpPost("api/nexus/pilot/off")]
        [AllowAnonymous]
        public async Task<IActionResult> NexusOff([FromBody] OffIn r, CancellationToken ct)
        {
            if (!await KeyOk(ct)) return Unauthorized();
            if (!string.Equals(r.Confirm?.Trim(), "REMOVE", StringComparison.Ordinal)) return BadRequest(new { message = "Type REMOVE." });
            var n = PilotState.On ? await RemoveAsync(null, ct) : 0;
            return Ok(new { ok = true, removed = n });
        }
    }
}
