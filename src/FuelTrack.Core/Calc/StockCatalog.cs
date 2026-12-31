// v0.17.71 (agreed with Faraz Moula, 31 Dec 2026): the donated stock is sorted by BMS section, every piece has a code,
// values follow a fair Tarahum price list for used donated items, and each piece has a short "fingerprint" of words
// (type, colour, material, brand, size) so a handover photo is compared with the 3 likeliest pieces only.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Text.RegularExpressions;
using FuelTrack.Core.Domain;

namespace FuelTrack.Core.Calc;

public static class StockCatalog
{
    // ------------------------------------------------------------------ sections (the three BMS sections)
    static readonly string[] ClothingWords =
    {
        "cloth", "shirt", "t-shirt", "tshirt", "blouse", "dress", "abaya", "kandura", "kandoora", "thobe", "jalabiya", "jacket", "coat", "hoodie", "sweater", "cardigan",
        "jumper", "trouser", "pant", "jeans", "skirt", "shorts", "legging", "pyjama", "pajama", "nightwear", "uniform", "suit", "blazer", "vest", "romper", "bodysuit",
        "onesie", "sock", "underwear", "flat", "pump", "loafer", "trainer", "slide", "clog", "moccasin", "espadrille", "mule", "flip flop", "flip-flop", "crocs", "oxford", "brogue", "wedge", "stiletto", "scarf", "shawl", "hijab", "sheila", "cap", "hat", "glove", "shoe", "sneaker", "sandal", "slipper", "boot", "heel", "footwear",
        "bag", "handbag", "backpack", "school bag", "wallet", "purse", "belt", "accessor", "accessories", "jewel", "jewellery", "jewelry", "necklace", "bracelet", "ring", "earring", "watch", "sunglass",
        "perfume", "cosmetic", "textile", "fabric", "towel", "bedding", "bed sheet", "bedsheet", "sheet set", "duvet", "blanket", "quilt", "pillow", "cushion cover",
        "linen", "curtain", "stationer", "notebook", "pen", "pencil", "book", "school", "toy", "doll", "game", "puzzle", "lego", "teddy", "plush", "fidget", "ball",
        "baby clothes", "garment", "wear",
    };
    static readonly string[] FoodWords =
    {
        "food", "rice", "flour", "sugar", "oil", "date", "dates", "tea", "coffee", "milk", "juice", "water bottle", "can ", "canned", "tin ", "pasta", "noodle", "lentil",
        "bean", "chickpea", "salt", "spice", "biscuit", "cereal", "grocery", "groceries", "ration", "meat", "chicken", "fish", "egg", "bread", "honey", "jam", "ghee", "food box",
    };
    // words that look like clothing words but are furniture/home items
    static readonly string[] FurnitureFirst = { "clothes rack", "clothing rack", "garment rack", "coat rack", "coat stand", "clothes stand", "clothes hanger stand", "flat pack", "flat-pack", "water pump", "air pump", "breast pump", "flat screen", "coffee table", "tea table", "coffee machine", "rice cooker", "water dispenser", "oil heater", "wardrobe", "shoe rack", "shoe cabinet", "bag rack", "book shelf", "bookshelf", "bookcase", "toy box", "game table", "baby cot", "crib", "bassinet", "cradle", "stroller", "pram", "high chair", "car seat", "mattress", "bed frame", "bunk" };

    static readonly string[] FurnitureWords =
    {
        "sofa", "couch", "settee", "armchair", "recliner", "chair", "stool", "bench", "bed", "table", "desk", "cabinet", "cupboard", "drawer", "dresser", "shelf", "shelves",
        "rack", "wardrobe", "closet", "sideboard", "console", "mirror", "lamp", "light", "carpet", "rug", "fridge", "refrigerator", "freezer", "washing", "dryer", "oven", "cooker",
        "stove", "microwave", "dishwasher", "air condition", "heater", "fan", "vacuum", "kettle", "toaster", "blender", "mixer", "tv", "television", "monitor", "laptop", "computer",
        "printer", "phone", "tablet", "speaker", "bicycle", "scooter", "dispenser", "iron", "kitchen", "cookware", "plate", "cutlery", "utensil", "pot", "teapot", "pan", "juicer", "majlis", "set of drawers",
    };
    static readonly string[] Materials = { "fabric", "textile", "wear", "linen", "cloth" };   // a description saying "grey fabric" is not clothing
    static bool Has(string text, IEnumerable<string> words) => words.Any(w => System.Text.RegularExpressions.Regex.IsMatch(text, @"(^|[^a-z])" + System.Text.RegularExpressions.Regex.Escape(w.Trim()) + @"(s|es|ies|y|ing|ery)?([^a-z]|$)"));

