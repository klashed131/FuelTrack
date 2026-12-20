// v0.13.20 (20 Dec 2026): live camera v4, agreed with Faraz Moula.
// Keeps one open Gemini Live session (Google's streaming model for cameras, gemini-robotics-er-2-streaming-preview, free
// tier) per person using the live camera. Each camera frame goes into the already-open session, so no new connection,
// no setup and no long prompt per reading: the answer comes back sooner and the item borders are more exact.
// If Google refuses the streaming model (limit, key restriction, not available), the camera falls back by itself to the
// normal one-request reading (Gemini Flash) and tries streaming again 15 minutes later.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace FuelTrack.Server.Services;

public sealed class GeminiLiveStream(ILogger<GeminiLiveStream> log)
{
    public const string Model = "gemini-robotics-er-2-streaming-preview";
    private const string Url = "wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent?key=";

    private sealed class Session
    {
        public ClientWebSocket? Ws;
        public string Key = "";
        public int Turns;
        public DateTime Opened, LastUsed;
        public readonly SemaphoreSlim Gate = new(1, 1);
    }

    private readonly ConcurrentDictionary<Guid, Session> sessions = new();
    private DateTime offUntil = DateTime.MinValue;
    private int thinkingChoice;          // which thinking setting Google accepted (0 = none sent works best, see Setups)
    public string? LastError { get; private set; }
    public bool Available => DateTime.UtcNow >= offUntil;

