// v0.20.0 (asked by Faraz Moula, 1 Jan 2027): Tarahum AI is exactly the same in Tarahum BMS and Tarahum Nexus as in Tarahum
// Logistics. The page around it tells it which screen is open and what the screen shows, so it can read the page and help
// the person do their work quickly. (c) 2027 Faraz Moula. All rights reserved.
using System.Text;
using System.Text.RegularExpressions;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Services;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

public partial class AssistantController
{
    /// <summary>BMS screens Tarahum AI can open (the page around the chat opens them).</summary>
    public static readonly string[] BmsScreens =
    {
        "bms-dashboard: Tarahum BMS overview (tokens, today, categories)", "bms-households: BMS beneficiaries (search, open a profile)",
        "bms-new: BMS register a beneficiary", "bms-distribution: BMS distribution desk (eligibility check with the AI camera, current form)",
        "bms-records: BMS distribution records", "bms-eligibilityChecks: BMS eligibility check records", "bms-reports: BMS reports and audit",
        "bms-completeness: BMS data completeness",
    };

    const string BmsGuide =
        "Tarahum BMS is Tarahum's beneficiary management system (beneficiaries and distribution of furniture, clothing and food). " +
        "Screens: Overview (today's tokens per section – furniture F-, clothing C-, food FD- – being served, next waiting, cancellations, totals); " +
        "Beneficiaries (search by name, file, phone or Emirates ID and open a profile); Register beneficiary; Distribution desk (staff: " +
        "eligibility check – the AI camera reads the Emirates ID, or search by Emirates ID or mobile – then the distribution form, items, " +
        "signature and finish); Distribution records; Eligibility check records; Reports & audit; Data completeness; Warehouse stock-in (warehouse staff). " +
        "Settings of BMS (items and form fields, devices, staff, import, archives, AI, rules) are in Tarahum Nexus → Settings, not in BMS. " +
        "Everyone signs in at Tarahum Nexus; passwords are changed in Nexus. Rules: explain steps exactly as the screen text shows them, " +
        "never invent a button or a field, and never promise to change a record yourself – tell the person which button to press. " +
        "Never repeat an Emirates ID number in full. Never mention which AI company or key is used unless the person is the super user.";

    const string NexusGuide =
        "Tarahum Nexus is the one sign-in for all Tarahum software: tiles open Tarahum Logistics and Tarahum BMS (Tarahum Studio is coming). " +
        "Settings (for people given the right) has every setting of both apps by topic: Health & backups, People & roles, Items & forms, Fleet & fuel, " +
        "Places & devices, Tarahum AI & links, Pilot mode, Data tools, General, and Access rights (who may open what). The 🔑 button changes the password.";

    static readonly Regex EidRx = new(@"\b784[-\s]?\d{4}[-\s]?\d{7}[-\s]?\d\b", RegexOptions.Compiled);

    /// <summary>Page context for a BMS or Nexus page: the guide, the person's BMS rights and what the screen shows now.</summary>
    async Task<string?> HostPageAsync(string page, string? record, CancellationToken ct)
    {
        var bms = page.StartsWith("bms", StringComparison.OrdinalIgnoreCase);
        var sb = new StringBuilder(bms ? $"The person is in Tarahum BMS on the screen \"{page[(page.IndexOf(':') + 1)..]}\". " + BmsGuide
                                       : $"The person is in Tarahum Nexus on \"{page}\". " + NexusGuide + " " + BmsGuide);
        try
        {
            var me = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
            var r = NexusAccess.Of(await NexusAccess.LoadAsync(db, ct), me);
            sb.Append(r.Bms == "none" ? " This person has no Tarahum BMS access." :
                $" In Tarahum BMS this person is '{r.Bms}' for the sections {string.Join(", ", r.Sections)}{(r.Warehouse ? " and does warehouse stock-in" : "")}. ");
        }
        catch { }
        if (record is not null && record.StartsWith("screen:", StringComparison.Ordinal))
        {
            var text = EidRx.Replace(record[7..], m => "784-****-*******-" + m.Value[^1]);
            if (text.Length > 7000) text = text[..7000] + " …";
            sb.Append("\nWhat the screen shows right now (read it to answer and to guide the person step by step):\n").Append(text);
        }
        return sb.ToString();
    }

    static List<string>? HostStarters(string p, bool ar)
    {
        if (p.StartsWith("nexus"))
            return p.Contains("settings")
                ? new() { ar ? "أين أجد هذا الإعداد؟" : "Where do I find this setting?", ar ? "اشرح هذه الصفحة" : "Explain this page" }
                : new() { ar ? "ماذا يمكنني أن أفعل في تراحم نكسس؟" : "What can I do in Tarahum Nexus?", ar ? "كيف أغيّر كلمة المرور؟" : "How do I change my password?" };
        if (!p.StartsWith("bms")) return null;
        var v = p[(p.IndexOf(':') + 1)..].Split('?', '&')[0];
        (string, string)[] L(params (string En, string Ar)[] x) => x;
        var q = v switch
        {
            "dashboard" => L(("Explain today's figures", "اشرح أرقام اليوم"), ("Which section is busiest now?", "أي قسم هو الأكثر ازدحاماً الآن؟")),
            "households" => L(("How do I find a beneficiary quickly?", "كيف أجد مستفيداً بسرعة؟"), ("What does this profile show?", "ماذا يعرض هذا الملف؟")),
            "new" => L(("Help me register this beneficiary", "ساعدني في تسجيل هذا المستفيد"), ("Which fields are still missing?", "ما الحقول الناقصة؟")),
            "distribution" or "mobile" or "form" or "eligibility" => L(("What is the next step?", "ما الخطوة التالية؟"), ("Is this beneficiary eligible, and why?", "هل هذا المستفيد مؤهل ولماذا؟")),
            "records" => L(("Summarise these distribution records", "لخّص سجلات التوزيع هذه"), ("How do I cancel or correct a distribution?", "كيف ألغي توزيعاً أو أصححه؟")),
            "eligibilityChecks" => L(("Why were these checks not eligible?", "لماذا لم تكن هذه الفحوصات مؤهلة؟"), ("Summarise today's checks", "لخّص فحوصات اليوم")),
            "reports" => L(("Explain this report", "اشرح هذا التقرير"), ("Which report do I need for the monthly summary?", "أي تقرير أحتاجه للملخص الشهري؟")),
            "completeness" => L(("What data is missing most?", "ما أكثر البيانات الناقصة؟"), ("How do I complete these records?", "كيف أكمل هذه السجلات؟")),
            _ => L(("Explain this page", "اشرح هذه الصفحة"), ("What should I do next?", "ماذا أفعل بعد ذلك؟")),
        };
        return q.Select(x => ar ? x.Item2 : x.Item1).ToList();
    }
}