    /// <summary>clothing | furniture | food - the BMS section a piece is handed out from. The item name decides; the description only when the name says nothing.</summary>
    public static string Section(string? category, string? description = null)
    {
        var c = (category ?? "").ToLowerInvariant();
        var first = true;
        foreach (var text in new[] { c, (description ?? "").ToLowerInvariant() })
        {
            if (text.Length == 0) { first = false; continue; }
            if (Has(text, FurnitureFirst)) return "furniture";
            if (Has(text, FoodWords)) return "food";
            if (Has(text, first ? ClothingWords : ClothingWords.Except(Materials))) return "clothing";
            first = false;
            if (Has(text, FurnitureWords)) return "furniture";
        }
        return "furniture";   // furniture, electronics, appliances and home items
    }

    /// <summary>A packed box / bag / bundle of clothing (its contents cannot be seen) - garments handed out are taken from it.</summary>
    public static bool PackedClothing(string? category, string? description, string? unit)
    {
        if (Section(category, description) != "clothing") return false;
        var all = $"{category} {description} {unit}".ToLowerInvariant();
        return Regex.IsMatch(all, @"\b(box|boxes|bag|bags|bundle|bundles|assorted|mixed|carton|cartons|lot|sack|bale|pile|set of clothes|clothes)\b");
    }

    // ------------------------------------------------------------------ codes
    public static string SectionCode(string section) => section switch { "clothing" => "CLO", "food" => "FOD", _ => "FUR" };
    public static string TypeCode(string? category)
    {
        var letters = new string((category ?? "").ToUpperInvariant().Where(ch => ch is >= 'A' and <= 'Z').ToArray());
        return (letters + "XXX")[..3];
    }
    public static string Code(string? category, string? description, long n) => $"{SectionCode(Section(category, description))}-{TypeCode(category)}-{n:D5}";

    // ------------------------------------------------------------------ fingerprint (words that describe the piece)
    static readonly HashSet<string> Stop = new(StringComparer.OrdinalIgnoreCase) { "the", "and", "with", "for", "set", "piece", "pieces", "item", "items", "closest", "match", "assorted", "unknown", "a", "an", "of", "in", "on", "used", "good", "new", "excellent" };
    static readonly HashSet<string> Colours = new(StringComparer.OrdinalIgnoreCase) { "white", "black", "grey", "gray", "silver", "brown", "beige", "cream", "ivory", "red", "pink", "purple", "blue", "navy", "green", "yellow", "orange", "gold", "wood", "wooden", "oak", "walnut", "glass", "metal", "steel", "plastic", "leather", "fabric", "velvet", "rattan", "marble" };
    public static string Stem(string w) => w.Length > 4 && w.EndsWith("es") ? w[..^2] : w.Length > 3 && w.EndsWith('s') ? w[..^1] : w;
    public static HashSet<string> Words(string? s) => Regex.Split((s ?? "").ToLowerInvariant(), "[^a-z0-9]+").Where(w => w.Length > 1 && !Stop.Contains(w)).Select(Stem).ToHashSet();
    public static string Fingerprint(FleetItem i) => string.Join(' ', Words($"{i.Category} {i.Description} {i.Brand} {i.Size}"));

    /// <summary>How alike two pieces are by their words: the type counts most, then colour/material, then the rest.</summary>
    public static double Score(string? catA, string? textA, string? catB, string? textB)
    {
        var ta = Words(catA); var tb = Words(catB);
        var a = Words($"{catA} {textA}"); var b = Words($"{catB} {textB}");
        if (a.Count == 0 || b.Count == 0) return 0;
        double s = 0;
        if (ta.Overlaps(tb) || ta.Overlaps(b) || tb.Overlaps(a)) s += 5;
        foreach (var w in a.Intersect(b)) s += Colours.Contains(w) ? 2 : 1;
        return s;
    }

