// Online AI for fleet collections and vehicle records (v0.12), agreed with Faraz Moula on 19 Dec 2026:
// item photos (what, how many, condition, typical UAE second-hand price), vehicle documents (dates, amounts, numbers),
// a vehicle's market value, and turning a spoken note (Urdu, Arabic or English) into English and Arabic text.
//  - Vision, reading, prices and translation: Claude (Anthropic API), model claude-opus-5-5, with web search for prices.
//  - Speech to text: OpenAI transcription (Claude does not take audio). Optional: without it voice notes are kept as
//    recordings and transcribed as soon as a key is added.
// Keys are entered by an admin in Settings → AI services (stored in the database, never sent to the phones).
// Everything the AI fills in is a suggestion: the team or the office can change it, and values are always "Estimate".
// (c) 2026 Faraz Moula. All rights reserved.
using System.Net.Http.Headers;
using System.Text.Json;
using Anthropic;
using Anthropic.Models.Beta.Messages;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

/// <summary>Admin-entered AI settings (Settings → AI services).</summary>
public record AiSettings
{
    public string? AnthropicApiKey { get; init; }
    public string Model { get; init; } = "claude-opus-5-5";
    public string? OpenAiApiKey { get; init; }
    public string TranscribeModel { get; init; } = "gpt-4o-transcribe";
    /// <summary>Optional Google Maps key: leg distance and drive time from Google instead of OpenStreetMap.</summary>
    public string? GoogleMapsApiKey { get; init; }
    /// <summary>v0.13.53: free TomTom key (developer.tomtom.com, no card): road km and drive time WITH LIVE TRAFFIC when no Google key.</summary>
    public string? TomTomApiKey { get; init; }
    /// <summary>Free Google Gemini key (aistudio.google.com): photos, documents, prices, translation AND voice notes, no card needed.
    /// Used when no Claude / OpenAI key is set.</summary>
    public string? GeminiApiKey { get; init; }
    public string GeminiModel { get; init; } = "auto";
    /// <summary>Charity valuation: % of the computed value counted for donated items (100 = as computed).</summary>
    public int ValuePercent { get; init; } = 100;
    /// <summary>v0.13.24: live prices on the camera - "auto" (while Gemini has allowance or credit), "on" (always), "off".</summary>
    public string LivePrices { get; init; } = "auto";
    /// <summary>v0.13.25 (agreed: smart mix): which Gemini models are used - "smart" (quick, low-cost model for the live
    /// camera; the strongest Flash for kept photos, bills, odometers and prices), "economy", "balanced", "best".</summary>
    public string Quality { get; init; } = "smart";
    /// <summary>v0.16.6: Tripo3D key (platform.tripo3d.ai): a real 3D model of each vehicle made from its inspection photos.</summary>
    public string? Tripo3dApiKey { get; init; }
}

public record ItemGroup(string Category, string? CategoryAr, string? Description, string? DescriptionAr, string? Brand, string? Size,
    int Count, int? Score, string? ConditionNote, decimal? TypicalLowAed, decimal? TypicalHighAed, string? PriceNote, string? Model = null,
    bool? Electrical = null, decimal? NewPriceAed = null, decimal? ValueAed = null, decimal? ValueHighAed = null,
    bool? PriceChecked = null, string? ValueCondition = null, decimal? UsedLowAed = null, decimal? UsedHighAed = null, int[]? Box = null);

/// <summary>v0.13.10: today's UAE prices for one item, looked up online by Tarahum AI.</summary>
public record PriceCheck(decimal? NewPriceAed, decimal? UsedLowAed, decimal? UsedHighAed, decimal? ValueAed, decimal? ValueHighAed,
    string? Model, string? Note, bool Searched, string? Brand = null, string? ProductName = null, bool Exact = false);

public record DocReading(string? Kind, string? Title, string? Date, string? ExpiryDate, string? ReferenceNo, decimal? CostAed,
    double? OdometerKm, string? Workshop, string? PlateNo, string? Details);

public record Translation(string? Language, string? Original, string En, string Ar, string? HintJson = null);

public class AiService(AppDbContext db, IHttpClientFactory httpFactory, ILogger<AiService> log, GeminiLiveStream liveStream)
{
    public const string SettingsKey = "ai_settings";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private AiSettings? cachedSettings;   // read once per request, so several photos can be read at the same time