    /// <summary>Sends one camera frame with the instruction and returns the model's text answer, or null (then the caller
    /// uses the normal reading).</summary>
    public async Task<string?> AskAsync(Guid user, string key, string system, string prompt, byte[] jpeg, CancellationToken ct)
    {
        if (!Available) return null;
        Cleanup();
        var s = sessions.GetOrAdd(user, _ => new Session());
        if (!await s.Gate.WaitAsync(TimeSpan.FromSeconds(4), ct)) return null;
        try
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                // a fresh session now and then: every frame stays in the session's memory, which slows it down over time
                if (s.Ws is null || s.Ws.State != WebSocketState.Open || s.Key != key || s.Turns >= 12 || DateTime.UtcNow - s.Opened > TimeSpan.FromMinutes(4))
                {
                    Close(s);
                    if (!await OpenAsync(s, key, system, ct)) { Off(); return null; }
                }
                try
                {
                    var text = await TurnAsync(s, prompt, jpeg, ct);
                    if (text is not null) { s.Turns++; s.LastUsed = DateTime.UtcNow; return text; }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception e) { LastError = e.Message; log.LogInformation("Gemini live session dropped: {Err}", e.Message); }
                Close(s);   // try once more on a new session
            }
            return null;
        }
        finally { s.Gate.Release(); }
    }

    private void Off()
    {
        offUntil = DateTime.UtcNow.AddMinutes(15);
        log.LogWarning("Gemini streaming camera model not available ({Err}); using the normal reading for 15 minutes", LastError);
    }

    // thinking off is fastest; Google decides which form the model takes, so the forms are tried in turn
    private static readonly string?[] Setups = ["{\"thinkingBudget\":0}", "{\"thinkingLevel\":\"low\"}", null];

    private async Task<bool> OpenAsync(Session s, string key, string system, CancellationToken ct)
    {
        for (var i = 0; i < Setups.Length; i++)
        {
            var choice = (thinkingChoice + i) % Setups.Length;
            var ws = new ClientWebSocket();
            ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(6));
                await ws.ConnectAsync(new Uri(Url + Uri.EscapeDataString(key)), cts.Token);
                var think = Setups[choice] is { } t ? $",\"thinkingConfig\":{t}" : "";
                var setup = "{\"setup\":{\"model\":\"models/" + Model + "\",\"generationConfig\":{\"responseModalities\":[\"TEXT\"],\"temperature\":0.2" + think
                    + "},\"systemInstruction\":{\"parts\":[{\"text\":" + JsonSerializer.Serialize(system) + "}]}}}";
                await SendAsync(ws, setup, cts.Token);
                while (true)
                {
                    var msg = await ReceiveAsync(ws, cts.Token);
                    if (msg is null) { LastError = ws.CloseStatusDescription ?? "Google closed the session"; break; }
                    using var doc = JsonDocument.Parse(msg);
                    if (doc.RootElement.TryGetProperty("setupComplete", out _))
                    {
                        thinkingChoice = choice;
                        s.Ws = ws; s.Key = key; s.Turns = 0; s.Opened = s.LastUsed = DateTime.UtcNow;
                        return true;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { ws.Dispose(); throw; }
            catch (Exception e) { LastError = e.Message; }
            ws.Dispose();
            // the key itself is refused, or the model is not offered: no point trying the other settings
            if (LastError is { } err && (err.Contains("API key", StringComparison.OrdinalIgnoreCase) || err.Contains("not found", StringComparison.OrdinalIgnoreCase)
                || err.Contains("quota", StringComparison.OrdinalIgnoreCase) || err.Contains("permission", StringComparison.OrdinalIgnoreCase))) break;
        }
        return false;
    }

    private async Task<string?> TurnAsync(Session s, string prompt, byte[] jpeg, CancellationToken ct)
    {
        var ws = s.Ws!;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(8));
        var turn = "{\"clientContent\":{\"turns\":[{\"role\":\"user\",\"parts\":[{\"inlineData\":{\"mimeType\":\"image/jpeg\",\"data\":\""
            + Convert.ToBase64String(jpeg) + "\"}},{\"text\":" + JsonSerializer.Serialize(prompt) + "}]}],\"turnComplete\":true}}";
        await SendAsync(ws, turn, cts.Token);
        var sb = new StringBuilder();
        while (true)
        {
            var msg = await ReceiveAsync(ws, cts.Token);
            if (msg is null) { LastError = ws.CloseStatusDescription ?? "Google closed the session"; return null; }
            using var doc = JsonDocument.Parse(msg);
            var root = doc.RootElement;
            if (root.TryGetProperty("goAway", out _)) s.Turns = 99;   // Google asks to reconnect: next frame opens a new session
            if (!root.TryGetProperty("serverContent", out var sc)) continue;
            if (sc.TryGetProperty("modelTurn", out var mt) && mt.TryGetProperty("parts", out var parts))
                foreach (var p in parts.EnumerateArray())
                    if (p.TryGetProperty("text", out var tx) && !(p.TryGetProperty("thought", out var th) && th.ValueKind == JsonValueKind.True))
                        sb.Append(tx.GetString());
            if (sc.TryGetProperty("turnComplete", out var done) && done.ValueKind == JsonValueKind.True) break;
            if (sc.TryGetProperty("interrupted", out var intr) && intr.ValueKind == JsonValueKind.True) return null;
        }
        return sb.Length > 0 ? sb.ToString() : null;
    }

    private static Task SendAsync(ClientWebSocket ws, string json, CancellationToken ct) =>
        ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct);

    /// <summary>One whole message from Google (text or binary frames both carry JSON), or null when the session closed.</summary>
    private static async Task<string?> ReceiveAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buf = new byte[64 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            var r = await ws.ReceiveAsync(buf, ct);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buf, 0, r.Count);
            if (r.EndOfMessage) return Encoding.UTF8.GetString(ms.ToArray());
        }
    }

    private static void Close(Session s)
    {
        var ws = s.Ws;
        s.Ws = null;
        if (ws is null) return;
        try { if (ws.State == WebSocketState.Open) _ = ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None); } catch { }
        _ = Task.Delay(2000).ContinueWith(_ => ws.Dispose());
    }

    /// <summary>Sessions of people who closed the camera are ended after a minute.</summary>
    private void Cleanup()
    {
        foreach (var (k, s) in sessions)
            if (s.Ws is not null && DateTime.UtcNow - s.LastUsed > TimeSpan.FromSeconds(60) && s.Gate.Wait(0))
            {
                try { Close(s); } finally { s.Gate.Release(); }
            }
    }
}