    // ------------------------------------------------------------------ fair price list (AED, ONE used donated piece in Good condition)
    // (typical, maximum). Other conditions: New ×1.5, Excellent ×1.25, Fair ×0.6 - never above the maximum for that condition.
    static readonly (string[] Words, decimal Typical, decimal Max)[] Prices =
    {
        (new[] { "bag of clothes", "bags of clothes", "box of clothes", "clothes bag", "clothes box", "bundle of clothes", "assorted clothes", "mixed clothes" }, 80, 150),
        (new[] { "box of toys", "toys box", "bag of toys", "assorted toys" }, 50, 100),
        (new[] { "box of shoes", "bag of shoes", "assorted shoes" }, 60, 120),
        (new[] { "bedding set", "bed sheet", "bedsheet", "sheet set", "bed linen", "bed cover", "bedspread" }, 25, 50),
        (new[] { "bedside", "nightstand" }, 30, 60),
        (new[] { "sofa set", "living room set", "majlis" }, 400, 700),
        (new[] { "corner sofa", "l-shape", "sectional" }, 300, 500),
        (new[] { "sofa", "couch", "settee", "loveseat" }, 180, 350),
        (new[] { "armchair", "recliner", "accent chair" }, 80, 150),
        (new[] { "chaise", "daybed" }, 120, 220),
        (new[] { "bedroom set" }, 500, 900),
        (new[] { "bunk" }, 200, 350),
        (new[] { "bed set", "bed frame", "bed" }, 120, 250),
        (new[] { "mattress" }, 70, 150),
        (new[] { "baby cot", "crib", "bassinet", "cradle" }, 80, 160),
        (new[] { "stroller", "pram" }, 60, 120),
        (new[] { "high chair", "car seat" }, 40, 80),
        (new[] { "wardrobe", "closet" }, 180, 350),
        (new[] { "dining set" }, 250, 450),
        (new[] { "dining table" }, 120, 250),
        (new[] { "tv unit", "tv stand", "tv cabinet", "entertainment" }, 120, 250),
        (new[] { "display cabinet", "showcase", "china cabinet" }, 120, 250),
        (new[] { "cupboard", "cabinet", "sideboard", "buffet" }, 100, 220),
        (new[] { "dresser", "chest of drawers", "drawer" }, 80, 180),
        (new[] { "storage drawer", "plastic drawer" }, 20, 40),
        (new[] { "desk", "study table", "office table" }, 80, 180),
        (new[] { "office chair", "gaming chair" }, 40, 90),
        (new[] { "coffee table", "center table", "centre table" }, 50, 120),
        (new[] { "console table" }, 50, 120),
        (new[] { "side table set", "nesting table" }, 50, 100),
        (new[] { "side table", "end table", "nightstand", "bedside" }, 30, 60),
        (new[] { "table" }, 50, 120),
        (new[] { "chair", "stool", "bench" }, 20, 45),
        (new[] { "bookshelf", "bookcase", "shelf", "shelves", "rack" }, 40, 90),
        (new[] { "shoe rack", "shoe cabinet" }, 25, 60),
        (new[] { "mirror" }, 30, 70),
        (new[] { "carpet", "rug" }, 40, 100),
        (new[] { "curtain" }, 15, 35),
        (new[] { "lamp", "light" }, 20, 45),
        (new[] { "storage box", "storage tub", "plastic box", "basket", "container" }, 5, 15),
        (new[] { "refrigerator", "fridge", "freezer" }, 300, 600),
        (new[] { "washing machine", "washer", "dryer" }, 300, 550),
        (new[] { "dishwasher" }, 200, 400),
        (new[] { "air condition", "a/c", " ac " }, 250, 500),
        (new[] { "cooker", "oven", "stove", "gas" }, 150, 350),
        (new[] { "microwave" }, 60, 120),
        (new[] { "water dispenser", "water cooler" }, 60, 120),
        (new[] { "vacuum" }, 50, 120),
        (new[] { "fan" }, 25, 60),
        (new[] { "heater" }, 25, 60),
        (new[] { "iron" }, 15, 35),
        (new[] { "kettle", "toaster", "blender", "mixer", "juicer", "rice cooker", "coffee machine" }, 15, 40),
        (new[] { "laptop" }, 300, 600),
        (new[] { "computer", "desktop", "pc" }, 200, 400),
        (new[] { "monitor" }, 80, 160),
        (new[] { "printer" }, 50, 120),
        (new[] { "tablet", "ipad" }, 120, 250),
        (new[] { "phone", "mobile" }, 100, 250),
        (new[] { "tv", "television" }, 200, 450),
        (new[] { "bicycle", "bike", "scooter" }, 80, 180),
        (new[] { "food box", "ration box", "food basket" }, 100, 200),
        (new[] { "rice" }, 40, 80),
        (new[] { "flour", "sugar", "oil", "dates", "lentil", "pasta", "tea", "coffee", "milk", "juice", "canned", "biscuit", "cereal", "grocer", "food" }, 10, 30),
        (new[] { "kitchen set", "cookware", "pots", "pans", "dinner set", "plates", "cutlery", "utensil" }, 20, 60),
        (new[] { "bedding set", "sheet set", "duvet", "comforter", "quilt" }, 25, 50),
        (new[] { "blanket" }, 15, 30),
        (new[] { "pillow", "cushion" }, 5, 15),
        (new[] { "towel" }, 3, 8),
        (new[] { "abaya", "kandura", "kandoora", "thobe", "jalabiya" }, 20, 40),
        (new[] { "jacket", "coat", "blazer", "suit" }, 20, 40),
        (new[] { "dress" }, 15, 35),
        (new[] { "baby" }, 5, 12),
        (new[] { "shoe", "sneaker", "sandal", "slipper", "boot", "heel", "footwear", "flat", "pump", "loafer", "trainer", "slide", "clog", "moccasin", "espadrille", "mule", "flip flop", "crocs", "wedge" }, 15, 35),
        (new[] { "handbag", "school bag", "backpack", "bag" }, 15, 35),
        (new[] { "shirt", "t-shirt", "blouse", "trouser", "pant", "jeans", "skirt", "sweater", "hoodie", "cardigan", "jumper", "shorts", "legging", "pyjama", "uniform", "scarf", "shawl", "hijab", "cap", "hat" }, 8, 20),
        (new[] { "clothes", "clothing", "garment", "textile", "wear" }, 8, 20),
        (new[] { "toy", "doll", "game", "puzzle", "lego", "teddy", "plush", "fidget", "ball" }, 10, 40),
        (new[] { "book" }, 3, 10),
        (new[] { "stationer", "notebook", "pen", "pencil" }, 3, 10),
        (new[] { "watch", "jewel", "necklace", "bracelet", "earring", "accessor", "perfume", "sunglass" }, 15, 40),
    };

