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
    /// <summary>Free Google Gemini key (aistudio.google.com): photos, documents, prices, translation AND voice notes, no card needed.
    /// Used when no Claude / OpenAI key is set.</summary>
    public string? GeminiApiKey { get; init; }
    public string GeminiModel { get; init; } = "gemini-flash-latest";
}

public record ItemGroup(string Category, string? CategoryAr, string? Description, string? DescriptionAr, string? Brand, string? Size,
    int Count, int? Score, string? ConditionNote, decimal? TypicalLowAed, decimal? TypicalHighAed, string? PriceNote);

public record DocReading(string? Kind, string? Title, string? Date, string? ExpiryDate, string? ReferenceNo, decimal? CostAed,
    double? OdometerKm, string? Workshop, string? PlateNo, string? Details);

public record Translation(string? Language, string? Original, string En, string Ar);

public class AiService(AppDbContext db, IHttpClientFactory httpFactory, ILogger<AiService> log)
{
    public const string SettingsKey = "ai_settings";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<AiSettings> GetSettingsAsync(CancellationToken ct = default)
    {
        var row = await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == SettingsKey, ct);
        return row is null ? new AiSettings() : JsonSerializer.Deserialize<AiSettings>(row.Value, Json) ?? new AiSettings();
    }

    public async Task SaveSettingsAsync(AiSettings s, CancellationToken ct = default)
    {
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
        Look at the photo and list every group of items you can see. Put mixed items into categories
        (for example Toys by type, Plates, Cups, Spoons, Forks, Boxes) and COUNT each category carefully,
        one by one. Counts must be exact; if part of a pile is hidden, count what you can see and say so in conditionNote.
        For each group give:
        - category: a short English name (Sofa, Cupboard, TV, Bed, Mattress, Fridge, Washing machine, Toys, Plates, Boxes...)
        - categoryAr: the same in Arabic
        - description: short details, e.g. "5-seater sofa set", "cupboard, 6 doors", "TV, 55 inch"; descriptionAr in Arabic
        - brand: only when a logo or name is visible, otherwise "Unknown"
        - size: a rough size (e.g. "about 2 m wide") or null
        - count: how many
        - score: condition 0-100 (100 = new, 65 = the lowest condition fit to give to a family; below 65 = damaged, too old or unfit)
        - conditionNote: one short English line on what you see (stains, scratches, tears, missing parts)
        - typicalLowAed / typicalHighAed: the typical price range in AED that ONE such item sells for SECOND-HAND in the UAE
          in good used condition (use web search on UAE listings such as Dubizzle when unsure); null if you cannot tell
        - priceNote: where the price range comes from, in a few words
        Return only the JSON.
        """;

    private static readonly Dictionary<string, JsonElement> ItemSchema = Schema("""
        {"type":"object","additionalProperties":false,"required":["groups"],"properties":{"groups":{"type":"array","items":{
          "type":"object","additionalProperties":false,
          "required":["category","categoryAr","description","descriptionAr","brand","size","count","score","conditionNote","typicalLowAed","typicalHighAed","priceNote"],
          "properties":{"category":{"type":"string"},"categoryAr":{"type":"string"},"description":{"type":"string"},"descriptionAr":{"type":"string"},
            "brand":{"type":"string"},"size":{"type":["string","null"]},"count":{"type":"integer"},"score":{"type":"integer"},
            "conditionNote":{"type":"string"},"typicalLowAed":{"type":["number","null"]},"typicalHighAed":{"type":["number","null"]},
            "priceNote":{"type":["string","null"]}}}}}}
        """);

    /// <summary>What is in the photo, counted per category, with condition and a typical price. Null when the AI is not set up or fails.</summary>
    public async Task<List<ItemGroup>?> IdentifyItemsAsync(byte[] jpeg, CancellationToken ct = default)
    {
        var json = await AskAsync(ItemPrompt, ItemSchema, webSearch: true, ct, [(jpeg, "image/jpeg")], Image(jpeg, "image/jpeg"));
        if (json is not JsonElement j || !j.TryGetProperty("groups", out var groups)) return null;
        var list = new List<ItemGroup>();
        foreach (var g in groups.EnumerateArray())
        {
            var count = Int(g, "count") ?? 1;
            if (count < 1) continue;
            list.Add(new ItemGroup(Str(g, "category") ?? "Item", Str(g, "categoryAr"), Str(g, "description"), Str(g, "descriptionAr"),
                Str(g, "brand") ?? "Unknown", Str(g, "size"), count, Int(g, "score") is int sc ? Math.Clamp(sc, 0, 100) : null,
                Str(g, "conditionNote"), Dec(g, "typicalLowAed"), Dec(g, "typicalHighAed"), Str(g, "priceNote")));
        }
        return list;
    }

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
        var json = await AskAsync(prompt, TranslateSchema, webSearch: false, ct, []);
        if (json is not JsonElement j) return null;
        return new Translation(Str(j, "language"), text, Str(j, "en") ?? text, Str(j, "ar") ?? text);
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
                """, false, ct, [(audio, mime)]);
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
        (byte[] Data, string Mime)[] files, params BetaContentBlockParam[] attachments)
    {
        var s = await GetSettingsAsync(ct);
        if (string.IsNullOrWhiteSpace(s.AnthropicApiKey))
        {
            if (string.IsNullOrWhiteSpace(s.GeminiApiKey)) return null;
            // Gemini: the JSON shape goes in the prompt; the answer is read from the first { to the last }
            var shape = JsonSerializer.Serialize(schema);
            var text = await GeminiAsync(s, prompt + "\nAnswer with one JSON object only, matching this JSON schema:\n" + shape, webSearch, ct, files);
            if (text is null) return null;
            var a = text.IndexOf('{'); var b = text.LastIndexOf('}');
            if (a < 0 || b <= a) return null;
            try { using var d = JsonDocument.Parse(text[a..(b + 1)]); return d.RootElement.Clone(); }
            catch (JsonException) { log.LogWarning("Gemini answer was not JSON"); return null; }
        }
        try
        {
            AnthropicClient client = new() { ApiKey = s.AnthropicApiKey };
            var content = new List<BetaContentBlockParam>(attachments) { new BetaTextBlockParam { Text = prompt } };
            var p = new MessageCreateParams
            {
                Model = s.Model,
                MaxTokens = 16000,
                // a declined request is answered by the recommended fallback model instead of failing
                Betas = ["server-side-fallback-2026-07-01"],
                Fallbacks = new Default(),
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
            return doc.RootElement.Clone();
        }
        catch (Exception ex) { log.LogWarning(ex, "AI request failed"); return null; }
    }

    /// <summary>Why the last Gemini request failed (for messages), or null.</summary>
    public static string? LastGeminiError { get; private set; }

    /// <summary>The Gemini model that worked last (found automatically when the saved name is not known).</summary>
    private static string? workingModel;

    /// <summary>One request to Google Gemini (free tier works). Returns the answer text, or null when it fails.
    /// If the model name is not known, the newest Flash model on the account is found and used; if web search is not
    /// allowed (free limits), the request is sent again without it.</summary>
    private async Task<string?> GeminiAsync(AiSettings s, string prompt, bool webSearch, CancellationToken ct, (byte[] Data, string Mime)[] files)
    {
        var key = s.GeminiApiKey!.Trim();
        var model = workingModel ?? (string.IsNullOrWhiteSpace(s.GeminiModel) ? "gemini-flash-latest" : s.GeminiModel.Trim());
        var (ok, text, status, err) = await GeminiCallAsync(key, model, prompt, webSearch, ct, files);
        if (!ok && (status == 404 || (status == 400 && err.Contains("model", StringComparison.OrdinalIgnoreCase))))
        {
            var found = await NewestFlashAsync(key, ct);
            if (found is not null && found != model)
            {
                log.LogInformation("Gemini model {Old} not available, using {New}", model, found);
                model = found;
                (ok, text, status, err) = await GeminiCallAsync(key, model, prompt, webSearch, ct, files);
            }
        }
        if (!ok && webSearch && status is 400 or 403 or 429)
            (ok, text, status, err) = await GeminiCallAsync(key, model, prompt, false, ct, files);   // without web search
        // busy ("high demand", 503/500) or this model's free limit used up: wait a moment, then try the other free models
        if (!ok && Busy(status, err))
        {
            await Task.Delay(2000, ct);
            (ok, text, status, err) = await GeminiCallAsync(key, model, prompt, webSearch && status != 429, ct, files);
            if (!ok && Busy(status, err))
                foreach (var other in await FreeModelsAsync(key, ct))
                {
                    if (other == model) continue;
                    var r = await GeminiCallAsync(key, other, prompt, false, ct, files);
                    if (r.Ok) { log.LogInformation("Gemini {Model} busy, used {Other}", model, other); model = other; (ok, text, status, err) = r; break; }
                    (status, err) = (r.Status, r.Error);
                    if (!Busy(r.Status, r.Error) && r.Status != 404) break;
                }
        }
        if (ok) { workingModel = model; LastGeminiError = null; return text; }
        LastGeminiError = status switch
        {
            0 => "the server could not reach Google (internet)",
            _ when KeyProblem(err) => "the Gemini key was refused (check it in Settings → AI services)",
            429 => "the free Gemini limit for now is used up (try again in a minute)",
            _ => $"Gemini said: {(err.Length > 160 ? err[..160] : err)}",
        };
        LastTranscribeError = LastGeminiError;
        return null;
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
            if (webSearch) body["tools"] = new[] { new { google_search = new { } } };
            var http = httpFactory.CreateClient("ai");
            using var req = new HttpRequestMessage(HttpMethod.Post, $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent")
            { Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json") };
            req.Headers.Add("x-goog-api-key", key);
            using var res = await http.SendAsync(req, ct);
            var raw = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
            {
                log.LogWarning("Gemini {Model} failed: {Status} {Body}", model, (int)res.StatusCode, raw.Length > 400 ? raw[..400] : raw);
                var msg = raw;
                try { using var e = JsonDocument.Parse(raw); msg = e.RootElement.GetProperty("error").GetProperty("message").GetString() ?? raw; } catch { }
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
        catch (Exception ex)
        {
            log.LogWarning(ex, "Gemini request failed");
            return (false, "", 0, ex.Message);
        }
    }

    /// <summary>Worth trying another model: busy, free limit used up, or this model not allowed for the key (the key itself is fine).</summary>
    private static bool Busy(int status, string err) => status is 429 or 500 or 503 or 504
        || err.Contains("high demand", StringComparison.OrdinalIgnoreCase) || err.Contains("overloaded", StringComparison.OrdinalIgnoreCase)
        || (status is 400 or 403 or 404 && !KeyProblem(err));
    private static bool KeyProblem(string err) =>
        err.Contains("API key not valid", StringComparison.OrdinalIgnoreCase) || err.Contains("API_KEY_INVALID", StringComparison.Ordinal)
        || err.Contains("API key expired", StringComparison.OrdinalIgnoreCase);

    /// <summary>Other Flash / Flash-Lite models to try when one is busy (newest first), from Google's list, with known names as backup.</summary>
    private async Task<List<string>> FreeModelsAsync(string key, CancellationToken ct)
    {
        var list = new List<string>();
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
                    if (gen && name.Contains("flash") && !name.Contains("image") && !name.Contains("tts") && !name.Contains("live")
                        && !name.Contains("audio") && !name.Contains("thinking")) list.Add(name);
                }
            }
        }
        catch (Exception ex) { log.LogWarning(ex, "Gemini model list failed"); }
        static double Ver(string n) { var m = System.Text.RegularExpressions.Regex.Match(n, @"(\d+(\.\d+)?)"); return m.Success ? double.Parse(m.Value, System.Globalization.CultureInfo.InvariantCulture) : 0; }
        list = list.OrderBy(n => n.Contains("preview") || n.Contains("exp") ? 1 : 0).ThenByDescending(Ver).ThenBy(n => n.Contains("lite") ? 1 : 0).Take(6).ToList();
        foreach (var k in new[] { "gemini-flash-latest", "gemini-flash-lite-latest" }) if (!list.Contains(k)) list.Add(k);
        return list;
    }

    /// <summary>The newest Flash model this key may use (from Google's model list), e.g. gemini-3.8-flash.</summary>
    private async Task<string?> NewestFlashAsync(string key, CancellationToken ct)
    {
        try
        {
            var http = httpFactory.CreateClient("ai");
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://generativelanguage.googleapis.com/v1beta/models?pageSize=200");
            req.Headers.Add("x-goog-api-key", key);
            using var res = await http.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            var names = new List<string>();
            foreach (var m in doc.RootElement.GetProperty("models").EnumerateArray())
            {
                var name = m.GetProperty("name").GetString()?.Replace("models/", "") ?? "";
                var gen = m.TryGetProperty("supportedGenerationMethods", out var g) && g.EnumerateArray().Any(x => x.GetString() == "generateContent");
                if (!gen || !name.Contains("flash") || name.Contains("lite") || name.Contains("image") || name.Contains("tts")
                    || name.Contains("live") || name.Contains("audio") || name.Contains("exp") || name.Contains("thinking")) continue;
                names.Add(name);
            }
            // stable before preview, then the highest version number
            static double Ver(string n) { var m = System.Text.RegularExpressions.Regex.Match(n, @"(\d+(\.\d+)?)"); return m.Success ? double.Parse(m.Value, System.Globalization.CultureInfo.InvariantCulture) : 0; }
            return names.OrderBy(n => n.Contains("preview") ? 1 : 0).ThenByDescending(Ver).ThenBy(n => n.Length).FirstOrDefault();
        }
        catch (Exception ex) { log.LogWarning(ex, "Gemini model list failed"); return null; }
    }

    /// <summary>A quick check from Settings → AI services: does the key work, and which model answers.</summary>
    public async Task<(bool Ok, string Message)> TestAsync(CancellationToken ct = default)
    {
        var s = await GetSettingsAsync(ct);
        if (string.IsNullOrWhiteSpace(s.GeminiApiKey) && string.IsNullOrWhiteSpace(s.AnthropicApiKey))
            return (false, "No AI key is saved yet.");
        if (!string.IsNullOrWhiteSpace(s.AnthropicApiKey))
        {
            var j = await AskAsync("Reply with {\"ok\":true}.", Schema("""{"type":"object","properties":{"ok":{"type":"boolean"}},"required":["ok"],"additionalProperties":false}"""), false, ct, []);
            return j is null ? (false, "Claude did not answer (check the Claude key).") : (true, "Claude works.");
        }
        var t = await GeminiAsync(s, "Reply with the single word OK.", false, ct, []);
        return t is null ? (false, $"Gemini did not work: {LastGeminiError}") : (true, $"Gemini works (model {workingModel}).");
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