    public async Task<AiSettings> GetSettingsAsync(CancellationToken ct = default)
    {
        if (cachedSettings is not null) return cachedSettings;
        var row = await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == SettingsKey, ct);
        cachedSettings = row is null ? new AiSettings() : JsonSerializer.Deserialize<AiSettings>(row.Value, Json) ?? new AiSettings();
        FleetCollectionService.ValueShare = Math.Clamp(cachedSettings.ValuePercent, 10, 200) / 100m;
        return cachedSettings;
    }

    public async Task SaveSettingsAsync(AiSettings s, CancellationToken ct = default)
    {
        cachedSettings = s;
        FleetCollectionService.ValueShare = Math.Clamp(s.ValuePercent, 10, 200) / 100m;
        var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == SettingsKey, ct);
        var json = JsonSerializer.Serialize(s, Json);
        if (row is null) db.AppSettings.Add(new AppSetting { Key = SettingsKey, Value = json }); else row.Value = json;
        await db.SaveChangesAsync(ct);
    }

    public async Task<bool> VisionReadyAsync(CancellationToken ct = default)
    { var s = await GetSettingsAsync(ct); return !string.IsNullOrWhiteSpace(s.AnthropicApiKey) || !string.IsNullOrWhiteSpace(s.GeminiApiKey); }
    public async Task<bool> SpeechReadyAsync(CancellationToken ct = default)
    { var s = await GetSettingsAsync(ct); return !string.IsNullOrWhiteSpace(s.OpenAiApiKey) || !string.IsNullOrWhiteSpace(s.GeminiApiKey); }

    // ================================================================== items from a photo
    private const string ItemPrompt = """
        You help Tarahum Charity Foundation (UAE) record donated household items collected from donors' homes.
        The photo was taken by the collection team to record what the donor is GIVING. List only the donated items:
        the main object(s) in the photo, normally in the middle or front, the ones the photo is clearly about.
        Do NOT list the room around them (walls, floor, carpet, curtains, windows, lamps, built-in furniture, the furniture the
        item stands or lies on, people, phones or bags of the team) unless that thing is itself clearly the subject of the photo.
        Example: a laptop photographed lying on a sofa is "1 Laptop", not a laptop and a sofa.
        v0.13.49: ONE THING, ONE ENTRY. An item's own case, bag, box, cover or packaging is part of that item, never a second item
        (roller skates in their carrying bag = "1 Roller skates with carrying bag", not roller skates plus a bag or "fabrics").
        Normally a photo shows ONE donated item or one group; list more than one only when several DIFFERENT donated things are
        clearly placed together in the front for the photo. Things cut off at the edges, out of focus, behind the item, in another
        room or on shelves in the background are never listed.
        If you are not sure what an item is, describe what you see (e.g. "Small wooden side table") instead of guessing a brand.
        Look at the photo and list every group of donated items. Put mixed items into categories
        (for example Toys by type, Plates, Cups, Spoons, Forks, Boxes) and COUNT each category carefully,
        one by one. Counts must be exact; if part of a pile is hidden, count what you can see and say so in conditionNote.
        For each group give:
        - category: a short English name (Sofa, Cupboard, TV, Bed, Mattress, Fridge, Washing machine, Toys, Plates, Boxes...)
        - categoryAr: the same in Arabic
        - description: short details, e.g. "5-seater sofa set", "cupboard, 6 doors", "TV, 55 inch"; descriptionAr in Arabic
        - branded fashion and luxury goods (handbags, wallets, watches, sunglasses, perfumes, shoes, jewellery) are often copies
          ("first copy"): never assume they are genuine. Unless the photo clearly proves it, price them like a good unbranded item
          of the same kind and add "(authenticity not checked)" to brand
        - model: if a model number or product name is readable on the item or a sticker, add it to description
        - brand: look closely for a logo or name (TV bezel and stand, appliance door and control panel, furniture labels).
          When none is visible but the design clearly belongs to one maker, give it and add "(likely)"; otherwise "Unknown"
        - size: a rough size (e.g. "about 2 m wide") or null
        - count: how many
        - score: condition 0-100 (100 = new, 65 = the lowest condition fit to give to a family; below 65 = damaged, too old or unfit)
        - conditionNote: one short English line on what you see (stains, scratches, tears, missing parts)
        - newPriceAed: the ORIGINAL price in AED of ONE such item bought new in the UAE today: the same brand / model /
          specification when you can see it (size, capacity, material, features), otherwise a typical mid-range item of this type
          and size (as sold at e.g. Sharaf DG, Carrefour, IKEA, Home Centre, Pan Emirates, Amazon.ae). Always give a number:
          when you cannot find this exact item, use the average new price of the most similar items of the same type, size and
          quality, and say so in priceNote. Use null only when you cannot tell what the item is at all
        - valueAed: what THIS item is worth now, worked out from its newPriceAed and the condition and age you see
          (a fair price a buyer would pay for it as it is). As a guide: like new 70-85% of the new price, excellent 55-70%,
          good 40-55%, visibly old or worn less. Never below what the same item in the same condition really sells for on
          UAE second-hand sites. Not a quick-sale price and not the new price. Always give a number when newPriceAed has one.
          valueHighAed: the top of a fair range
        - typicalLowAed / typicalHighAed: what similar used items actually sell for on UAE second-hand sites (e.g. Dubizzle),
          as a cross-check; null if you cannot tell
        - electrical: true if the item needs electricity or batteries to work (TV, fridge, washing machine, AC, microwave, laptop, fan, lamp...)
        - you can only judge how it LOOKS; never assume an electrical item works
        - priceNote: in a few words, the new price you used and why the value is that share of it
        - inFront: true only for the item(s) the photo was taken of: in front, in focus, mostly inside the photo.
          false for anything behind or beside them (furniture in the background, things cut off at the edge, things only
          partly visible). Example: plants photographed in a room with an armchair in the corner: the plants are inFront true,
          the armchair inFront false. When unsure, false
        - box: where this group is in the photo, [ymin, xmin, ymax, xmax] on a 0-1000 scale, tight around ALL pieces of this
          group and nothing else (used to cut the item's own picture out of the photo)
        """ + "\n" + SetRule + "\n" + BrandRule + "\n" + SmallThingsRule + "\n" + UsedValueRule + "\n" + """
        Return only the JSON.
        """;

    private static readonly Dictionary<string, JsonElement> ItemSchema = Schema("""
        {"type":"object","additionalProperties":false,"required":["groups"],"properties":{"groups":{"type":"array","items":{
          "type":"object","additionalProperties":false,
          "required":["category","categoryAr","description","descriptionAr","brand","size","count","score","conditionNote","newPriceAed","valueAed","valueHighAed","typicalLowAed","typicalHighAed","priceNote","electrical","inFront","box"],
          "properties":{"category":{"type":"string"},"categoryAr":{"type":"string"},"description":{"type":"string"},"descriptionAr":{"type":"string"},
            "brand":{"type":"string"},"size":{"type":["string","null"]},"count":{"type":"integer"},"score":{"type":"integer"},
            "conditionNote":{"type":"string"},"newPriceAed":{"type":["number","null"]},"valueAed":{"type":["number","null"]},"valueHighAed":{"type":["number","null"]},"typicalLowAed":{"type":["number","null"]},"typicalHighAed":{"type":["number","null"]},
            "priceNote":{"type":["string","null"]},"electrical":{"type":"boolean"},"inFront":{"type":"boolean"},"box":{"type":"array","items":{"type":"integer"}}}}}}}
        """);

    /// <summary>What is in the photo, counted per category, with condition and a typical price. Null when the AI is not set up or fails.</summary>
    public async Task<List<ItemGroup>?> IdentifyItemsAsync(byte[] jpeg, CancellationToken ct = default, string? focus = null, string? live = null)
    {
        // v0.13.31: what the live camera showed the team for this item - the saved item keeps the same name, condition and value
        (string? type, string? brand, int? score, decimal? lo, decimal? hi, bool set)? seen = null;
        if (!string.IsNullOrWhiteSpace(live))
            try
            {
                using var lj = JsonDocument.Parse(live);
                var x = lj.RootElement;
                seen = (Str(x, "type"), Str(x, "brand"), Int(x, "score"), Dec(x, "valueLowAed"), Dec(x, "valueHighAed"),
                    x.TryGetProperty("set", out var st) && st.ValueKind == JsonValueKind.True);
            }
            catch (JsonException) { }
        if (seen is { } sv && !string.IsNullOrWhiteSpace(sv.type))
            focus = (focus ?? sv.type) + $"""

                The live camera already showed the team: "{sv.type!.Replace("\"", "'")}"{(sv.brand is null ? "" : $", brand {sv.brand}")}{(sv.score is int sc0 ? $", condition {sc0}/100" : "")}{(sv.lo is decimal l0 ? $", value {l0:0}-{sv.hi ?? l0:0} AED" : "")}{(sv.set ? ", as ONE set" : "")}.
                Keep the same item name, brand and condition{(sv.set ? ", treat it as one set (count 1)" : "")}, and keep valueAed / valueHighAed inside that value range,
                unless the photo clearly shows that reading was wrong.
                """;

        // v0.13.15: the item the team tapped in the live camera; only that item (or group) is listed
        var prompt = string.IsNullOrWhiteSpace(focus) ? ItemPrompt : ItemPrompt + $"""

            IMPORTANT: the team tapped ONE item in the live camera: "{focus.Replace("\"", "'")}". List ONLY that item (or, for a group
            such as clothes, plates or toys, that one group with its exact count). Ignore everything else in the photo, including
            things standing on it, next to it or behind it.
            """;
        // no web search here: it made each photo take a minute; prices come from the model's own knowledge of UAE listings
        var json = await AskAsync(prompt, ItemSchema, webSearch: false, ct, [(jpeg, "image/jpeg")], fast: true, Image(jpeg, "image/jpeg"));
        var s = await GetSettingsAsync(ct);
        var model = !string.IsNullOrWhiteSpace(s.AnthropicApiKey) ? s.Model : WorkingModel;
        if (json is not JsonElement j || !j.TryGetProperty("groups", out var groups)) return null;
        var list = new List<ItemGroup>();
        // v0.13.32 (21 Dec 2026): things in the background of the photo (an armchair behind the plants) are not donated items
        var all = groups.EnumerateArray().ToList();
        static bool Front(JsonElement g) => !(g.TryGetProperty("inFront", out var f) && f.ValueKind == JsonValueKind.False);
        if (all.Any(Front)) all = all.Where(Front).ToList();
        foreach (var g in all)
        {
            var count = Int(g, "count") ?? 1;
            if (count < 1) continue;
            list.Add(new ItemGroup(Str(g, "category") ?? "Item", Str(g, "categoryAr"), Str(g, "description"), Str(g, "descriptionAr"),
                Str(g, "brand") ?? "Unknown", Str(g, "size"), count, Int(g, "score") is int sc ? Math.Clamp(sc, 0, 100) : null,
                Str(g, "conditionNote"), Dec(g, "typicalLowAed"), Dec(g, "typicalHighAed"), Str(g, "priceNote"), model,
                g.TryGetProperty("electrical", out var el) && el.ValueKind is JsonValueKind.True or JsonValueKind.False ? el.GetBoolean() : null,
                Dec(g, "newPriceAed"), Dec(g, "valueAed"), Dec(g, "valueHighAed"), Box: BoxOf(g)));
        }
        // the value stays inside what the live camera showed (one item or one set)
        if (seen is { lo: decimal slo } sv2 && list.Count == 1 && list[0].ValueAed is decimal va)
        {
            var shi = sv2.hi ?? slo;
            var clamped = Math.Clamp(va, slo, Math.Max(slo, shi));
            list[0] = list[0] with { ValueAed = clamped, ValueHighAed = Math.Max(clamped, Math.Min(list[0].ValueHighAed ?? shi, shi)) };
        }
        return list;
    }

    /// <summary>v0.15.2: a [ymin, xmin, ymax, xmax] 0-1000 box from the AI, or null when it is missing or makes no sense.</summary>
    private static int[]? BoxOf(JsonElement g)
    {
        if (!g.TryGetProperty("box", out var b) || b.ValueKind != JsonValueKind.Array) return null;
        var v = b.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => Math.Clamp((int)x.GetDouble(), 0, 1000)).ToArray();
        return v.Length == 4 && v[2] - v[0] >= 20 && v[3] - v[1] >= 20 ? v : null;
    }

    private static readonly Dictionary<string, JsonElement> LocateSchema = Schema("""
        {"type":"object","additionalProperties":false,"required":["items"],"properties":{"items":{"type":"array","items":{
          "type":"object","additionalProperties":false,"required":["n","box"],
          "properties":{"n":{"type":"integer"},"box":{"type":"array","items":{"type":"integer"}}}}}}}
        """);

    /// <summary>v0.15.2: for an older photo holding several items, where each listed item is. Null when the AI can't be reached.</summary>
    public async Task<Dictionary<int, int[]>?> LocateItemsAsync(byte[] jpeg, IReadOnlyList<string> names, CancellationToken ct = default)
    {
        var prompt = """
            This photo of donated household items holds several items that were already listed. For each numbered item below give
            where it is in the photo: box = [ymin, xmin, ymax, xmax] on a 0-1000 scale, tight around ALL pieces of that item or
            group and nothing else. n = the item's number. Leave out an item you cannot find. Return only the JSON.

            """ + string.Join("\n", names.Select((x, k) => $"{k + 1}. {x.Replace("\"", "'")}"));
        var json = await AskAsync(prompt, LocateSchema, webSearch: false, ct, [(jpeg, "image/jpeg")], fast: true, Image(jpeg, "image/jpeg"));
        if (json is not JsonElement j || !j.TryGetProperty("items", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        var d = new Dictionary<int, int[]>();
        foreach (var x in arr.EnumerateArray())
            if (Int(x, "n") is int n && n >= 1 && n <= names.Count && BoxOf(x) is int[] b) d[n - 1] = b;
        return d;
    }

    // ================================================================== v0.15.8: loading work (helpers' appraisal)
    public record ItemEffort(int N, double? WeightKg, string? SizeClass, int? Carriers, string? Dismantle, double? DismantleMin, double? LoadMin);
    public record VisitEffort(List<ItemEffort> Items, string? SiteKind, double? SiteExtraMin, string? SiteNote);

    private static readonly Dictionary<string, JsonElement> EffortSchema = Schema("""
        {"type":"object","additionalProperties":false,"required":["items","siteKind","siteExtraMin","siteNote"],"properties":{
          "items":{"type":"array","items":{"type":"object","additionalProperties":false,
            "required":["n","weightKg","sizeClass","carriers","dismantle","dismantleMin","loadMin"],
            "properties":{"n":{"type":"integer"},"weightKg":{"type":"number"},"sizeClass":{"type":"string","enum":["small","medium","large","very large"]},
              "carriers":{"type":"integer"},"dismantle":{"type":"string","enum":["no","maybe","yes"]},"dismantleMin":{"type":"number"},"loadMin":{"type":"number"}}}},
          "siteKind":{"type":"string","enum":["villa / open area","building","corridor","basement / storage","stairs","cluttered room"]},
          "siteExtraMin":{"type":"number"},"siteNote":{"type":"string"}}}
        """);

    /// <summary>For one donor visit: how heavy and big each item is, whether it must be taken apart and how long that takes,
    /// how long carrying and loading one piece takes for a team of two helpers, and what the place adds (from the photo
    /// backgrounds: basement, corridor, stairs, cluttered storage...). Null when Tarahum AI can't be reached.</summary>
    public async Task<VisitEffort?> EstimateEffortAsync(IReadOnlyList<byte[]> photos, IReadOnlyList<string> items, CancellationToken ct = default)
    {
        var prompt = """
            Tarahum Charity Foundation (UAE) collects donated household items from donors' homes with a van, a driver and two
            helpers. The photos were taken by the team at one donor's place. For an appraisal of the helpers, estimate the WORK of
            loading each listed item, realistically for a team of two trained helpers:
            - weightKg: the weight of ONE piece in kg
            - sizeClass: small (carried in one hand), medium (one person, both arms), large (two people), very large (two or more
              people, hard to turn in doors)
            - carriers: people needed to carry one piece
            - dismantle: yes when this kind of item normally has to be taken apart to get it out and into a van (e.g. a large
              wardrobe or cupboard, a bed frame, a bunk bed, a big dining table with fixed legs, a sectional sofa); maybe when it
              depends on the doors and stairs; no otherwise. Never yes for items that are carried whole (fridge, washing machine,
              TV, mattress, chairs, small tables, boxes, bags)
            - dismantleMin: minutes to take ONE piece apart when needed (0 when dismantle is no)
            - loadMin: minutes to carry ONE piece from where it stands to the van at the door and load it, without the place
              difficulty (e.g. a bag of clothes 0.3, a chair 0.7, a TV 2, a fridge 6, a 3-seater sofa 5, a wardrobe in parts 10)
            - a box, bag, carton or sack of clothes, toys, books, shoes or small things is carried by ONE person: carriers 1,
              sizeClass small or medium, dismantle no, loadMin 0.3-0.5 (a heavy box of books or kitchen items up to 1)
            - think about each kind of item: does it go out whole (chairs, TVs, mattresses, bags) or must it be taken apart
              (big wardrobes, bed frames, office desks with returns, fixed shelving, sectional sofas, big office tables)
            Then look at the BACKGROUND of the photos to judge the place:
            - siteKind: villa / open area (easy access, ground floor, garden, majlis), building (apartment, lift), corridor (long
              corridors), basement / storage (basement or storeroom), stairs (stairs with no lift seen), cluttered room (things must
              be moved first to reach the items)
            - siteExtraMin: extra minutes the place adds to the WHOLE visit (0 for an open villa ground floor; lifts, corridors,
              basements, stairs and clearing space add time - be realistic, at most 60)
            - siteNote: a few words on what you saw about the place
            n = the item's number in the list. Return only the JSON.

            Items:
            """ + "\n" + string.Join("\n", items.Select((x, k) => $"{k + 1}. {x.Replace("\"", "'")}"));
        var files = photos.Take(4).Select(b => (b, "image/jpeg")).ToArray();
        var json = await AskAsync(prompt, EffortSchema, webSearch: false, ct, files, fast: true, photos.Take(4).Select(b => Image(b, "image/jpeg")).ToArray());
        if (json is not JsonElement j || !j.TryGetProperty("items", out var arr)) return null;
        var list = new List<ItemEffort>();
        foreach (var x in arr.EnumerateArray())
            if (Int(x, "n") is int n && n >= 1 && n <= items.Count)
                list.Add(new ItemEffort(n - 1, Dec(x, "weightKg") is decimal w ? Math.Clamp((double)w, 0, 500) : null, Str(x, "sizeClass"),
                    Int(x, "carriers") is int c ? Math.Clamp(c, 1, 6) : null, Str(x, "dismantle"),
                    Dec(x, "dismantleMin") is decimal dm ? Math.Clamp((double)dm, 0, 120) : null, Dec(x, "loadMin") is decimal lm ? Math.Clamp((double)lm, 0.1, 60) : null));
        return new VisitEffort(list, Str(j, "siteKind"), Dec(j, "siteExtraMin") is decimal se ? Math.Clamp((double)se, 0, 60) : null, Str(j, "siteNote"));
    }

    // ================================================================== v0.13.13: live item camera
    private bool liteFirst;
    private bool quick;
    // v0.17.68: per call (AsyncLocal) so parallel stock checks cannot switch each other back to the slow path
    private static readonly AsyncLocal<bool> geminiFirstFlag = new();
    private bool geminiFirst { get => geminiFirstFlag.Value; set => geminiFirstFlag.Value = value; }   // v0.17.16: the chat's quick answers go to Gemini Flash first even when a Claude key is set
    private bool camera;   // v0.13.21: a live camera reading - spread over every free model that can see photos
    private static int cameraTurn;
    private static List<string>? cameraModels;
    /// <summary>v0.13.21: while someone uses the live camera, background AI checks wait (they share the free limits).</summary>
    public static DateTime CameraActiveUntil { get; private set; }
    public record LiveItem(int[] Box, string Type, string? Brand, int? Score, decimal? ValueLowAed, decimal? ValueHighAed, bool Branded, bool Electrical, int Count = 1, bool Set = false);

    private static readonly Dictionary<string, JsonElement> LiveSchema = Schema("""
        {"type":"object","required":["items"],"properties":{"items":{"type":"array","items":{"type":"object",
          "required":["box","type","count","brand","score","valueLowAed","valueHighAed","branded","electrical"],
          "properties":{"box":{"type":"array","items":{"type":"integer"}},"type":{"type":"string"},"count":{"type":"integer"},"brand":{"type":["string","null"]},
            "score":{"type":["integer","null"]},"valueLowAed":{"type":["number","null"]},"valueHighAed":{"type":["number","null"]},
            "branded":{"type":"boolean"},"electrical":{"type":"boolean"},"set":{"type":"boolean"}}}}}}
        """);

    /// <summary>v0.13.30 (21 Dec 2026): furniture that belongs together is one set; brands looked for harder; small things valued per piece.</summary>
    public const string SetRule = """
        SETS: furniture that belongs together (same colour, material and style, standing together) is ONE set, never separate pieces:
        a sectional / modular / L-shaped or U-shaped sofa (all seats, corner, chaise and matching ottomans or poufs) = 1 sectional sofa;
        a sofa with matching armchairs or loveseat = 1 sofa set; a bed with its matching side tables, dresser, bench or console = 1
        bedroom set; a dining table with its chairs = 1 dining set; an outdoor table with its chairs or loveseat = 1 outdoor set.
        Name it as a set with its pieces ("L-shaped 7-seat fabric sectional sofa with 2 ottomans", "black bedroom set: king bed,
        2 side tables, bench"), count = 1, and value the whole set. Pieces that clearly do not match stay separate.
        """;
    public const string BrandRule = """
        BRAND: look hard for it - logos, badges, labels, stickers, the TV bezel and stand, appliance doors and control panels,
        printed packaging. If no name is visible but the design clearly belongs to one maker (IKEA, Samsung, LG, Apple, Dyson, Pop Mart...),
        give that maker followed by " (likely)". Only when you really cannot tell, use null / "Unknown".
        """;
    public const string SmallThingsRule = """
        SMALL THINGS: cups, glasses, plates, cutlery, vases, small toys and similar cheap things are worth only a few dirhams each when
        used (e.g. a glass tea cup 2-5 AED, a plate 3-8 AED, a small blind-box toy 5-15 AED): value them per piece, realistically.
        """;

    /// <summary>v0.13.32 (21 Dec 2026): used decor and furniture sell for far less than electronics; artificial plants were valued too high.</summary>
    public const string UsedValueRule = """
        USED VALUE BY KIND: used furniture, decor and household things sell for much less than electronics. valueAed at most:
        decor (artificial plants and trees, flowers, vases, frames, paintings, ornaments, candles, cushions, curtains) 15-30% of the
        new price; furniture, rugs and carpets 25-45%; clothes, shoes, bags, toys and books 15-35%. Artificial plants used in the UAE:
        small (under 60 cm) 10-25 AED each, medium (60-120 cm) 20-50 AED, large plants and trees (over 120 cm) 40-100 AED.
        valueAed is for ONE piece; count multiplies it.
        """;

    public const string FakeGoodsRule = """
        branded = true ONLY for fashion and luxury goods (handbags, wallets, watches, sunglasses, perfumes, shoes, jewellery,
        designer clothes); always false for electronics, appliances, furniture and everything else.
        Collectible toys (Labubu, Pop Mart and similar) are very often copies too: value them like unbranded toys unless clearly genuine.
        Branded fashion and luxury goods (handbags, wallets, watches, sunglasses, perfumes, shoes, jewellery, phones) are often
        copies ("first copy"). Never assume they are genuine: unless the photo clearly proves it (box, papers, serial, unmistakable
        quality), value them like a good unbranded item of the same kind, set branded true and add "(authenticity not checked)" to brand.
        """;

    /// <summary>Quick look at one camera frame: the items in view with a box, type, brand, condition and value. Uses the fastest model.</summary>
    public async Task<List<LiveItem>?> LiveScanAsync(byte[] jpeg, CancellationToken ct = default, bool single = false, Guid user = default, bool marked = false)
    {
        // v0.13.20: the open live session first (faster, exact borders); the normal reading if Google refuses it
        if (!single && user != Guid.Empty && liveStream.Available)
        {
            var st = await GetSettingsAsync(ct);
            if (!string.IsNullOrWhiteSpace(st.GeminiApiKey))
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var text = await liveStream.AskAsync(user, st.GeminiApiKey.Trim(), LiveSystem, LiveTurn, jpeg, ct);
                if (text is not null && ParseLoose(text) is JsonElement lj && ParseLive(lj) is { } got)
                {
                    LastLiveEngine = "stream"; LastLiveMs = (int)sw.ElapsedMilliseconds;
                    return got;
                }
                if (text is not null) log.LogInformation("Gemini live session answer not readable: {Text}", text.Length > 200 ? text[..200] : text);
            }
        }
        var t0 = System.Diagnostics.Stopwatch.StartNew();
        var res = await LiveScanOnceAsync(jpeg, ct, single, marked);
        LastLiveEngine = "flash"; LastLiveMs = (int)t0.ElapsedMilliseconds;
        return res;
    }

    public static string LastLiveEngine { get; private set; } = "";
    public static int LastLiveMs { get; private set; }

    private const string LiveSystem = $"""
        You are the eyes of a charity's collection team in the UAE, at a donor's home. Every message is ONE new camera frame.
        Look only at the image in the latest message. List the items in view that could be donated (at most 8, the biggest and
        most central first). Do NOT list walls, floor, ceiling, doors, windows, light switches, sockets, ceiling lights,
        air-conditioner units fixed to the wall, curtain rails or people.
        An item's own case, bag, box or cover is part of that item (skates in their bag = one entry). Things far behind the
        item being shown, cut off at the edges or out of focus are not listed.
        For each item:
        - box = [ymin, xmin, ymax, xmax] on a 0-1000 scale of the latest image, tight around that item only
        - type = a short, specific English name ("2-door wooden wardrobe", "55-inch LED TV", "white hard-shell suitcase",
          "Creality 3D printer", "king-size bed"); for a group of the same things (clothes on a rail, plates, toys, shoes) one
          entry for the whole group with count = how many you can see; count = 1 for a single item
        - brand if a logo or a clearly recognisable design is visible, else null
        - score = condition 0-100: clean, undamaged and modern-looking = 85-95; light signs of use = 75-84; clear wear = 65-74;
          damaged, broken, stained or very old = below 65
        - valueLowAed / valueHighAed = fair UAE value of the item (or the whole group) used, in this condition, not a quick-sale price
        - electrical = needs power
        {FakeGoodsRule}
        Answer with ONE JSON object only, no other text, exactly in this form:
        {"{"}"items":[{"{"}"box":[0,0,0,0],"type":"","count":1,"brand":null,"score":0,"valueLowAed":0,"valueHighAed":0,"branded":false,"electrical":false{"}"}]{"}"}
        If nothing donatable is in view: {"{"}"items":[]{"}"}
        """;
    private const string LiveTurn = "New camera frame. List the donatable items in THIS image as the JSON object.";

    /// <summary>The first JSON object in a model's text answer (it may wrap it in ```json … ```).</summary>
    private static JsonElement? ParseLoose(string text)
    {
        var a = text.IndexOf('{'); var b = text.LastIndexOf('}');
        if (a < 0 || b <= a) return null;
        try { using var d = JsonDocument.Parse(text[a..(b + 1)]); return d.RootElement.Clone(); } catch { return null; }
    }

    private static List<LiveItem>? ParseLive(JsonElement j)
    {
        if (j.ValueKind != JsonValueKind.Object || !j.TryGetProperty("items", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        var list = new List<LiveItem>();
        foreach (var x in arr.EnumerateArray())
        {
            if (x.ValueKind != JsonValueKind.Object) continue;
            var box = x.TryGetProperty("box", out var b) && b.ValueKind == JsonValueKind.Array ? b.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Number).Select(v => Math.Clamp((int)v.GetDouble(), 0, 1000)).ToArray() : [];
            if (box.Length != 4 || box[2] <= box[0] || box[3] <= box[1]) continue;
            list.Add(new LiveItem(box, Str(x, "type") ?? "Item", Str(x, "brand"), Int(x, "score"), Dec(x, "valueLowAed"), Dec(x, "valueHighAed"),
                x.TryGetProperty("branded", out var br) && br.ValueKind == JsonValueKind.True, x.TryGetProperty("electrical", out var el) && el.ValueKind == JsonValueKind.True,
                Math.Max(1, Int(x, "count") ?? 1), x.TryGetProperty("set", out var st) && st.ValueKind == JsonValueKind.True));
        }
        return list;
    }

    private async Task<List<LiveItem>?> LiveScanOnceAsync(byte[] jpeg, CancellationToken ct, bool single, bool marked = false)
    {
        var prompt = marked ? $"""
            Live camera of a charity's collection team in the UAE. The app drew a CYAN RECTANGLE around the item the team points at
            (the rectangle is not part of the scene). Describe that item. Use the rest of the photo to see whether it is part of a set:
            {SetRule}
            Return exactly one entry: set = true when it is part of a set (then type names the whole set and box = [ymin, xmin, ymax,
            xmax] on a 0-1000 scale around the WHOLE set), else set = false and box = tight around the marked item only.
            For a group of the same small things (clothes, plates, toys) count = how many you can see and start type with that count.
            If the marked thing is part of the building (door, window, wall-mounted air conditioner, built-in cupboard, light switch,
            socket, wall tiles) type = its name followed by " (fixed)"; if it is a person, type = "person".
            type = a short specific English name with size or kind ("55-inch LED TV", "3-seater fabric sofa").
            {BrandRule}
            score = condition 0-100 (clean, undamaged and modern-looking = 85-95; light signs of use = 75-84; clear wear = 65-74;
            damaged or very old = below 65); valueLowAed / valueHighAed = fair UAE value of this used item (or the whole set) in this
            condition; electrical = needs power.
            {SmallThingsRule}
            {UsedValueRule}
            {FakeGoodsRule}
            Return only the JSON.
            """ : single ? $"""
            This photo is cropped to ONE item (or one group of the same items, e.g. clothes on a rail, plates, toys) that a charity's
            collection team in the UAE is looking at. The item is the one in the MIDDLE that fills most of the photo; ignore
            anything cut off at the edges and anything behind it. Return exactly one entry; for a group, count = how many you can
            see and start type with that count ("17 shirts and dresses"); count = 1 for a single item.
            If the item is part of the building (door, window, wall-mounted air conditioner, ceiling fan, built-in cupboard,
            light switch, socket, wall tiles) type = its name followed by " (fixed)", e.g. "wooden door (fixed)". If it is a person
            or part of a person (hand, arm, face) type = "person". Otherwise:
            box = [0, 0, 1000, 1000]; type = a short specific English name with size or kind ("55-inch LED TV", "canister vacuum cleaner",
            "3-seater fabric sofa"); {BrandRule} score = condition 0-100
            (clean, undamaged and modern-looking = 85-95; light signs of use = 75-84; clear wear = 65-74; damaged or very old = below 65);
            valueLowAed / valueHighAed = fair UAE value of this used item in this condition (not a quick-sale price); electrical = needs power.
            {SetRule}
            {SmallThingsRule}
            {UsedValueRule}
            {FakeGoodsRule}
            Return only the JSON.
            """ : $"""
            Live camera of a charity's collection team in the UAE, at a donor's home. List the items in view that could be donated
            (at most 8, the biggest and most central first). Do NOT list walls, floor, ceiling, doors, windows, light switches,
            sockets, ceiling lights, air-conditioner units fixed to the wall, curtains rails or people.
            For each item:
            - box = [ymin, xmin, ymax, xmax] on a 0-1000 scale, tight around that item only
            - type = a short, specific English name ("2-door wooden wardrobe", "55-inch LED TV", "white hard-shell suitcase",
              "Creality 3D printer", "king-size bed"); for a group of the same things (clothes on a rail, plates, toys, shoes)
              one entry for the whole group, with type naming what they are ("shirts and dresses") and count = how many you
              can see; count = 1 for a single item
            - brand if a logo or a clearly recognisable design is visible, else null
            - score = condition 0-100 from what you can see: clean, undamaged and modern-looking = 85-95; light signs of use = 75-84;
              clear wear = 65-74; damaged, broken, stained or very old = below 65
            - valueLowAed / valueHighAed = fair UAE value of the item (or the whole group) used, in
              this condition, not a quick-sale price; electrical = needs power
            {SetRule}
            {BrandRule}
            {SmallThingsRule}
            {UsedValueRule}
            {FakeGoodsRule}
            Return only the JSON.
            """;
        liteFirst = false;
        quick = true;
        camera = true;
        CameraActiveUntil = DateTime.UtcNow.AddSeconds(90);
        try
        {
            var json = await AskAsync(prompt, LiveSchema, webSearch: false, ct, [(jpeg, "image/jpeg")], fast: true);
            return json is JsonElement j ? ParseLive(j) : null;
        }
        finally { liteFirst = false; quick = false; camera = false; }
    }

    // ================================================================== v0.13.10: item prices checked online
    private static readonly Dictionary<string, JsonElement> PriceSchema = Schema("""
        {"type":"object","additionalProperties":false,"required":["brand","productName","exact","model","newPriceAed","usedLowAed","usedHighAed","valueAed","valueHighAed","note"],
         "properties":{"brand":{"type":["string","null"]},"productName":{"type":["string","null"]},"exact":{"type":"boolean"},"model":{"type":["string","null"]},"newPriceAed":{"type":["number","null"]},"usedLowAed":{"type":["number","null"]},
           "usedHighAed":{"type":["number","null"]},"valueAed":{"type":["number","null"]},"valueHighAed":{"type":["number","null"]},"note":{"type":"string"}}}
        """);

    /// <summary>
    /// Looks up today's UAE prices for a recognised item with Google Search (Gemini 2.5 Flash; the free key allows it):
    /// the new price, what the same item sells for used, and its value in the condition the team recorded.
    /// </summary>
    public async Task<PriceCheck?> PriceCheckAsync(ItemGroup g, string condition, int? score, CancellationToken ct = default, byte[]? photo = null)
    {
        var prompt = $"""
            {(photo is null ? "" : "The photo shows the item. Look at its design, logos, labels and stickers.")}
            A charity in the UAE collected this donated item and needs its fair value today, in AED.
            Item: {g.Category}. Details: {g.Description}. Brand: {g.Brand}. Size: {g.Size ?? "unknown"}.
            Condition recorded by the team: {condition}{(score is int sc ? $" ({sc}/100)" : "")}. Notes: {g.ConditionNote}.
            Search the web now for UAE prices:
            1. newPriceAed: the price of this item (or, if the exact model is unknown, the most similar current models of the same
               brand, type and size) bought NEW in the UAE (Amazon.ae, Noon, Sharaf DG, Carrefour, IKEA, Home Centre ...).
            2. usedLowAed / usedHighAed: what the same or the most similar items sell for USED or refurbished in the UAE
               (Dubizzle, Amazon.ae Renewed, used-goods shops) - real listing prices, typical range.
            3. valueAed / valueHighAed: the fair value of THIS item in the recorded condition: within the used range,
               towards its top for New / Excellent, the middle for Good. Never a quick-sale price and never above the new price.
            {FakeGoodsRule}
            First identify the item as exactly as you can (search the web with what you see: brand, design, size, labels):
            brand: the maker (null if unknown). productName: the product's real name and specification, e.g.
            "Samsung 55\" Crystal UHD 4K Smart TV (CU7000)" or "IKEA HEMNES 3-drawer chest, white". exact: true only when you are
            confident it is this exact product (a visible model number, or a design that clearly matches); otherwise false and
            productName is the closest match.
            model: the model you based the prices on (or "similar: ..."). note: one short English line naming where the prices
            come from. Return only the JSON.
            """;
        searchUsed = false;
        var json = await AskAsync(prompt, PriceSchema, webSearch: true, ct, photo is null ? [] : [(photo, "image/jpeg")]);
        if (json is not JsonElement j) return null;
        return new PriceCheck(Dec(j, "newPriceAed"), Dec(j, "usedLowAed"), Dec(j, "usedHighAed"), Dec(j, "valueAed"), Dec(j, "valueHighAed"),
            Str(j, "model"), Str(j, "note"), searchUsed, Str(j, "brand"), Str(j, "productName"),
            j.TryGetProperty("exact", out var ex) && ex.ValueKind == JsonValueKind.True);
    }
    private bool searchUsed;

    // ================================================================== vehicle documents
    private const string DocPrompt = """
        This is a document of a Tarahum Charity Foundation vehicle in the UAE (for example a registration card / Mulkiya,
        an insurance policy, a workshop invoice, a permit, a fine). Read it and return:
        kind: one of Registration, Insurance, Permit, Service, Repair, Tyres, Purchase, Fine, Accident, Other;
        title: a short English title (e.g. "Insurance renewal - Oman Insurance", "Service at 120,000 km");
        date: the document date (YYYY-MM-DD); expiryDate: valid-until date for registration, insurance or permits (YYYY-MM-DD);
        referenceNo: policy, invoice or registration number; costAed: total amount paid in AED including VAT;
        odometerKm: odometer reading shown, if any; workshop: workshop or company name; plateNo: plate number shown;
        details: one or two short English lines on what was done or covered.
        Use null for anything not shown. Do not guess. Return only the JSON.
        """;

    private static readonly Dictionary<string, JsonElement> DocSchema = Schema("""
        {"type":"object","additionalProperties":false,
         "required":["kind","title","date","expiryDate","referenceNo","costAed","odometerKm","workshop","plateNo","details"],
         "properties":{"kind":{"type":["string","null"]},"title":{"type":["string","null"]},"date":{"type":["string","null"]},
           "expiryDate":{"type":["string","null"]},"referenceNo":{"type":["string","null"]},"costAed":{"type":["number","null"]},
           "odometerKm":{"type":["number","null"]},"workshop":{"type":["string","null"]},"plateNo":{"type":["string","null"]},
           "details":{"type":["string","null"]}}}
        """);

    public async Task<DocReading?> ReadDocumentAsync(byte[] bytes, string mime, CancellationToken ct = default)
    {
        BetaContentBlockParam block = mime == "application/pdf"
            ? new BetaRequestDocumentBlock { Source = new BetaBase64PdfSource { Data = Convert.ToBase64String(bytes) } }
            : Image(bytes, mime);
        var json = await AskAsync(DocPrompt, DocSchema, webSearch: false, ct, [(bytes, mime)], block);
        if (json is not JsonElement j) return null;
        return new DocReading(Str(j, "kind"), Str(j, "title"), Str(j, "date"), Str(j, "expiryDate"), Str(j, "referenceNo"),
            Dec(j, "costAed"), j.TryGetProperty("odometerKm", out var o) && o.ValueKind == JsonValueKind.Number ? o.GetDouble() : null,
            Str(j, "workshop"), Str(j, "plateNo"), Str(j, "details"));
    }

    // ================================================================== v0.17.26: registration card (Mulkiya) and insurance
    public record PapersReading(string DocType, string? PlateCode, string? PlateNo, string? Emirate, string? Make, string? Model, int? Year, string? Colour,
        string? EngineNo, string? ChassisNo, string? FirstRegistration, string? RegistrationExpiry, string? InsuranceExpiry, string? Insurer,
        string? PolicyNo, string? InsuranceType, string? TcNo, string? Owner, string? Origin, int? Seats, double? EmptyWeightKg, double? GrossWeightKg);
    private static readonly Dictionary<string, JsonElement> PapersSchema = Schema("""
        {"type":"object","additionalProperties":false,
         "required":["docType","plateCode","plateNo","emirate","make","model","year","colour","engineNo","chassisNo","firstRegistration","registrationExpiry","insuranceExpiry","insurer","policyNo","insuranceType","tcNo","owner","origin","seats","emptyWeightKg","grossWeightKg"],
         "properties":{"docType":{"type":"string","enum":["mulkiya","insurance","other"]},
           "plateCode":{"type":["string","null"]},"plateNo":{"type":["string","null"]},"emirate":{"type":["string","null"]},
           "make":{"type":["string","null"]},"model":{"type":["string","null"]},"year":{"type":["integer","null"]},"colour":{"type":["string","null"]},
           "engineNo":{"type":["string","null"]},"chassisNo":{"type":["string","null"]},"firstRegistration":{"type":["string","null"]},
           "registrationExpiry":{"type":["string","null"]},"insuranceExpiry":{"type":["string","null"]},"insurer":{"type":["string","null"]},
           "policyNo":{"type":["string","null"]},"insuranceType":{"type":["string","null"]},"tcNo":{"type":["string","null"]},"owner":{"type":["string","null"]},
           "origin":{"type":["string","null"]},"seats":{"type":["integer","null"]},"emptyWeightKg":{"type":["number","null"]},"grossWeightKg":{"type":["number","null"]}}}
        """);
    const string PapersPrompt = """
        This is a UAE vehicle document: a registration card (Mulkiya / Vehicle License, front and back, English and Arabic) or an insurance
        certificate / policy. Read it exactly. docType: mulkiya, insurance or other.
        plateCode: the plate letter/code (e.g. N, P, AA, 1); plateNo: the plate digits only (e.g. 37148); emirate: Dubai, Abu Dhabi, Sharjah... (from "Place of Issue").
        make and model: as written (e.g. Mitsubishi, Canter - read carefully, Canter is a truck, not "Center"); year: model year.
        engineNo and chassisNo: copy every character exactly (no spaces); colour in English.
        firstRegistration: on a mulkiya the "Reg. Date" / first registration date; registrationExpiry: "Exp. Date" of the registration;
        insuranceExpiry: "Ins. Exp." (on the mulkiya) or the policy end date (on an insurance document).
        insurer: the insurance company name (if only an insurance type like "ضد الغير" / Third party is shown, put that in insuranceType and leave insurer null).
        policyNo: the insurance policy number. tcNo: the T.C. No. owner: the owner name in English. origin: country of origin.
        seats: number of passengers; weights in kg. All dates as YYYY-MM-DD (UAE documents write DD/MM/YYYY).
        Use null for anything not shown. Do not guess. Return only the JSON.
        """;

    public async Task<PapersReading?> ReadPapersAsync(byte[] bytes, string mime, CancellationToken ct = default)
    {
        BetaContentBlockParam block = mime == "application/pdf"
            ? new BetaRequestDocumentBlock { Source = new BetaBase64PdfSource { Data = Convert.ToBase64String(bytes) } }
            : Image(bytes, mime);
        var json = await AskAsync(PapersPrompt, PapersSchema, webSearch: false, ct, [(bytes, mime)], block);
        if (json is not JsonElement j) return null;
        double? N(string n) => j.TryGetProperty(n, out var o) && o.ValueKind == JsonValueKind.Number ? o.GetDouble() : null;
        return new PapersReading(Str(j, "docType") ?? "other", Str(j, "plateCode"), Str(j, "plateNo"), Str(j, "emirate"), Str(j, "make"), Str(j, "model"), Int(j, "year"), Str(j, "colour"),
            Str(j, "engineNo"), Str(j, "chassisNo"), Str(j, "firstRegistration"), Str(j, "registrationExpiry"), Str(j, "insuranceExpiry"), Str(j, "insurer"),
            Str(j, "policyNo"), Str(j, "insuranceType"), Str(j, "tcNo"), Str(j, "owner"), Str(j, "origin"), Int(j, "seats"), N("emptyWeightKg"), N("grossWeightKg"));
    }

    /// <summary>v0.17.26: spoken words for a text box - written in English or Arabic (the screen's language), whatever language was spoken.</summary>
    public async Task<string?> DictateAsync(byte[] audio, string mime, string lang, CancellationToken ct = default)
    {
        var schema = Schema("""{"type":"object","required":["text"],"properties":{"text":{"type":"string"}}}""");
        geminiFirst = true;
        try
        {
            var json = await AskAsync($"""
                Someone dictated text for a box in Tarahum Charity Foundation's fleet system (vehicle notes, comments, reasons, addresses).
                They may speak Urdu, Arabic, English, Hindi, Malayalam, Tagalog or a mix. Write what they said as clean, natural
                {(lang == "ar" ? "Arabic (Modern Standard, UAE friendly)" : "English")} - translate if needed; keep names, plate numbers,
                numbers and item names exactly; add normal punctuation; no extra words. If nothing is said, text is empty.
                """, schema, false, ct, [(audio, mime)], fast: true);
            return json is JsonElement j ? Str(j, "text") : null;
        }
        finally { geminiFirst = false; }
    }

    // ================================================================== v0.16.1: vehicle bills, inspections, advice
    public record BillLine(string Description, string Category, decimal? AmountAed);
    public record BillRead(string? PlateNo, string? ChassisNo, string? Date, string? Supplier, string? InvoiceNo, double? OdometerKm, decimal? TotalAed,
        string? Kind, string? Title, string? Notes, string? ExpiryDate, List<BillLine> Lines,
        bool OilChange = false, double? NextServiceKm = null, string? NextServiceDate = null);   // v0.17.3
    private static readonly Dictionary<string, JsonElement> BillSchema = Schema("""
        {"type":"object","additionalProperties":false,"required":["plateNo","chassisNo","date","supplier","invoiceNo","odometerKm","totalAed","kind","title","notes","expiryDate","lines","oilChange","nextServiceKm","nextServiceDate"],
         "properties":{"plateNo":{"type":["string","null"]},"chassisNo":{"type":["string","null"]},"date":{"type":["string","null"]},"supplier":{"type":["string","null"]},
           "invoiceNo":{"type":["string","null"]},"odometerKm":{"type":["number","null"]},"totalAed":{"type":["number","null"]},
           "kind":{"type":"string","enum":["Service","Repair","Registration","Insurance","Permit","Purchase","Fine","Tyres","Accident","CarWash","Fuel","Other"]},
           "title":{"type":"string"},"notes":{"type":["string","null"]},"expiryDate":{"type":["string","null"]},
           "oilChange":{"type":"boolean"},"nextServiceKm":{"type":["number","null"]},"nextServiceDate":{"type":["string","null"]},
           "lines":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["description","category","amountAed"],
             "properties":{"description":{"type":"string"},"category":{"type":"string","enum":["parts","labour","tyres","battery","oil","ac","body","electrical","brakes","engine","fine","insurance","registration","cleaning","other"]},
               "amountAed":{"type":["number","null"]}}}}}}
        """);

    // ================================================================== v0.17.34 (agreed 28 Dec 2026): many bills scanned into one file
    public record SplitDoc(List<int> Pages, BillRead Bill, bool IsEstimate, bool Supporting, int? SupportsDoc, List<string> Plates, List<string> Warnings);
    private static readonly Dictionary<string, JsonElement> SplitSchema = Schema("""
        {"type":"object","additionalProperties":false,"required":["docs"],"properties":{"docs":{"type":"array","items":{"type":"object","additionalProperties":false,
          "required":["pages","isEstimate","supporting","supportsDoc","plates","warnings","date","supplier","invoiceNo","odometerKm","totalAed","kind","title","notes","expiryDate","lines","oilChange","nextServiceKm","nextServiceDate","chassisNo"],
          "properties":{"pages":{"type":"array","items":{"type":"integer"}},"isEstimate":{"type":"boolean"},"supporting":{"type":"boolean"},"supportsDoc":{"type":["integer","null"]},
            "plates":{"type":"array","items":{"type":"string"}},"warnings":{"type":"array","items":{"type":"string"}},
            "chassisNo":{"type":["string","null"]},"date":{"type":["string","null"]},"supplier":{"type":["string","null"]},"invoiceNo":{"type":["string","null"]},"odometerKm":{"type":["number","null"]},"totalAed":{"type":["number","null"]},
            "kind":{"type":"string","enum":["Service","Repair","Registration","Insurance","Permit","Purchase","Fine","Tyres","Accident","CarWash","Fuel","Other"]},
            "title":{"type":"string"},"notes":{"type":["string","null"]},"expiryDate":{"type":["string","null"]},
            "oilChange":{"type":"boolean"},"nextServiceKm":{"type":["number","null"]},"nextServiceDate":{"type":["string","null"]},
            "lines":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["description","category","kind","amountAed"],
              "properties":{"description":{"type":"string"},"category":{"type":"string","enum":["parts","labour","tyres","battery","oil","ac","body","electrical","brakes","engine","fine","insurance","registration","cleaning","other"]},
                "kind":{"type":"string","enum":["Service","Repair","Registration","Insurance","Permit","Purchase","Fine","Tyres","Accident","CarWash","Fuel","Other"]},
                "amountAed":{"type":["number","null"]}}}}}}}}}
        """);

    // v0.17.56: the first pass over a whole scan only finds the documents (pages, plates, estimate / supporting) - a short
    // answer even for 40+ pages; every document's details are then read from its own pages (ReadOneSplitDocAsync).
    // Asking for every detail of 30 bills in one answer took longer than Tarahum AI is allowed to take.
    private static readonly Dictionary<string, JsonElement> GroupSchema = Schema("""
        {"type":"object","additionalProperties":false,"required":["docs"],"properties":{"docs":{"type":"array","items":{"type":"object","additionalProperties":false,
          "required":["pages","isEstimate","supporting","supportsDoc","plates","warnings","title"],
          "properties":{"pages":{"type":"array","items":{"type":"integer"}},"isEstimate":{"type":"boolean"},"supporting":{"type":"boolean"},"supportsDoc":{"type":["integer","null"]},
            "plates":{"type":"array","items":{"type":"string"}},"warnings":{"type":"array","items":{"type":"string"}},"title":{"type":"string"}}}}}}
        """);

    /// <summary>One scan with many bills: finds each document (its pages, even when scanned out of order), reads it, and says what
    /// needs a person's eye (no plate, another plate, several vehicles, an estimate, no date, a fine for another vehicle).</summary>
    public async Task<List<SplitDoc>?> SplitBillsAsync(IReadOnlyList<(byte[] Data, string Mime)> pages, IReadOnlyList<string> knownPlates, CancellationToken ct = default)
    {
        var prompt = $"""
            These are {pages.Count} scanned pages (in this order: page 1, page 2, ...) of bills and papers for Tarahum Charity Foundation's
            vehicles (UAE), scanned together into one file. Find every separate document and read it.
            - pages: the page numbers that belong to this document. A document can have several pages, and pages can be out of order
              (e.g. a "Tax Summary" page that belongs to the estimate on the next page). Every page belongs to exactly one document.
            - isEstimate: true for an estimate / quotation / proforma or anything marked "Yet to be approved" (not a paid invoice).
            - supporting: true for a paper that belongs to another document's payment and must not be counted again (an insurance
              schedule with its debit invoice, a test certificate with its test receipt, a card slip on a bill); supportsDoc = the
              0-based index of that other document in your list; else supporting false, supportsDoc null.
            - plates: EVERY vehicle plate the cost is for, as written (e.g. "X 20788", "N-37148"); several when one bill is for several
              vehicles; empty when no plate is written anywhere. Tarahum's plates include: {string.Join(", ", knownPlates.Take(80))}
              A fine paid on one vehicle's traffic file for ANOTHER plate: plates = the fined vehicle's plate, and say it in warnings.
            - warnings: short plain English for things a person must check: "No plate on this bill", "Fine is for G 19236 but paid on
              20788's traffic file", "Same battery and price as page 2 on the same day - possible duplicate", "Late renewal fee AED 20",
              "Estimate - not approved yet", "No date". Empty when all is clear.
            - date: the document date YYYY-MM-DD (UAE dates are day/month/year); supplier; invoiceNo; odometerKm if written;
              totalAed paid including VAT; kind of the whole document; title (short English); notes (faults found, recommendations);
              expiryDate for insurance/registration/test validity.
            - lines: each item with amountAed INCLUDING VAT, its category and its kind (oil change = Service, car wash = CarWash,
              tyres/alignment/balancing = Tyres, brakes/clutch/battery/body = Repair, RTA renewal = Registration, test = Registration,
              fine = Fine, insurance = Insurance), so one bill with an oil change and a car wash can be split by kind.
            - oilChange, nextServiceKm, nextServiceDate as on a service bill.
            Do not guess numbers that are not on the documents. Return only the JSON.
            """;
        var blocks = pages.Select(x => Image(x.Data, x.Mime)).ToArray();
        var json = await AskAsync(prompt + "\nEach picture has its page number printed in a dark band at its top (PAGE n OF N): use those numbers." +
            "\nIn THIS step only find the documents: for each give pages, plates, isEstimate, supporting, supportsDoc, warnings and a short title. " +
            "Do not read amounts, dates or lines now - each document is read in detail afterwards from its own pages.", GroupSchema, webSearch: false, ct, pages.ToArray(), blocks);
        if (json is not JsonElement j || !j.TryGetProperty("docs", out var docs) || docs.ValueKind != JsonValueKind.Array) return null;
        var first = docs.EnumerateArray().Select(d => ParseSplitDoc(d, pages.Count)).OfType<SplitDoc>().ToList();
        // v0.17.36 (28 Dec 2026, "skips bills, wrong amounts, details of another document"): every page must be in a bill -
        // a page left out becomes its own bill to check, a page given to two bills is flagged - and then each bill is read
        // again from ITS OWN pages only, so its plate, date and amounts come from the right document.
        var used = new Dictionary<int, int>();
        foreach (var d in first) foreach (var p0 in d.Pages) used[p0] = used.GetValueOrDefault(p0) + 1;
        for (var p0 = 1; p0 <= pages.Count; p0++)
            if (!used.ContainsKey(p0))
                first.Add(new SplitDoc(new() { p0 }, new BillRead(null, null, null, null, null, null, null, "Other", $"Page {p0}", null, null, new()), false, false, null, new(),
                    new() { $"Page {p0} was not placed in any bill - check it (it may belong to the bill before it)." }));
        var outp = new SplitDoc?[first.Count];
        using var gate = new SemaphoreSlim(3);
        await Task.WhenAll(first.Select(async (d, k) =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var again = await ReadOneSplitDocAsync(d.Pages.Select(n => pages[n - 1]).ToList(), d.Pages, pages.Count, knownPlates, ct);
                var dupPages = d.Pages.Where(n => used.GetValueOrDefault(n) > 1).ToList();
                var warn = (again?.Warnings ?? d.Warnings).Concat(dupPages.Count > 0 ? new[] { $"Page {string.Join(", ", dupPages)} is also in another bill - check which bill it belongs to." } : Array.Empty<string>())
                    .Concat(d.Warnings.Where(w => w.StartsWith("Page ") && w.Contains("not placed"))).Distinct().ToList();
                outp[k] = again is null ? d with { Warnings = d.Warnings.Append("Could not read this bill again on its own - check the amounts.").ToList() }
                    : again with { Pages = d.Pages, SupportsDoc = d.SupportsDoc, Supporting = again.Supporting || d.Supporting, Warnings = warn };
            }
            finally { gate.Release(); }
        }));
        return outp.OfType<SplitDoc>().ToList();
    }

    /// <summary>One document of the scan read from its own pages only.</summary>
    private async Task<SplitDoc?> ReadOneSplitDocAsync(List<(byte[] Data, string Mime)> imgs, List<int> pageNos, int total, IReadOnlyList<string> knownPlates, CancellationToken ct)
    {
        var prompt = $"""
            These {imgs.Count} picture(s) are ONE document (page {string.Join(", ", pageNos)} of a scan of {total} pages) about Tarahum Charity
            Foundation's vehicles (UAE): a bill, invoice, estimate, receipt, RTA paper, insurance paper, test certificate or vehicle licence.
            Read ONLY what is on these pictures. Return docs with exactly ONE entry:
            - pages: {string.Join(", ", pageNos)}
            - plates: every vehicle plate the cost is for, as written (several when one bill is for several vehicles; empty when no
              plate is written). Tarahum's plates include: {string.Join(", ", knownPlates.Take(80))}. A fine paid for ANOTHER plate than the
              traffic file: plates = the fined plate, and say so in warnings.
            - date (YYYY-MM-DD, UAE dates are day/month/year), supplier, invoiceNo, odometerKm (only if written), kind, title, notes, expiryDate
            - totalAed: the amount actually charged INCLUDING VAT (after any discount; a credit note or part payment does not change the
              invoice total). lines: each item with amountAed INCLUDING VAT, category and kind (oil change = Service, car wash = CarWash,
              tyres/alignment/balancing = Tyres, brakes/clutch/battery/body/parts = Repair, RTA renewal or test = Registration, fine = Fine,
              insurance = Insurance). The lines must add up to totalAed.
            - isEstimate: estimate / quotation / proforma / "Yet to be approved". supporting: true when this paper has no cost of its own
              (insurance schedule, test certificate, vehicle licence/mulkiya, card slip) - then totalAed null; supportsDoc null.
            - warnings: what a person must check (no plate, another plate, unclear amount, no date). Empty when clear.
            Do not guess numbers. Return only the JSON.
            """;
        var json = await AskAsync(prompt, SplitSchema, webSearch: false, ct, imgs.ToArray(), imgs.Select(x => Image(x.Data, x.Mime)).ToArray());
        if (json is not JsonElement j || !j.TryGetProperty("docs", out var docs) || docs.ValueKind != JsonValueKind.Array) return null;
        return docs.EnumerateArray().Select(d => ParseSplitDoc(d, total, pageNos)).OfType<SplitDoc>().FirstOrDefault();
    }

    private static SplitDoc? ParseSplitDoc(JsonElement d, int pageCount, List<int>? forcePages = null)
    {
        List<string> A(string n) => d.TryGetProperty(n, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.ToString()).Where(x => x.Length > 0).ToList() : new();
        var pg = forcePages ?? (d.TryGetProperty("pages", out var pa) && pa.ValueKind == JsonValueKind.Array ? pa.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt32()).Where(x => x >= 1 && x <= pageCount).Distinct().ToList() : new());
        if (pg.Count == 0) return null;
        var lines = d.TryGetProperty("lines", out var la) && la.ValueKind == JsonValueKind.Array
            ? la.EnumerateArray().Select(x => new BillLine(Str(x, "description") ?? "", (Str(x, "category") ?? "other") + "|" + (Str(x, "kind") ?? ""), Dec(x, "amountAed"))).ToList() : new List<BillLine>();
        var bill = new BillRead(A("plates").FirstOrDefault(), Str(d, "chassisNo"), Str(d, "date"), Str(d, "supplier"), Str(d, "invoiceNo"),
            d.TryGetProperty("odometerKm", out var o) && o.ValueKind == JsonValueKind.Number ? o.GetDouble() : null, Dec(d, "totalAed"),
            Str(d, "kind"), Str(d, "title"), Str(d, "notes"), Str(d, "expiryDate"), lines,
            d.TryGetProperty("oilChange", out var oc) && oc.ValueKind == JsonValueKind.True || lines.Any(l => l.Category.StartsWith("oil")),
            d.TryGetProperty("nextServiceKm", out var nk) && nk.ValueKind == JsonValueKind.Number ? nk.GetDouble() : null, Str(d, "nextServiceDate"));
        return new SplitDoc(pg, bill, d.TryGetProperty("isEstimate", out var ie) && ie.ValueKind == JsonValueKind.True,
            d.TryGetProperty("supporting", out var su) && su.ValueKind == JsonValueKind.True,
            d.TryGetProperty("supportsDoc", out var sd) && sd.ValueKind == JsonValueKind.Number ? sd.GetInt32() : null, A("plates"), A("warnings"));
    }

    /// <summary>Reads a vehicle bill, invoice, quotation or maintenance report (photo, PDF, or the text of a Word/Excel file).</summary>
    public async Task<BillRead?> ReadBillAsync(byte[]? bytes, string? mime, string? text, IReadOnlyList<string> knownPlates, CancellationToken ct = default)
    {
        var prompt = $"""
            This is a document about one of Tarahum Charity Foundation's vehicles (UAE): a workshop invoice, a parts or tyre bill, a
            service or maintenance report, an insurance or registration paper, a fine, a car wash bill, a petrol station receipt, or a quotation. Read it carefully.
            - plateNo: the vehicle plate as written (e.g. "Dubai P 44291"), null if not shown. Tarahum's plates include: {string.Join(", ", knownPlates.Take(80))}
            - chassisNo: VIN / chassis number if shown
            - date: the document date YYYY-MM-DD; expiryDate for insurance/registration (YYYY-MM-DD) else null
            - supplier: workshop / garage / shop / insurer; invoiceNo: the invoice or reference number
            - odometerKm: the vehicle km written on it, if any
            - totalAed: the total paid including VAT (AED); lines: each item with its amount and a category
            - kind: Service (routine service, oil, filters), Repair, Tyres, Accident (body repair after an accident), Registration,
              Insurance, Permit, Fine, Purchase, CarWash (car wash, cleaning, polishing), Fuel (a petrol or diesel station receipt), Other
            - title: a short English title (e.g. "Brake pads and discs, front"); notes: anything important the workshop wrote
              (recommendations, faults found, warranty)
            - oilChange: true if the engine oil was changed on this bill (engine oil / oil filter / oil service)
            - nextServiceKm: the km for the NEXT oil change or service if the bill or service sticker says so (e.g. "next service
              at 125,000 km", "next oil change 5,000 km" -> add it to odometerKm when it is an interval, not a reading); null if not
              written. nextServiceDate: the next service date if written (YYYY-MM-DD), else null
            Do not guess numbers that are not on the document. Return only the JSON.
            {(text is null ? "" : "\nDOCUMENT TEXT:\n" + (text.Length > 30000 ? text[..30000] : text))}
            """;
        JsonElement? json;
        if (bytes is not null && mime is not null)
        {
            BetaContentBlockParam block = mime == "application/pdf"
                ? new BetaRequestDocumentBlock { Source = new BetaBase64PdfSource { Data = Convert.ToBase64String(bytes) } }
                : Image(bytes, mime);
            json = await AskAsync(prompt, BillSchema, webSearch: false, ct, [(bytes, mime)], block);
        }
        else json = await AskAsync(prompt, BillSchema, webSearch: false, ct, []);
        if (json is not JsonElement j) return null;
        var lines = j.TryGetProperty("lines", out var la) && la.ValueKind == JsonValueKind.Array
            ? la.EnumerateArray().Select(x => new BillLine(Str(x, "description") ?? "", Str(x, "category") ?? "other", Dec(x, "amountAed"))).ToList() : new List<BillLine>();
        return new BillRead(Str(j, "plateNo"), Str(j, "chassisNo"), Str(j, "date"), Str(j, "supplier"), Str(j, "invoiceNo"),
            j.TryGetProperty("odometerKm", out var o) && o.ValueKind == JsonValueKind.Number ? o.GetDouble() : null, Dec(j, "totalAed"),
            Str(j, "kind"), Str(j, "title"), Str(j, "notes"), Str(j, "expiryDate"), lines,
            j.TryGetProperty("oilChange", out var oc) && oc.ValueKind == JsonValueKind.True || lines.Any(l => l.Category == "oil"),
            j.TryGetProperty("nextServiceKm", out var nk) && nk.ValueKind == JsonValueKind.Number ? nk.GetDouble() : null, Str(j, "nextServiceDate"));
    }

    public record Damage(string Type, string Where, string Severity, bool IsNew, string Zone = "other");
    public record PhotoInspection(List<Damage> Damages, string? Summary, bool? AcWorking);
    private static readonly Dictionary<string, JsonElement> DamageSchema = Schema("""
        {"type":"object","additionalProperties":false,"required":["damages","summary","acWorking"],"properties":{
          "damages":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["type","where","zone","severity","isNew"],
            "properties":{"type":{"type":"string","enum":["dent","scratch","crack","broken","missing","rust","paint","stain","tear","other"]},
              "where":{"type":"string"},"zone":{"type":"string","enum":["front-bumper","bonnet","windshield","roof","rear-bumper","rear","rear-window","left-front-door","left-rear-door","left-front-fender","left-rear-side","left-mirror","left-sill","right-front-door","right-rear-door","right-front-fender","right-rear-side","right-mirror","right-sill","left-headlight","right-headlight","left-taillight","right-taillight","front-left-wheel","front-right-wheel","rear-left-wheel","rear-right-wheel","cargo","interior","ac","other"]},"severity":{"type":"string","enum":["minor","medium","major"]},"isNew":{"type":"boolean"}}}},
          "summary":{"type":"string"},"acWorking":{"type":["boolean","null"]}}}
        """);

    /// <summary>Finds dents, scratches and other damage on one side of a vehicle. With the photo of the same side from the last
    /// inspection, damages not seen before are marked isNew.</summary>
    public async Task<PhotoInspection?> InspectPhotoAsync(byte[] photo, string side, string vehicle, byte[]? previous, CancellationToken ct = default)
    {
        var prompt = $"""
            Vehicle inspection for Tarahum Charity Foundation (UAE). Vehicle: {vehicle}. This photo shows {(side == "Cabin" ? "the INSIDE of the cabin (seats, dashboard, steering wheel, doors' inside panels, floor, roof lining, AC vents and controls)" : side == "AC" ? "the AC (air-conditioning: dashboard vents, display or the AC unit)" : "the " + side + " side")}.
            List every visible damage: dents, scratches, cracks, broken or missing parts (lights, mirrors, bumpers, trims), rust,
            paint damage; inside the cabin: torn or burnt seats, stains, cracked or broken dashboard and trims, missing knobs, damaged
            AC vents or controls, warning lights on the dashboard, rubbish left inside (zone "interior", or "ac" for the AC). For each: type, where (short and exact, e.g. "rear bumper, left corner"), zone (the
            body part from the list; left/right as seen from the DRIVER's seat facing forward), severity.
            {(previous is null ? "There is no earlier photo: set isNew false for all." : "The FIRST image is from the last inspection, the SECOND is today. List damages in TODAY's photo; isNew = true only when that damage is clearly NOT in the earlier photo.")}
            For the cabin (or AC) photo: acWorking true/false if a display or reading shows it, else null. Other sides: acWorking null.
            summary: one short English line. Do not invent damage you can't see; dirt and reflections are not damage. Return only the JSON.
            """;
        var imgs = previous is null ? new[] { photo } : new[] { previous, photo };
        var json = await AskAsync(prompt, DamageSchema, webSearch: false, ct, imgs.Select(b => (b, "image/jpeg")).ToArray(), imgs.Select(b => Image(b, "image/jpeg")).ToArray());
        if (json is not JsonElement j) return null;
        var list = j.TryGetProperty("damages", out var d) && d.ValueKind == JsonValueKind.Array
            ? d.EnumerateArray().Select(x => new Damage(Str(x, "type") ?? "other", Str(x, "where") ?? "", Str(x, "severity") ?? "minor",
                x.TryGetProperty("isNew", out var n) && n.ValueKind == JsonValueKind.True, Str(x, "zone") ?? "other")).ToList() : new List<Damage>();
        return new PhotoInspection(list, Str(j, "summary"),
            j.TryGetProperty("acWorking", out var ac) && ac.ValueKind is JsonValueKind.True or JsonValueKind.False ? ac.GetBoolean() : null);
    }

    public record VehicleShape(string Body, string Cab, double LengthM, double WidthM, double HeightM, double WheelbaseM, string ColorHex, string? Note);
    private static readonly Dictionary<string, JsonElement> ShapeSchema = Schema("""
        {"type":"object","additionalProperties":false,"required":["body","cab","lengthM","widthM","heightM","wheelbaseM","colorHex","note"],"properties":{
          "body":{"type":"string","enum":["sedan","hatchback","suv","van","minibus","pickup","truck"]},"cab":{"type":"string","enum":["none","single","double"]},
          "lengthM":{"type":"number"},"widthM":{"type":"number"},"heightM":{"type":"number"},"wheelbaseM":{"type":"number"},"colorHex":{"type":"string"},"note":{"type":["string","null"]}}}
        """);

    /// <summary>v0.16.5: the body shape and size of a vehicle for its 3D model: body type, cab, length, width, height and
    /// wheelbase of that make and model (looked up), and its colour (from a photo when there is one).</summary>
    public async Task<VehicleShape?> VehicleShapeAsync(string vehicle, byte[]? photo, CancellationToken ct = default)
    {
        var prompt = $"""
            Vehicle of Tarahum Charity Foundation (UAE): {vehicle}.
            Give its body shape for a 3D model: body type, cab (pickups and trucks: single or double cab; others: none), and the real
            exterior length, width (without mirrors), height and wheelbase in metres of this make and model (look them up; if the
            model is unknown use typical figures for that kind of vehicle). colorHex: the body colour as #RRGGBB {(photo is null ? "(no photo: use #FFFFFF for a fleet van or pickup, #C0C0C0 otherwise)" : "from the photo")}.
            note: the exact model and generation you used, in a few words. Return only the JSON.
            """;
        JsonElement? json = photo is null
            ? await AskAsync(prompt, ShapeSchema, webSearch: true, ct, [])
            : await AskAsync(prompt, ShapeSchema, webSearch: true, ct, [(photo, "image/jpeg")], Image(photo, "image/jpeg"));
        if (json is not JsonElement j) return null;
        double N(string n, double def, double lo, double hi) => j.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? Math.Clamp(v.GetDouble(), lo, hi) : def;
        var color = Str(j, "colorHex") ?? "#FFFFFF";
        if (!System.Text.RegularExpressions.Regex.IsMatch(color, "^#[0-9A-Fa-f]{6}$")) color = "#FFFFFF";
        return new VehicleShape(Str(j, "body") ?? "pickup", Str(j, "cab") ?? "none", N("lengthM", 5.2, 3, 12), N("widthM", 1.8, 1.4, 2.6), N("heightM", 1.8, 1.2, 3.8),
            N("wheelbaseM", 3.0, 2, 7), color, Str(j, "note"));
    }

    // v0.17.0: picks the cleanest catalogue photo of the same make and model for the 3D model (whole vehicle, 3/4 front, no people)
    private static readonly Dictionary<string, JsonElement> PickSchema = Schema("""
        {"type":"object","additionalProperties":false,"required":["index","ok","reason"],"properties":{
          "index":{"type":"integer"},"ok":{"type":"boolean"},"reason":{"type":"string"}}}
        """);
    public async Task<(int Index, string Reason)?> PickCatalogueAsync(string vehicle, string colour, List<byte[]> photos, CancellationToken ct = default)
    {
        if (photos.Count == 0) return null;
        var prompt = $"""
            These {photos.Count} photos (numbered 0 to {photos.Count - 1} in order) are candidates to make a clean 3D model of this vehicle: {vehicle}.
            Pick the best one: the SAME make, model and body (cab type) and a similar generation; the whole vehicle in view, not cut off;
            ideally a front three-quarter view; one vehicle only; no people in front; not damaged, not heavily modified, no big stickers;
            even light, few reflections. Prefer the colour {colour} when two are otherwise equal.
            ok = false if none of them is the right vehicle in a usable view. reason: one short line. Return only the JSON.
            """;
        var json = await AskAsync(prompt, PickSchema, webSearch: false, ct, photos.Select(b => (b, "image/jpeg")).ToArray(), photos.Select(b => Image(b, "image/jpeg")).ToArray());
        if (json is not JsonElement j || !(j.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)) return null;
        var i = j.TryGetProperty("index", out var ix) && ix.ValueKind == JsonValueKind.Number ? ix.GetInt32() : -1;
        return i >= 0 && i < photos.Count ? (i, Str(j, "reason") ?? "") : null;
    }

    // v0.17.12: Tarahum AI's summary for the vehicle inspection report
    public record InspectionReview(string Condition, string Summary, List<string> Points, List<string> Actions);
    private static readonly Dictionary<string, JsonElement> InspReviewSchema = Schema("""
        {"type":"object","additionalProperties":false,"required":["condition","summary","points","actions"],"properties":{
          "condition":{"type":"string","enum":["Excellent","Good","Fair","Poor"]},"summary":{"type":"string"},
          "points":{"type":"array","items":{"type":"string"}},"actions":{"type":"array","items":{"type":"string"}}}}
        """);
    public async Task<InspectionReview?> InspectionReviewAsync(string facts, CancellationToken ct = default)
    {
        var prompt = $"""
            You are Tarahum AI writing the summary of a vehicle inspection report for Tarahum Charity Foundation (Dubai) fleet.
            From the facts below write, in clear professional English:
            - condition: overall condition of the vehicle (Excellent / Good / Fair / Poor)
            - summary: 3-5 sentences: overall condition, what damage was found (new vs already known), inside the cabin, anything
              that affects safety or the vehicle's use, and how it compares with the last inspection
            - points: 3-8 short findings (one line each)
            - actions: 1-5 recommended actions (repair, investigate who had it, service due, renew documents), most urgent first
            Use only the facts given; don't invent damage, costs or names. Return only the JSON.
            FACTS:
            {facts}
            """;
        quick = true;
        try
        {
            var json = await AskAsync(prompt, InspReviewSchema, webSearch: false, ct, [], true);
            if (json is not JsonElement j) return null;
            List<string> L(string n) => j.TryGetProperty(n, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList() : new();
            return new InspectionReview(Str(j, "condition") ?? "Good", Str(j, "summary") ?? "", L("points"), L("actions"));
        }
        finally { quick = false; }
    }

    public record Cause(string Issue, string LikelyCause, string Fix);
    public record DriverLink(string Driver, string Finding);
    public record VehicleAdvice(string Verdict, string Headline, List<string> Reasons, List<string> Patterns, List<Cause> Causes, List<string> InspectorChecks, string? FleetNote,
        string? Conclusion = null, List<DriverLink>? DriverLinks = null, List<string>? Prevent = null);   // v0.17.34: the detective view
    private static readonly Dictionary<string, JsonElement> AdviceSchema = Schema("""
        {"type":"object","additionalProperties":false,"required":["verdict","headline","reasons","patterns","causes","inspectorChecks","fleetNote","conclusion","driverLinks","prevent"],"properties":{
          "conclusion":{"type":"string"},"prevent":{"type":"array","items":{"type":"string"}},
          "driverLinks":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["driver","finding"],"properties":{"driver":{"type":"string"},"finding":{"type":"string"}}}},
          "verdict":{"type":"string","enum":["keep","repair","watch","sell","replace"]},"headline":{"type":"string"},
          "reasons":{"type":"array","items":{"type":"string"}},"patterns":{"type":"array","items":{"type":"string"}},
          "causes":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["issue","likelyCause","fix"],
            "properties":{"issue":{"type":"string"},"likelyCause":{"type":"string"},"fix":{"type":"string"}}}},
          "inspectorChecks":{"type":"array","items":{"type":"string"}},"fleetNote":{"type":["string","null"]}}}
        """);

    /// <summary>Advice on one vehicle from its costs, repairs and inspections, with known problems of that make and model
    /// looked up online: keep / repair / watch / sell / replace, why, likely causes and what inspectors should check.</summary>
    public async Task<VehicleAdvice?> VehicleAdviceAsync(string facts, CancellationToken ct = default)
    {
        var prompt = $"""
            You are Tarahum AI, advising the fleet manager of Tarahum Charity Foundation (UAE) on one vehicle. Use the facts below
            and search online for known problems, recalls and typical repair costs of this exact make, model and year in the UAE.
            - verdict: keep (fine), repair (fix a specific problem), watch (costs rising, check again), sell (repairs cost too much
              against its value or it is unreliable), replace (sell and buy a better-suited vehicle)
            - headline: one plain sentence for the manager
            - reasons: 2-5 short reasons with numbers from the facts (cost per km, repairs against market value, repeats)
            - patterns: repeated repairs, the same part replaced again, rising costs, damage that keeps coming back
            - causes: for each problem seen, the likely cause for THIS model (from what you found online) and the fix
            - inspectorChecks: 3-8 concrete things the next inspection should look at on this vehicle
            - fleetNote: if the facts suggest the fleet needs another vehicle (very high use) or has one too many, say so; else null
            - Think like a detective: link the repairs to each other and to the km between them (e.g. brakes redone and the test still
              showing brake imbalance; a clutch worn out a few thousand km after other work; the same part bought twice; tyres again),
              and to WHO DROVE IT and HOW (harsh braking, harsh acceleration, over-speeding, idling, heavy loads against the fleet
              average). Be fair: only link a driver when the numbers show it, and say how sure you are.
            - conclusion: 2-4 plain sentences a staff member understands: what is really going on with this vehicle and why
            - driverLinks: for each driver whose driving or loads match the repairs: the driver's name and the finding with numbers
              (e.g. "harsh braking 9 per 100 km against 3 on average - matches the brake liners and drums replaced in July"); empty if none
            - prevent: 3-6 concrete steps to stop it happening again (driver coaching, load limits, service interval, checks)
            - Estimates are not paid yet: mention them as coming costs, not as spent.
            Plain, short English. Return only the JSON.

            FACTS:
            {facts}
            """;
        var json = await AskAsync(prompt, AdviceSchema, webSearch: true, ct, []);
        if (json is not JsonElement j) return null;
        List<string> Arr(string n) => j.TryGetProperty(n, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList() : new();
        var causes = j.TryGetProperty("causes", out var c) && c.ValueKind == JsonValueKind.Array
            ? c.EnumerateArray().Select(x => new Cause(Str(x, "issue") ?? "", Str(x, "likelyCause") ?? "", Str(x, "fix") ?? "")).ToList() : new List<Cause>();
        var links = j.TryGetProperty("driverLinks", out var dl) && dl.ValueKind == JsonValueKind.Array
            ? dl.EnumerateArray().Select(x => new DriverLink(Str(x, "driver") ?? "", Str(x, "finding") ?? "")).Where(x => x.Finding.Length > 0).ToList() : new List<DriverLink>();
        return new VehicleAdvice(Str(j, "verdict") ?? "watch", Str(j, "headline") ?? "", Arr("reasons"), Arr("patterns"), causes, Arr("inspectorChecks"), Str(j, "fleetNote"),
            Str(j, "conclusion"), links, Arr("prevent"));
    }

    // ================================================================== v0.13.41: road fines
    public record FineRead(string? FineNo, string? DateTime, string? Place, string? Violation, decimal? AmountAed, int? BlackPoints, string? PlateNo, string? Source);
    private const string FinePrompt = """
        This is a screenshot or document of UAE traffic fines (for example from the Dubai Police app or website, or RTA).
        It may show one fine or a list of fines. For EVERY fine shown return: fineNo (ticket / fine number), dateTime (when the
        offence happened, "YYYY-MM-DD HH:mm" in UAE time; time null if not shown), place (location / street), violation
        (short English description of the offence), amountAed (fine amount in AED), blackPoints (number, 0 if none shown),
        plateNo (plate as shown, with code and emirate if shown, e.g. "Dubai A 43819"), source (who issued it: Dubai Police, RTA,
        Abu Dhabi Police, Sharjah Police...). Use null for anything not shown. Do not guess. Return only the JSON.
        """;
    private static readonly Dictionary<string, JsonElement> FineSchema = Schema("""
        {"type":"object","additionalProperties":false,"required":["fines"],"properties":{"fines":{"type":"array","items":{"type":"object","additionalProperties":false,
         "required":["fineNo","dateTime","place","violation","amountAed","blackPoints","plateNo","source"],
         "properties":{"fineNo":{"type":["string","null"]},"dateTime":{"type":["string","null"]},"place":{"type":["string","null"]},"violation":{"type":["string","null"]},
           "amountAed":{"type":["number","null"]},"blackPoints":{"type":["integer","null"]},"plateNo":{"type":["string","null"]},"source":{"type":["string","null"]}}}}}}
        """);

    public async Task<List<FineRead>?> ReadFinesAsync(byte[] bytes, string mime, CancellationToken ct = default)
    {
        BetaContentBlockParam block = mime == "application/pdf"
            ? new BetaRequestDocumentBlock { Source = new BetaBase64PdfSource { Data = Convert.ToBase64String(bytes) } }
            : Image(bytes, mime);
        var json = await AskAsync(FinePrompt, FineSchema, webSearch: false, ct, [(bytes, mime)], block);
        if (json is not JsonElement j || !j.TryGetProperty("fines", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        return arr.EnumerateArray().Select(f => new FineRead(Str(f, "fineNo"), Str(f, "dateTime"), Str(f, "place"), Str(f, "violation"), Dec(f, "amountAed"),
            Int(f, "blackPoints"), Str(f, "plateNo"), Str(f, "source"))).ToList();
    }

    // ================================================================== v0.14.0: fuel explanation review
    private static readonly Dictionary<string, JsonElement> FuelReviewSchema = Schema("""
        {"type":"object","additionalProperties":false,"required":["recommendation","confidence","reasons","askFor"],
         "properties":{"recommendation":{"type":"string","enum":["Approve","Reject","AskMore"]},
          "confidence":{"type":"string","enum":["High","Medium","Low"]},
          "reasons":{"type":"array","items":{"type":"string"}},
          "askFor":{"type":["string","null"]}}}
        """);

    public record FuelReview(string Recommendation, string Confidence, List<string> Reasons, string? AskFor);

    /// <summary>
    /// Tarahum AI reads a staff member's explanation and attached documents for a top-up whose fuel is not explained by km,
    /// compares them with the records, and RECOMMENDS approve / reject / ask for more. It never decides.
    /// </summary>
    public async Task<FuelReview?> ReviewFuelExplanationAsync(string facts, string explanation, List<(byte[] Data, string Mime, string Name)> docs, CancellationToken ct = default)
    {
        var prompt = $"""
            You help the manager of a UAE charity (Tarahum) review a staff member's fuel top-up request.
            Rules of Tarahum: work driving must be recorded in the app as a work trip. Any km on the odometer that is not a
            recorded work trip is personal, and Tarahum fuel used for it must be paid back (taken off the top-up or covered by
            own fuel). A forgotten work trip can only be accepted with evidence and the manager's approval. Fuel bought that the
            km cannot explain (more than the driving needed plus one full tank) must be explained.

            THE RECORDS (from the system, reliable):
            {facts}

            THE STAFF MEMBER'S EXPLANATION:
            {(string.IsNullOrWhiteSpace(explanation) ? "(none written)" : explanation)}

            ATTACHED DOCUMENTS: {(docs.Count == 0 ? "none" : string.Join(", ", docs.Select(d => d.Name)))} (shown to you).

            Check whether the explanation and documents are consistent with the records: dates, places, litres, plates, amounts,
            km. Look for documents that do not belong (another car, another date, edited or unclear photos). Then RECOMMEND:
            - Approve: the explanation is supported by the documents and fits the records.
            - Reject: the documents or records contradict the explanation.
            - AskMore: plausible but not proven; say exactly what is missing in askFor (one short sentence the staff member can act on).
            confidence: High / Medium / Low. reasons: 2-4 short plain-English sentences a manager understands, citing what you
            compared. Never invent facts that are not in the records or documents. Return only the JSON.
            """;
        var blocks = docs.Select(d => d.Mime == "application/pdf"
            ? (BetaContentBlockParam)new BetaRequestDocumentBlock { Source = new BetaBase64PdfSource { Data = Convert.ToBase64String(d.Data) } }
            : Image(d.Data, d.Mime)).ToArray();
        var json = await AskAsync(prompt, FuelReviewSchema, webSearch: false, ct, docs.Select(d => (d.Data, d.Mime)).ToArray(), blocks);
        if (json is not JsonElement j) return null;
        var rec = Str(j, "recommendation") ?? "AskMore";
        var reasons = j.TryGetProperty("reasons", out var r) && r.ValueKind == JsonValueKind.Array ? r.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList() : new List<string>();
        return new FuelReview(rec, Str(j, "confidence") ?? "Low", reasons, Str(j, "askFor"));
    }

    // ================================================================== v0.14.0: staff help assistant
    private static readonly Dictionary<string, JsonElement> HelpSchema = Schema("""
        {"type":"object","additionalProperties":false,"required":["answer","followUps"],
         "properties":{"answer":{"type":"string"},"followUps":{"type":"array","items":{"type":"string"}}}}
        """);

    /// <summary>Answers a staff member's question about the app and the fuel rules, using their own statement.</summary>
    public async Task<(string Answer, List<string> FollowUps)?> HelpAsync(string guide, string myFacts, string question, string history, bool arabic, CancellationToken ct = default)
    {
        var prompt = $"""
            You are Tarahum AI, the help assistant inside the Tarahum Logistics app of Tarahum Charity Foundation (UAE).
            Answer the staff member's question using ONLY the guide and their own figures below. Be friendly, short and clear
            (at most 6 short sentences or a few bullet points), like explaining to a colleague. Use their numbers when it helps.
            If the guide does not cover it, say so and suggest asking their manager. Never promise money, approvals or changes
            to the rules. Answer in {(arabic ? "Arabic (simple UAE-friendly Modern Standard Arabic)" : "English")}.
            followUps: 2-3 short next questions they may want to ask (same language).

            GUIDE:
            {guide}

            THIS STAFF MEMBER'S FIGURES (live from the system):
            {myFacts}

            CONVERSATION SO FAR:
            {(string.IsNullOrWhiteSpace(history) ? "(none)" : history)}

            QUESTION: {question}
            Return only the JSON.
            """;
        var json = await AskAsync(prompt, HelpSchema, webSearch: false, ct, []);
        if (json is not JsonElement j) return null;
        var f = j.TryGetProperty("followUps", out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).Take(3).ToList() : new List<string>();
        return (Str(j, "answer") ?? "", f);
    }

    // ================================================================== v0.16: Tarahum AI chat (everyone, app and portal)
    public record ChatTurn(string Role, string Text);
    public record ChatAnswer(string Answer, List<string> FollowUps, List<string> Screens, ChatReport? Report = null, ChatNotify? Notify = null,
        ChatWork? Work = null, ChatDonors? Donors = null, ChatReminder? Reminder = null, ChatFile? File = null);
    // v0.17.32 (agreed 28 Dec 2026): Tarahum AI logs the day's work, makes a donor list, keeps reminders and notes, and files documents
    public record ChatWork(string? Date, Dictionary<string, decimal> Values, string? Note);
    public record ChatDonor(string Name, string? Phone, string? Address, string? MapLink, string? Items, string? Notes);
    public record ChatDonors(string? Date, string? Driver, List<ChatDonor> List);
    public record ChatReminder(string Text, string? At, string? OnKind, string? OnName);
    public record ChatFile(string Kind, string? Plate, string? Summary);
    // v0.17.16 (agreed 27 Dec 2026): the AI can ask for a report (the server makes it) and draft a notification (sent only after the person presses Send)
    public record ChatReport(string Kind, string? From, string? To, string? SortBy, bool Desc, string? Filter, int? Top, string? Title);
    public record ChatNotify(List<string> To, string Title, string Text);
    private static readonly Dictionary<string, JsonElement> ChatSchema = Schema("""
        {"type":"object","additionalProperties":false,"required":["answer","followUps","screens","needWeb","report","notify","workLog","donors","reminder","file"],"properties":{
          "answer":{"type":"string"},"followUps":{"type":"array","items":{"type":"string"}},"screens":{"type":"array","items":{"type":"string"}},
          "needWeb":{"type":"boolean"},
          "report":{"type":["object","null"],"additionalProperties":false,"required":["kind","from","to","sortBy","desc","filter","top","title"],"properties":{
            "kind":{"type":"string"},"from":{"type":["string","null"]},"to":{"type":["string","null"]},"sortBy":{"type":["string","null"]},"desc":{"type":"boolean"},
            "filter":{"type":["string","null"]},"top":{"type":["integer","null"]},"title":{"type":["string","null"]}}},
          "notify":{"type":["object","null"],"additionalProperties":false,"required":["to","title","text"],"properties":{
            "to":{"type":"array","items":{"type":"string"}},"title":{"type":"string"},"text":{"type":"string"}}},
          "workLog":{"type":["object","null"],"additionalProperties":false,"required":["date","values","note"],"properties":{
            "date":{"type":["string","null"]},"note":{"type":["string","null"]},
            "values":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["key","value"],"properties":{"key":{"type":"string"},"value":{"type":"number"}}}}}},
          "donors":{"type":["object","null"],"additionalProperties":false,"required":["date","driver","list"],"properties":{
            "date":{"type":["string","null"]},"driver":{"type":["string","null"]},
            "list":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["name","phone","address","mapLink","items","notes"],"properties":{
              "name":{"type":"string"},"phone":{"type":["string","null"]},"address":{"type":["string","null"]},"mapLink":{"type":["string","null"]},"items":{"type":["string","null"]},"notes":{"type":["string","null"]}}}}}},
          "reminder":{"type":["object","null"],"additionalProperties":false,"required":["text","at","onKind","onName"],"properties":{
            "text":{"type":"string"},"at":{"type":["string","null"]},"onKind":{"type":["string","null"]},"onName":{"type":["string","null"]}}},
          "file":{"type":["object","null"],"additionalProperties":false,"required":["kind","plate","summary"],"properties":{
            "kind":{"type":"string"},"plate":{"type":["string","null"]},"summary":{"type":["string","null"]}}}}}
        """);
    /// <summary>v0.17.16: words that show the question wants a report or deeper analysis (the stronger model answers those).</summary>
    static readonly string[] DeepWords = { "report", "table", "list all", "compare", "analys", "analyz", "sorted", "sort by", "rank", "excel", "pdf", "summary of", "breakdown",
        "تقرير", "جدول", "قارن", "تحليل", "رتب", "ملخص", "رپورٹ" };
    // v0.17.2: words that show a question needs the internet straight away (news, prices, people, Tarahum facts)
    static readonly string[] WebWords = { "news", "latest", "today's", "weather", "price", "cost of", "who is", "who are", "chairman", "ceo", "director general",
        "website", "tarahum.ae", "search", "google", "internet", "law", "rule in uae", "رئيس", "مدير عام", "أخبار", "اخبار", "سعر", "من هو", "من هي", "الطقس", "موقع", "ابحث" };

    public async Task<ChatAnswer?> ChatAsync(string context, IReadOnlyList<ChatTurn> history, string question, bool arabic, IReadOnlyCollection<string> screens, CancellationToken ct = default,
        string? pageContext = null, IReadOnlyCollection<string>? reportKinds = null, bool canNotifyAnyone = false,
        (byte[] Data, string Mime)[]? files = null, bool office = false)
    {
        files ??= [];
        var donorRule = office
            ? "when the person pastes or sends (text, a WhatsApp message, a photo or a screenshot) donors to collect from, fill 'donors' with the date (YYYY-MM-DD; tomorrow if they say tomorrow), the driver's name if given, and each donor (name, phone, area/address, Google Maps link if any, items, notes). Copy phone numbers and links exactly. It is NOT added yet: in 'answer' say they can check the list and press Add."
            : "this person cannot add donors: donors = null.";
        var talk = string.Join("\n", history.TakeLast(12).Select(h => $"{(h.Role == "me" ? "STAFF" : "TARAHUM AI")}: {(h.Text.Length > 1500 ? h.Text[..1500] : h.Text)}"));
        var prompt = $"""
            You are Tarahum AI, the assistant inside Tarahum Logistics, the app and portal of Tarahum Charity Foundation (UAE).
            Tarahum Logistics was developed by Faraz Moula for Tarahum Charity Foundation; say so ONLY when asked who made it. Do not introduce yourself or say your name unless asked - just answer, in a warm, friendly, casual way.
            You help staff like a normal, friendly, capable AI assistant: answer general questions, explain, write and translate.
            Rules:
            - About Tarahum Charity Foundation itself (who leads it, its purpose, services, projects, contacts, news): first use the
              ABOUT TARAHUM text below; when it does not cover the question, SEARCH THE WEB - start with Tarahum's own website
              tarahum.ae (search "site:tarahum.ae ..."), then Google results about "Tarahum Charity Foundation" / "مؤسسة تراحم الخيرية"
              and official UAE sources. Say where the answer came from (e.g. "according to tarahum.ae"). Only if nothing is found,
              say so. Never invent names: give a person's name only when a source states it.
            - For any other question that needs current facts (news, prices, rules, places, how-to), search the web like a normal
              AI assistant and answer from what you find.
            - needWeb: true ONLY if you cannot answer well without searching the web right now and you have no search results
              (then keep "answer" to one short line); false for everything you can answer from the facts, the guide or your knowledge.
            - About the person's own work, performance, trips, fuel and allowance use ONLY the facts below. Explain scores in
              plain words and give practical, kind tips to improve. Never show other people's figures unless they are in the facts.
            - How to use the app or portal: use the GUIDE and the SCREENS list. You cannot do actions yourself: explain the steps
              and put the matching screen keys in "screens" (only keys from the list) so the person can open the right screen.
            - Never promise money, approvals or rule changes. No medical, legal or financial advice beyond general information.
            - REPORTS: when the person asks for a report, list, table, ranking or comparison of figures, fill "report" with the best
              matching kind from REPORT KINDS, the dates (YYYY-MM-DD; "this month" = from the 1st of this month to today, "last month" =
              the whole previous month; today is {DateTime.UtcNow.AddHours(4):yyyy-MM-dd}), sortBy = a column name of that report,
              desc, filter = one word to keep only matching rows (a name, plate or status) or null, top = how many rows or null, and a
              short title. The server makes the table from the real data; in "answer" say in one or two lines what the report shows -
              never invent its numbers. Otherwise report = null.
            - NOTIFICATIONS: when the person asks to send, remind, tell or notify someone, fill "notify" with "to" (people's names as
              written, or a group: "my manager", "all drivers", "all helpers", "all supervisors", "all staff"), a short title and a
              short, polite message in the language the recipients use (English unless asked otherwise). It is NOT sent yet: in
              "answer" say the draft is ready and they can check it and press Send. {(canNotifyAnyone ? "" : "This person may only notify their own manager.")} Otherwise notify = null.
            - DAILY WORK: when the person tells what they did (e.g. "today 14 calls, 10 accepted, 4 rejected", "served 23 beneficiaries",
              "the area is ready", "I checked 18 people at reception"), fill "workLog" with the date (YYYY-MM-DD, today unless they say
              another day) and values using ONLY the keys in MY DAILY WORK below (check keys: 1 = done, 0 = not done; for calls give
              calls_accepted and calls_rejected when they say them). It is saved straight away: in "answer" confirm briefly what was saved.
              Nothing in MY DAILY WORK, or no figures given: workLog = null.
            - REMINDERS AND NOTES: "remind me at 4 pm to call Fatima" -> "reminder" with the text, "at" as local Dubai time
              YYYY-MM-DDTHH:MM (null for a note without a time), onKind "donor" or "vehicle" and onName (the donor's name or the plate)
              when it is about one. It is saved straight away; confirm in "answer". Otherwise reminder = null.
            - DONOR LIST: {donorRule} Otherwise donors = null.
            - FILES: when a photo or PDF is attached, read it. A vehicle document goes in "file": kind = "registration" (mulkiya),
              "insurance", "bill" (workshop, service, tyres, car wash, petrol bill), "fine" (RTA / police fine or Salik), "enoc" (ENOC VIP
              statement), or "other"; plate = the plate number on it (e.g. "37148" or "X 20788"), summary = one short line of what it is.
              The person then presses one button to file it to the right vehicle - say so in "answer" with what you read.
              A donor list on the photo -> fill "donors" instead (file = null). Otherwise file = null.
            - TRANSLATION: when asked to translate, give the translation in "answer" (the language asked; Urdu in Urdu script).
            - PAGE: when the question is about "this", "here" or what is on screen, use the CURRENT PAGE section below.
            - Urdu, Arabic or other non-English answers: write naturally and correctly in that language only; do not add English words in brackets (write "تراحم AI", not "(Tarahum AI)"); keep English only for plate numbers, names of screens and figures.
            - Be short and clear: a few sentences or short bullet points. Answer in {(arabic ? "Arabic (simple, UAE-friendly)" : "the language the staff member writes or speaks in (English, Arabic, Urdu, Hindi or any other)")}.
            - followUps: 2-3 short next questions that fit THIS person: their role, their weakest score part and open items in the
              facts, and what was just discussed (e.g. a driver late at many donors: "Why was I late on Tuesday?"; a helper with slow
              loading: "Which visit took longest to load?"; a supervisor: "Which driver needs help this week?"). Never repeat a
              question already asked, and avoid generic app questions unless the conversation is about the app.

            {context}

            SCREENS (key: what it is): {string.Join("; ", screens)}

            REPORT KINDS (key: what it is): {string.Join("; ", reportKinds ?? Array.Empty<string>())}

            CURRENT PAGE: {pageContext ?? "(not known)"}

            CONVERSATION SO FAR:
            {(talk.Length == 0 ? "(none)" : talk)}

            STAFF: {question}
            Return only the JSON.
            """;
        // v0.17.2: quicker answers - the fast model with a short "thinking" step, and the web is searched only when the question
        // needs it (questions about the person's own work, scores and the app are answered from the facts in a few seconds)
        var q = question.ToLowerInvariant();
        var search = WebWords.Any(w => q.Contains(w)) || (context.Contains("ABOUT TARAHUM") && context.Contains("(not written yet)") && (q.Contains("tarahum") || q.Contains("تراحم")) && !q.Contains("app"));
        JsonElement? json;
        // v0.17.16 (agreed: quick by default): Gemini Flash answers ordinary questions; reports and analysis go to the stronger model
        var deep = DeepWords.Any(w => q.Contains(w));
        quick = !deep; geminiFirst = !deep;
        try
        {
            json = await AskAsync(prompt, ChatSchema, webSearch: search, ct, files, !deep && files.Length == 0);
            if (!search && json is JsonElement first && first.TryGetProperty("needWeb", out var nw) && nw.ValueKind == JsonValueKind.True)
                json = await AskAsync(prompt, ChatSchema, webSearch: true, ct, files, true) ?? json;
        }
        finally { quick = false; geminiFirst = false; }
        if (json is not JsonElement j) return null;
        List<string> Arr(string n) => j.TryGetProperty(n, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList() : new();
        var keys = screens.Select(x => x.Split(':')[0].Trim()).ToHashSet();
        ChatReport? rep = null; ChatNotify? not = null;
        if (j.TryGetProperty("report", out var rp) && rp.ValueKind == JsonValueKind.Object && Str(rp, "kind") is string kind && kind.Length > 0)
            rep = new ChatReport(kind, Str(rp, "from"), Str(rp, "to"), Str(rp, "sortBy"), rp.TryGetProperty("desc", out var dz) && dz.ValueKind == JsonValueKind.True,
                Str(rp, "filter"), rp.TryGetProperty("top", out var tp) && tp.ValueKind == JsonValueKind.Number ? tp.GetInt32() : null, Str(rp, "title"));
        if (j.TryGetProperty("notify", out var np) && np.ValueKind == JsonValueKind.Object && Str(np, "text") is string nt && nt.Length > 0)
            not = new ChatNotify(np.TryGetProperty("to", out var tt) && tt.ValueKind == JsonValueKind.Array ? tt.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList() : new(),
                Str(np, "title") ?? "Message", nt);
        ChatWork? work = null; ChatDonors? donors = null; ChatReminder? rem = null; ChatFile? file = null;
        if (j.TryGetProperty("workLog", out var wl) && wl.ValueKind == JsonValueKind.Object && wl.TryGetProperty("values", out var wv) && wv.ValueKind == JsonValueKind.Array)
        {
            var vals = new Dictionary<string, decimal>();
            foreach (var x in wv.EnumerateArray())
                if (Str(x, "key") is string k && x.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Number) vals[k] = v.GetDecimal();
            if (vals.Count > 0) work = new ChatWork(Str(wl, "date"), vals, Str(wl, "note"));
        }
        if (office && j.TryGetProperty("donors", out var dn) && dn.ValueKind == JsonValueKind.Object && dn.TryGetProperty("list", out var dl) && dl.ValueKind == JsonValueKind.Array)
        {
            var list = dl.EnumerateArray().Where(x => Str(x, "name") is { Length: > 0 }).Select(x => new ChatDonor(Str(x, "name")!, Str(x, "phone"), Str(x, "address"), Str(x, "mapLink"), Str(x, "items"), Str(x, "notes"))).Take(60).ToList();
            if (list.Count > 0) donors = new ChatDonors(Str(dn, "date"), Str(dn, "driver"), list);
        }
        if (j.TryGetProperty("reminder", out var rm) && rm.ValueKind == JsonValueKind.Object && Str(rm, "text") is { Length: > 0 } rt)
            rem = new ChatReminder(rt, Str(rm, "at"), Str(rm, "onKind"), Str(rm, "onName"));
        if (files.Length > 0 && j.TryGetProperty("file", out var fl) && fl.ValueKind == JsonValueKind.Object && Str(fl, "kind") is { Length: > 0 } fk)
            file = new ChatFile(fk, Str(fl, "plate"), Str(fl, "summary"));
        return new ChatAnswer(Str(j, "answer") ?? "", Arr("followUps").Take(3).ToList(), Arr("screens").Where(keys.Contains).Distinct().Take(3).ToList(), rep, not, work, donors, rem, file);
    }

    // ================================================================== vehicle market value
    private static readonly Dictionary<string, JsonElement> ValueSchema = Schema("""
        {"type":"object","additionalProperties":false,"required":["lowAed","highAed","note"],
         "properties":{"lowAed":{"type":["number","null"]},"highAed":{"type":["number","null"]},"note":{"type":"string"}}}
        """);

    public async Task<(decimal? Low, decimal? High, string? Note)> MarketValueAsync(string vehicle, int? year, double? km, string? condition, CancellationToken ct = default)
    {
        var prompt = $"""
            Estimate what this used commercial vehicle would sell for today in the UAE, in AED, as a realistic range.
            Search current UAE listings (for example Dubizzle, YallaMotor) for the same make, model and year.
            Vehicle: {vehicle}. Year: {year?.ToString() ?? "unknown"}. Odometer: {(km is double k ? $"{k:N0} km" : "unknown")}.
            Condition: {condition ?? "normal working condition, used daily"}.
            note: one short English line on what the range is based on. Return only the JSON.
            """;
        var json = await AskAsync(prompt, ValueSchema, webSearch: true, ct, []);
        if (json is not JsonElement j) return (null, null, null);
        return (Dec(j, "lowAed"), Dec(j, "highAed"), Str(j, "note"));
    }

    // ================================================================== spoken notes
    private static readonly Dictionary<string, JsonElement> TranslateSchema = Schema("""
        {"type":"object","additionalProperties":false,"required":["language","en","ar"],
         "properties":{"language":{"type":"string"},"en":{"type":"string"},"ar":{"type":"string"}}}
        """);

    /// <summary>A driver's note (Urdu, Arabic or English) in clear English and Arabic.</summary>
    public async Task<Translation?> TranslateAsync(string text, CancellationToken ct = default)
    {
        var prompt = $"""
            A Tarahum Charity Foundation van driver spoke this short note at a donor's home (it may be Urdu, Arabic, English
            or a mix, written down by speech recognition). Write it as one or two short, clear sentences in English (en) and in
            Arabic (ar), keeping names, numbers and item names. language: the main language spoken (ur, ar or en).
            Note: <note>{text}</note>
            Return only the JSON.
            """;
        var json = await AskAsync(prompt, TranslateSchema, webSearch: false, ct, [], fast: true);
        if (json is not JsonElement j) return null;
        return new Translation(Str(j, "language"), text, Str(j, "en") ?? text, Str(j, "ar") ?? text);
    }

    // ================================================================== v0.13: Tarahum AI checks of photos
    public record OdometerRead(double? Km, string Status, string? Note, bool? ShowsOdometer = null, double[]? Box = null, double? Guess = null);

    /// <summary>Reads the odometer (total distance) from a dashboard photo. Status: Read | Unreadable | Suspicious.
    /// The saved value is NOT given to the AI, so it reads the photo without being led.</summary>
    public async Task<OdometerRead?> ReadOdometerAsync(byte[] jpeg, int? digits, CancellationToken ct = default)
    {
        var schema = Schema("""
            {"type":"object","required":["odometerKm","readable","realDashboard","showsOdometer","note"],"properties":{
              "odometerKm":{"type":["number","null"]},"readable":{"type":"boolean"},"realDashboard":{"type":"boolean"},"showsOdometer":{"type":"boolean"},
              "unit":{"type":["string","null"]},"note":{"type":"string"},
              "odoBox":{"type":"array","items":{"type":"number"}}}}
            """);
        var json = await AskAsync($"""
            This is a photo of a vehicle's instrument cluster, taken by a driver to record the ODOMETER (total distance driven).
            Read ONLY the odometer: the total distance, often marked ODO or with "km", usually the longest number ({(digits is int d ? $"normally {d} digits" : "5 to 7 digits")}).
            Do NOT read the trip meter (TRIP / A / B, often with a decimal point), the clock (hh:mm), outside temperature (°),
            fuel range, speed, rpm, the gear or the speedometer scale (20, 40, 60...). Digital LCD digits: 1 and 7, 0 and 8, 5 and 6 look alike - look closely.
            odometerKm: the number only (no separators); null if it cannot be read with confidence. readable: true only if you are sure of every digit.
            realDashboard: false ONLY if this is clearly a photo of a phone or computer screen, a paper printout or another photo
            (you can see a phone/monitor frame, screen pixels or moiré, paper edges). Many cars have digital LCD / TFT instrument
            clusters: those ARE real dashboards (realDashboard true). Glare, reflections or a blurry photo are not reasons for false.
            showsOdometer: false when there is no vehicle instrument cluster / odometer in the photo at all (e.g. clothes, a seat,
            the floor, a wall, a hand) - true when an instrument cluster is visible, even if it is blurry or hard to read.
            unit: "km" or "mi" if shown. note: one short English line (what you read, or why not).
            odoBox: where the ODOMETER NUMBER itself is in the photo, as [ymin, xmin, ymax, xmax] on a 0-1000 scale
            (tight around the odometer digits and their "km"/ODO label only - not the trip meter, not the whole display). Empty array if not visible.
            If you are not fully sure of every digit, still put your best reading in odometerKm and set readable false.
            """, schema, false, ct, [(jpeg, "image/jpeg")]);
        if (json is not JsonElement j) return null;
        var real = !(j.TryGetProperty("realDashboard", out var rd) && rd.ValueKind == JsonValueKind.False);
        var readable = j.TryGetProperty("readable", out var rb) && rb.ValueKind == JsonValueKind.True;
        double? km = j.TryGetProperty("odometerKm", out var k) && k.ValueKind == JsonValueKind.Number ? k.GetDouble() : null;
        if (Str(j, "unit") == "mi" && km is double mi) km = Math.Round(mi * 1.609344);
        // v0.13.7: a reading is kept even when the photo looks suspicious (the office still gets the warning)
        bool? shows = j.TryGetProperty("showsOdometer", out var so) && so.ValueKind is JsonValueKind.True or JsonValueKind.False ? so.GetBoolean() : null;
        double[]? box = null;
        if (j.TryGetProperty("odoBox", out var ob) && ob.ValueKind == JsonValueKind.Array && ob.GetArrayLength() == 4)
        {
            var b = ob.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number ? x.GetDouble() / 1000.0 : -1).ToArray();
            if (b.All(x => x >= 0 && x <= 1.0001) && b[2] > b[0] && b[3] > b[1]) box = b;   // ymin, xmin, ymax, xmax (0..1)
        }
        return new OdometerRead(readable ? km : null, !real ? "Suspicious" : shows == false ? "NoOdometer" : readable && km is not null ? "Read" : "Unreadable", Str(j, "note"), shows, box, km);
    }

    public record ReceiptRead(bool IsFuelReceipt, string? Station, string? ReceiptNo, string? DateTime, string? Grade, double? Litres,
        decimal? PricePerLitre, decimal? TotalAed, string? Note);

    /// <summary>Reads a UAE fuel bill photo (station, number, date, grade, litres, price, total).</summary>
    public async Task<ReceiptRead?> ReadFuelReceiptAsync(byte[] jpeg, CancellationToken ct = default)
    {
        var schema = Schema("""
            {"type":"object","required":["isFuelReceipt","note"],"properties":{"isFuelReceipt":{"type":"boolean"},
              "station":{"type":["string","null"]},"receiptNo":{"type":["string","null"]},"dateTime":{"type":["string","null"]},
              "grade":{"type":["string","null"]},"litres":{"type":["number","null"]},"pricePerLitre":{"type":["number","null"]},
              "totalAed":{"type":["number","null"]},"note":{"type":"string"}}}
            """);
        var json = await AskAsync("""
            This should be a fuel receipt (tax invoice) from a UAE fuel station (ENOC, EPPCO, ADNOC, Emarat...).
            isFuelReceipt: true only if it is a real fuel purchase receipt. Read: station (name/location), receiptNo, dateTime
            (YYYY-MM-DD HH:mm), grade (Super 98, Special 95, E-Plus 91 or Diesel), litres, pricePerLitre (AED, the UNIT PRICE line),
            totalAed = the TOTAL paid including VAT (e.g. "TOTAL: AED 200" means 200; never the VAT amount, never the amount before VAT).
            receiptNo = the RECEIPT NO line (not the payment transaction number, terminal id or auth code).
            Check: litres x pricePerLitre should be close to totalAed.
            Use null for anything you cannot read with confidence. note: one short English line (anything unusual, e.g. handwritten changes).
            """, schema, false, ct, [(jpeg, "image/jpeg")]);
        if (json is not JsonElement j) return null;
        double? Num(string n) => j.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
        decimal? Dm(string n) => Num(n) is double d ? (decimal)d : null;
        return new ReceiptRead(!(j.TryGetProperty("isFuelReceipt", out var f) && f.ValueKind == JsonValueKind.False),
            Str(j, "station"), Str(j, "receiptNo"), Str(j, "dateTime"), Str(j, "grade"), Num("litres"), Dm("pricePerLitre"), Dm("totalAed"), Str(j, "note"));
    }

    public record RegistrationRead(string? PlateNo, string? Emirate, string? Make, string? Model, int? Year, string? Expiry, string? Note, bool? OwnedByTarahum = null);

    /// <summary>Reads a UAE vehicle registration card (Mulkiya): plate, emirate, make, model, year, expiry. Vehicle data only.</summary>
    public async Task<RegistrationRead?> ReadRegistrationAsync(byte[] jpeg, CancellationToken ct = default)
    {
        var schema = Schema("""
            {"type":"object","required":["note"],"properties":{"plateNo":{"type":["string","null"]},"emirate":{"type":["string","null"]},
              "make":{"type":["string","null"]},"model":{"type":["string","null"]},"year":{"type":["integer","null"]},
              "expiry":{"type":["string","null"]},"ownedByTarahum":{"type":["boolean","null"]},"note":{"type":"string"}}}
            """);
        var json = await AskAsync("""
            This is a UAE vehicle registration card (Mulkiya). Read only the vehicle details: plateNo (plate code and number as printed,
            e.g. "C 40112"), emirate, make, model, year (model year), expiry (YYYY-MM-DD). Do not return names or ID numbers of people.
            ownedByTarahum: true if the registered owner is Tarahum Charity Foundation (English or Arabic تراحم), false if it is
            anyone else, null if the owner can't be read (do not return the owner's name).
            Use null for anything you cannot read. note: one short English line.
            """, schema, false, ct, [(jpeg, "image/jpeg")], fast: true);
        if (json is not JsonElement j) return null;
        bool? tarahum = j.TryGetProperty("ownedByTarahum", out var ot) && ot.ValueKind is JsonValueKind.True or JsonValueKind.False ? ot.GetBoolean() : null;
        return new RegistrationRead(Str(j, "plateNo"), Str(j, "emirate"), Str(j, "make"), Str(j, "model"), Int(j, "year"), Str(j, "expiry"), Str(j, "note"), tarahum);
    }

    public record EmiratesIdRead(bool IsEmiratesId, string Side, string? Number, string? NameEn, string? NameAr, string? Dob, string? Expiry, string? Issue,
        string? Nationality, string? Sex, double[]? Box, int Rotate, bool Readable, string? Note);

    /// <summary>v0.17.61 (Tarahum Nexus, agreed 30 Dec 2026): reads one UAE Emirates ID card photo for Tarahum BMS - where the card is
    /// (to crop it), how to turn it upright, and its details. Dates are dd/MM/yyyy as printed on the card.</summary>
    public async Task<EmiratesIdRead?> ReadEmiratesIdAsync(byte[] jpeg, CancellationToken ct = default)
    {
        // v0.17.62: Gemini Flash first for ID cards (a few seconds); Claude answers only when Gemini cannot
        geminiFirst = true;
        var schema = Schema("""
            {"type":"object","required":["isEmiratesId","side","readable","note","cardBox","rotate"],"properties":{
              "isEmiratesId":{"type":"boolean"},"side":{"type":"string","enum":["front","back","unknown"]},
              "number":{"type":["string","null"]},"nameEn":{"type":["string","null"]},"nameAr":{"type":["string","null"]},
              "dob":{"type":["string","null"]},"expiry":{"type":["string","null"]},"issue":{"type":["string","null"]},
              "nationality":{"type":["string","null"]},"sex":{"type":["string","null"]},
              "cardBox":{"type":"array","items":{"type":"number"}},"rotate":{"type":"integer","enum":[0,90,180,270]},
              "readable":{"type":"boolean"},"note":{"type":"string"}}}
            """);
        var json = await AskAsync("""
            This is a photo of a UAE Emirates ID card (United Arab Emirates Identity Card / Resident Identity Card), front or back, possibly
            with glare, a hologram or a purple/pink security pattern behind the text, taken at an angle or on a table.
            - isEmiratesId: true only if this is an Emirates ID card. side: front (photo, name, number) or back.
            - number: the ID number exactly as printed: 784-YYYY-NNNNNNN-N (15 digits starting 784). Read every digit carefully; null if any digit is unsure.
            - nameEn: the English name as printed; nameAr: the Arabic name as printed.
            - dob, issue, expiry: dates exactly as printed, dd/MM/yyyy (the card prints day/month/year). The EXPIRY date is the one labelled
              Expiry Date / تاريخ الانتهاء - never the issuing date or the birth date.
            - nationality (English). sex: M or F - from the card's Sex field; when it is not printed or not readable, decide from the
              person's photo and name (a woman in a headscarf, a female name such as Fatima, Aisha, Maryam = F). Always give M or F for a front side.
            - cardBox: where the whole card is in the photo, [ymin, xmin, ymax, xmax] on a 0-1000 scale, tight around the card's edges.
            - rotate: degrees to turn the photo CLOCKWISE so the card text reads upright (0, 90, 180 or 270).
            - readable: true when the number, name and expiry are all clearly readable. note: one short English line (what is unclear, if anything).
            Use null for anything you cannot read with confidence. Never guess digits.
            """, schema, false, ct, [(jpeg, "image/jpeg")], fast: true);
        geminiFirst = false;
        if (json is not JsonElement j) return null;
        double[]? box = null;
        if (j.TryGetProperty("cardBox", out var cb) && cb.ValueKind == JsonValueKind.Array && cb.GetArrayLength() == 4)
        {
            var b = cb.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number ? x.GetDouble() / 1000.0 : -1).ToArray();
            if (b.All(x => x >= 0 && x <= 1.0001) && b[2] > b[0] + 0.05 && b[3] > b[1] + 0.05) box = b;
        }
        var rot = j.TryGetProperty("rotate", out var r) && r.ValueKind == JsonValueKind.Number ? r.GetInt32() : 0;
        bool B(string k) => j.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
        var side = Str(j, "side") ?? "unknown";
        return new EmiratesIdRead(B("isEmiratesId"), side, Str(j, "number"), Str(j, "nameEn"), Str(j, "nameAr"), Str(j, "dob"), Str(j, "expiry"), Str(j, "issue"),
            Str(j, "nationality"), Str(j, "sex"), box, rot is 90 or 180 or 270 ? rot : 0, B("readable"), Str(j, "note"));
    }

    // v0.17.64 (agreed 30 Dec 2026): Tarahum BMS handover photos are matched to the exact pieces in the donated stock
    public record HandoverItem(string Category, string? Description, int Count);
    public async Task<List<HandoverItem>?> SeeHandoverAsync(IReadOnlyList<byte[]> photos, IReadOnlyCollection<string> stockCategories, CancellationToken ct = default)
    {
        geminiFirst = true;
        try
        {
            var schema = Schema("""
                {"type":"object","required":["items"],"properties":{"items":{"type":"array","items":{"type":"object","required":["category","description","count"],
                  "properties":{"category":{"type":"string"},"description":{"type":"string"},"count":{"type":"integer"}}}}}}
                """);
            var json = await AskAsync($"""
                These {photos.Count} photo(s) were taken at a charity's handover desk: the donated items a family is receiving now.
                List every separate item being handed over (ignore people, walls, the desk, bags that only carry things).
                category: use one of these names from the charity's stock when it fits: {string.Join(", ", stockCategories.Take(150))}. Otherwise a short English name.
                description: a few words (type, colour, size, brand if visible). count: how many of that item are visible (count each piece once even if it is on two photos).
                Return only the JSON.
                """, schema, false, ct, photos.Select(b => (b, "image/jpeg")).ToArray(), true, photos.Select(b => Image(b, "image/jpeg")).ToArray());
            if (json is not JsonElement j || !j.TryGetProperty("items", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
            return arr.EnumerateArray().Select(x => new HandoverItem(Str(x, "category") ?? "Item", Str(x, "description"),
                Math.Clamp(x.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : 1, 1, 500))).ToList();
        }
        finally { geminiFirst = false; }
    }

    // v0.17.67 (agreed 30 Dec 2026): the new handover page - one item under the dot, every item in the photo, or clothes on a table
    public record SeenItem(int Index, string Category, string? Description, string? Brand, string? Size, int Count, int? Score, decimal? LowAed, decimal? HighAed,
        bool Electrical, string? Set, List<string> StockTypes, int[]? Box, string? CategoryAr = null, string? Condition = null, string? Marks = null);
    public async Task<List<SeenItem>?> SeeItemsAsync(IReadOnlyList<byte[]> photos, string mode, double? dotX, double? dotY, IReadOnlyCollection<string> stockTypes, CancellationToken ct = default)
    {
        geminiFirst = true;
        try
        {
            var schema = Schema("""
                {"type":"object","required":["items"],"properties":{"items":{"type":"array","items":{"type":"object",
                  "required":["category","categoryAr","description","brand","size","count","score","condition","marks","lowAed","highAed","electrical","set","stockTypes","box"],
                  "properties":{"category":{"type":"string"},"categoryAr":{"type":"string"},"condition":{"type":"string"},"marks":{"type":["string","null"]},"description":{"type":"string"},"brand":{"type":["string","null"]},"size":{"type":["string","null"]},
                    "count":{"type":"integer"},"score":{"type":"integer"},"lowAed":{"type":["number","null"]},"highAed":{"type":["number","null"]},
                    "electrical":{"type":"boolean"},"set":{"type":["string","null"]},"stockTypes":{"type":"array","items":{"type":"string"}},
                    "box":{"type":"array","items":{"type":"integer"}}}}}}}
                """);
            var what = mode switch
            {
                "dot" => $"ONLY the single item at the point x={dotX ?? 0.5:0.00}, y={dotY ?? 0.5:0.00} of the FIRST photo (0..1 from the top-left). Ignore everything else, even items touching it. Return exactly one item.",
                "clothes" => "every piece of clothing, shoes or bag laid out on the table (several photos may show the same pieces: count each piece ONCE). Group identical pieces (same type, colour and size) with a count.",
                _ => "EVERY separate item being handed over, counted (5 plates = one line with count 5). Ignore walls, floors, people and the room.",
            };
            var json = await AskAsync($"""
                These {photos.Count} photo(s) were taken at a charity's handover desk: donated items a family is receiving now. List {what}
                For each item:
                - category: short English name (Sofa, Bed frame, Mattress, Nightstand, Dresser, Table lamp, T-shirt, Rice bag...). categoryAr: the same name in correct Arabic
                  (Sofa set = طقم كنب, Bed = سرير, Mattress = مرتبة, Console table = طاولة كونسول). description: type, colour, material, size in a few words.
                - condition: New (unused, labels/packaging), Excellent (like new, no marks), Good (normal light use), Fair (clear wear, marks or small damage).
                - marks: any label, logo, scratch, stain or pattern that makes THIS piece different from others of its kind, else null.
                - brand: from a visible logo or label, else null. size: printed or clear size (120x200, 55 inch, M, 6 years), else null. count: how many.
                - score: condition 0-100 (100 = new). lowAed / highAed: the typical UAE second-hand price range for ONE such item in this condition (dubizzle-style), in AED.
                - electrical: needs power or batteries. set: when items clearly belong together as one set (a bedroom set: bed frame + mattress + nightstands + dresser of the same
                  style; a sofa set; a dining set), the same short set name for all of them (e.g. "Bedroom set - single, grey"); else null.
                - stockTypes: which of these names from the charity's stock this item could be filed under (any that fit, else empty): {string.Join(", ", stockTypes.Take(200))}.
                - box: where it is in the FIRST photo where it appears, [ymin,xmin,ymax,xmax] 0-1000.
                Return only the JSON.
                """, schema, false, ct, photos.Select(b => (b, "image/jpeg")).ToArray(), true, photos.Select(b => Image(b, "image/jpeg")).ToArray());
            if (json is not JsonElement j || !j.TryGetProperty("items", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
            var list = new List<SeenItem>(); var k = 0;
            foreach (var x in arr.EnumerateArray())
            {
                decimal? D(string n) => x.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : null;
                int? I(string n) => x.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
                var types = x.TryGetProperty("stockTypes", out var st) && st.ValueKind == JsonValueKind.Array ? st.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList() : new List<string>();
                int[]? box = x.TryGetProperty("box", out var bx) && bx.ValueKind == JsonValueKind.Array && bx.GetArrayLength() == 4 ? bx.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Number ? Math.Clamp(e.GetInt32(), 0, 1000) : 0).ToArray() : null;
                list.Add(new SeenItem(k++, Str(x, "category") ?? "Item", Str(x, "description"), Str(x, "brand"), Str(x, "size"), Math.Clamp(I("count") ?? 1, 1, 9999), I("score"),
                    D("lowAed"), D("highAed"), x.TryGetProperty("electrical", out var el) && el.ValueKind == JsonValueKind.True, Str(x, "set"), types, box,
                    Str(x, "categoryAr"), Str(x, "condition"), Str(x, "marks")));
                if (mode == "dot") break;
            }
            return list;
        }
        finally { geminiFirst = false; }
    }

    /// <summary>v0.17.67: is any of these numbered stock photos the SAME physical piece as the item in the handover photo? Only an exact match counts.</summary>
    public async Task<HashSet<int>?> SamePieceAsync(byte[] item, string what, IReadOnlyList<(byte[] Photo, string Text)> candidates, CancellationToken ct = default)
    {
        if (candidates.Count == 0) return new();
        geminiFirst = true;
        try
        {
            var schema = Schema("""{"type":"object","required":["same"],"properties":{"same":{"type":"array","items":{"type":"integer"}}}}""");
            var list = string.Join("\n", candidates.Select((c, i) => $"{i}: {c.Text}"));
            var json = await AskAsync($"""
                The FIRST photo shows a donated item being handed to a family now: {what}.
                The next {candidates.Count} photos are numbered 0 to {candidates.Count - 1}; each was taken when one piece was collected from a donor:
                {list}
                same: the numbers of the photos that show THE SAME PHYSICAL PIECE (same model and shape, same colour and pattern, same details, marks or damage),
                not just the same kind of item. Be strict: when you are not sure it is the very same piece, leave it out. Return only the JSON.
                """, schema, false, ct, new[] { (item, "image/jpeg") }.Concat(candidates.Select(c => (c.Photo, "image/jpeg"))).ToArray(), true,
                new[] { item }.Concat(candidates.Select(c => c.Photo)).Select(b => Image(b, "image/jpeg")).ToArray());
            if (json is not JsonElement j || !j.TryGetProperty("same", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
            return arr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt32()).Where(i => i >= 0 && i < candidates.Count).ToHashSet();
        }
        finally { geminiFirst = false; }
    }

    /// <summary>v0.17.71 (agreed 31 Dec 2026): the 3 likeliest stock pieces only. Sure = the very same piece; Possible = may be the same (staff confirm with one tap).</summary>
    public async Task<(HashSet<int> Sure, HashSet<int> Possible)?> SamePieceSureAsync(byte[] item, string what, IReadOnlyList<(byte[] Photo, string Text)> candidates, CancellationToken ct = default)
    {
        if (candidates.Count == 0) return (new(), new());
        geminiFirst = true;
        try
        {
            var schema = Schema("""{"type":"object","required":["sure","possible"],"properties":{"sure":{"type":"array","items":{"type":"integer"}},"possible":{"type":"array","items":{"type":"integer"}}}}""");
            var list = string.Join("\n", candidates.Select((c, i) => $"{i}: {c.Text}"));
            var json = await AskAsync($"""
                The FIRST photo shows a donated item being handed to a family now: {what}.
                The next {candidates.Count} photos are numbered 0 to {candidates.Count - 1}; each was taken when one piece was collected from a donor (another angle and light):
                {list}
                sure: the numbers that are certainly THE SAME PHYSICAL PIECE - same model and shape, same colour and pattern, same legs, handles, buttons,
                labels, marks or damage. A similar piece of the same kind is NOT the same piece.
                possible: numbers that may be the same piece but you cannot be certain from these photos. Leave out everything else. Return only the JSON.
                """, schema, false, ct, new[] { (item, "image/jpeg") }.Concat(candidates.Select(c => (c.Photo, "image/jpeg"))).ToArray(), true,
                new[] { item }.Concat(candidates.Select(c => c.Photo)).Select(b => Image(b, "image/jpeg")).ToArray());
            if (json is not JsonElement j) return null;
            HashSet<int> Read(string n) => j.TryGetProperty(n, out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt32()).Where(i => i >= 0 && i < candidates.Count).ToHashSet() : new();
            var sure = Read("sure"); var possible = Read("possible"); possible.ExceptWith(sure);
            return (sure, possible);
        }
        finally { geminiFirst = false; }
    }

    /// <summary>Which of the numbered stock photos (taken when each piece was collected) show the same piece as the handover photos.</summary>
    public async Task<HashSet<int>?> MatchPiecesAsync(IReadOnlyList<byte[]> handover, IReadOnlyList<(byte[] Photo, string Text)> candidates, CancellationToken ct = default)
    {
        if (candidates.Count == 0) return new();
        geminiFirst = true;
        try
        {
            var schema = Schema("""
                {"type":"object","required":["same"],"properties":{"same":{"type":"array","items":{"type":"integer"}}}}
                """);
            var list = string.Join("\n", candidates.Select((c, i) => $"{i}: {c.Text}"));
            var json = await AskAsync($"""
                The first {handover.Count} photo(s) show donated items being handed to a family now. The next {candidates.Count} photos are numbered 0 to {candidates.Count - 1}
                in order; each was taken when one piece was collected from a donor:
                {list}
                same: the numbers of the collection photos that show THE SAME physical piece as one being handed over (same type, shape, colour, pattern, details,
                damage marks). A similar but different piece is not the same. Return only the JSON.
                """, schema, false, ct, handover.Select(b => (b, "image/jpeg")).Concat(candidates.Select(c => (c.Photo, "image/jpeg"))).ToArray(), true,
                handover.Concat(candidates.Select(c => c.Photo)).Select(b => Image(b, "image/jpeg")).ToArray());
            if (json is not JsonElement j || !j.TryGetProperty("same", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
            return arr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt32()).Where(i => i >= 0 && i < candidates.Count).ToHashSet();
        }
        finally { geminiFirst = false; }
    }

    /// <summary>A short summary of a collection day for its report, in English and Arabic (from the day's figures, no photos).</summary>
    public async Task<(string En, string Ar)?> DaySummaryAsync(string facts, CancellationToken ct = default)
    {
        var schema = Schema("""{"type":"object","required":["en","ar"],"properties":{"en":{"type":"string"},"ar":{"type":"string"}}}""");
        var json = await AskAsync($"""
            Write a short factual summary (2-3 sentences) of this Tarahum Charity Foundation donation-collection day for its report:
            what was collected, what was not and why, notable waiting or stops, and anything the supervisor should look at.
            Use only these facts; do not invent anything; no praise. en: English. ar: the same in Arabic.
            Facts: {facts}
            """, schema, false, ct, [], fast: true);
        if (json is not JsonElement j || Str(j, "en") is not string en) return null;
        return (en, Str(j, "ar") ?? en);
    }

    /// <summary>A spoken note in one step: what was said (in its own language) plus clear English and Arabic.
    /// With the free Gemini key this is ONE request (listen + translate); with an OpenAI key it is transcription then translation.</summary>
    public async Task<Translation?> VoiceToTextAsync(byte[] audio, string fileName, CancellationToken ct = default)
    {
        var s = await GetSettingsAsync(ct);
        if (string.IsNullOrWhiteSpace(s.OpenAiApiKey) && !string.IsNullOrWhiteSpace(s.GeminiApiKey) && string.IsNullOrWhiteSpace(s.AnthropicApiKey))
        {
            var mime = fileName.EndsWith(".wav") ? "audio/wav" : "audio/aac";
            var schema = Schema("""
                {"type":"object","required":["language","original","en","ar"],"properties":{"language":{"type":"string"},
                 "original":{"type":"string"},"en":{"type":"string"},"ar":{"type":"string"},
                 "outcome":{"type":["string","null"]},"newDate":{"type":["string","null"]},"rejectReason":{"type":["string","null"]}}}
                """);
            var json = await AskAsync($"""
                This is a short voice note from a Tarahum Charity Foundation van driver at a donor's home. It may be Urdu, Arabic,
                English, Hindi or a mix. original: exactly what is said, in the language spoken (Urdu in Urdu script).
                en: the same as one or two short, clear English sentences. ar: the same in clear Arabic. Keep names, numbers and item names.
                language: the main language spoken (ur, ar, en or hi). If nothing is said, use empty strings.
                If the driver says what happened at the stop, also fill: outcome = Collected, NotAvailable, Rescheduled, Cancelled or
                Rejected (else null); newDate = the new collection date as YYYY-MM-DD if a day is mentioned (today is {DateTime.UtcNow.AddHours(4):yyyy-MM-dd},
                {DateTime.UtcNow.AddHours(4):dddd}); rejectReason = Damaged, TooOld, NotFitToDistribute or Other when items were refused.
                """, schema, false, ct, [(audio, mime)], fast: true);
            if (json is not JsonElement j) return null;
            var en = Str(j, "en");
            if (string.IsNullOrWhiteSpace(en)) { LastTranscribeError = "no speech was heard in the recording"; return null; }
            LastTranscribeError = null;
            var hint = Str(j, "outcome") is string o ? JsonSerializer.Serialize(new { outcome = o, newDate = Str(j, "newDate"), rejectReason = Str(j, "rejectReason") }) : null;
            return new Translation(Str(j, "language"), Str(j, "original") ?? en, en, Str(j, "ar") ?? en, hint);
        }
        var text = await TranscribeAsync(audio, fileName, ct);
        if (string.IsNullOrWhiteSpace(text)) return null;
        return await TranslateAsync(text, ct) ?? new Translation(null, text, text, text);
    }

    /// <summary>v0.17.17: natural voices for Tarahum AI (Gemini text-to-speech, the same voices as Google's own apps).</summary>
    public static readonly (string Name, string En, string Ar)[] Voices =
    {
        ("Kore", "Kore – calm, clear (female)", "كوري – هادئ وواضح (أنثى)"), ("Aoede", "Aoede – warm, friendly (female)", "أويدي – دافئ وودود (أنثى)"),
        ("Leda", "Leda – young, bright (female)", "ليدا – شاب ومشرق (أنثى)"), ("Despina", "Despina – smooth (female)", "ديسبينا – ناعم (أنثى)"),
        ("Charon", "Charon – deep, informative (male)", "شارون – عميق (ذكر)"), ("Puck", "Puck – upbeat (male)", "باك – حيوي (ذكر)"),
        ("Orus", "Orus – firm (male)", "أوروس – واثق (ذكر)"), ("Iapetus", "Iapetus – clear (male)", "يابيتوس – واضح (ذكر)"),
    };
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> SpeechCache = new();
    static readonly string SpeechDir = Path.Combine(Path.GetTempPath(), "tarahum-speech");
    static void TrimSpeechDir()
    {
        try
        {
            var files = new DirectoryInfo(SpeechDir).GetFiles("*.wav").OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            foreach (var f in files.Skip(2000)) f.Delete();   // the newest 2000 read-aloud parts are kept
        }
        catch { }
    }
    static volatile string? lastTtsModel;
    static readonly string[] TtsModels = { "gemini-3.1-flash-tts-preview", "gemini-2.5-flash-preview-tts" };

    /// <summary>The text as a WAV file in a natural voice, or null when Gemini is not set or cannot speak now (the browser voice is used then).</summary>
    public async Task<byte[]?> SpeakAsync(string text, string? voice, CancellationToken ct = default)
    {
        var s = await GetSettingsAsync(ct);
        if (string.IsNullOrWhiteSpace(s.GeminiApiKey) || string.IsNullOrWhiteSpace(text)) return null;
        var v = Voices.Any(x => x.Name == voice) ? voice! : "Kore";
        // v0.17.20: the same sentence in the same voice (voice tests, the hello, "read it again") plays at once from memory
        var key = v + "|" + text;
        if (SpeechCache.TryGetValue(key, out var hit)) return hit;
        // v0.17.74 (agreed 31 Dec 2026): read-aloud answers are also kept on disk, so reading the same answer again costs nothing, even after a restart
        var diskFile = Path.Combine(SpeechDir, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..32] + ".wav");
        try { if (File.Exists(diskFile)) { var b = await File.ReadAllBytesAsync(diskFile, ct); SpeechCache[key] = b; return b; } } catch { }
        var prompt = "Read this aloud in a natural, warm, friendly voice, at a relaxed conversational pace, in the language it is written in. " +
            "\"Tarahum\" is an Arabic name said ta-RAA-hum (تراحم); \"AI\" is said as the two letters A. I.\n\n" + (text.Length > 1800 ? text[..1800] : text);
        var body = JsonSerializer.Serialize(new
        {
            contents = new[] { new { parts = new[] { new { text = prompt } } } },
            generationConfig = new { responseModalities = new[] { "AUDIO" }, speechConfig = new { voiceConfig = new { prebuiltVoiceConfig = new { voiceName = v } } } },
        });
        foreach (var model in TtsModels.OrderBy(m => m == lastTtsModel ? 0 : 1))
        {
            try
            {
                var http = httpFactory.CreateClient("ai");
                using var req = new HttpRequestMessage(HttpMethod.Post, $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent")
                { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
                req.Headers.Add("x-goog-api-key", s.GeminiApiKey.Trim());
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(TimeSpan.FromSeconds(45));
                using var res = await http.SendAsync(req, cts.Token);
                var json = await res.Content.ReadAsStringAsync(cts.Token);
                if (!res.IsSuccessStatusCode) { log.LogWarning("Gemini voice {Model}: {Status} {Body}", model, (int)res.StatusCode, json.Length > 300 ? json[..300] : json); continue; }
                using var d = JsonDocument.Parse(json);
                var part = d.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0];
                if (!part.TryGetProperty("inlineData", out var inl)) continue;
                var pcm = Convert.FromBase64String(inl.GetProperty("data").GetString() ?? "");
                var rate = 24000;
                var mt = inl.TryGetProperty("mimeType", out var mm) ? mm.GetString() ?? "" : "";
                if (System.Text.RegularExpressions.Regex.Match(mt, @"rate=(\d+)") is { Success: true } rm) rate = int.Parse(rm.Groups[1].Value);
                var wav = Wav(pcm, rate);
                lastTtsModel = model;
                if (SpeechCache.Count > 300) SpeechCache.Clear();
                SpeechCache[key] = wav;
                try { Directory.CreateDirectory(SpeechDir); await File.WriteAllBytesAsync(diskFile, wav, ct); TrimSpeechDir(); } catch { }
                return wav;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogWarning(ex, "Gemini voice {Model}", model); }
        }
        return null;
    }

    static byte[] Wav(byte[] pcm, int rate)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8.ToArray()); w.Write(36 + pcm.Length); w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8.ToArray()); w.Write(pcm.Length); w.Write(pcm);
        w.Flush();
        return ms.ToArray();
    }

    /// <summary>v0.17.16: a spoken chat question in any language → the words as said (Gemini listens; Claude does not take audio).</summary>
    public async Task<(string Text, string Lang)?> ChatVoiceAsync(byte[] audio, string mime, CancellationToken ct = default)
    {
        var schema = Schema("""{"type":"object","required":["text","language"],"properties":{"text":{"type":"string"},"language":{"type":"string"}}}""");
        geminiFirst = true;
        try
        {
            var json = await AskAsync("""
                This is a spoken question to Tarahum AI, the assistant of Tarahum Charity Foundation's staff app. It may be English, Arabic,
                Urdu, Hindi or a mix. text: exactly what is said, in the language spoken (Arabic in Arabic script, Urdu in Urdu script).
                language: the main language code (en, ar, ur, hi, ...). If nothing is said, text is empty.
                """, schema, false, ct, [(audio, mime)], fast: true);
            if (json is not JsonElement j || string.IsNullOrWhiteSpace(Str(j, "text"))) return null;
            return (Str(j, "text")!, Str(j, "language") ?? "en");
        }
        finally { geminiFirst = false; }
    }

    /// <summary>Speech to text (OpenAI transcription). Null when no key is set or the call fails.</summary>
    /// <summary>Why the last voice note could not be turned into text (shown to the driver), or null when it worked.</summary>
    public static string? LastTranscribeError { get; private set; }

    public async Task<string?> TranscribeAsync(byte[] audio, string fileName, CancellationToken ct = default)
    {
        var s = await GetSettingsAsync(ct);
        if (string.IsNullOrWhiteSpace(s.OpenAiApiKey))
        {
            if (string.IsNullOrWhiteSpace(s.GeminiApiKey)) { LastTranscribeError = "no key"; return null; }
            var mime = fileName.EndsWith(".wav") ? "audio/wav" : "audio/aac";
            var said = await GeminiAsync(s, """
                Write down exactly what is said in this short voice note from a Tarahum Charity Foundation van driver at a donor's home.
                It may be Urdu, Arabic, English or a mix; write it in the language spoken (Urdu in Urdu script).
                If nothing is said, answer with an empty text. Answer with the words only, no comments.
                """, false, ct, [(audio, mime)], fast: true);
            if (said is null) return null;
            LastTranscribeError = string.IsNullOrWhiteSpace(said) ? "no speech was heard in the recording" : null;
            return string.IsNullOrWhiteSpace(said) ? null : said.Trim();
        }
        try
        {
            var http = httpFactory.CreateClient("ai");
            using var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(audio);
            file.Headers.ContentType = new MediaTypeHeaderValue(fileName.EndsWith(".wav") ? "audio/wav" : "audio/mp4");
            form.Add(file, "file", fileName);
            form.Add(new StringContent(s.TranscribeModel), "model");
            // a hint about the words drivers use; the language is detected (Urdu, Arabic or English)
            form.Add(new StringContent("Tarahum donation collection: sofa, cupboard, TV, fridge, mattress, toys, damaged, old, not available, reschedule."), "prompt");
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/audio/transcriptions") { Content = form };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s.OpenAiApiKey);
            using var res = await http.SendAsync(req, ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
            {
                log.LogWarning("Transcription failed: {Status} {Body}", (int)res.StatusCode, body.Length > 300 ? body[..300] : body);
                LastTranscribeError = (int)res.StatusCode switch
                {
                    401 or 403 => "the OpenAI key was refused (check it in Settings → AI services)",
                    429 => "the OpenAI account has no credit or is busy",
                    _ => $"OpenAI answered {(int)res.StatusCode}",
                };
                return null;
            }
            using var doc = JsonDocument.Parse(body);
            var text = doc.RootElement.TryGetProperty("text", out var t) ? t.GetString()?.Trim() : null;
            LastTranscribeError = string.IsNullOrWhiteSpace(text) ? "no speech was heard in the recording" : null;
            return text;
        }
        catch (Exception ex) { log.LogWarning(ex, "Transcription failed"); LastTranscribeError = "the server could not reach OpenAI (internet)"; return null; }
    }

    // ================================================================== the call to Claude
    /// <summary>
    /// One request with a JSON answer (structured output). Returns null when the AI is not set up, the call fails,
    /// or the model declines: every caller then falls back to the team filling in the details by hand.
    /// </summary>
    private async Task<JsonElement?> AskAsync(string prompt, Dictionary<string, JsonElement> schema, bool webSearch, CancellationToken ct,
        (byte[] Data, string Mime)[] files, params BetaContentBlockParam[] attachments) => await AskAsync(prompt, schema, webSearch, ct, files, false, attachments);

    private async Task<JsonElement?> AskAsync(string prompt, Dictionary<string, JsonElement> schema, bool webSearch, CancellationToken ct,
        (byte[] Data, string Mime)[] files, bool fast, params BetaContentBlockParam[] attachments)
    {
        var s = await GetSettingsAsync(ct);
        async Task<JsonElement?> Gemini()
        {
            if (string.IsNullOrWhiteSpace(s.GeminiApiKey)) return null;
            // Gemini: the JSON shape goes in the prompt; the answer is read from the first { to the last }
            var shape = JsonSerializer.Serialize(schema);
            var text = await GeminiAsync(s, prompt + "\nAnswer with one JSON object only, matching this JSON schema:\n" + shape, webSearch, ct, files, fast);
            if (text is null) return null;
            var a = text.IndexOf('{'); var b = text.LastIndexOf('}');
            if (a < 0 || b <= a) return null;
            try { using var d = JsonDocument.Parse(text[a..(b + 1)]); return d.RootElement.Clone(); }
            catch (JsonException) { log.LogWarning("Gemini answer was not JSON"); return null; }
        }
        if (string.IsNullOrWhiteSpace(s.AnthropicApiKey)) return await Gemini();
        if (geminiFirst && !string.IsNullOrWhiteSpace(s.GeminiApiKey) && await Gemini() is JsonElement gq) return gq;
        // v0.15.11: after Claude refused the key or had no credit, Gemini answers straight away for 30 minutes (no wasted wait)
        if (claudePausedUntil > DateTime.UtcNow && !string.IsNullOrWhiteSpace(s.GeminiApiKey)) return await Gemini();
        // v0.15.9: Claude first; when Claude fails (key, credit, model) Gemini answers instead, so Tarahum AI keeps working
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                AnthropicClient client = new() { ApiKey = s.AnthropicApiKey.Trim() };
                var content = new List<BetaContentBlockParam>(attachments) { new BetaTextBlockParam { Text = prompt } };
                // a declined request is answered by the recommended fallback model instead of failing (dropped if the API refuses it)
                var p = attempt == 0
                    ? new MessageCreateParams
                    {
                        Model = s.Model,
                        MaxTokens = 16000,
                        Betas = ["server-side-fallback-2026-07-01"],
                        Fallbacks = new Default(),
                        OutputConfig = new BetaOutputConfig { Effort = Effort.Medium, Format = new BetaJsonOutputFormat { Schema = schema } },
                        Messages = [new BetaUserMessageParam { Content = content }],
                        Tools = webSearch ? [new BetaToolUnion(new BetaWebSearchTool20260318 { MaxUses = 3 })] : null,
                    }
                    : new MessageCreateParams
                    {
                        Model = s.Model,
                        MaxTokens = 16000,
                        OutputConfig = new BetaOutputConfig { Effort = Effort.Medium, Format = new BetaJsonOutputFormat { Schema = schema } },
                        Messages = [new BetaUserMessageParam { Content = content }],
                        Tools = webSearch ? [new BetaToolUnion(new BetaWebSearchTool20260318 { MaxUses = 3 })] : null,
                    };
                var r = await client.Beta.Messages.Create(p, ct);
                if (r.StopReason == "refusal" || r.StopReason == "max_tokens") { log.LogWarning("AI answer stopped: {Reason}", r.StopReason); return null; }
                var text = string.Concat(r.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text)).Trim();
                var start = text.IndexOf('{');
                var end = text.LastIndexOf('}');
                if (start < 0 || end <= start) return null;
                using var doc = JsonDocument.Parse(text[start..(end + 1)]);
                ProblemLog.Current?.Resolve("ai-claude");
                LastClaudeError = null;
                return doc.RootElement.Clone();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var msg = ex.GetBaseException().Message;
                LastClaudeError = Plain(msg);
                log.LogWarning(ex, "AI request failed (try {N})", attempt + 1);
                // the fallback setting itself refused: try once more without it
                if (attempt == 0 && (msg.Contains("fallback", StringComparison.OrdinalIgnoreCase) || msg.Contains("beta", StringComparison.OrdinalIgnoreCase))) continue;
                if (msg.Contains("credit balance", StringComparison.OrdinalIgnoreCase) || msg.Contains("authentication_error", StringComparison.OrdinalIgnoreCase))
                    claudePausedUntil = DateTime.UtcNow.AddMinutes(30);
                ProblemLog.Current?.Report("ai-claude", "AI", "Tarahum AI (Claude) is not answering", LastClaudeError + (string.IsNullOrWhiteSpace(s.GeminiApiKey) ? "" : " Google Gemini is answering instead."), "#/settings", "Error");
                break;
            }
        }
        return await Gemini();
    }

    /// <summary>v0.20.0: a JSON answer from the strongest model (Claude when its key is set, else Gemini Pro first) - used by
    /// the appraisal writer and the developer Tarahum AI.</summary>
    public async Task<JsonElement?> AskJsonAsync(string prompt, string schemaJson, CancellationToken ct = default)
    {
        proFirst = true;
        try { return await AskAsync(prompt, Schema(schemaJson), false, ct, Array.Empty<(byte[] Data, string Mime)>(), false); }
        finally { proFirst = false; }
    }
    private static readonly AsyncLocal<bool> proFirstFlag = new();
    private bool proFirst { get => proFirstFlag.Value; set => proFirstFlag.Value = value; }

    /// <summary>v0.15.9: why the last Claude request failed, in plain words (shown by Test Tarahum AI).</summary>
    public static string? LastClaudeError { get; private set; }
    private static DateTime claudePausedUntil;
    /// <summary>Test Tarahum AI and a newly saved key always try Claude again.</summary>
    public static void RetryClaudeNow() => claudePausedUntil = DateTime.MinValue;
    private static string Plain(string m)
    {
        var raw = m.Length > 240 ? m[..240] : m;
        if (m.Contains("invalid x-api-key", StringComparison.OrdinalIgnoreCase) || m.Contains("authentication_error", StringComparison.OrdinalIgnoreCase) || m.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase))
            return $"The Claude key is not accepted (Anthropic says: {raw}). Check the saved key's start and end shown above against the key in console.anthropic.com > API Keys.";
        if (m.Contains("credit balance", StringComparison.OrdinalIgnoreCase) || m.Contains("billing", StringComparison.OrdinalIgnoreCase))
            return $"The Claude account has no credit. Add credit at console.anthropic.com > Billing. (Anthropic says: {raw})";
        if (m.Contains("model", StringComparison.OrdinalIgnoreCase) && (m.Contains("404") || m.Contains("not_found", StringComparison.OrdinalIgnoreCase)))
            return $"The Claude model in Settings is not available to this key (Anthropic says: {raw}).";
        if (m.Contains("429") || m.Contains("rate", StringComparison.OrdinalIgnoreCase)) return "Claude is busy or the limit is reached; it will work again shortly.";
        return "Claude answered with an error: " + (m.Length > 300 ? m[..300] : m);
    }

    /// <summary>Why the last Gemini request failed (for messages), or null.</summary>
    public static string? LastGeminiError { get; private set; }
    public static int LastGeminiStatus { get; private set; }
    public static bool LastGeminiDaily { get; private set; }

    /// <summary>The Gemini model that answered last (shown in Settings and on what the AI filled in).</summary>
    private static string? workingModel;
    public static string? WorkingModel => workingModel;
    /// <summary>Models that just said "busy / free limit used up / not allowed for this key": skipped for a while.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> resting = new();
    private static List<string>? rankedModels;
    private static DateTime rankedAt;

    /// <summary>
    /// One request to Google Gemini (free tier works). "auto" (the default) uses the newest, most capable model the key may
    /// use - Pro first, then Flash, then Flash-Lite - and moves down the list by itself when one is busy or not allowed.
    /// </summary>
    private async Task<string?> GeminiAsync(AiSettings s, string prompt, bool webSearch, CancellationToken ct, (byte[] Data, string Mime)[] files,
        bool fast = false)
    {
        var key = s.GeminiApiKey!.Trim();
        var chosen = (s.GeminiModel ?? "").Trim();
        var auto = chosen.Length == 0 || chosen is "auto" or "gemini-flash-latest" or "gemini-flash-lite-latest";
        var ranked = await RankedModelsAsync(key, ct);
        if (fast) ranked = ranked.Where(m => !m.Contains("pro")).Concat(ranked.Where(m => m.Contains("pro"))).ToList();   // short jobs: Flash first
        if (liteFirst) ranked = ranked.Where(m => m.Contains("lite")).Concat(ranked.Where(m => !m.Contains("lite") && !m.Contains("pro"))).ToList();   // live camera: quickest
        var list = auto ? ranked : new[] { chosen }.Concat(ranked.Where(m => m != chosen)).ToList();
        if (webSearch)   // v0.13.10: Google Search with a free key works on Gemini 2.5 Flash / Flash-Lite
            list = list.Where(m => m.Contains("2.5-flash") && !m.Contains("lite")).Concat(list.Where(m => m.Contains("2.5-flash-lite")))
                .Concat(new[] { "gemini-2.5-flash" }).Concat(list).Distinct().ToList();
        if (auto)
        {
            // v0.13.25: the quality setting decides which model is tried first (the others stay as fallbacks)
            var want = Preferred(s.Quality, camera);
            var first = want.Select(p => ranked.FirstOrDefault(m => Matches(m, p)) ?? (cameraModels ?? []).FirstOrDefault(m => Matches(m, p)))
                .Where(m => m is not null).Select(m => m!).Distinct().ToList();
            if (first.Count > 0)
            {
                list = first.Concat(list.Where(m => !first.Contains(m))).ToList();   // with web search too (paid keys search on every model)
            }
        }
        if (camera && cameraModels is { Count: > 0 } pool && s.Quality == "free")
        {
            // v0.13.21: each free model has its own per-minute allowance; the camera takes turns over all of them, Google's
            // camera model (Robotics ER 2) first, so a few seconds of camera use no longer blocks one model after another
            var turn = Interlocked.Increment(ref cameraTurn);
            var robo = pool.Where(m => m.Contains("robotics")).ToList();
            var rest = pool.Where(m => !m.Contains("robotics")).ToList();
            var rotated = rest.Count == 0 ? rest : rest.Skip(turn % rest.Count).Concat(rest.Take(turn % rest.Count)).ToList();
            // receipts, odometer and pricing keep the strongest models: the camera uses them only as a last resort
            list = robo.Concat(rotated).Concat(list.Where(m => !pool.Contains(m))).Distinct().ToList();
        }
        if (proFirst) list = list.Where(m => m.Contains("pro") && !m.Contains("vision")).Concat(list.Where(m => !m.Contains("pro"))).ToList();   // v0.20.0: hard jobs - the strongest model first
        int status = 0; string err = "no Gemini model answered";
        var tries = 0;
        foreach (var model in list)
        {
            if (resting.TryGetValue(model, out var until) && until > DateTime.UtcNow) continue;
            if (++tries > (camera ? 4 : 5)) break;
            var r = await GeminiCallAsync(key, model, prompt, webSearch, ct, files);
            if (!r.Ok && quick && r.Status == 400 && !KeyProblem(r.Error))
            {   // this model does not take the "no thinking" setting: ask it again without
                quick = false;
                try { r = await GeminiCallAsync(key, model, prompt, webSearch, ct, files); } finally { quick = true; }
            }
            var searched = webSearch;
            if (!r.Ok && webSearch && r.Status is 400 or 403 or 429 && !KeyProblem(r.Error))
            { r = await GeminiCallAsync(key, model, prompt, false, ct, files); searched = false; }   // without web search
            if (r.Ok) { workingModel = model; LastGeminiError = null; searchUsed = searched; return r.Text; }
            (status, err) = (r.Status, r.Error);
            if (KeyProblem(err) || !Busy(status, err)) break;
            resting[model] = RestUntil(status, err);
            log.LogInformation("Gemini {Model} not available now ({Status}), trying the next model", model, status);
        }
        LastGeminiStatus = status;
        LastGeminiDaily = err.Contains("PerDay", StringComparison.OrdinalIgnoreCase) || err.Contains("per day", StringComparison.OrdinalIgnoreCase);
        LastGeminiError = status switch
        {
            0 => "the server could not reach Google (internet)",
            _ when KeyProblem(err) => "the Gemini key was refused (check it in Settings → AI services)",
            402 => "the Gemini credit is used up (top it up on the Billing page in AI Studio)",
            429 when LastGeminiDaily => "today's Gemini limit is used up (it resets at 12:00 noon)",
            429 => "the Gemini limit for now is used up (try again in a minute)",
            _ => $"Gemini said: {(err.Length > 160 ? err[..160] : err)}",
        };
        LastTranscribeError = LastGeminiError;
        return null;
    }

    /// <summary>Model families in the order they are tried, by quality setting and job.</summary>
    private static string[] Preferred(string? quality, bool camera) => (quality ?? "smart") switch
    {
        "economy" => ["2.5-flash-lite", "3.1-flash-lite"],
        "balanced" => camera ? ["3.1-flash-lite", "2.5-flash-lite"] : ["3-flash", "3.1-flash-lite"],
        "best" => camera ? ["3-flash", "3.1-flash-lite"] : ["3.5-flash", "3-flash"],
        _ => camera ? ["3.1-flash-lite", "2.5-flash-lite"] : ["3.5-flash", "3-flash"],
    };

    /// <summary>"3-flash" matches gemini-3-flash(-preview) but not gemini-3.5-flash; "-flash" never matches a flash-lite model.</summary>
    private static bool Matches(string model, string family)
    {
        var i = model.IndexOf("gemini-" + family, StringComparison.Ordinal);
        if (i < 0) return false;
        var rest = model[(i + 7 + family.Length)..];
        return family.EndsWith("lite") || !rest.StartsWith("-lite");
    }

    /// <summary>v0.13.21: how long a model is skipped. A per-minute limit only for a minute (it was 30 minutes, which wasted the
    /// free allowance); a used-up daily limit until Google resets it (midnight Pacific time = 12:00 noon in Dubai).</summary>
    private static DateTime RestUntil(int status, string err)
    {
        var now = DateTime.UtcNow;
        if (status == 429)
        {
            var daily = err.Contains("per day", StringComparison.OrdinalIgnoreCase) || err.Contains("PerDay", StringComparison.OrdinalIgnoreCase)
                || err.Contains("daily", StringComparison.OrdinalIgnoreCase);
            if (!daily) return now.AddSeconds(65);
            var reset = now.Date.AddHours(8);
            return reset > now ? reset : reset.AddDays(1);
        }
        return status is 403 or 404 or 400 ? now.AddHours(6) : now.AddMinutes(3);
    }

    /// <summary>Worth trying another model: busy, free limit used up, or this model not allowed for the key (the key itself is fine).</summary>
    private static bool Busy(int status, string err) => status is 429 or 500 or 503 or 504
        || err.Contains("high demand", StringComparison.OrdinalIgnoreCase) || err.Contains("overloaded", StringComparison.OrdinalIgnoreCase)
        || (status is 400 or 403 or 404 && !KeyProblem(err));
    private static bool KeyProblem(string err) =>
        err.Contains("API key not valid", StringComparison.OrdinalIgnoreCase) || err.Contains("API_KEY_INVALID", StringComparison.Ordinal)
        || err.Contains("API key expired", StringComparison.OrdinalIgnoreCase);

    /// <summary>Gemini models this key can use, best first: newest Pro, then newest Flash, then Flash-Lite (from Google's own list,
    /// checked every 6 hours, so a newly released model is used without an upgrade).</summary>
    private async Task<List<string>> RankedModelsAsync(string key, CancellationToken ct)
    {
        if (rankedModels is { Count: > 0 } && DateTime.UtcNow - rankedAt < TimeSpan.FromHours(6)) return rankedModels;
        var names = new List<string>();
        var cam = new List<string>();
        try
        {
            var http = httpFactory.CreateClient("ai");
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://generativelanguage.googleapis.com/v1beta/models?pageSize=200");
            req.Headers.Add("x-goog-api-key", key);
            using var res = await http.SendAsync(req, ct);
            if (res.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
                foreach (var m in doc.RootElement.GetProperty("models").EnumerateArray())
                {
                    var name = m.GetProperty("name").GetString()?.Replace("models/", "") ?? "";
                    var gen = m.TryGetProperty("supportedGenerationMethods", out var g) && g.EnumerateArray().Any(x => x.GetString() == "generateContent");
                    // v0.13.21: models the live camera may take turns on (they can see photos; Pro is kept for harder work)
                    if (gen && !name.Contains("pro") && !name.Contains("streaming")
                        && new[] { "image", "tts", "live", "audio", "embedding", "computer", "native", "transcribe", "customtools", "lyria", "veo", "imagen", "nano" }.All(x => !name.Contains(x))
                        && (name.StartsWith("gemini-robotics-er-2") || name.StartsWith("gemma-4") || (name.StartsWith("gemini-") && !name.Contains("robotics"))))
                        cam.Add(name);
                    if (!gen || !name.StartsWith("gemini") || !(name.Contains("pro") || name.Contains("flash"))) continue;
                    if (new[] { "image", "tts", "live", "audio", "embedding", "thinking", "computer", "robotics", "exp", "customtools", "native" }.Any(name.Contains)) continue;
                    names.Add(name);
                }
            }
        }
        catch (Exception ex) { log.LogWarning(ex, "Gemini model list failed"); }
        static double Ver(string n) { var m = System.Text.RegularExpressions.Regex.Match(n, @"(\d+(\.\d+)?)"); return m.Success ? double.Parse(m.Value, System.Globalization.CultureInfo.InvariantCulture) : 0; }
        static int Tier(string n) => n.Contains("lite") ? 2 : n.Contains("pro") ? 0 : 1;
        var ranked = names.Distinct()
            .OrderBy(Tier).ThenByDescending(n => n.Contains("latest") ? 0 : Ver(n)).ThenBy(n => n.Contains("preview") ? 1 : 0).ThenBy(n => n.Length)
            .ToList();
        foreach (var k in new[] { "gemini-pro-latest", "gemini-flash-latest", "gemini-flash-lite-latest" }) if (!ranked.Contains(k)) ranked.Add(k);
        rankedModels = ranked; rankedAt = DateTime.UtcNow;
        // newest first; never more than 12 so a failing camera reading stops trying quickly
        cameraModels = cam.Distinct().OrderByDescending(n => n.Contains("robotics")).ThenBy(n => n.Contains("lite") ? 1 : 0).ThenByDescending(Ver).Take(12).ToList();
        return ranked;
    }

    /// <summary>A quick check from Settings → AI services: does the key work, and which model answers.</summary>
    public async Task<(bool Ok, string Message)> TestAsync(CancellationToken ct = default)
    {
        var s = await GetSettingsAsync(ct);
        if (string.IsNullOrWhiteSpace(s.GeminiApiKey) && string.IsNullOrWhiteSpace(s.AnthropicApiKey))
            return (false, "No AI key is saved yet.");
        if (!string.IsNullOrWhiteSpace(s.AnthropicApiKey))
        {
            RetryClaudeNow();
            var j = await AskAsync("Reply with {\"ok\":true}.", Schema("""{"type":"object","properties":{"ok":{"type":"boolean"}},"required":["ok"],"additionalProperties":false}"""), false, ct, []);
            if (j is not null && LastClaudeError is null) return (true, "Tarahum AI works (Claude).");
            if (j is not null) return (true, $"Claude is not working: {LastClaudeError} Google Gemini answered instead, so Tarahum AI still works.");
            return (false, $"Claude is not working: {LastClaudeError ?? "no answer"}{(string.IsNullOrWhiteSpace(s.GeminiApiKey) ? "" : $" Gemini also failed: {LastGeminiError}")}");
        }
        var t = await GeminiAsync(s, "Reply with the single word OK.", false, ct, []);
        return t is null ? (false, $"Tarahum AI did not work: {LastGeminiError}") : (true, $"Tarahum AI works (Google Gemini, model {workingModel}).");
    }

    private async Task<(bool Ok, string Text, int Status, string Error)> GeminiCallAsync(string key, string model, string prompt, bool webSearch,
        CancellationToken ct, (byte[] Data, string Mime)[] files)
    {
        try
        {
            var parts = new List<object>();
            foreach (var f in files) parts.Add(new { inline_data = new { mime_type = f.Mime, data = Convert.ToBase64String(f.Data) } });
            parts.Add(new { text = prompt });
            var body = new Dictionary<string, object>
            {
                ["contents"] = new[] { new { role = "user", parts } },
                ["generationConfig"] = new { temperature = 0.2 },
            };
            // v0.13.18: live camera readings skip the model's long "thinking" step (answers in about 1-2 s instead of 4-8 s)
            if (quick && !model.Contains("pro") && !model.StartsWith("gemma"))
                body["generationConfig"] = model.StartsWith("gemini-2") || model.Contains("robotics")
                    ? new { temperature = 0.2, thinkingConfig = new { thinkingBudget = 0 } }
                    : (object)new { temperature = 0.2, thinkingConfig = new { thinkingLevel = "low" } };
            if (webSearch) body["tools"] = new[] { new { google_search = new { } } };
            var http = httpFactory.CreateClient("ai");
            using var req = new HttpRequestMessage(HttpMethod.Post, $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent")
            { Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json") };
            req.Headers.Add("x-goog-api-key", key);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(60));   // a model that hangs is skipped, not waited for
            using var res = await http.SendAsync(req, cts.Token);
            var raw = await res.Content.ReadAsStringAsync(cts.Token);
            if (!res.IsSuccessStatusCode)
            {
                log.LogWarning("Gemini {Model} failed: {Status} {Body}", model, (int)res.StatusCode, raw.Length > 400 ? raw[..400] : raw);
                var msg = raw;
                try { using var e = JsonDocument.Parse(raw); msg = e.RootElement.GetProperty("error").GetProperty("message").GetString() ?? raw; } catch { }
                if (raw.Contains("PerDay", StringComparison.OrdinalIgnoreCase)) msg += " (PerDay)";
                return (false, "", (int)res.StatusCode, msg);
            }
            using var doc = JsonDocument.Parse(raw);
            var sb = new System.Text.StringBuilder();
            if (doc.RootElement.TryGetProperty("candidates", out var cands) && cands.GetArrayLength() > 0
                && cands[0].TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var ps))
                foreach (var p in ps.EnumerateArray())
                    if (p.TryGetProperty("text", out var t) && !(p.TryGetProperty("thought", out var th) && th.ValueKind == JsonValueKind.True))
                        sb.Append(t.GetString());
            if (sb.Length == 0)
            {
                var why = doc.RootElement.TryGetProperty("promptFeedback", out var pf) ? pf.ToString() : "empty answer";
                return (false, "", 500, why);
            }
            return (true, sb.ToString(), 200, "");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            log.LogWarning("Gemini {Model} took over 60 s", model);
            return (false, "", 504, "took too long");
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Gemini request failed");
            ProblemLog.Current?.Report("ai-gemini", "AI", "Gemini is not answering", ProblemLog.Detail(ex), "#/settings", "Error");   // v0.15
            return (false, "", 0, ex.Message);
        }
    }

    private static BetaContentBlockParam Image(byte[] bytes, string mime) => new BetaImageBlockParam
    {
        Source = new BetaBase64ImageSource
        {
            Data = Convert.ToBase64String(bytes),
            MediaType = mime switch { "image/png" => MediaType.ImagePng, "image/webp" => MediaType.ImageWebP, _ => MediaType.ImageJpeg },
        },
    };

    private static Dictionary<string, JsonElement> Schema(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString()!.Trim() : null;
    private static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? (int)Math.Round(v.GetDouble()) : null;
    private static decimal? Dec(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.GetDecimal() > 0 ? Math.Round(v.GetDecimal(), 0) : null;
}
