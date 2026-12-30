// One car list for the app, the portal and the server (v0.12, point 33): wwwroot/car_catalog.json, the same file the
// phone app carries. Each model has the maker's combined figure (L/100 km) and tank size; Tarahum's figure for a car is
// that figure × the UAE driving factor in the policy (point 32).
// (c) 2026 Faraz Moula. All rights reserved.
using System.Text.Json;

namespace FuelTrack.Server.Services;

public static class CarCatalog
{
    public record Model(string Make, string Name, double L100, double Tank);
    private static List<Model>? _list;
    private static readonly object Gate = new();

    private static string N(string? s) => (s ?? "").Trim().ToLowerInvariant().Replace("mercedes-benz", "mercedes").Replace("landcruiser", "land cruiser").Replace("-", " ");

    static double Num(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    public static List<Model> All(string webRoot)
    {
        lock (Gate)
        {
            if (_list is not null) return _list;
            var list = new List<Model>();
            var path = Path.Combine(webRoot, "car_catalog.json");
            if (File.Exists(path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                foreach (var make in doc.RootElement.EnumerateObject())
                    foreach (var m in make.Value.EnumerateArray())
                        list.Add(new Model(make.Name, m.GetProperty("model").GetString() ?? "", Num(m, "l100"), Num(m, "tank")));   // v0.17.55: electric cars have no figure (null) - this broke every car save
            }
            return _list = list;
        }
    }

    /// <summary>The maker's combined figure for a make and model (exact model name first, then the closest name). Null when unknown or electric.</summary>
    public static Model? Find(string webRoot, string? make, string? model)
    {
        var mk = N(make); var md = N(model);
        if (mk.Length == 0 || md.Length == 0) return null;
        var ofMake = All(webRoot).Where(m => N(m.Make) == mk || N(m.Make).StartsWith(mk) || mk.StartsWith(N(m.Make))).ToList();
        var hit = ofMake.FirstOrDefault(m => N(m.Name) == md)
                  ?? ofMake.Where(m => md.StartsWith(N(m.Name) + " ") || md.Contains(N(m.Name))).OrderByDescending(m => m.Name.Length).FirstOrDefault()
                  ?? ofMake.Where(m => N(m.Name).StartsWith(md)).OrderBy(m => m.Name.Length).FirstOrDefault();
        return hit is { L100: > 0 } ? hit : null;
    }
}
