// v0.17.22 (agreed with Faraz Moula, 27 Dec 2026): Tarahum AI live voice call - talk and it answers at once, like talking
// to a person: no buttons, it notices when you stop, you can interrupt it, any language. The phone or browser talks to this
// server; this server talks to Google's Gemini Live (the Gemini key never leaves the server). During the call it can make
// reports from the system data and draft notifications (sent only when the person taps Send).
// (c) 2026 Faraz Moula. All rights reserved.
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

public partial class AssistantController
{
    record LiveTicket(ClaimsPrincipal User, string? Page, string? Record, string? Voice, DateTime Utc);
    static readonly ConcurrentDictionary<string, LiveTicket> liveTickets = new();
    static volatile string? liveModelOk;

    /// <summary>The newest live voice models first; the first one this Gemini key may use is remembered.</summary>
    static readonly string[] LiveModels = { "gemini-3.1-flash-live-preview", "gemini-2.5-flash-native-audio-preview-12-2025", "gemini-live-1", "gemini-3.8-live", "gemini-2.5-flash-native-audio-preview-09-2025" };

    /// <summary>Calm, natural voices for the call (Gemini voice names).</summary>
    public static readonly (string Name, string En)[] LiveVoices =
    {
        ("Umbriel", "Easy-going, calm — recommended (male)"),
        ("Sulafat", "Warm (female)"),
        ("Achird", "Friendly (male)"),
        ("Vindemiatrix", "Gentle (female)"),
        ("Achernar", "Soft (female)"),
        ("Callirrhoe", "Easy-going (female)"),
        ("Algieba", "Smooth (male)"),
        ("Despina", "Smooth (female)"),
        ("Schedar", "Even (male)"),
        ("Zubenelgenubi", "Casual (male)"),
        ("Sadaltager", "Knowledgeable (male)"),
        ("Charon", "Informative, deep (male)"),
        ("Rasalgethi", "Informative (male)"),
        ("Gacrux", "Mature (female)"),
        ("Iapetus", "Clear (male)"),
        ("Erinome", "Clear (female)"),
        ("Kore", "Firm (female)"),
        ("Orus", "Firm (male)"),
        ("Alnilam", "Firm (male)"),
        ("Aoede", "Breezy (female)"),
        ("Leda", "Youthful (female)"),
        ("Zephyr", "Bright (female)"),
        ("Autonoe", "Bright (female)"),
        ("Puck", "Upbeat (male)"),
        ("Laomedeia", "Upbeat (female)"),
        ("Sadachbia", "Lively (male)"),
        ("Pulcherrima", "Forward (female)"),
        ("Fenrir", "Excitable (male)"),
        ("Enceladus", "Breathy (male)"),
        ("Algenib", "Gravelly (male)"),
    };


    public record LiveStart(string? Page, string? Record, string? Voice);

    public record DictateIn(string Audio, string? Mime, string? Lang);
    /// <summary>v0.17.26: the mic on every text box - speak any language, it is written in English or Arabic (the screen's language).</summary>
    [HttpPost("dictate")]
    [RequestSizeLimit(20_000_000)]
    public async Task<IActionResult> Dictate(DictateIn r, CancellationToken ct)
    {
        byte[] audio;
        try { audio = Convert.FromBase64String(r.Audio); } catch { return BadRequest(new { message = "The recording could not be read." }); }
        if (audio.Length < 500) return BadRequest(new { message = "Nothing was recorded." });
        var mime = string.IsNullOrWhiteSpace(r.Mime) ? "audio/webm" : r.Mime.Split(';')[0];
        var text = await ai.DictateAsync(audio, mime, r.Lang == "ar" ? "ar" : "en", ct);
        if (string.IsNullOrWhiteSpace(text)) return BadRequest(new { message = "Nothing was heard. Hold the phone closer and try again." });
        return Ok(new { text });
    }

    /// <summary>A one-minute ticket for opening the call (the call page cannot send the sign-in header).</summary>
    [HttpPost("live/ticket")]
    public async Task<IActionResult> LiveTicketCreate(LiveStart r, CancellationToken ct)
    {
        var s = await ai.GetSettingsAsync(ct);
        if (string.IsNullOrWhiteSpace(s.GeminiApiKey))
            return BadRequest(new { message = "The live call needs the Google Gemini key. An admin adds it in Settings → Tarahum AI." });
        foreach (var old in liveTickets.Where(x => DateTime.UtcNow - x.Value.Utc > TimeSpan.FromMinutes(2)).Select(x => x.Key).ToList()) liveTickets.TryRemove(old, out _);
        var t = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
        liveTickets[t] = new LiveTicket(User, r.Page, r.Record, LiveVoices.Any(v => v.Name == r.Voice) ? r.Voice : "Umbriel", DateTime.UtcNow);
        // the person's facts are worked out now, so the call can start talking at once
        _ = ContextAsync(false, CancellationToken.None);
        return Ok(new { ticket = t, voices = LiveVoices.Select(v => new { name = v.Name, label = v.En }) });
    }

