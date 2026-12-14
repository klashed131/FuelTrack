// Reads the version details from an iPhone app file (.ipa) so the AltStore update list fills itself.
// (c) 2026 Faraz Moula. All rights reserved.
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace FuelTrack.Server.Services;

public record IpaDetails(string Version, string Build, string BundleId, string? MinOs, Dictionary<string, string> Privacy);

public static class IpaInfo
{
    /// <summary>Returns null when the file is not an iPhone app.</summary>
    public static IpaDetails? Read(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.Entries.FirstOrDefault(e => Regex.IsMatch(e.FullName, @"^Payload/[^/]+\.app/Info\.plist$"));
            if (entry is null) return null;
            using var ms = new MemoryStream();
            using (var s = entry.Open()) s.CopyTo(ms);
            var dict = Parse(ms.ToArray());
            if (dict is null) return null;
            string? S(string k) => dict.TryGetValue(k, out var v) ? v as string : null;
            var privacy = dict.Where(kv => kv.Key.StartsWith("NS") && kv.Key.EndsWith("UsageDescription") && kv.Value is string)
                .ToDictionary(kv => kv.Key, kv => (string)kv.Value!);
            var version = S("CFBundleShortVersionString");
            var bundle = S("CFBundleIdentifier");
            if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(bundle)) return null;
            return new IpaDetails(version, S("CFBundleVersion") ?? "1", bundle, S("MinimumOSVersion"), privacy);
        }
        catch { return null; }
    }

    /// <summary>Top-level dictionary of a binary or XML property list.</summary>
    public static Dictionary<string, object?>? Parse(byte[] b)
    {
        if (b.Length > 40 && Encoding.ASCII.GetString(b, 0, 8) == "bplist00") return new Bplist(b).Top();
        var xml = Encoding.UTF8.GetString(b);
        if (!xml.Contains("<plist")) return null;
        var d = new Dictionary<string, object?>();
        foreach (Match m in Regex.Matches(xml, @"<key>([^<]+)</key>\s*<string>([^<]*)</string>"))
            d[m.Groups[1].Value] = System.Net.WebUtility.HtmlDecode(m.Groups[2].Value);
        return d;
    }

    private sealed class Bplist(byte[] b)
    {
        private readonly int _offSize = b[^26], _refSize = b[^25];
        private readonly long _count = Be(b, b.Length - 24, 8), _top = Be(b, b.Length - 16, 8), _table = Be(b, b.Length - 8, 8);

        private static long Be(byte[] b, long at, int n)
        {
            long v = 0;
            for (var i = 0; i < n; i++) v = (v << 8) | b[at + i];
            return v;
        }

        public Dictionary<string, object?>? Top() => Obj(_top, 0) as Dictionary<string, object?>;

        private object? Obj(long index, int depth)
        {
            if (depth > 16 || index < 0 || index >= _count) return null;
            var p = Be(b, _table + index * _offSize, _offSize);
            int marker = b[p], hi = marker >> 4, lo = marker & 0xF;
            long len = lo, start = p + 1;
            if (lo == 0xF && hi is 0x4 or 0x5 or 0x6 or 0xA or 0xD)
            {
                var n = 1 << (b[p + 1] & 0xF);
                len = Be(b, p + 2, n);
                start = p + 2 + n;
            }
            switch (hi)
            {
                case 0x0: return lo == 0x9 ? true : lo == 0x8 ? false : null;
                case 0x1: return Be(b, p + 1, 1 << lo);
                case 0x5: return Encoding.ASCII.GetString(b, (int)start, (int)len);
                case 0x6: return Encoding.BigEndianUnicode.GetString(b, (int)start, (int)len * 2);
                case 0xA:
                {
                    var list = new List<object?>();
                    for (var i = 0; i < len; i++) list.Add(Obj(Be(b, start + i * _refSize, _refSize), depth + 1));
                    return list;
                }
                case 0xD:
                {
                    var d = new Dictionary<string, object?>();
                    for (var i = 0; i < len; i++)
                    {
                        var key = Obj(Be(b, start + i * _refSize, _refSize), depth + 1) as string;
                        if (key is null) continue;
                        d[key] = Obj(Be(b, start + (len + i) * _refSize, _refSize), depth + 1);
                    }
                    return d;
                }
                default: return null;
            }
        }
    }
}
