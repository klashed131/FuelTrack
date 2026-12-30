// v0.17.55 (asked by Faraz Moula, 30 Dec 2026): a super user can find, change or delete any record in the system.
// Every change and delete is in the audit log; a delete also keeps a JSON copy of the record on the server (data\backups\deleted).
// (c) 2026 Faraz Moula. All rights reserved.
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Data;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/super/data")]
public class SuperDataController(AppDbContext db, AuditService audit, FileStorage files) : ControllerBase
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Every table of the database (the DbSet properties of the data context whose records have an Id).</summary>
    static readonly Dictionary<string, Type> Tables = typeof(AppDbContext).GetProperties()
        .Where(p => p.PropertyType.IsGenericType && p.PropertyType.GetGenericTypeDefinition() == typeof(DbSet<>) && typeof(Entity).IsAssignableFrom(p.PropertyType.GetGenericArguments()[0]))
        .Select(p => p.PropertyType.GetGenericArguments()[0]).Distinct().ToDictionary(t => t.Name, t => t, StringComparer.OrdinalIgnoreCase);

    static bool Scalar(Type t)
    {
        t = Nullable.GetUnderlyingType(t) ?? t;
        return t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(Guid) || t == typeof(DateTime) || t == typeof(DateOnly) || t == typeof(TimeOnly) || t == typeof(decimal) || t == typeof(byte[]);
    }

    /// <summary>The stored fields of a record type (navigation properties and calculated ones are left out).</summary>
    static List<PropertyInfo> Props(Type t) => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0 && Scalar(p.PropertyType))
        .OrderBy(p => p.Name == "Id" ? 0 : p.DeclaringType == typeof(Entity) ? 2 : 1).ToList();

    Task<object> Call(string method, Type t, params object?[] args) =>
        (Task<object>)GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.MakeGenericMethod(t).Invoke(this, args)!;

    /// <summary>All tables a super user can open, with how many records each has.</summary>
    [HttpGet("tables")]
    public async Task<IActionResult> AllTables(CancellationToken ct)
    {
        if (!User.IsSuper()) return Forbid();
        var list = new List<object>();
        foreach (var (name, t) in Tables.OrderBy(x => x.Key))
            list.Add(new { name, count = await Call(nameof(CountOf), t, ct) });
        return Ok(list);
    }

    async Task<object> CountOf<T>(CancellationToken ct) where T : Entity => await db.Set<T>().CountAsync(ct);

    /// <summary>Records of one table, newest first; q searches every text field (or an exact Id).</summary>
    [HttpGet("{table}")]
    public async Task<IActionResult> List(string table, [FromQuery] string? q, [FromQuery] int skip, CancellationToken ct)
    {
        if (!User.IsSuper()) return Forbid();
        if (!Tables.TryGetValue(table, out var t)) return NotFound(new { message = "No such table." });
        try { return Ok(await Call(nameof(ListOf), t, q, Math.Max(0, skip), ct)); }
        catch (Exception ex) { return BadRequest(new { message = "Could not search this table: " + (ex.InnerException?.Message ?? ex.Message) }); }
    }

    async Task<object> ListOf<T>(string? q, int skip, CancellationToken ct) where T : Entity
    {
        IQueryable<T> query = db.Set<T>().AsNoTracking();
        var props = Props(typeof(T));
        q = q?.Trim();
        if (!string.IsNullOrEmpty(q))
        {
            if (Guid.TryParse(q, out var gid)) query = query.Where(x => x.Id == gid);
            else
            {
                var x = System.Linq.Expressions.Expression.Parameter(typeof(T), "x");
                System.Linq.Expressions.Expression? any = null;
                var contains = typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!;
                foreach (var p in props.Where(p => p.PropertyType == typeof(string)))
                {
                    var prop = System.Linq.Expressions.Expression.Property(x, p);
                    var test = System.Linq.Expressions.Expression.AndAlso(
                        System.Linq.Expressions.Expression.NotEqual(prop, System.Linq.Expressions.Expression.Constant(null, typeof(string))),
                        System.Linq.Expressions.Expression.Call(prop, contains, System.Linq.Expressions.Expression.Constant(q)));
                    any = any is null ? test : System.Linq.Expressions.Expression.OrElse(any, test);
                }
                if (any is null) return new { total = 0, columns = props.Select(p => p.Name).ToList(), rows = new List<object>() };
                query = query.Where(System.Linq.Expressions.Expression.Lambda<Func<T, bool>>(any, x));
            }
        }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(x => x.CreatedUtc).Skip(skip).Take(50).ToListAsync(ct);
        return new { total, columns = props.Select(p => p.Name).ToList(), rows = rows.Select(r => Row(props, r)).ToList() };
    }

    static Dictionary<string, object?> Row(IEnumerable<PropertyInfo> props, object r)
    {
        var d = new Dictionary<string, object?>();
        foreach (var p in props)
        {
            var v = p.GetValue(r);
            d[p.Name] = v switch
            {
                byte[] b => $"({b.Length} bytes)",
                Enum e => e.ToString(),
                DateOnly x => x.ToString("yyyy-MM-dd"),
                TimeOnly x => x.ToString("HH:mm:ss"),
                _ => v,
            };
        }
        return d;
    }

    async Task<object> FindOf<T>(Guid id, bool track, CancellationToken ct) where T : Entity =>
        (track ? await db.Set<T>().FirstOrDefaultAsync(x => x.Id == id, ct) : await db.Set<T>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))!;

    async Task<object> RemoveOf<T>(object e, CancellationToken ct) where T : Entity { db.Set<T>().Remove((T)e); await Task.CompletedTask; return true; }

    /// <summary>One record with the type of every field (for the edit form).</summary>
    [HttpGet("{table}/{id:guid}")]
    public async Task<IActionResult> One(string table, Guid id, CancellationToken ct)
    {
        if (!User.IsSuper()) return Forbid();
        if (!Tables.TryGetValue(table, out var t)) return NotFound();
        var e = await Call(nameof(FindOf), t, id, false, ct);
        if (e is null) return NotFound(new { message = "Record not found." });
        var props = Props(t);
        return Ok(new
        {
            values = Row(props, e),
            fields = props.Select(p =>
            {
                var ty = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
                var nullable = Nullable.GetUnderlyingType(p.PropertyType) is not null || new NullabilityInfoContext().Create(p).WriteState != NullabilityState.NotNull;
                return new
                {
                    name = p.Name, type = ty.IsEnum ? "enum" : ty.Name, nullable, key = p.Name == "Id",
                    options = ty.IsEnum ? Enum.GetNames(ty) : null, editable = p.Name != "Id" && ty != typeof(byte[]),
                };
            }),
        });
    }

    /// <summary>Changes any fields of a record (no checks: the super user decides). Logged with before and after.</summary>
    [HttpPut("{table}/{id:guid}")]
    public async Task<IActionResult> Update(string table, Guid id, [FromBody] Dictionary<string, JsonElement> values, CancellationToken ct)
    {
        if (!User.IsSuper()) return Forbid();
        if (!Tables.TryGetValue(table, out var t)) return NotFound();
        var e = await Call(nameof(FindOf), t, id, true, ct);
        if (e is null) return NotFound(new { message = "Record not found." });
        var props = Props(t).ToDictionary(p => p.Name);
        var changes = new List<string>();
        foreach (var (name, val) in values)
        {
            if (name == "Id" || !props.TryGetValue(name, out var p) || p.PropertyType == typeof(byte[])) continue;
            object? nv;
            try { nv = Convert(val, p.PropertyType); }
            catch (Exception ex) { return BadRequest(new { message = $"{name}: {ex.Message}" }); }
            var old = p.GetValue(e);
            if (Equals(old, nv)) continue;
            p.SetValue(e, nv);
            changes.Add($"{name}: {Short(old)} → {Short(nv)}");
        }
        if (changes.Count == 0) return Ok(new { changed = 0 });
        if (e is Entity ent && !values.ContainsKey(nameof(Entity.UpdatedUtc))) ent.UpdatedUtc = DateTime.UtcNow;
        audit.Log(User.UserId(), "SuperUserEdited", t.Name, id, string.Join("; ", changes));
        try { await db.SaveChangesAsync(ct); }
        catch (Exception ex) { return Conflict(new { message = "Could not save: " + (ex.InnerException?.Message ?? ex.Message) }); }
        return Ok(new { changed = changes.Count });
    }

    public record DeleteReq(string? Confirm);

    /// <summary>Deletes any record after typing DELETE. A JSON copy is kept and the delete is in the audit log.</summary>
    [HttpPost("{table}/{id:guid}/delete")]
    public async Task<IActionResult> Delete(string table, Guid id, DeleteReq r, CancellationToken ct)
    {
        if (!User.IsSuper()) return Forbid();
        if (!string.Equals(r.Confirm?.Trim(), "DELETE", StringComparison.OrdinalIgnoreCase)) return BadRequest(new { message = "Type DELETE to confirm." });
        if (!Tables.TryGetValue(table, out var t)) return NotFound();
        var e = await Call(nameof(FindOf), t, id, true, ct);
        if (e is null) return NotFound(new { message = "Record not found." });
        var copy = JsonSerializer.Serialize(Row(Props(t), e), Json);
        var dir = files.Under("backups", "deleted");
        Directory.CreateDirectory(dir);
        await System.IO.File.WriteAllTextAsync(Path.Combine(dir, $"{t.Name}-{id:N}-{DateTime.UtcNow:yyyyMMddHHmmss}.json"), copy, ct);
        await Call(nameof(RemoveOf), t, e, ct);
        audit.Log(User.UserId(), "SuperUserDeleted", t.Name, id, copy.Length > 3800 ? copy[..3800] : copy);
        try { await db.SaveChangesAsync(ct); }
        catch (Exception ex)
        {
            return Conflict(new { message = "Other records still use this one, so it cannot be deleted on its own. Delete or change those first, or make it inactive. (" + (ex.InnerException?.Message ?? ex.Message) + ")" });
        }
        return Ok(new { deleted = 1 });
    }

    static string Short(object? v) { var s = v?.ToString() ?? "null"; return s.Length > 120 ? s[..120] + "…" : s; }

    static object? Convert(JsonElement v, Type type)
    {
        var under = Nullable.GetUnderlyingType(type);
        var nullable = under is not null || !type.IsValueType;
        var t = under ?? type;
        if (v.ValueKind == JsonValueKind.Null || (v.ValueKind == JsonValueKind.String && v.GetString() == "" && t != typeof(string)))
        {
            if (nullable) return null;
            throw new InvalidOperationException("cannot be empty");
        }
        var s = v.ValueKind == JsonValueKind.String ? v.GetString()! : v.GetRawText();
        if (t == typeof(string)) return v.ValueKind == JsonValueKind.String ? s : v.GetRawText();
        if (t == typeof(Guid)) return Guid.Parse(s);
        if (t == typeof(bool)) return v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : bool.Parse(s);
        if (t.IsEnum) return int.TryParse(s, out var ei) ? Enum.ToObject(t, ei) : Enum.Parse(t, s, true);
        if (t == typeof(DateTime)) return DateTime.SpecifyKind(DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal), DateTimeKind.Utc);
        if (t == typeof(DateOnly)) return DateOnly.Parse(s, CultureInfo.InvariantCulture);
        if (t == typeof(TimeOnly)) return TimeOnly.Parse(s, CultureInfo.InvariantCulture);
        if (t == typeof(int)) return int.Parse(s, CultureInfo.InvariantCulture);
        if (t == typeof(long)) return long.Parse(s, CultureInfo.InvariantCulture);
        if (t == typeof(double)) return double.Parse(s, CultureInfo.InvariantCulture);
        if (t == typeof(float)) return float.Parse(s, CultureInfo.InvariantCulture);
        if (t == typeof(decimal)) return decimal.Parse(s, CultureInfo.InvariantCulture);
        if (t == typeof(short)) return short.Parse(s, CultureInfo.InvariantCulture);
        if (t == typeof(byte)) return byte.Parse(s, CultureInfo.InvariantCulture);
        throw new InvalidOperationException($"type {t.Name} cannot be edited here");
    }
}
