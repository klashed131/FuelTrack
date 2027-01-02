// v0.17.64 (Tarahum Nexus, agreed with Faraz Moula, 30 Dec 2026): Tarahum BMS hands out the donated stock by photo.
//   BMS photographs what a family receives; Tarahum AI finds the exact pieces in the stock (by their collection photos);
//   BMS confirms and the pieces are marked Distributed with the BMS household number, name and distribution number.
//   A cancelled BMS distribution puts its pieces back in stock. Part of a piece's count can be given (20 plates, 6 given).
//   BMS proves who it is with the same link key as the ID reading (header X-Nexus-Key). (c) 2026 Faraz Moula. All rights reserved.
using System.Security.Cryptography;
using System.Text;
using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/nexus/stock")]
public class NexusStockController(AppDbContext db, AiService ai, AuditService audit, FileStorage files) : ControllerBase
{
    static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s.Trim())));

    async Task<bool> KeyOk(CancellationToken ct)
    {
        var given = Request.Headers["X-Nexus-Key"].ToString();
        var stored = (await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == "Nexus.BmsKeyHash", ct))?.Value;
        return stored is not null && given.Length >= 10 && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(given)), Encoding.ASCII.GetBytes(stored));
    }
    IActionResult NoKey() => Unauthorized(new { message = "The Tarahum BMS link key is not valid. Make a new key in Tarahum Logistics → Settings → Tarahum BMS link." });

    static int Avail(FleetItem i) => i.ReceivedCount ?? i.Count;

    async Task<Dictionary<Guid, FleetJob>> JobsAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var l = ids.Distinct().ToList();
        return await db.FleetJobs.IgnoreQueryFilters().AsNoTracking().Where(j => l.Contains(j.Id)).ToDictionaryAsync(j => j.Id, ct);
    }

    /// <summary>The small picture of a piece (its part of the collection photo), or null.</summary>
    async Task<byte[]?> ThumbAsync(FleetItem i)
    {
        if (i.PhotoPath is null) return null;
        try
        {
            var full = files.FullPath(i.PhotoPath);
            if (!System.IO.File.Exists(full)) return null;
            var use = await Thumbnails.ItemImageAsync(full, i.CropBox, true);
            var b = await System.IO.File.ReadAllBytesAsync(use);
            return b.Length <= 1_500_000 ? b : null;
        }
        catch { return null; }
    }

    async Task<object> RowAsync(FleetItem i, FleetJob? j, bool? same = null)
    {
        var t = await ThumbAsync(i);
        return new
        {
            id = i.Id, code = i.Code, i.Category, i.CategoryAr, i.Description, count = Avail(i), condition = i.Condition.ToString(), place = i.StockLocation,
            donor = j?.DonorName, source = j?.Status == FleetJobStatus.StockIn ? "stock-in" : "collection", date = j?.Date.ToString("yyyy-MM-dd"),
            received = i.ReceivedUtc, thumb = t is null ? null : "data:image/jpeg;base64," + Convert.ToBase64String(t), same,
        };
    }

    IQueryable<FleetItem> InStock() => db.FleetItems.AsNoTracking().Where(i => i.StockStatus == "InStock" && (i.ReceivedCount == null || i.ReceivedCount > 0));
    /// <summary>v0.17.67: in stock and not reserved by another tablet.</summary>
    IQueryable<FleetItem> Free(string? me) { var now = DateTime.UtcNow; return InStock().Where(i => i.ReservedUntil == null || i.ReservedUntil < now || i.ReservedFor == me); }

    [HttpGet("ping")]
    public async Task<IActionResult> Ping(CancellationToken ct) => await KeyOk(ct) ? Ok(new { ok = true, inStock = await InStock().CountAsync(ct), aiReady = await ai.VisionReadyAsync(ct) }) : NoKey();

    /// <summary>Browse the stock (when the AI cannot be used, staff pick from these photos).</summary>
    [HttpGet("")]
    public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] string? category, [FromQuery] int skip, CancellationToken ct)
    {
        if (!await KeyOk(ct)) return NoKey();
        var qy = InStock();
        if (!string.IsNullOrWhiteSpace(category)) qy = qy.Where(i => i.Category == category);
        if (!string.IsNullOrWhiteSpace(q)) qy = qy.Where(i => i.Category.Contains(q) || (i.Code ?? "").Contains(q) || (i.Description ?? "").Contains(q) || (i.StockLocation ?? "").Contains(q));
        var items = await qy.OrderByDescending(i => i.ReceivedUtc).Skip(Math.Max(0, skip)).Take(48).ToListAsync(ct);
        var jobs = await JobsAsync(items.Select(i => i.JobId), ct);
        var rows = new List<object>();
        foreach (var i in items) rows.Add(await RowAsync(i, jobs.GetValueOrDefault(i.JobId)));
        var cats = await InStock().GroupBy(i => i.Category).Select(g => new { category = g.Key, count = g.Sum(i => i.ReceivedCount ?? i.Count) }).OrderByDescending(x => x.count).ToListAsync(ct);
        return Ok(new { rows, categories = cats, more = items.Count == 48 });
    }

    public record MatchIn(List<string> Images);

    static byte[] B64(string s) => Convert.FromBase64String(s.Contains(',') ? s[(s.IndexOf(',') + 1)..] : s);
    static HashSet<string> Words(string? s) => (s ?? "").ToLowerInvariant().Split(new[] { ' ', ',', '-', '/', '(', ')', '.' }, StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 2).ToHashSet();
    static bool SameKind(string a, string b)
    {
        a = a.Trim().ToLowerInvariant(); b = b.Trim().ToLowerInvariant();
        if (a == b || a.TrimEnd('s') == b.TrimEnd('s') || a.Contains(b) || b.Contains(a)) return true;
        return Words(a).Overlaps(Words(b));
    }

    /// <summary>The handover photo(s): what is in them, and for each, the pieces in stock that are the same piece (same = true).</summary>
    [HttpPost("match")]
    [RequestSizeLimit(40_000_000)]
    public async Task<IActionResult> Match([FromBody] MatchIn r, CancellationToken ct)
    {
        if (!await KeyOk(ct)) return NoKey();
        if (!await ai.VisionReadyAsync(ct)) return StatusCode(503, new { message = "Tarahum AI is not set up in Tarahum Logistics." });
        List<byte[]> photos;
        try { photos = (r.Images ?? new()).Take(4).Select(B64).Where(b => b.Length > 1000).ToList(); }
        catch { return BadRequest(new { message = "The photo could not be read." }); }
        if (photos.Count == 0) return BadRequest(new { message = "Send at least one photo of the items." });
        var stock = await InStock().ToListAsync(ct);
        var cats = stock.GroupBy(i => i.Category).OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();
        var seen = await ai.SeeHandoverAsync(photos, cats, ct);
        if (seen is null) return StatusCode(503, new { message = AiService.LastGeminiError ?? "Tarahum AI could not look at the photo right now." });

        // the likely pieces for each thing seen: same kind of item, closest description first, newest first (at most 6 each, 18 in all)
        var picked = new List<(int Seen, FleetItem Item)>();
        for (var k = 0; k < seen.Count; k++)
        {
            var w = Words(seen[k].Description);
            foreach (var i in stock.Where(i => SameKind(i.Category, seen[k].Category) && picked.All(p => p.Item.Id != i.Id))
                         .OrderByDescending(i => Words(i.Description).Intersect(w).Count()).ThenByDescending(i => i.ReceivedUtc).Take(6))
                picked.Add((k, i));
        }
        picked = picked.Take(18).ToList();
        var cand = new List<(int Seen, FleetItem Item, byte[] Photo)>();
        foreach (var p in picked) if (await ThumbAsync(p.Item) is byte[] t) cand.Add((p.Seen, p.Item, t));
        var same = cand.Count == 0 ? new HashSet<int>() : await ai.MatchPiecesAsync(photos, cand.Select(c => (c.Photo, $"{c.Item.Category}: {c.Item.Description}")).ToList(), ct) ?? new HashSet<int>();
        var sameIds = cand.Where((c, ix) => same.Contains(ix)).Select(c => c.Item.Id).ToHashSet();

        var jobs = await JobsAsync(picked.Select(p => p.Item.JobId), ct);
        var outItems = new List<object>();
        for (var k = 0; k < seen.Count; k++)
        {
            var rows = new List<object>();
            foreach (var p in picked.Where(p => p.Seen == k).OrderByDescending(p => sameIds.Contains(p.Item.Id)))
                rows.Add(await RowAsync(p.Item, jobs.GetValueOrDefault(p.Item.JobId), sameIds.Contains(p.Item.Id)));
            outItems.Add(new { seen[k].Category, seen[k].Description, seen[k].Count, candidates = rows });
        }
        return Ok(new { items = outItems });
    }

    // ======================================================================================================================
    // v0.17.67 (agreed 30 Dec 2026): the new handover page. Tarahum AI sees the item(s) - the one under the dot, every item in the photo,
    // or clothes on a table - and checks EVERY piece of that kind in the stock by photo. Only two answers: the same piece (in stock),
    // or not in stock after the whole check. No "similar" choices. Values follow the Logistics pricing rules.
    public record ScanIn(List<string> Images, string? Mode, double? DotX, double? DotY, string? Ref, string? Phase = null, string? Section = null);

    async Task<byte[]?> Pic512(FleetItem i)
    {
        if (i.PhotoPath is null) return null;
        try
        {
            var full = files.FullPath(i.PhotoPath);
            if (!System.IO.File.Exists(full)) return null;
            var box = Thumbnails.ParseBox(i.CropBox);
            var target = full + (box is null ? "" : $".c{box[0]}-{box[1]}-{box[2]}-{box[3]}") + ".m512.jpg";
            if (await Thumbnails.MakeAsync(full, target, box, 512) && System.IO.File.Exists(target)) return await System.IO.File.ReadAllBytesAsync(target);
            return await ThumbAsync(i);
        }
        catch { return await ThumbAsync(i); }
    }

    async Task<byte[]> CropAsync(byte[] photo, int[]? box)
    {
        if (box is null || box.Length != 4 || box[2] - box[0] < 30 || box[3] - box[1] < 30) return photo;
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "tarahum-scan"); Directory.CreateDirectory(dir);
            var f = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".jpg"); await System.IO.File.WriteAllBytesAsync(f, photo);
            // a little room around the item
            var b = new[] { Math.Max(0, box[0] - 30), Math.Max(0, box[1] - 30), Math.Min(1000, box[2] + 30), Math.Min(1000, box[3] + 30) };
            var t = f + ".c.jpg";
            var ok = await Thumbnails.MakeAsync(f, t, b, 900);
            var bytes = ok && System.IO.File.Exists(t) ? await System.IO.File.ReadAllBytesAsync(t) : photo;
            try { System.IO.File.Delete(f); System.IO.File.Delete(t); } catch { }
            return bytes;
        }
        catch { return photo; }
    }

    // v0.17.69 speed: the scan is done in two steps so staff see the items at once.
    //   1) scan (phase "see"): one AI look at the photo -> the items are shown straight away as "checking the stock".
    //   2) scan/check for each item, all at the same time -> each card turns "in stock" or "not in stock" as soon as it is done.
    // The old one-step scan (no phase) still works and uses the same checks.
    sealed class ScanState
    {
        public required byte[] Photo; public required List<AiService.SeenItem> Seen; public required List<FleetItem> Stock;
        public required Dictionary<Guid, FleetJob> Jobs; public readonly HashSet<Guid> Taken = new(); public DateTime Until; public string? Section; public string? Ref;
        public readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Task<byte[]?>> Pics = new();
        public readonly System.Collections.Concurrent.ConcurrentDictionary<int, Task<byte[]>> Crops = new();
    }
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ScanState> Scans = new();
    static readonly SemaphoreSlim AiGate = new(4);   // v0.17.73: 4 at a time (8 made Google refuse)

    // v0.17.70 (instant handover): BMS keeps its own copy of the stock list and the piece photos, so it can show
    // "in stock / not in stock" without asking Logistics for every photo. Logistics stays the main record:
    // every handover is still sent here (out) and checked here before it is saved.
    [HttpGet("index")]
    public async Task<IActionResult> Index([FromQuery] string? since, CancellationToken ct)
    {
        if (!await KeyOk(ct)) return NoKey();
        var list = await InStock().ToListAsync(ct);
        var jobs = await JobsAsync(list.Select(i => i.JobId), ct);
        var items = list.Select(i => { var j = jobs.GetValueOrDefault(i.JobId); return new
        {
            id = i.Id, code = i.Code, section = i.Section ?? StockCatalog.Section(i.Category, i.Description), fp = i.Fingerprint, packed = Packed(i), brand = i.Brand, size = i.Size,
            i.Category, i.CategoryAr, i.Description, count = Avail(i), condition = i.Condition.ToString(), place = i.StockLocation, unit = i.Unit,
            low = i.UnitValueLowAed, value1 = FuelTrack.Core.Calc.FleetCalc.ReportValue(i.Condition, 1, i.UnitValueLowAed),
            donor = j?.DonorName, date = j?.Date.ToString("yyyy-MM-dd"), received = i.ReceivedUtc,
            reservedFor = i.ReservedUntil > DateTime.UtcNow ? i.ReservedFor : null,
            photo = i.PhotoPath is null ? null : Hash(i.PhotoPath + "|" + i.CropBox)[..12],
        }; }).ToList();
        return Ok(new { at = DateTime.UtcNow, items });
    }

    [HttpGet("pic/{id:guid}")]
    public async Task<IActionResult> Pic(Guid id, CancellationToken ct)
    {
        if (!await KeyOk(ct)) return NoKey();
        var i = await db.FleetItems.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (i is null) return NotFound();
        var b = await Pic512(i);
        return b is null ? NotFound() : File(b, "image/jpeg");
    }

    [HttpPost("scan")]
    [RequestSizeLimit(40_000_000)]
    public async Task<IActionResult> Scan([FromBody] ScanIn r, CancellationToken ct)
    {
        if (!await KeyOk(ct)) return NoKey();
        if (!await ai.VisionReadyAsync(ct)) return StatusCode(503, new { message = "Tarahum AI is not set up in Tarahum Logistics." });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        List<byte[]> photos;
        try { photos = (r.Images ?? new()).Take(6).Select(B64).Where(b => b.Length > 1000).ToList(); }
        catch { return BadRequest(new { message = "The photo could not be read." }); }
        if (photos.Count == 0) return BadRequest(new { message = "Send at least one photo of the items." });
        var mode = r.Mode is "dot" or "clothes" ? r.Mode : "whole";
        // v0.17.71: only the stock of the handover's own section group (no toys in a furniture handover)
        var section = r.Section is "clothing" or "furniture" or "food" ? r.Section : null;
        var stockQ = Free(r.Ref).AsNoTracking();
        if (section is not null) stockQ = stockQ.Where(i => i.Section == section || i.Section == null);
        var stock = await stockQ.ToListAsync(ct);
        var types = stock.GroupBy(i => i.Category).OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();
        var seen = await ai.SeeItemsAsync(photos, mode, r.DotX, r.DotY, types, ct);
        if (seen is null) return StatusCode(503, new { message = AiService.LastGeminiError ?? "Tarahum AI could not look at the photo right now." });
        var seeSec = Math.Round(sw.Elapsed.TotalSeconds, 1);
        var state = new ScanState { Photo = photos[0], Seen = seen, Stock = stock, Jobs = await JobsAsync(stock.Select(i => i.JobId), ct), Until = DateTime.UtcNow.AddMinutes(20), Section = section, Ref = r.Ref };
        foreach (var k in Scans.Where(x => x.Value.Until < DateTime.UtcNow).Select(x => x.Key).ToList()) Scans.TryRemove(k, out _);
        if (r.Phase == "see")
        {
            var id = Guid.NewGuid().ToString("N"); Scans[id] = state;
            var list = new List<object>();
            for (var n = 0; n < seen.Count; n++)
            {
                var it = seen[n]; var crop = await CropOf(state, n);
                list.Add(new { it.Index, check = n, it.Category, it.CategoryAr, it.Description, it.Brand, it.Size, it.Count, it.Set, it.Electrical, status = "checking",
                    thumb = "data:image/jpeg;base64," + Convert.ToBase64String(crop.Length < 1_500_000 ? crop : photos[0]) });
            }
            return Ok(new { scanId = id, items = list, stockLines = stock.Count, seconds = seeSec });
        }
        var checks = await Task.WhenAll(Enumerable.Range(0, seen.Count).Select(n => CheckOne(state, n, ct)));
        var results = new List<object>();
        for (var n = 0; n < seen.Count; n++) results.Add(await Result(state, n, checks[n]));
        return Ok(new { items = results, stockLines = stock.Count, seconds = Math.Round(sw.Elapsed.TotalSeconds, 1), seeSeconds = seeSec });
    }

    public record CheckIn(string ScanId, int Check);

    [HttpPost("scan/check")]
    public async Task<IActionResult> ScanCheck([FromBody] CheckIn r, CancellationToken ct)
    {
        if (!await KeyOk(ct)) return NoKey();
        if (!Scans.TryGetValue(r.ScanId ?? "", out var state) || r.Check < 0 || r.Check >= state.Seen.Count)
            return NotFound(new { message = "This photo check has expired - take the photo again." });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var c = await CheckOne(state, r.Check, ct);
        var item = await Result(state, r.Check, c);
        return Ok(new { item, seconds = Math.Round(sw.Elapsed.TotalSeconds, 1) });
    }

    Task<byte[]> CropOf(ScanState s, int n) => s.Crops.GetOrAdd(n, _ => CropAsync(s.Photo, s.Seen[n].Box));

    // v0.17.71 (agreed 31 Dec 2026): accurate matching. Clothes are counted, not matched (they arrive packed in boxes and bags).
    // Other items: the stock of the same section and kind is ranked by its fingerprint words, and only the 3 likeliest pieces
    // are compared by photo. "In stock" only when Tarahum AI is sure; "possible" pieces are confirmed by staff with one tap.
    // Single pieces are never matched to packed boxes, bundles or assorted lots.
    public static bool Packed(FleetItem i) => System.Text.RegularExpressions.Regex.IsMatch($"{i.Category} {i.Description} {i.Unit}".ToLowerInvariant(), @"\b(box|boxes|bag of|bags of|bundle|bundles|assorted|mixed|carton|cartons|lot|sack|bale)\b");
    public static bool ClothesKind(string? category, string? description) => StockCatalog.Section(category, description) == "clothing";
    public static List<FleetItem> Likeliest(IEnumerable<FleetItem> stock, string category, string? text, IReadOnlyCollection<string>? types, int take = 3, bool packedToo = false)
    {
        var typeSet = (types ?? Array.Empty<string>()).Select(t => t.Trim().ToLowerInvariant()).ToHashSet();
        return stock.Where(i => (packedToo || !Packed(i)) && (typeSet.Contains(i.Category.Trim().ToLowerInvariant()) || SameKind(i.Category, category)))
            .Select(i => (i, sc: StockCatalog.Score(category, text, i.Category, i.Fingerprint ?? $"{i.Description} {i.Brand} {i.Size}")))
            .OrderByDescending(x => x.sc).ThenByDescending(x => x.i.ReceivedUtc).Take(take).Select(x => x.i).ToList();
    }

    async Task<(List<FleetItem> Cands, HashSet<Guid>? Same, int Checked, HashSet<Guid> Possible, int Kind)> CheckOne(ScanState s, int n, CancellationToken ct)
    {
        var it = s.Seen[n];
        var warehouse = s.Ref?.StartsWith("wh-") == true;   // BMS Warehouse stock-in: packed boxes and clothes are checked too (no duplicates)
        if (!warehouse && (s.Section == "clothing" || ClothesKind(it.Category, it.Description))) return (new(), new(), 0, new(), 0);   // clothes: new to stock, counted
        var text = $"{it.Description} {it.Brand} {it.Size} {it.Marks}";
        var kind = s.Stock.Count(i => (warehouse || !Packed(i)) && (it.StockTypes.Any(t => string.Equals(t.Trim(), i.Category.Trim(), StringComparison.OrdinalIgnoreCase)) || SameKind(i.Category, it.Category)));
        var look = Likeliest(s.Stock, it.Category, text, it.StockTypes, 3, warehouse);
        var crop = await CropOf(s, n);
        var what = $"{it.Category}{(string.IsNullOrWhiteSpace(it.Description) ? "" : " - " + it.Description)}{(string.IsNullOrWhiteSpace(it.Marks) ? "" : " (marks: " + it.Marks + ")")}";
        var batch = new List<(FleetItem Item, byte[] Pic)>();
        foreach (var c in look) if (await s.Pics.GetOrAdd(c.Id, _ => Pic512(c)) is byte[] pic) batch.Add((c, pic));
        if (batch.Count == 0) return (look, new(), 0, new(), kind);
        await AiGate.WaitAsync(ct);
        try
        {
            var cands = batch.Select(x => (x.Pic, $"{x.Item.Code} {x.Item.Category}: {x.Item.Description}")).ToList();
            var res = await ai.SamePieceSureAsync(crop, what, cands, ct);
            // v0.17.73: Google sometimes refuses when many photos are checked at once - try again twice, a little later
            for (var t = 1; res is null && t <= 2; t++) { await Task.Delay(1500 * t, ct); res = await ai.SamePieceSureAsync(crop, what, cands, ct); }
            if (res is null) return (look, null, batch.Count, new(), kind);
            return (look, res.Value.Sure.Select(ix => batch[ix].Item.Id).ToHashSet(), batch.Count, res.Value.Possible.Select(ix => batch[ix].Item.Id).ToHashSet(), kind);
        }
        finally { AiGate.Release(); }
    }

    async Task<object> Result(ScanState s, int n, (List<FleetItem> Cands, HashSet<Guid>? Same, int Checked, HashSet<Guid> Possible, int Kind) c)
    {
        var it = s.Seen[n]; var crop = await CropOf(s, n);
        var failed = c.Same is null;
        var found = new List<(FleetItem Item, int Take)>(); var need = it.Count;
        if (c.Same is not null)
            lock (s.Taken)
                foreach (var p in c.Cands.Where(x => c.Same.Contains(x.Id) && !s.Taken.Contains(x.Id)))
                {
                    if (need <= 0) break;
                    var k = Math.Min(need, Avail(p)); found.Add((p, k)); need -= k; s.Taken.Add(p.Id);
                }
        var cond = ConditionOf(it.Condition, it.Score);
        var clothes = s.Ref?.StartsWith("wh-") != true && (s.Section == "clothing" || ClothesKind(it.Category, it.Description));
        var rows = new List<object>();
        foreach (var f in found)
        {
            var t = await ThumbAsync(f.Item); var j = s.Jobs.GetValueOrDefault(f.Item.JobId);
            rows.Add(new { id = f.Item.Id, code = f.Item.Code, f.Item.Category, f.Item.CategoryAr, f.Item.Description, take = f.Take, available = Avail(f.Item), condition = f.Item.Condition.ToString(),
                donor = j?.DonorName, date = j?.Date.ToString("yyyy-MM-dd"), place = f.Item.StockLocation, unit = f.Item.Unit,
                value = FuelTrack.Core.Calc.FleetCalc.ReportValue(f.Item.Condition, f.Take, f.Item.UnitValueLowAed),
                thumb = t is null ? null : "data:image/jpeg;base64," + Convert.ToBase64String(t) });
        }
        // possible matches (not sure): staff confirm with one tap - never added by themselves
        var maybe = new List<object>();
        if (need > 0)
            foreach (var p in c.Cands.Where(x => c.Possible.Contains(x.Id)))
            {
                var t = await ThumbAsync(p); var j = s.Jobs.GetValueOrDefault(p.JobId);
                maybe.Add(new { id = p.Id, code = p.Code, p.Category, p.CategoryAr, p.Description, take = Math.Min(need, Avail(p)), available = Avail(p), condition = p.Condition.ToString(),
                    donor = j?.DonorName, date = j?.Date.ToString("yyyy-MM-dd"), place = p.StockLocation, unit = p.Unit,
                    value = FuelTrack.Core.Calc.FleetCalc.ReportValue(p.Condition, Math.Min(need, Avail(p)), p.UnitValueLowAed),
                    thumb = t is null ? null : "data:image/jpeg;base64," + Convert.ToBase64String(t) });
            }
        // a new item: the fair price list (AI only chooses type and condition; the value is capped); electrical items count 0 until tested
        var unit = StockCatalog.FairUnit(it.Category, it.Description, cond, it.LowAed);
        var newValue = need > 0 ? FuelTrack.Core.Calc.FleetCalc.ReportValue(cond, need, unit) : 0m;   // v0.17.72: electrical items have their fair value too (marked not tested)
        return new
        {
            it.Index, check = n, it.Category, it.CategoryAr, it.Description, it.Brand, it.Size, it.Count, it.Set, it.Electrical, it.Box, condition = cond.ToString(), score = it.Score,
            unitLowAed = unit, unitHighAed = unit is null ? null : (decimal?)Math.Round(unit.Value * 1.5m), clothes,
            section = StockCatalog.Section(it.Category, it.Description),
            status = failed ? "unchecked" : need <= 0 ? "in" : maybe.Count > 0 ? "possible" : found.Count > 0 ? "partial" : "new",
            err = failed ? "Tarahum AI could not compare the photos: " + (AiService.LastGeminiError ?? "no answer from Google") : null,
            missing = Math.Max(0, need), checkedCount = c.Checked, sameKindInStock = c.Kind,
            pieces = rows, possible = maybe, newValue,
            thumb = "data:image/jpeg;base64," + Convert.ToBase64String(crop.Length < 1_500_000 ? crop : s.Photo),
        };
    }

    public static ItemCondition ConditionOf(string? said, int? score) => (said ?? "").Trim().ToLowerInvariant() switch
    {
        "new" => ItemCondition.New, "excellent" => ItemCondition.Excellent, "good" => ItemCondition.Good, "fair" => ItemCondition.Fair,
        _ => score switch { null => ItemCondition.Good, >= 90 => ItemCondition.New, >= 78 => ItemCondition.Excellent, >= 55 => ItemCondition.Good, _ => ItemCondition.Fair },
    };

    public record ReserveIn(string Ref, List<Guid>? Ids, bool Release = false, int Minutes = 45);

    /// <summary>v0.17.67: a piece ticked on a tablet is kept for that handover (45 minutes) so no other tablet takes it.</summary>
    [HttpPost("reserve")]
    public async Task<IActionResult> Reserve([FromBody] ReserveIn r, CancellationToken ct)
    {
        if (!await KeyOk(ct)) return NoKey();
        if (string.IsNullOrWhiteSpace(r.Ref)) return BadRequest(new { message = "Missing handover reference." });
        var now = DateTime.UtcNow;
        var mine = await db.FleetItems.Where(i => i.ReservedFor == r.Ref).ToListAsync(ct);
        foreach (var i in mine) { i.ReservedFor = null; i.ReservedUntil = null; }
        var taken = new List<string>();
        if (!r.Release && r.Ids is { Count: > 0 })
        {
            var ids = r.Ids.Distinct().ToList();
            foreach (var i in await db.FleetItems.Where(i => ids.Contains(i.Id)).ToListAsync(ct))
            {
                if (i.StockStatus != "InStock") { taken.Add($"{i.Category}: already {i.StockStatus?.ToLowerInvariant()}"); continue; }
                if (i.ReservedUntil > now && i.ReservedFor != r.Ref) { taken.Add($"{i.Category}: being handed over on another tablet"); continue; }
                i.ReservedFor = r.Ref; i.ReservedUntil = now.AddMinutes(Math.Clamp(r.Minutes, 5, 240));
            }
        }
        await db.SaveChangesAsync(ct);
        return Ok(new { ok = taken.Count == 0, problems = taken });
    }

    /// <summary>v0.17.67: what Tarahum Logistics recorded for BMS distributions (for the BMS record and the daily match report).</summary>
    [HttpGet("given")]
    public async Task<IActionResult> Given([FromQuery] string ids, CancellationToken ct)
    {
        if (!await KeyOk(ct)) return NoKey();
        var list = (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => int.TryParse(x, out var n) ? n : 0).Where(n => n > 0).Take(500).ToList();
        var items = await db.FleetItems.AsNoTracking().Where(i => i.BmsSubmissionId != null && list.Contains(i.BmsSubmissionId.Value)).ToListAsync(ct);
        var jobs = await JobsAsync(items.Select(i => i.JobId), ct);
        var detail = list.Count == 1;
        var rows = new List<object>();
        foreach (var i in items)
        {
            var t = detail ? await ThumbAsync(i) : null; var j = jobs.GetValueOrDefault(i.JobId);
            rows.Add(new { submission = i.BmsSubmissionId, id = i.Id, code = i.Code, i.Category, i.Description, count = Avail(i), condition = i.Condition.ToString(), unit = i.Unit,
                donor = j?.DonorName, collected = j?.Date.ToString("yyyy-MM-dd"), notCheckedIn = i.ReceiveNote == FoundAtHandover,
                value = FuelTrack.Core.Calc.FleetCalc.ReportValue(i.Condition, Avail(i), i.UnitValueLowAed), thumb = t is null ? null : "data:image/jpeg;base64," + Convert.ToBase64String(t) });
        }
        return Ok(new { rows });
    }

    /// <summary>v0.17.67: BMS sends its daily match report (BMS distributions vs what Logistics recorded) - shown in Received vs donated.</summary>
    [HttpPost("report")]
    public async Task<IActionResult> Report([FromBody] System.Text.Json.JsonElement body, CancellationToken ct)
    {
        if (!await KeyOk(ct)) return NoKey();
        var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == "Nexus.MatchReport", ct);
        var v = body.GetRawText(); if (v.Length > 200_000) v = v[..200_000];
        if (row is null) db.AppSettings.Add(new AppSetting { Key = "Nexus.MatchReport", Value = v }); else row.Value = v;
        await db.SaveChangesAsync(ct);
        return Ok(new { ok = true });
    }

    public record Pick(Guid Id, int Count);
    /// <summary>v0.17.65 (agreed 30 Dec 2026): an item handed out that was never checked in (the bed frame, clothes, food...):
    /// it is recorded as received AND given out at once, from the handover photo, and flagged for the warehouse.</summary>
    public record NewItem(Guid Ref, string Category, string? Description, int Count, string? Photo, string? Brand = null, string? Size = null, decimal? UnitLowAed = null, decimal? UnitHighAed = null,
        int? Score = null, bool Electrical = false, string? Unit = null, string? CategoryAr = null, string? Condition = null, string? Set = null);
    public record OutIn(int SubmissionId, string? HouseholdNo, string? HouseholdName, string? Category, List<Pick>? Picks, List<NewItem>? NewItems = null);
    public const string FoundAtHandover = "Found at handover – not checked in at receiving";

    /// <summary>BMS saved a distribution: its pieces leave the stock (part of a count becomes its own item).</summary>
    [HttpPost("out")]
    public async Task<IActionResult> Out([FromBody] OutIn r, CancellationToken ct)
    {
        if (!await KeyOk(ct)) return NoKey();
        var picksIn = r.Picks ?? new(); var newIn = r.NewItems ?? new();
        if (r.SubmissionId <= 0 || picksIn.Count + newIn.Count == 0) return BadRequest(new { message = "Nothing to give out." });
        if (await db.FleetItems.AnyAsync(i => i.BmsSubmissionId == r.SubmissionId, ct)) return Ok(new { ok = true, already = true });
        var ids = picksIn.Select(p => p.Id).ToList();
        var items = await db.FleetItems.Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var problems = new List<string>();
        var to = $"BMS household {r.HouseholdNo} – {r.HouseholdName}".Trim();
        var now = DateTime.UtcNow;
        foreach (var p in picksIn)
        {
            if (!items.TryGetValue(p.Id, out var i)) { problems.Add($"{p.Id}: not found"); continue; }
            if (i.StockStatus != "InStock") { problems.Add($"{i.Category}: already {i.StockStatus?.ToLowerInvariant() ?? "not in stock"} ({i.StockOutTo})"); continue; }
            var have = Avail(i);
            var n = Math.Clamp(p.Count, 1, Math.Max(1, have));
            if (p.Count > have) problems.Add($"{i.Category}: {p.Count} asked, only {have} in stock - {have} given");
            var given = i;
            if (n < have)
            {
                // part of the count: the given part becomes its own item, the rest stays in stock (collection totals unchanged)
                given = new FleetItem();
                foreach (var pr in typeof(FleetItem).GetProperties().Where(x => x.CanWrite && x.CanRead)) pr.SetValue(given, pr.GetValue(i));
                given.Id = Guid.NewGuid(); given.CreatedUtc = now; given.SplitFromId = i.Id; given.Count = n; given.ReceivedCount = n; given.AiCount = null;
                i.Count = Math.Max(0, i.Count - n); i.ReceivedCount = have - n; i.UpdatedUtc = now;
                db.FleetItems.Add(given);
            }
            given.StockStatus = "Distributed"; given.StockOutUtc = now; given.StockOutTo = to.Length > 400 ? to[..400] : to;
            given.StockOutNote = $"Tarahum BMS distribution #{r.SubmissionId}{(string.IsNullOrWhiteSpace(r.Category) ? "" : " (" + r.Category + ")")}";
            given.BmsSubmissionId = r.SubmissionId; given.BmsHouseholdNo = r.HouseholdNo; given.BmsHouseholdName = r.HouseholdName; given.UpdatedUtc = now;
            given.ReservedFor = null; given.ReservedUntil = null; i.ReservedFor = null; i.ReservedUntil = null;
        }
        if (newIn.Count > 0)
        {
            var job = new FleetJob { Date = DateOnly.FromDateTime(now.AddHours(4)), DonorName = "Found at handover (BMS #" + r.SubmissionId + ")", Status = FleetJobStatus.StockIn,
                Notes = FoundAtHandover, Items = string.Join(", ", newIn.Select(x => $"{x.Count} × {x.Category}")) };
            db.FleetJobs.Add(job);
            foreach (var x in newIn)
            {
                string? rel = null;
                if (!string.IsNullOrWhiteSpace(x.Photo))
                    try { using var ms = new MemoryStream(B64(x.Photo)); if (ms.Length > 1000) rel = (await files.SaveAsync("fleet", Guid.NewGuid(), ms)).path; } catch { }
                var n = Math.Clamp(x.Count, 1, 100000);
                var clothes = ClothesKind(x.Category, x.Description);
                db.FleetItems.Add(new FleetItem
                {
                    JobId = job.Id, PhotoPath = rel, PhotoId = Guid.NewGuid(), Category = (x.Category ?? "Item").Trim(), CategoryAr = x.CategoryAr?.Trim(), Description = x.Description?.Trim(), Count = n,
                    Condition = ConditionOf(x.Condition, x.Score), AiScore = x.Score, AddedSource = "Handover", AddedBy = "Tarahum BMS", Brand = x.Brand, Size = x.Size, Unit = x.Unit,
                    UnitValueLowAed = x.UnitLowAed, UnitValueHighAed = x.UnitHighAed, IsElectrical = x.Electrical, WorkingStatus = x.Electrical ? "NotTested" : null,
                    Confirmed = true, ReceiveStatus = "Received", ReceivedCount = n, ReceivedUtc = now, ReceiveNote = FoundAtHandover,
                    StockStatus = "Distributed", StockOutUtc = now, StockOutTo = to.Length > 400 ? to[..400] : to,
                    StockOutNote = $"Tarahum BMS distribution #{r.SubmissionId}{(string.IsNullOrWhiteSpace(r.Category) ? "" : " (" + r.Category + ")")}",
                    BmsSubmissionId = r.SubmissionId, BmsHouseholdNo = r.HouseholdNo, BmsHouseholdName = r.HouseholdName,
                });
            }
            // v0.17.71: clothes handed out come from the packed clothing boxes/bags - the oldest one of the same kind is drawn down,
            // so the same clothes are not counted twice (one box or bag = 25 garments)
            foreach (var x in newIn.Where(x => ClothesKind(x.Category, x.Description)))
                await DrawClothesAsync(Math.Clamp(x.Count, 1, 100000), x.Category, x.Description, r.SubmissionId, now, ct);
            // the warehouse is told: these were never checked in when they arrived
            var rules = await new SettingsService(db).GetAsync();
            foreach (var who in new[] { rules.WarehouseReceiverId, rules.WarehouseBackupId }.OfType<Guid>().Distinct())
                audit.Notify(who, null, $"Not checked in: {newIn.Count} item(s) handed out by BMS", $"BMS distribution #{r.SubmissionId} gave out {string.Join(", ", newIn.Select(x => $"{x.Count} × {x.Category}"))} that were never received in the warehouse. Check how they arrived.", "#/fleet?t=warehouse&v=out");
        }
        audit.Log(null, "BmsStockOut", nameof(FleetItem), null, $"BMS distribution #{r.SubmissionId} to household {r.HouseholdNo}: {picksIn.Count} piece(s), {newIn.Count} not checked in before{(problems.Count > 0 ? " - " + string.Join("; ", problems) : "")}");
        await db.SaveChangesAsync(ct);
        PerfCache.Clear();
        return Ok(new { ok = true, problems });
    }

    public const int GarmentsPerBox = 25;
    static string ClothesGroup(string? category, string? description)
    {
        var t = $"{category} {description}".ToLowerInvariant();
        if (System.Text.RegularExpressions.Regex.IsMatch(t, @"shoe|sneaker|sandal|slipper|boot|heel|footwear")) return "shoes";
        if (System.Text.RegularExpressions.Regex.IsMatch(t, @"toy|doll|game|puzzle|lego|teddy|plush")) return "toys";
        if (System.Text.RegularExpressions.Regex.IsMatch(t, @"stationer|notebook|pen|pencil|book")) return "stationery";
        if (System.Text.RegularExpressions.Regex.IsMatch(t, @"handbag|backpack|school bag|wallet|purse|belt|jewel|watch|accessor|perfume")) return "accessories";
        if (System.Text.RegularExpressions.Regex.IsMatch(t, @"towel|bedding|sheet|duvet|blanket|quilt|pillow|curtain|linen")) return "textiles";
        return "clothes";
    }
    async Task DrawClothesAsync(int garments, string? category, string? description, int submissionId, DateTime now, CancellationToken ct)
    {
        var group = ClothesGroup(category, description);
        var boxes = (await db.FleetItems.Where(i => i.StockStatus == "InStock" && i.Section == "clothing" && (i.ReceivedCount == null || i.ReceivedCount > 0)).OrderBy(i => i.ReceivedUtc).ToListAsync(ct))
            .Where(i => StockCatalog.PackedClothing(i.Category, i.Description, i.Unit)).ToList();
        var same = boxes.Where(b => ClothesGroup(b.Category, b.Description) == group).ToList();
        var use = same.Count > 0 ? same : group == "clothes" ? boxes.Where(b => ClothesGroup(b.Category, b.Description) == "clothes").ToList() : same;
        foreach (var b in use)
        {
            if (garments <= 0) break;
            var room = Avail(b) * GarmentsPerBox - (b.DrawnPieces ?? 0);
            var take = Math.Min(garments, Math.Max(0, room)); if (take <= 0) continue;
            garments -= take; b.DrawnPieces = (b.DrawnPieces ?? 0) + take; b.UpdatedUtc = now;
            var full = b.DrawnPieces.Value / GarmentsPerBox;
            if (full <= 0) continue;
            // whole boxes emptied: they leave the stock as given out (their garments were recorded one by one)
            var have = Avail(b); b.DrawnPieces -= full * GarmentsPerBox;
            if (full >= have) { b.StockStatus = "Distributed"; b.StockOutUtc = now; b.StockOutTo = "Opened for BMS handovers"; b.StockOutNote = $"Garments handed out one by one (last: BMS #{submissionId})"; b.DrawnPieces = 0; continue; }
            var gone = new FleetItem();
            foreach (var pr in typeof(FleetItem).GetProperties().Where(x => x.CanWrite && x.CanRead)) pr.SetValue(gone, pr.GetValue(b));
            gone.Id = Guid.NewGuid(); gone.CreatedUtc = now; gone.SplitFromId = b.Id; gone.Count = full; gone.ReceivedCount = full; gone.AiCount = null; gone.Code = null; gone.DrawnPieces = 0;
            gone.StockStatus = "Distributed"; gone.StockOutUtc = now; gone.StockOutTo = "Opened for BMS handovers"; gone.StockOutNote = $"Garments handed out one by one (last: BMS #{submissionId})";
            b.Count = Math.Max(0, b.Count - full); b.ReceivedCount = have - full;
            db.FleetItems.Add(gone);
        }
    }

    // ======================================================================================================================
    // v0.17.71 (agreed 31 Dec 2026): the BMS Warehouse stock-in tab. Assigned staff walk the warehouse with a live camera;
    // each item is checked against the stock and anything not in it is added straight away (no approval), recorded as
    // source Warehouse with the staff name and time. It counts in the staff member's performance.
    public record WhItem(string Category, string? CategoryAr, string? Description, string? Brand, string? Size, int Count, string? Condition, int? Score,
        decimal? UnitLowAed, bool Electrical = false, string? Photo = null, string? Set = null, string? Ref = null);
    public record WhAddIn(string Staff, string? StaffUser, List<WhItem> Items, string? Place = null, string? Source = null);

    [HttpPost("warehouse-add")]
    [RequestSizeLimit(60_000_000)]
    public async Task<IActionResult> WarehouseAdd([FromBody] WhAddIn r, CancellationToken ct)
    {
        if (!await KeyOk(ct)) return NoKey();
        var staff = (r.Staff ?? "").Trim(); if (staff.Length == 0) return BadRequest(new { message = "Staff name missing." });
        if (staff.Length > 100) staff = staff[..100];
        var list = (r.Items ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.Category)).Take(60).ToList();
        if (list.Count == 0) return BadRequest(new { message = "Nothing to add." });
        // the same item sent twice (tablet retried): not added again
        var refs = list.Select(x => x.Ref).OfType<string>().ToList();
        var done = refs.Count == 0 ? new HashSet<string>() : (await db.FleetItems.AsNoTracking().Where(i => (i.AddedSource == "Warehouse" || i.AddedSource == "Handover") && i.ReceiveNote != null && refs.Contains(i.ReceiveNote)).Select(i => i.ReceiveNote!).ToListAsync(ct)).ToHashSet();
        var now = DateTime.UtcNow;
        // v0.17.72 (asked 31 Dec 2026): a piece seen at a BMS handover that is not in the stock is added to the stock at once
        // (source Handover) - it stays in the stock even when it is not given to that family
        var handover = r.Source == "Handover";
        var job = new FleetJob { Date = DateOnly.FromDateTime(now.AddHours(4)), DonorName = handover ? $"Found at handover – {staff}" : $"Warehouse stock-in – {staff}", Status = FleetJobStatus.StockIn,
            Notes = handover ? "Seen at a Tarahum BMS handover, not in the stock before" : "Added in Tarahum BMS → Warehouse stock-in", Items = string.Join(", ", list.Select(x => $"{x.Count} × {x.Category}")) };
        var added = new List<FleetItem>();
        foreach (var x in list)
        {
            if (x.Ref is not null && done.Contains(x.Ref)) continue;
            string? rel = null;
            if (!string.IsNullOrWhiteSpace(x.Photo))
                try { using var ms = new MemoryStream(B64(x.Photo)); if (ms.Length > 1000) rel = (await files.SaveAsync("fleet", Guid.NewGuid(), ms)).path; } catch { }
            var n = Math.Clamp(x.Count, 1, 100000); var cond = ConditionOf(x.Condition, x.Score);
            var i = new FleetItem
            {
                JobId = job.Id, PhotoPath = rel, PhotoId = Guid.NewGuid(), Category = x.Category.Trim(), CategoryAr = x.CategoryAr?.Trim(), Description = x.Description?.Trim(),
                Brand = x.Brand, Size = x.Size, Count = n, Condition = cond, AiScore = x.Score, IsElectrical = x.Electrical, WorkingStatus = x.Electrical ? "NotTested" : null,
                UnitValueLowAed = StockCatalog.FairUnit(x.Category, x.Description, cond, x.UnitLowAed), Confirmed = true,
                ReceiveStatus = "Received", ReceivedCount = n, ReceivedUtc = now, ReceiveNote = x.Ref, StockStatus = "InStock", StockLocation = r.Place,
                AddedSource = handover ? "Handover" : "Warehouse", AddedBy = staff,
            };
            if (i.UnitValueLowAed is decimal lo) i.UnitValueHighAed = Math.Round(lo * 1.5m);
            added.Add(i);
        }
        if (added.Count == 0) return Ok(new { ok = true, added = Array.Empty<object>() });
        db.FleetJobs.Add(job); db.FleetItems.AddRange(added);
        audit.Log(null, "WarehouseStockIn", nameof(FleetItem), null, $"{staff} added {added.Sum(i => i.Count)} item(s) in BMS Warehouse stock-in");
        await db.SaveChangesAsync(ct);
        PerfCache.Clear();
        return Ok(new { ok = true, added = added.Select(i => new { id = i.Id, code = i.Code, i.Category, i.CategoryAr, count = i.Count, condition = i.Condition.ToString(),
            value = FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed), section = i.Section, @ref = i.ReceiveNote }) });
    }

    /// <summary>v0.17.88: the key BMS uses to check that a person came through Tarahum Nexus (asked with the BMS link key).</summary>
    [HttpGet("sso-key")]
    public async Task<IActionResult> SsoKey(CancellationToken ct) =>
        await KeyOk(ct) ? Ok(new { key = await NexusAccess.SecretAsync(db, NexusAccess.SsoKeySetting, ct) }) : NoKey();

    // ------------------------------------------------------------------ v0.17.85 warehouse staff counted in performance
    public record WhStaff(string Name, string? User);
    public record WhTally(string Name, string? User, DateOnly Date, int CheckedLines, int CheckedPieces, int AddedLines, int AddedPieces);
    public record WhSyncIn(List<WhStaff>? Staff, List<WhTally>? Tallies);

    static string Norm(string? s) => System.Text.RegularExpressions.Regex.Replace((s ?? "").ToLowerInvariant(), "[^a-z0-9\u0600-\u06ff]+", " ").Trim();

    /// <summary>The Logistics employee a BMS staff member is: linked by the office, else the same name (all name words found).</summary>
    public static async Task<Guid?> EmployeeOfAsync(AppDbContext db, string name, string? user, List<Employee>? emps, CancellationToken ct)
    {
        var links = await LinksAsync(db, ct);
        if (links.TryGetValue(Norm(name), out var id)) return id;
        emps ??= await db.Employees.AsNoTracking().Where(e => e.IsActive).ToListAsync(ct);
        var n = Norm(name);
        var exact = emps.Where(e => Norm(e.FullName) == n).ToList();
        if (exact.Count == 1) return exact[0].Id;
        var words = n.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 1).ToList();
        if (words.Count == 0) return null;
        var hit = emps.Where(e => { var ew = Norm(e.FullName).Split(' ').ToHashSet(); return words.All(ew.Contains); }).ToList();
        if (hit.Count == 1) return hit[0].Id;
        if (!string.IsNullOrWhiteSpace(user))
        {
            var u = Norm(user);
            var byUser = emps.Where(e => Norm(e.Email?.Split('@')[0]) == u || Norm(e.EmployeeNo) == u).ToList();
            if (byUser.Count == 1) return byUser[0].Id;
        }
        return null;
    }

    public const string LinksKey = "Warehouse.Links", StaffKey = "Warehouse.BmsStaff";
    public static async Task<Dictionary<string, Guid>> LinksAsync(AppDbContext db, CancellationToken ct)
    {
        var v = (await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == LinksKey, ct))?.Value;
        try { return string.IsNullOrEmpty(v) ? new() : System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Guid>>(v) ?? new(); } catch { return new(); }
    }

    /// <summary>BMS sends its warehouse staff and what each checked and added per day. Each staff member gets the
    /// "Warehouse stock-in" job role automatically (and loses it when taken off in BMS), so whoever is chosen is counted.</summary>
    [HttpPost("warehouse-sync")]
    public async Task<IActionResult> WarehouseSync([FromBody] WhSyncIn r, CancellationToken ct)
    {
        if (!await KeyOk(ct)) return NoKey();
        var emps = await db.Employees.AsNoTracking().Where(e => e.IsActive).ToListAsync(ct);
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
        var unlinked = new List<string>();
        foreach (var t in (r.Tallies ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.Name)).Take(2000))
        {
            var name = t.Name.Trim(); if (name.Length > 100) name = name[..100];
            var row = await db.WarehouseTallies.FirstOrDefaultAsync(x => x.StaffName == name && x.Date == t.Date, ct);
            if (row is null) db.WarehouseTallies.Add(row = new WarehouseTally { StaffName = name, Date = t.Date });
            row.StaffUser = t.User; row.CheckedLines = Math.Max(0, t.CheckedLines); row.CheckedPieces = Math.Max(0, t.CheckedPieces);
            row.AddedLines = Math.Max(0, t.AddedLines); row.AddedPieces = Math.Max(0, t.AddedPieces); row.UpdatedUtc = DateTime.UtcNow;
            row.EmployeeId = await EmployeeOfAsync(db, name, t.User, emps, ct);
        }
        if (r.Staff is not null)
        {
            var role = await new WorkService(db).SeedWarehouseAsync(ct);
            var json = System.Text.Json.JsonSerializer.Serialize(r.Staff.Select(x => new { name = x.Name, user = x.User }));
            var srow = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == StaffKey, ct);
            if (srow is null) db.AppSettings.Add(new AppSetting { Key = StaffKey, Value = json }); else srow.Value = json;
            var want = new HashSet<Guid>();
            foreach (var st in r.Staff) { if (await EmployeeOfAsync(db, st.Name, st.User, emps, ct) is Guid id) want.Add(id); else unlinked.Add(st.Name); }
            var auto = await db.JobAssignments.Where(a => a.JobRoleId == role.Id && a.Note == AutoNote && (a.To == null || a.To >= today)).ToListAsync(ct);
            foreach (var a in auto.Where(a => !want.Contains(a.EmployeeId)))
            { if (a.From == today) db.JobAssignments.Remove(a); else a.To = today.AddDays(-1); }
            var any = await db.JobAssignments.Where(a => a.JobRoleId == role.Id && (a.To == null || a.To >= today)).Select(a => a.EmployeeId).ToListAsync(ct);
            await db.SaveChangesAsync(ct);   // the tallies above are linked first
            foreach (var id in want.Where(id => !any.Contains(id)))
            {
                // counted from his first stock-in work (December onwards), or from today for someone new
                var first = (await db.WarehouseTallies.Where(x => x.EmployeeId == id && x.CheckedPieces + x.AddedPieces > 0).Select(x => x.Date).ToListAsync(ct)).Select(x => (DateOnly?)x).DefaultIfEmpty().Min();
                db.JobAssignments.Add(new JobAssignment { EmployeeId = id, JobRoleId = role.Id, SharePct = 100, From = first is DateOnly fd && fd < today ? fd : today, Note = AutoNote });
            }
        }
        await db.SaveChangesAsync(ct);
        PerfCache.Clear();
        return Ok(new { ok = true, unlinked });
    }
    public const string AutoNote = "Warehouse staff in Tarahum BMS";

    public record UndoIn(List<Guid> Ids);
    /// <summary>v0.17.72: the handover photo was deleted in BMS - pieces it added to the stock today (and not given out) are taken off again.</summary>
    [HttpPost("warehouse-undo")]
    public async Task<IActionResult> WarehouseUndo([FromBody] UndoIn r, CancellationToken ct)
    {
        if (!await KeyOk(ct)) return NoKey();
        var ids = (r.Ids ?? new()).Take(60).ToList(); var since = DateTime.UtcNow.AddHours(-24);
        var items = await db.FleetItems.Where(i => ids.Contains(i.Id) && (i.AddedSource == "Handover" || i.AddedSource == "Warehouse") && i.StockStatus == "InStock" && i.CreatedUtc >= since && i.BmsSubmissionId == null).ToListAsync(ct);
        db.FleetItems.RemoveRange(items);
        if (items.Count > 0) audit.Log(null, "HandoverStockUndo", nameof(FleetItem), null, $"{items.Count} piece(s) taken off in Tarahum BMS (handover photo deleted or warehouse capture removed)");
        await db.SaveChangesAsync(ct);
        return Ok(new { ok = true, removed = items.Count });
    }

    /// <summary>Warehouse stock-in by staff (items added, pieces, value) for a period - BMS Reports and the Logistics stock page.</summary>
    [HttpGet("warehouse-perf")]
    public async Task<IActionResult> WarehousePerf([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct)
    {
        if (!await KeyOk(ct)) return NoKey();
        return Ok(await WarehousePerfAsync(db, from, to, ct));
    }
    public static async Task<object> WarehousePerfAsync(AppDbContext db, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var f = (from ?? DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4)).AddDays(-30)).ToDateTime(TimeOnly.MinValue).AddHours(-4);
        var t = (to ?? DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4))).ToDateTime(TimeOnly.MaxValue).AddHours(-4);
        var items = await db.FleetItems.AsNoTracking().Where(i => i.AddedSource == "Warehouse" && i.ReceivedUtc >= f && i.ReceivedUtc <= t && i.SplitFromId == null).ToListAsync(ct);
        // v0.17.85: with what BMS reports each staff member checked (already in stock) and the Logistics employee they are
        var fd = DateOnly.FromDateTime(f.AddHours(4)); var tdd = DateOnly.FromDateTime(t.AddHours(4));
        var tallies = await db.WarehouseTallies.AsNoTracking().Where(x => x.Date >= fd && x.Date <= tdd).ToListAsync(ct);
        var names = await db.Employees.AsNoTracking().Select(e => new { e.Id, e.FullName }).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        var staff = items.Select(i => i.AddedBy ?? "—").Concat(tallies.Select(x => x.StaffName)).Distinct().ToList();
        var rows = staff.Select(n =>
        {
            var g = items.Where(i => (i.AddedBy ?? "—") == n).ToList(); var tl = tallies.Where(x => x.StaffName == n).ToList();
            var emp = tl.Select(x => x.EmployeeId).FirstOrDefault(x => x != null);
            return new
            {
                staff = n, employee = emp is Guid eid ? names.GetValueOrDefault(eid) : null, lines = g.Count, pieces = g.Sum(i => i.Count),
                checkedPieces = tl.Sum(x => x.CheckedPieces), addedPieces = Math.Max(tl.Sum(x => x.AddedPieces), g.Sum(i => i.Count)),
                valueAed = g.Sum(i => FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed)),
                days = g.Select(i => DateOnly.FromDateTime(i.ReceivedUtc!.Value.AddHours(4))).Concat(tl.Where(x => x.CheckedPieces + x.AddedPieces > 0).Select(x => x.Date)).Distinct().Count(),
                last = g.Count > 0 ? g.Max(i => i.ReceivedUtc) : tl.Max(x => (DateTime?)x.UpdatedUtc),
            };
        }).OrderByDescending(x => x.checkedPieces + x.addedPieces).ToList();
        return new { from = f.AddHours(4).ToString("yyyy-MM-dd"), to = t.AddHours(4).ToString("yyyy-MM-dd"), rows };
    }

    /// <summary>RemoveNew (v0.17.66): the distribution was deleted in BMS - items that were only recorded at that handover are removed, not put in stock.</summary>
    public record ReturnIn(int SubmissionId, string? Reason, bool RemoveNew = false);

    /// <summary>A BMS distribution was cancelled: its pieces go back in stock (a split part joins its piece again).</summary>
    [HttpPost("return")]
    public async Task<IActionResult> Return([FromBody] ReturnIn r, CancellationToken ct)
    {
        if (!await KeyOk(ct)) return NoKey();
        var items = await db.FleetItems.Where(i => i.BmsSubmissionId == r.SubmissionId).ToListAsync(ct);
        var parents = items.Where(i => i.SplitFromId != null).Select(i => i.SplitFromId!.Value).ToList();
        var from = await db.FleetItems.Where(i => parents.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        foreach (var i in items)
        {
            if (r.RemoveNew && i.ReceiveNote == FoundAtHandover) { db.FleetItems.Remove(i); continue; }
            if (i.SplitFromId is Guid pid && from.TryGetValue(pid, out var p) && p.StockStatus == "InStock")
            {
                p.Count += i.Count; p.ReceivedCount = Avail(p) + Avail(i); p.UpdatedUtc = DateTime.UtcNow;
                db.FleetItems.Remove(i);
                continue;
            }
            i.StockStatus = "InStock"; i.StockOutUtc = null; i.StockOutTo = null; i.StockOutById = null;
            i.StockOutNote = $"Returned: BMS distribution #{r.SubmissionId} cancelled{(string.IsNullOrWhiteSpace(r.Reason) ? "" : " - " + r.Reason)}";
            i.BmsSubmissionId = null; i.BmsHouseholdNo = null; i.BmsHouseholdName = null; i.UpdatedUtc = DateTime.UtcNow;
        }
        audit.Log(null, "BmsStockReturn", nameof(FleetItem), null, $"BMS distribution #{r.SubmissionId} {(r.RemoveNew ? "deleted" : "cancelled")}: {items.Count} piece(s) back in stock{(r.RemoveNew ? " (items recorded only at that handover removed)" : "")}");
        await db.SaveChangesAsync(ct);
        PerfCache.Clear();
        return Ok(new { ok = true, returned = items.Count });
    }
}