    [HttpGet("live")]
    [AllowAnonymous]
    public async Task Live([FromQuery] string t, CancellationToken ct)
    {
        if (!HttpContext.WebSockets.IsWebSocketRequest) { Response.StatusCode = 400; return; }
        if (string.IsNullOrEmpty(t) || !liveTickets.TryRemove(t, out var tk) || DateTime.UtcNow - tk.Utc > TimeSpan.FromMinutes(1)) { Response.StatusCode = 401; return; }
        HttpContext.User = tk.User;
        using var phone = await HttpContext.WebSockets.AcceptWebSocketAsync();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct, HttpContext.RequestAborted);
        var key = (await ai.GetSettingsAsync(cts.Token)).GeminiApiKey!;
        var me = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), cts.Token);
        var first = (me.FullName ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";

        ClientWebSocket? g = null; string? model = null; string? lastErr = null;
        var tries = LiveModels.OrderBy(x => x == liveModelOk ? 0 : 1).SelectMany(m => new[] { (m, true), (m, false) }).ToList();
        foreach (var (m, fastVad) in tries)
        {
            try
            {
                var ws = new ClientWebSocket();
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                await ws.ConnectAsync(new Uri("wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent?key=" + Uri.EscapeDataString(key)), cts.Token);
                await SendJson(ws, Setup(m, tk.Voice!, first, me, fastVad, HttpContext.Request.Query["al"].ToString()), cts.Token);
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(cts.Token); wait.CancelAfter(TimeSpan.FromSeconds(8));
                var reply = await ReceiveText(ws, wait.Token);
                if (reply != null && reply.Contains("setupComplete")) { g = ws; model = m; liveModelOk = m; break; }
                lastErr = ws.CloseStatusDescription ?? reply;
                ws.Dispose();
            }
            catch (Exception ex) when (!cts.IsCancellationRequested) { lastErr = ex.Message; }
        }
        if (g == null)
        {
            ProblemLog.Current?.Report("live-voice", "Tarahum AI", "The live voice call could not start", lastErr ?? "No answer from Google Gemini Live.", "#/settings");
            await SendJson(phone, new JsonObject { ["error"] = "The live call could not start. Check the Gemini key in Settings → Tarahum AI, or try again in a minute." }, cts.Token);
            await phone.CloseAsync(WebSocketCloseStatus.NormalClosure, "no live model", CancellationToken.None);
            return;
        }
        await SendJson(phone, new JsonObject { ["ready"] = true, ["model"] = model, ["voice"] = tk.Voice }, cts.Token);
        audit.Log(me.Id, "AiLiveCall", "Employee", me.Id, model);
        await db.SaveChangesAsync(cts.Token);

        var send = new SemaphoreSlim(1, 1);
        var gLock = new SemaphoreSlim(1, 1);   // v0.17.28: a WebSocket takes one send at a time (sending from 3 places broke the call)
        async Task ToGemini(string json) { await gLock.WaitAsync(); try { if (g.State == WebSocketState.Open) await g.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, cts.Token); } finally { gLock.Release(); } }
        // the person's facts and the open page are given straight after the call opens (they are usually ready already)
        _ = Task.Run(async () =>
        {
            try
            {
                var facts = await ContextAsync(false, cts.Token);
                if (await new WorkService(db).AiFactsAsync(me.Id, cts.Token) is string wf) facts += "\n" + wf + "\nUse log_work to save what they tell you they did today.";   // v0.17.32
                var page = await PageContextAsync(tk.Page, tk.Record, cts.Token);
                var text = "BACKGROUND FACTS for this call (do not read them out; use them to answer):\n" + facts + (page is null ? "" : "\nTHE SCREEN THE PERSON HAS OPEN: " + page);
                await ToGemini(new JsonObject { ["clientContent"] = new JsonObject { ["turns"] = new JsonArray(new JsonObject { ["role"] = "user", ["parts"] = new JsonArray(new JsonObject { ["text"] = text }) }), ["turnComplete"] = false } }.ToJsonString());
            }
            catch { }
        });

        async Task ToPhone(string json) { await send.WaitAsync(); try { if (phone.State == WebSocketState.Open) await phone.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, cts.Token); } finally { send.Release(); } }

        // phone -> Gemini (microphone sound, typed words) and the person's taps (send a drafted message)
        var up = Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested && phone.State == WebSocketState.Open)
                {
                    var msg = await ReceiveText(phone, cts.Token, 512 * 1024);
                    if (msg is null) break;
                    if (msg.StartsWith("{\"realtimeInput\"") || msg.StartsWith("{\"clientContent\"")) { await ToGemini(msg); continue; }
                    var j = JsonNode.Parse(msg);
                    if (j?["send"] is JsonObject s) await ToPhone((await SendDraftAsync(me, s, cts.Token)).ToJsonString());
                }
            }
            catch { }
            cts.Cancel();
        });

        // Gemini -> phone (the voice, the words on screen); tool calls are done here with the person's own access
        var down = Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested && g.State == WebSocketState.Open)
                {
                    var msg = await ReceiveText(g, cts.Token, 8 * 1024 * 1024);
                    if (msg is null) break;
                    if (msg.Contains("\"toolCall\""))
                    {
                        var calls = JsonNode.Parse(msg)?["toolCall"]?["functionCalls"]?.AsArray() ?? new JsonArray();
                        var answers = new JsonArray();
                        foreach (var c in calls)
                        {
                            var (forAi, forScreen) = await ToolAsync(me, c?["name"]?.GetValue<string>() ?? "", c?["args"] as JsonObject ?? new JsonObject(), cts.Token);
                            if (forScreen != null) await ToPhone(new JsonObject { ["ui"] = forScreen }.ToJsonString());
                            answers.Add(new JsonObject { ["id"] = c?["id"]?.GetValue<string>(), ["name"] = c?["name"]?.GetValue<string>(), ["response"] = forAi });
                        }
                        await ToGemini(new JsonObject { ["toolResponse"] = new JsonObject { ["functionResponses"] = answers } }.ToJsonString());
                        continue;
                    }
                    await ToPhone(msg);
                }
                if (g.CloseStatus is { } cs && cs != WebSocketCloseStatus.NormalClosure)
                    await ToPhone(new JsonObject { ["error"] = "The call ended (" + (g.CloseStatusDescription ?? cs.ToString()) + "). Tap to talk again." }.ToJsonString());
            }
            catch { }
            cts.Cancel();
        });

        try { await Task.WhenAny(up, down); } catch { }
        cts.Cancel();
        try { if (g.State == WebSocketState.Open) await g.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); } catch { }
        try { if (phone.State == WebSocketState.Open) await phone.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); } catch { }
        g.Dispose();
    }

    /// <summary>v0.17.37: the language the person chose on the call screen (Auto = the language they speak).</summary>
    static string LangRule(string? al) => al switch
    {
        "en" => "THE PERSON CHOSE ENGLISH: always answer in English.",
        "ar" => "THE PERSON CHOSE ARABIC: always answer in UAE-friendly Arabic.",
        "ur" => "THE PERSON CHOSE URDU: always answer in Urdu.",
        "hi" => "THE PERSON CHOSE HINDI: always answer in Hindi.",
        "fa" => "THE PERSON CHOSE FARSI: always answer in Persian (Farsi).",
        "bal" => "THE PERSON CHOSE BALOCHI: always answer in spoken Balochi (simple words; use Urdu or Farsi words only when there is no Balochi one).",
        "ps" => "THE PERSON CHOSE PASHTO: always answer in Pashto.",
        _ => "",
    };

    JsonObject Setup(string model, string voice, string first, Employee me, bool fastVad = true, string? answerLang = null)
    {
        var anyone = CanNotifyAnyone(me);
        var rules = $"""
            You are Tarahum AI, the voice assistant of Tarahum Logistics at Tarahum Charity Foundation in Dubai, on a live voice call with {me.FullName} (call them {first}).
            HOW YOU TALK: friendly, casual, smooth and warm - like a good colleague chatting face to face - natural and relaxed, never robotic, never like reading a document.
            Keep answers short and spoken: one to three sentences, then let them talk. Use everyday words, contractions and small natural reactions ("Sure", "Okay", "Got it", "Mm, let me check").
            Never read out lists, tables, symbols, links or long numbers digit by digit; say the key point and offer more. Round figures the way people say them.
            Answer immediately. If you need a moment for a tool, say a few words first ("One second, let me pull that up").
            If they interrupt, stop and listen. If you did not catch something, or the words sound cut off or make no sense, ask them to say it again - never guess.
            WHO IS TALKING: the call starts in "only me" mode: you talk with {first} only; ignore other voices, TV, radio or people in the background and never answer them.
            If {first} says they are with a group ("we are a group", "listen to everyone", "talk to all of us"), call set_listening with mode "group": then several people may speak -
            notice the different voices, ask a new voice its name once, address people by name, and when they discuss something give them clear options and a solution.
            You cannot be sure who someone is from the voice alone: for anything personal or sensitive, ask. "Only me" / "focus on me" = set_listening mode "me".
            SHOWING THINGS (v0.17.60): when they ask to SEE, SHOW, LIST or GIVE anything, it ALWAYS appears as a pop-up on their screen - never say you cannot show pictures.
            System photos (items, odometer, fuel bills) = show_photos. System figures and lists = make_report. EVERYTHING ELSE = show_card: weather, prices, news, facts,
            steps, comparisons, a summary of what you said, translations, or a picture of a thing or place (put a few English search words in imageQuery, e.g. "Toyota Hiace van",
            "Burj Khalifa", "sunny Dubai skyline"). Call the tool in the same answer, then say the headline in one sentence.
            LANGUAGE: always answer in the language they speak right now - English, Arabic (UAE-friendly), Urdu, Hindi, Farsi (Persian), Balochi, Pashto or any other - and switch when they switch. Do not mix in English words in brackets.
            Farsi: answer in natural spoken Persian. Balochi: understand it (it is close to Farsi and Urdu) and answer in simple spoken Balochi; if a word is hard, use the Urdu or Farsi word. Never answer in English when they speak another language.
            If they ASK you to answer in a certain language ("answer me in English", "كلمني انجليزي", "Balochi a gap jan"), do exactly that from now on, even while they keep speaking another language, until they ask for a different one. Never apologise at length for the language - just switch.
            {LangRule(answerLang)}
            Do not introduce yourself, do not say your name and never mention who built the app - just talk. Only if they ask who you are: you are Tarahum A I (in Arabic: تراحم); only if they ask who made it: Faraz Moula.
            WHAT YOU KNOW: background facts about this person, their work and the system are given to you at the start of the call. Use only those facts and the tools for figures - never guess numbers. If something is not there, say so and say where in the app to look.
            TOOLS: make_report shows a report on their screen from the real system data (only what they may see) - then tell them the headline in one or two sentences.
            think_deeper: use it for hard questions, calculations, comparisons or advice - say "Let me think about that for a second" first.
            open_screen: puts a button on the call screen to open that part of the app.
            show_photos: shows photos from the system on the call screen - collected items (by donor, driver or what it is), odometer photos of a van's working day (by plate or driver), fuel bill photos (by plate or person). Use it whenever they ask to see a picture or photo.
            Google Search is available for news, prices, weather and general questions - use it whenever the answer depends on today's facts.
            You can also translate, explain, write messages, summarise, brainstorm and chat about anything, like a smart friend - and stay useful for their work.
            log_work saves what they did today (calls taken - accepted and rejected -, beneficiaries served, checks done, area ready) using the keys in MY DAILY WORK; confirm in a few words.
            save_reminder keeps a reminder ("remind me at 4 to call Fatima") or a note; at = local Dubai time yyyy-MM-ddTHH:mm, or empty for a note.
            draft_notification puts a message draft on the screen; it is sent ONLY when they tap Send on the screen - say so. {(anyone ? "They may message anyone." : "They may message only their own manager.")}
            You cannot change, approve, delete or pay anything; for that, tell them which screen to open.
            """;
        var tools = new JsonArray(new JsonObject
        {
            ["functionDeclarations"] = new JsonArray(
                new JsonObject
                {
                    ["name"] = "make_report",
                    ["description"] = "Show a report on the person's screen from the system data. Kinds: " + string.Join(" | ", AssistantReports.Kinds),
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "OBJECT",
                        ["properties"] = new JsonObject
                        {
                            ["kind"] = new JsonObject { ["type"] = "STRING", ["description"] = "the report kind (the word before the colon)" },
                            ["from"] = new JsonObject { ["type"] = "STRING", ["description"] = "first day yyyy-MM-dd (optional, default this month)" },
                            ["to"] = new JsonObject { ["type"] = "STRING", ["description"] = "last day yyyy-MM-dd (optional)" },
                            ["sortBy"] = new JsonObject { ["type"] = "STRING", ["description"] = "column name to sort by (optional)" },
                            ["desc"] = new JsonObject { ["type"] = "BOOLEAN" },
                            ["filter"] = new JsonObject { ["type"] = "STRING", ["description"] = "a word to keep only matching rows, e.g. a person's name or a plate (optional)" },
                            ["top"] = new JsonObject { ["type"] = "INTEGER" },
                            ["title"] = new JsonObject { ["type"] = "STRING" },
                        },
                        ["required"] = new JsonArray("kind"),
                    },
                },
                new JsonObject
                {
                    ["name"] = "open_screen",
                    ["description"] = "Offer a button on the call screen that opens a screen of the app. Screens: " + string.Join(" | ", Screens.Concat(BmsScreens)),
                    ["parameters"] = new JsonObject { ["type"] = "OBJECT", ["properties"] = new JsonObject { ["screen"] = new JsonObject { ["type"] = "STRING", ["description"] = "the screen key (the word before the colon)" } }, ["required"] = new JsonArray("screen") },
                },
                new JsonObject
                {
                    ["name"] = "show_photos",
                    ["description"] = "Show photos from the system on the call screen: items = collected donated items; odometer = start/end odometer photos of vans' working days; bills = fuel bill photos.",
                    ["parameters"] = new JsonObject { ["type"] = "OBJECT", ["properties"] = new JsonObject {
                        ["what"] = new JsonObject { ["type"] = "STRING", ["description"] = "items | odometer | bills" },
                        ["filter"] = new JsonObject { ["type"] = "STRING", ["description"] = "a donor name, driver or person name, plate or item word (optional)" },
                        ["date"] = new JsonObject { ["type"] = "STRING", ["description"] = "yyyy-MM-dd (optional; default the last 7 days)" } },
                        ["required"] = new JsonArray("what") },
                },
                new JsonObject
                {
                    ["name"] = "show_card",
                    ["description"] = "Show a pop-up card on the call screen with anything: a title, an icon, key facts, lines of text, a small table and/or pictures found on the web (imageQuery).",
                    ["parameters"] = new JsonObject { ["type"] = "OBJECT", ["properties"] = new JsonObject {
                        ["title"] = new JsonObject { ["type"] = "STRING" },
                        ["icon"] = new JsonObject { ["type"] = "STRING", ["description"] = "one emoji, e.g. ☀️ for sunny weather (optional)" },
                        ["big"] = new JsonObject { ["type"] = "STRING", ["description"] = "one big headline value, e.g. 26°C or AED 2.61 (optional)" },
                        ["lines"] = new JsonObject { ["type"] = "ARRAY", ["items"] = new JsonObject { ["type"] = "STRING" }, ["description"] = "short lines of text (optional)" },
                        ["columns"] = new JsonObject { ["type"] = "ARRAY", ["items"] = new JsonObject { ["type"] = "STRING" }, ["description"] = "table columns (optional)" },
                        ["rows"] = new JsonObject { ["type"] = "ARRAY", ["items"] = new JsonObject { ["type"] = "ARRAY", ["items"] = new JsonObject { ["type"] = "STRING" } }, ["description"] = "table rows (optional)" },
                        ["imageQuery"] = new JsonObject { ["type"] = "STRING", ["description"] = "English words to find pictures of a thing or place (optional)" } },
                        ["required"] = new JsonArray("title") },
                },
                new JsonObject
                {
                    ["name"] = "set_listening",
                    ["description"] = "Who the call listens to: me = only the person on the call (default), group = everyone in the room.",
                    ["parameters"] = new JsonObject { ["type"] = "OBJECT", ["properties"] = new JsonObject { ["mode"] = new JsonObject { ["type"] = "STRING", ["description"] = "me | group" } }, ["required"] = new JsonArray("mode") },
                },
                new JsonObject
                {
                    ["name"] = "think_deeper",
                    ["description"] = "For hard questions about this person's data, rules of the system, calculations, comparisons, advice or anything that needs careful reasoning: asks Tarahum AI's deep model and returns its answer for you to say in short spoken words.",
                    ["parameters"] = new JsonObject { ["type"] = "OBJECT", ["properties"] = new JsonObject { ["question"] = new JsonObject { ["type"] = "STRING", ["description"] = "the full question, in English" } }, ["required"] = new JsonArray("question") },
                },
                new JsonObject
                {
                    ["name"] = "log_work",
                    ["description"] = "Save figures of the person's work today (or another recent day), using the keys of MY DAILY WORK. Check keys: 1 = done.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "OBJECT",
                        ["properties"] = new JsonObject
                        {
                            ["date"] = new JsonObject { ["type"] = "STRING", ["description"] = "yyyy-MM-dd, empty for today" },
                            ["values"] = new JsonObject { ["type"] = "ARRAY", ["items"] = new JsonObject { ["type"] = "OBJECT", ["properties"] = new JsonObject {
                                ["key"] = new JsonObject { ["type"] = "STRING" }, ["value"] = new JsonObject { ["type"] = "NUMBER" } }, ["required"] = new JsonArray("key", "value") } },
                            ["note"] = new JsonObject { ["type"] = "STRING" },
                        },
                        ["required"] = new JsonArray("values"),
                    },
                },
                new JsonObject
                {
                    ["name"] = "save_reminder",
                    ["description"] = "Save a reminder (sent as a notification at that time) or a note.",
                    ["parameters"] = new JsonObject { ["type"] = "OBJECT", ["properties"] = new JsonObject {
                        ["text"] = new JsonObject { ["type"] = "STRING" }, ["at"] = new JsonObject { ["type"] = "STRING", ["description"] = "local Dubai time yyyy-MM-ddTHH:mm, empty for a note" } },
                        ["required"] = new JsonArray("text") },
                },
                new JsonObject
                {
                    ["name"] = "draft_notification",
                    ["description"] = "Put a notification draft on the screen for the person to check and send.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "OBJECT",
                        ["properties"] = new JsonObject
                        {
                            ["to"] = new JsonObject { ["type"] = "ARRAY", ["items"] = new JsonObject { ["type"] = "STRING" }, ["description"] = "names of people, or groups: all drivers, all helpers, all supervisors, my team, everyone" },
                            ["title"] = new JsonObject { ["type"] = "STRING" },
                            ["text"] = new JsonObject { ["type"] = "STRING" },
                        },
                        ["required"] = new JsonArray("to", "text"),
                    },
                }),
        });
        tools.Add(new JsonObject { ["googleSearch"] = new JsonObject() });   // news, prices, weather, general knowledge
        var setup = new JsonObject
        {
            ["model"] = "models/" + model,
            ["generationConfig"] = new JsonObject
            {
                ["responseModalities"] = new JsonArray("AUDIO"),
                ["speechConfig"] = new JsonObject { ["voiceConfig"] = new JsonObject { ["prebuiltVoiceConfig"] = new JsonObject { ["voiceName"] = voice } } },
            },
            ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = rules }) },
            ["tools"] = tools,
            ["inputAudioTranscription"] = new JsonObject(),
            ["outputAudioTranscription"] = new JsonObject(),
            ["contextWindowCompression"] = new JsonObject { ["slidingWindow"] = new JsonObject() },
        };
        if (model.StartsWith("gemini-2.5") && fastVad) ((JsonObject)setup["generationConfig"]!)["enableAffectiveDialog"] = true;
        // v0.17.28: answers start as soon as the person stops talking (half a second of silence)
        if (fastVad) setup["realtimeInputConfig"] = new JsonObject { ["automaticActivityDetection"] = new JsonObject
            { ["startOfSpeechSensitivity"] = "START_SENSITIVITY_LOW", ["endOfSpeechSensitivity"] = "END_SENSITIVITY_HIGH", ["prefixPaddingMs"] = 200, ["silenceDurationMs"] = 600 } };
        // v0.17.59: a clear voice must last 0.2 s to start a turn (noise, a cough or a door no longer stop the answer); the phone
        // already passes on only the person's own voice
        return new JsonObject { ["setup"] = setup };
    }

    async Task<(JsonObject ForAi, JsonObject? ForScreen)> ToolAsync(Employee me, string name, JsonObject a, CancellationToken ct)
    {
        string? S(string k) => a[k] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s : null;
        try
        {
            if (name == "make_report")
            {
                int? top = a["top"] is JsonValue tv && tv.TryGetValue<int>(out var n) ? n : null;
                bool desc = a["desc"] is JsonValue dv && dv.TryGetValue<bool>(out var b) && b;
                var t = await reports.RunAsync(User, new AssistantReports.Request(S("kind") ?? "trips", S("from"), S("to"), S("sortBy"), desc, S("filter"), top, S("title")), ct);
                if (t is null) return (new JsonObject { ["result"] = "That report is not available for this person." }, null);
                var preview = new StringBuilder($"{t.Title} ({t.Subtitle}): {t.Rows.Count} rows. Columns: {string.Join(", ", t.Columns)}.\n");
                foreach (var r in t.Rows.Take(25)) preview.AppendLine(string.Join(" | ", r.Select(x => x?.ToString() ?? "")));
                if (t.Note != null) preview.AppendLine(t.Note);
                return (new JsonObject { ["result"] = "Shown on the screen. Data: " + preview }, new JsonObject { ["table"] = JsonSerializer.SerializeToNode(t, new JsonSerializerOptions(JsonSerializerDefaults.Web)) });
            }
            if (name == "open_screen")
            {
                var key = (S("screen") ?? "").Split(':')[0].Trim();
                var hit = Screens.Concat(BmsScreens).FirstOrDefault(x => x.StartsWith(key + ":"));
                if (hit is null) return (new JsonObject { ["result"] = "There is no such screen." }, null);
                return (new JsonObject { ["result"] = "A button to open it is on the screen now." }, new JsonObject { ["screen"] = new JsonObject { ["key"] = key, ["label"] = hit.Split(':', 2)[1].Trim() } });
            }
            if (name == "show_card")
            {
                var card = new JsonObject { ["title"] = S("title") ?? "", ["icon"] = S("icon"), ["big"] = S("big") };
                foreach (var k in new[] { "lines", "columns", "rows" }) if (a[k] is JsonArray arr) card[k] = arr.DeepClone();
                var pics = S("imageQuery") is string iq ? await WebPicturesAsync(iq, ct) : new List<string>();
                if (pics.Count > 0) card["images"] = new JsonArray(pics.Select(u => (JsonNode)JsonValue.Create(u)!).ToArray());
                return (new JsonObject { ["result"] = "The card is on the screen" + (pics.Count > 0 ? $" with {pics.Count} picture(s)." : S("imageQuery") is null ? "." : " (no picture was found for that; the card shows the facts).") }, new JsonObject { ["card"] = card });
            }
            if (name == "set_listening")
            {
                var mode = (S("mode") ?? "me").ToLowerInvariant().StartsWith("g") ? "group" : "me";
                return (new JsonObject { ["result"] = mode == "group" ? "Now listening to everyone in the room." : "Now listening only to the person on the call." }, new JsonObject { ["listen"] = mode });
            }
            if (name == "show_photos") return await ShowPhotosAsync(me, (S("what") ?? "items").ToLowerInvariant(), S("filter"), S("date"), ct);
            if (name == "think_deeper")
            {
                var q = S("question") ?? "";
                var facts = await ContextAsync(false, ct);
                var x = await ai.ChatAsync(facts, new List<AiService.ChatTurn>(), q + "\n(Answer in plain short sentences that can be spoken; no tables.)", false, Screens, ct, null, AssistantReports.Kinds, CanNotifyAnyone(me));
                return (new JsonObject { ["result"] = x?.Answer ?? "No answer right now." }, null);
            }
            if (name == "log_work")
            {
                var vals = new Dictionary<string, decimal>();
                foreach (var x in (a["values"] as JsonArray) ?? new JsonArray())
                    if (x?["key"]?.ToString() is string k && decimal.TryParse(x["value"]?.ToString(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var v)) vals[k] = v;
                var w = new WorkService(db);
                var d = DateOnly.TryParse(S("date"), out var wd) && wd <= WorkService.Today() && wd >= WorkService.Today().AddDays(-7) ? wd : WorkService.Today();
                var n = await w.SaveAsync(me.Id, d, vals, S("note"), "ai", me.Id, ct);
                var keys = string.Join(", ", (await w.DayAsync(me.Id, d, ct)).Select(k => k.Key));
                return (new JsonObject { ["result"] = n > 0 ? $"Saved {n} figure(s) for {d:d MMM}." : $"Nothing saved: use these keys: {keys}" }, n > 0 ? new JsonObject { ["work"] = new JsonObject { ["date"] = d.ToString("yyyy-MM-dd"), ["saved"] = n } } : null);
            }
            if (name == "save_reminder")
            {
                DateTime? at = DateTime.TryParse(S("at"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var local) ? DateTime.SpecifyKind(local.AddHours(-4), DateTimeKind.Utc) : null;
                if (at < DateTime.UtcNow) at = DateTime.UtcNow.AddMinutes(1);
                db.WorkNotes.Add(new WorkNote { EmployeeId = me.Id, Text = S("text") ?? "Reminder", RemindUtc = at });
                await db.SaveChangesAsync(ct);
                return (new JsonObject { ["result"] = at is null ? "Note saved." : $"Reminder set for {at.Value.AddHours(4):HH:mm, d MMM}." }, null);
            }
            if (name == "draft_notification")
            {
                var asked = (a["to"] as JsonArray)?.Select(x => x?.ToString() ?? "").Where(x => x != "").ToList() ?? new();
                var to = await RecipientsAsync(me, asked, ct);
                if (to.Count == 0) return (new JsonObject { ["result"] = "No matching people were found; ask who it should go to." }, null);
                var draft = new JsonObject { ["title"] = S("title") ?? "Message", ["text"] = S("text") ?? "", ["to"] = new JsonArray(to.Select(x => (JsonNode)new JsonObject { ["id"] = x.Id.ToString(), ["name"] = x.Name }).ToArray()) };
                return (new JsonObject { ["result"] = $"Draft shown on the screen for {to.Count} people ({string.Join(", ", to.Take(5).Select(x => x.Name))}{(to.Count > 5 ? "…" : "")}). It is sent only when they tap Send." }, new JsonObject { ["notify"] = draft });
            }
        }
        catch (Exception ex) { return (new JsonObject { ["result"] = "That did not work: " + ex.Message }, null); }
        return (new JsonObject { ["result"] = "Unknown tool." }, null);
    }

    /// <summary>v0.17.60: up to 4 pictures of a thing or place from Wikimedia Commons (free, no key), shown on the call card.</summary>
    async Task<List<string>> WebPicturesAsync(string query, CancellationToken ct)
    {
        try
        {
            var http = sp.GetRequiredService<IHttpClientFactory>().CreateClient("ai");
            var url = "https://commons.wikimedia.org/w/api.php?action=query&format=json&generator=search&gsrnamespace=6&gsrlimit=8&prop=imageinfo&iiprop=url|mime&iiurlwidth=900&gsrsearch="
                + Uri.EscapeDataString(query + " filetype:bitmap");
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd("TarahumLogistics/1.0 (tarahumdrive.com)");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(TimeSpan.FromSeconds(8));
            using var res = await http.SendAsync(req, cts.Token);
            if (!res.IsSuccessStatusCode) return new();
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(cts.Token));
            if (!doc.RootElement.TryGetProperty("query", out var q) || !q.TryGetProperty("pages", out var pages)) return new();
            return pages.EnumerateObject().Select(p => p.Value)
                .OrderBy(p => p.TryGetProperty("index", out var ix) ? ix.GetInt32() : 99)
                .Select(p => p.TryGetProperty("imageinfo", out var ii) && ii.GetArrayLength() > 0 ? ii[0] : default)
                .Where(i => i.ValueKind == JsonValueKind.Object && (i.TryGetProperty("mime", out var m) && (m.GetString() ?? "").StartsWith("image/jpeg") || (m.GetString() ?? "") == "image/png"))
                .Select(i => i.TryGetProperty("thumburl", out var t) ? t.GetString() : null).OfType<string>().Take(4).ToList();
        }
        catch { return new(); }
    }

    /// <summary>v0.17.59: photos for the call screen (sent as pictures inside the message; the call page has no sign-in of its own).
    /// Office people see all; drivers and helpers only their own days.</summary>
    async Task<(JsonObject ForAi, JsonObject? ForScreen)> ShowPhotosAsync(Employee me, string what, string? filter, string? date, CancellationToken ct)
    {
        var files = sp.GetRequiredService<FileStorage>();
        var office = User.IsAdmin() || User.Role() == UserRole.Manager || me.FleetRole == FleetRole.Supervisor;
        DateTime t0, t1;
        if (DateOnly.TryParse(date, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d0))
        { t0 = d0.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-4); t1 = t0.AddDays(1); }
        else { t0 = DateTime.UtcNow.AddDays(-7); t1 = DateTime.UtcNow.AddMinutes(5); }
        var f = filter?.Trim();
        var people = await db.Employees.AsNoTracking().Select(e => new { e.Id, e.FullName }).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        bool Has(string? x) => string.IsNullOrEmpty(f) || (x ?? "").Contains(f, StringComparison.OrdinalIgnoreCase);
        var pics = new List<(string Rel, string Caption, string? Crop)>();
        if (what.StartsWith("odo"))
        {
            var days = await db.FleetDays.AsNoTracking().Where(x => x.StartUtc >= t0 && x.StartUtc < t1 && (office || x.DriverId == me.Id || x.Helper1Id == me.Id || x.Helper2Id == me.Id))
                .OrderByDescending(x => x.StartUtc).Take(80).ToListAsync(ct);
            var vans = await db.FleetVehicles.AsNoTracking().ToDictionaryAsync(v => v.Id, v => v.PlateNo, ct);
            foreach (var x in days)
            {
                var plate = vans.GetValueOrDefault(x.VehicleId); var who = people.GetValueOrDefault(x.DriverId);
                if (!Has(plate) && !Has(who)) continue;
                var when = x.StartUtc.AddHours(4).ToString("d MMM");
                if (x.StartPhotoPath != null) pics.Add((x.StartPhotoPath, $"{plate} · {who} · {when} · start", null));
                if (x.EndPhotoPath != null) pics.Add((x.EndPhotoPath, $"{plate} · {who} · {when} · end", null));
            }
        }
        else if (what.StartsWith("bill") || what.StartsWith("fuel") || what.StartsWith("receipt"))
        {
            var bills = await db.FuelReceipts.AsNoTracking().Where(x => x.PhotoPath != null && x.ReceiptUtc >= t0 && x.ReceiptUtc < t1 && (office || x.EmployeeId == me.Id))
                .OrderByDescending(x => x.ReceiptUtc).Take(80).ToListAsync(ct);
            var cars = await db.Vehicles.AsNoTracking().ToDictionaryAsync(v => v.Id, v => v.PlateNumber, ct);
            foreach (var x in bills)
            {
                var plate = cars.GetValueOrDefault(x.VehicleId); var who = people.GetValueOrDefault(x.EmployeeId);
                if (!Has(plate) && !Has(who) && !Has(x.StationName)) continue;
                pics.Add((x.PhotoPath!, $"{plate} · {who} · {x.ReceiptUtc.AddHours(4):d MMM HH:mm} · {x.TotalAed:0.##} AED", null));
            }
        }
        else
        {
            var items = await (from i in db.FleetItems.AsNoTracking()
                               join j in db.FleetJobs.AsNoTracking() on i.JobId equals j.Id
                               where i.PhotoPath != null && i.CreatedUtc >= t0 && i.CreatedUtc < t1
                               orderby i.CreatedUtc descending
                               select new { i.PhotoPath, i.CropBox, i.Count, i.Category, i.Description, j.DonorName, j.DriverId, i.CreatedUtc }).Take(300).ToListAsync(ct);
            foreach (var x in items)
            {
                if (!office && x.DriverId != me.Id) continue;
                var who = x.DriverId is Guid dr ? people.GetValueOrDefault(dr) : null;
                if (!Has(x.DonorName) && !Has(x.Category) && !Has(x.Description) && !Has(who)) continue;
                pics.Add((x.PhotoPath!, $"{x.Count} × {x.Description ?? x.Category} · {x.DonorName} · {x.CreatedUtc.AddHours(4):d MMM}", x.CropBox));
            }
        }
        var shown = new JsonArray(); long bytes = 0; var captions = new List<string>();
        foreach (var p in pics)
        {
            if (shown.Count >= 8 || bytes > 5_000_000) break;
            var full = files.FullPath(p.Rel);
            if (!System.IO.File.Exists(full)) { if (System.IO.File.Exists(p.Rel)) full = p.Rel; else continue; }
            var use = p.Crop is not null ? await Thumbnails.ItemImageAsync(full, p.Crop, false) : full;
            if (new FileInfo(use).Length > 900_000)
            {
                var small = full + ".m.jpg";   // a 900 px copy for the call screen
                if (System.IO.File.Exists(small) || await Thumbnails.MakeAsync(full, small, null, 900)) use = small;
            }
            var b = await System.IO.File.ReadAllBytesAsync(use, ct);
            bytes += b.Length;
            shown.Add(new JsonObject { ["src"] = "data:image/jpeg;base64," + Convert.ToBase64String(b), ["caption"] = p.Caption });
            captions.Add(p.Caption);
        }
        if (shown.Count == 0) return (new JsonObject { ["result"] = $"No {what} photos found" + (f is null ? "" : $" for \"{f}\"") + " in that time. Say so, and ask for another name, plate or day." }, null);
        return (new JsonObject { ["result"] = $"{shown.Count} photo(s) shown on the screen (of {pics.Count} found): " + string.Join("; ", captions) },
            new JsonObject { ["photos"] = new JsonObject { ["title"] = what.StartsWith("odo") ? "Odometer photos" : what.StartsWith("bill") || what.StartsWith("fuel") ? "Fuel bills" : "Collected items", ["items"] = shown } });
    }

    async Task<JsonObject> SendDraftAsync(Employee me, JsonObject s, CancellationToken ct)
    {
        var ids = (s["to"] as JsonArray)?.Select(x => Guid.TryParse(x?.ToString(), out var id) ? id : Guid.Empty).Where(x => x != Guid.Empty).Distinct().ToList() ?? new();
        var text = s["text"]?.ToString()?.Trim() ?? ""; var title = (s["title"]?.ToString() ?? "Message").Trim();
        if (ids.Count == 0 || text == "" || ids.Count > 300 || text.Length > 1500) return new JsonObject { ["sent"] = 0, ["message"] = "Choose who gets it and write the message." };
        var ok = CanNotifyAnyone(me) ? ids : ids.Where(id => id == me.ManagerId).ToList();
        foreach (var id in ok) audit.Notify(id, null, title, $"{text}\n— {me.FullName} (sent with Tarahum AI)");
        audit.Log(me.Id, "AiNotificationSent", "Employee", me.Id, $"{ok.Count} people (live call): {title}");
        await db.SaveChangesAsync(ct);
        return new JsonObject { ["sent"] = ok.Count };
    }

    static Task SendJson(WebSocket ws, JsonNode j, CancellationToken ct) => ws.SendAsync(Encoding.UTF8.GetBytes(j.ToJsonString()), WebSocketMessageType.Text, true, ct);

    /// <summary>One whole message as text (Gemini sends its JSON as binary frames too); null when the socket closed.</summary>
    static async Task<string?> ReceiveText(WebSocket ws, CancellationToken ct, int max = 8 * 1024 * 1024)
    {
        var buf = new byte[64 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            var r = await ws.ReceiveAsync(buf, ct);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buf, 0, r.Count);
            if (ms.Length > max) return null;
            if (r.EndOfMessage) return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
        }
    }
}