    public static decimal ConditionFactor(ItemCondition c) => c switch { ItemCondition.New => 1.5m, ItemCondition.Excellent => 1.25m, ItemCondition.Fair => 0.6m, ItemCondition.Rejected => 0m, _ => 1m };

    /// <summary>The price-list entry for a piece, or null when the list has none.</summary>
    public static (decimal Typical, decimal Max)? Entry(string? category, string? description)
    {
        var c = (category ?? "").ToLowerInvariant();
        foreach (var p in Prices) if (Has(c, p.Words)) return (p.Typical, p.Max);
        var all = $"{category} {description}".ToLowerInvariant();
        foreach (var p in Prices) if (Has(all, p.Words)) return (p.Typical, p.Max);
        return null;
    }

    /// <summary>A fair value for ONE used donated piece: the AI's low price (or the typical price), never above the list's maximum for its condition.
    /// Bundles and packed boxes keep their own value (they hold several pieces).</summary>
    public static decimal? FairUnit(string? category, string? description, ItemCondition condition, decimal? aiLow, string? unit = null)
    {
        if (condition == ItemCondition.Rejected) return 0;
        var all = $"{category} {description} {unit}".ToLowerInvariant();
        var multi = Regex.IsMatch(all, @"\b(box|boxes|bundle|bundles|assorted|carton|cartons|lot|sack|bale)\b");
        var e = Entry(category, description);
        if (e is null)
        {
            if (aiLow is null) return null;
            var cap = Section(category, description) == "clothing" ? 40m : 150m;   // nothing unknown above this without a list entry
            return Math.Min(aiLow.Value, multi ? cap * 3 : cap);
        }
        var f = ConditionFactor(condition);
        var max = Math.Round(e.Value.Max * f);
        var typical = Math.Round(e.Value.Typical * f);
        if (multi) max *= 4;   // a box or bundle holds several pieces
        return Math.Min(aiLow ?? typical, max);
    }
}
