// v0.14.0 (24 Dec 2026): staff fuel statement + Help (FAQs and "Ask Tarahum AI").
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Server.Auth;
using FuelTrack.Server.Data;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Authorize]
[Route("api")]
public class FuelStatementController(AppDbContext db, FuelStatementService statements, AccessService access, AiService ai) : ControllerBase
{
    /// <summary>My fuel statement (app and staff portal).</summary>
    [HttpGet("fuel/statement")]
    public async Task<IActionResult> Mine([FromQuery] string? month, CancellationToken ct) => Ok(Dto(await statements.MonthAsync(User.UserId(), month, ct)));

    /// <summary>A staff member's statement (managers, procurement, admin).</summary>
    [HttpGet("fuel/statement/{employeeId:guid}")]
    public async Task<IActionResult> Of(Guid employeeId, [FromQuery] string? month, CancellationToken ct)
    {
        if (employeeId != User.UserId() && !await access.CanViewAsync(User, employeeId)) return Forbid();
        return Ok(Dto(await statements.MonthAsync(employeeId, month, ct)));
    }

    /// <summary>Everyone the user may see, one line each (portal list).</summary>
    [HttpGet("fuel/statements")]
    public async Task<IActionResult> All([FromQuery] string? month, CancellationToken ct)
    {
        var ids = await access.VisibleEmployeeIds(User).ToListAsync(ct);
        var people = await db.Employees.AsNoTracking().Where(e => ids.Contains(e.Id) && e.IsActive && db.Vehicles.Any(v => v.EmployeeId == e.Id && v.IsActive))
            .Select(e => new { e.Id, e.FullName, e.EmployeeNo, e.Department }).ToListAsync(ct);
        var rows = new List<object>();
        foreach (var p in people)
        {
            var st = await statements.MonthAsync(p.Id, month, ct);
            rows.Add(new { employeeId = p.Id, employee = p.FullName, p.EmployeeNo, p.Department, st.Plate, st.Result, st.BroughtLitres, st.CardAed, st.StartOdometerKm, st.LatestOdometerKm, st.WorkPending });
        }
        return Ok(rows);
    }

    private static object Dto(FuelStatementService.Statement s) => new
    {
        s.Result, s.Lines, s.Plate, s.VehicleId, s.RulesStartUtc, s.FromUtc, s.StartOdometerKm, s.LatestOdometerKm, s.LatestUtc,
        s.Month, s.BroughtLitres, s.CardAed, s.WorkPending, s.SentenceEn, s.SentenceAr,   // v0.17.4
    };

    // ------------------------------------------------------------------ Help
    [HttpGet("help/faq")]
    public IActionResult Faq([FromQuery] string? lang) => Ok(HelpGuide.Faq.Select(f => new
    {
        topic = lang == "ar" ? f.TopicAr : f.Topic, question = lang == "ar" ? f.QAr : f.Q, answer = lang == "ar" ? f.AAr : f.A,
    }));

    public record HelpAsk(string Question, string? History, string? Lang);

    /// <summary>"Ask Tarahum AI": answers from the guide and the staff member's own statement.</summary>
    [HttpPost("help/ask")]
    public async Task<IActionResult> Ask(HelpAsk r, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(r.Question) || r.Question.Length > 1000) return BadRequest(new { message = "Type a question (up to 1000 characters)." });
        var st = await statements.ForEmployeeAsync(User.UserId(), ct);
        var res = st.Result;
        var facts = res.Started
            ? $"Car {st.Plate}. Since {st.FromUtc?.AddHours(4):dd MMM yyyy}: odometer {st.StartOdometerKm:0} -> {st.LatestOdometerKm:0} km. " +
              $"Driven {res.DrivenKm:0} km, work {res.WorkKm:0} km, personal {res.PersonalKm:0} km. Car uses {res.LPer100Km:0.#} L/100 km ({res.RateSource}). " +
              $"Personal fuel {res.PersonalLitres:0.#} L. Own fuel bills {res.OwnLitres:0.#} L. Paid back {res.SettledLitres:0.#} L. " +
              $"Owes Tarahum {res.OwedLitres:0.#} L ({res.OwedAed:0.00} AED). Unused own fuel {res.CreditLitres:0.#} L. " +
              $"Card fuel {res.CardLitres:0.#} L. Fuel not explained by km: {res.UnexplainedLitres:0.#} L (tolerance {res.ToleranceLitres:0.#} L). Status: {res.Status}. " +
              $"Average card price {res.PricePerLitre:0.00} AED/L. Tank {res.TankLitres:0} L."
            : $"Statement not started yet (no odometer reading since the new rules began). Car {st.Plate ?? "none"}.";
        var history = (r.History ?? "");
        if (history.Length > 4000) history = history[^4000..];
        var a = await ai.HelpAsync(HelpGuide.Text, facts, r.Question.Trim(), history, r.Lang == "ar", ct);
        if (a is null) return Ok(new { answer = r.Lang == "ar" ? "تراحم AI غير متاح الآن. اطلع على الأسئلة الشائعة أو اسأل مديرك." : "Tarahum AI is not available right now. Please check the FAQs or ask your manager.", followUps = Array.Empty<string>() });
        return Ok(new { answer = a.Value.Answer, followUps = a.Value.FollowUps });
    }
}

/// <summary>The rules and how-tos staff can read (FAQs) and that Tarahum AI answers from.</summary>
public static class HelpGuide
{
    public record Item(string Topic, string TopicAr, string Q, string QAr, string A, string AAr);

    public static readonly Item[] Faq =
    {
        new("The fuel rule", "قاعدة الوقود",
            "What is the fuel rule in one line?", "ما هي قاعدة الوقود باختصار؟",
            "Tarahum pays for work km. You pay for personal km. Work driving must be recorded in the app as a work trip; every other km on your odometer counts as personal.",
            "تراحم تدفع كيلومترات العمل، وأنت تدفع الكيلومترات الشخصية. يجب تسجيل قيادة العمل في التطبيق كرحلة عمل، وكل كيلومتر آخر في عداد سيارتك يُحسب شخصياً."),
        new("The fuel rule", "قاعدة الوقود",
            "How is what I owe worked out?", "كيف يُحسب المبلغ المستحق علي؟",
            "Odometer km − recorded work km = personal km. Personal km × your car's consumption (litres per 100 km) = personal fuel. Minus your own fuel bills and anything already paid back = what you owe Tarahum, in litres and AED.",
            "كيلومترات العداد − كيلومترات العمل المسجلة = الكيلومترات الشخصية. الكيلومترات الشخصية × استهلاك سيارتك (لتر لكل 100 كم) = الوقود الشخصي. ناقص فواتير وقودك الخاص وما تم سداده = ما تدين به لتراحم باللتر والدرهم."),
        new("The fuel rule", "قاعدة الوقود",
            "Example?", "مثال؟",
            "Odometer 1,000 at a fill and 1,500 at the next: 500 km. You recorded 200 km of work trips, so 300 km are personal. Your car uses 10 L per 100 km, so personal fuel is 30 L. You filled 10 L of your own fuel, so you owe 20 L (about 63 AED).",
            "العداد 1,000 عند التعبئة و1,500 عند التعبئة التالية: 500 كم. سجلت 200 كم رحلات عمل، إذن 300 كم شخصية. سيارتك تستهلك 10 لتر لكل 100 كم، فالوقود الشخصي 30 لتر. عبأت 10 لتر من حسابك، فتدين بـ 20 لتر (حوالي 63 درهم)."),
        new("Paying back", "السداد",
            "How do I pay back?", "كيف أسدد؟",
            "Two ways: it is taken off your next top-up (you choose this when you ask for the top-up), or you fill with your own fuel and upload the bill as 'paid from my own pocket'. Then your statement goes back to 'All settled'.",
            "بطريقتين: يُخصم من تعبئة بطاقتك القادمة (تختار ذلك عند طلب التعبئة)، أو تعبئ وقوداً من حسابك وترفع الفاتورة كـ'مدفوعة من جيبي'. بعدها يعود كشفك إلى 'تمت التسوية'."),
        new("Paying back", "السداد",
            "Do I have to upload my own fuel bills?", "هل يجب أن أرفع فواتير وقودي الخاص؟",
            "It is your choice, but only uploaded bills reduce what you owe. If you don't upload them, the full personal fuel counts against you.",
            "الخيار لك، لكن الفواتير المرفوعة فقط تقلل المستحق عليك. إن لم ترفعها، يُحسب كامل الوقود الشخصي عليك."),
        new("Trips", "الرحلات",
            "I forgot to record a work trip. What now?", "نسيت تسجيل رحلة عمل. ماذا أفعل؟",
            "Add it as a missed trip within 3 days, with evidence (for example a receipt, the donor or beneficiary visit, a message from your manager). Your manager approves it; then those km move from personal to work. After 3 days they stay personal.",
            "أضفها كرحلة فائتة خلال 3 أيام مع دليل (مثل إيصال، زيارة متبرع أو مستفيد، رسالة من مديرك). يوافق مديرك، فتنتقل الكيلومترات من شخصية إلى عمل. بعد 3 أيام تبقى شخصية."),
        new("Trips", "الرحلات",
            "Is my location tracked all the time?", "هل يتم تتبع موقعي طوال الوقت؟",
            "No. Your location is recorded only during a trip you start in the app. Outside trips nothing is recorded; the odometer simply counts those km as personal.",
            "لا. يُسجل موقعك فقط أثناء رحلة تبدأها في التطبيق. خارج الرحلات لا يُسجل شيء، والعداد يحسب تلك الكيلومترات شخصية."),
        new("Fuel bills", "فواتير الوقود",
            "What do I do at every fuel fill?", "ماذا أفعل عند كل تعبئة؟",
            "Take a photo of the receipt and of the odometer. Tarahum AI reads both. The odometer photo is what makes your statement correct.",
            "صوّر الإيصال والعداد. تراحم AI يقرأ الاثنين. صورة العداد هي ما يجعل كشفك صحيحاً."),
        new("Top-ups", "تعبئة البطاقة",
            "Why does my top-up ask for an explanation?", "لماذا يطلب طلب التعبئة تفسيراً؟",
            "When more fuel was bought than your km and one full tank can explain (beyond 3 L or 5%), the system can't see where it went. Explain and attach evidence; Tarahum AI checks it and recommends to your manager, who decides.",
            "عندما يكون الوقود المشترى أكثر مما تفسره كيلومتراتك وخزان واحد ممتلئ (بأكثر من 3 لتر أو 5%)، لا يعرف النظام أين ذهب. اكتب تفسيراً وأرفق دليلاً؛ يراجعه تراحم AI ويوصي لمديرك الذي يقرر."),
        new("Top-ups", "تعبئة البطاقة",
            "Who approves my top-up?", "من يوافق على طلب التعبئة؟",
            "Your direct manager. Above 100 AED, the procurement manager also approves. Then procurement loads your card.",
            "مديرك المباشر. فوق 100 درهم يوافق مدير المشتريات أيضاً. ثم تقوم المشتريات بتعبئة بطاقتك."),
        new("My statement", "كشفي",
            "Why is my car's consumption 'provisional'?", "لماذا استهلاك سيارتي 'مؤقت'؟",
            "Until there are enough fuel bills with odometer readings, the figure comes from your car model. It is replaced by your car's real figure automatically. If it looks wrong, tell your manager.",
            "حتى تتوفر فواتير كافية مع قراءات العداد، يأتي الرقم من طراز سيارتك. يُستبدل تلقائياً بالرقم الحقيقي لسيارتك. إن بدا خاطئاً أبلغ مديرك."),
        new("My statement", "كشفي",
            "When does my statement start?", "متى يبدأ كشفي؟",
            "From your first odometer photo after the new rules started (a trip or a fuel bill). Older months are not recalculated.",
            "من أول صورة عداد بعد بدء القواعد الجديدة (رحلة أو فاتورة وقود). الأشهر السابقة لا يُعاد حسابها."),
        // v0.17.14 (audit): newer parts of the system, so the Help page and Tarahum AI can explain them too
        new("My statement", "كشفي",
            "Why does my month start with litres 'brought from last month'?", "لماذا يبدأ شهري بلترات 'مرحّلة من الشهر الماضي'؟",
            "Each calendar month has its own statement. Whatever was still owed (or still in your favour) at the end of last month is carried into this month, so nothing is lost or counted twice.",
            "لكل شهر ميلادي كشفه الخاص. ما بقي مستحقاً عليك (أو لصالحك) في نهاية الشهر الماضي يُرحّل إلى هذا الشهر، فلا يضيع شيء ولا يُحسب مرتين."),
        new("Fleet drivers", "سائقو الأسطول",
            "How is a fleet driver's score made?", "كيف تُحسب درجة سائق الأسطول؟",
            "Out of 100: reaching donors on time 25, collecting from donors 25, safe driving 25 (speeding, harsh braking, sudden starts, engine left running), fuel use 10, no road fines 5, vehicle care 10 (no damage found to be his fault). A part with no data is left out and the rest re-weighted.",
            "من 100: الوصول للمتبرعين في الوقت 25، الاستلام من المتبرعين 25، القيادة الآمنة 25 (السرعة، الفرملة القوية، الانطلاق المفاجئ، ترك المحرك يعمل)، استهلاك الوقود 10، عدم وجود مخالفات 5، العناية بالمركبة 10 (عدم ثبوت ضرر بسببه). الجزء بلا بيانات يُستبعد ويُعاد توزيع الباقي."),
        new("Vehicle care", "العناية بالمركبات",
            "What is the weekly vehicle inspection?", "ما هو الفحص الأسبوعي للمركبة؟",
            "Every week two inspectors photograph the vehicle (front, back, left, right and inside the cabin), mark any dent or scratch on the 3D model, and both sign. New damage opens an investigation: who had the vehicle is checked, a supervisor or admin confirms, and a confirmed 'responsible' lowers that person's vehicle care score. The report PDF has the details, photos and Tarahum AI's summary.",
            "كل أسبوع يصوّر مفتشان المركبة (الأمام والخلف واليسار واليمين وداخل المقصورة)، ويحددان أي صدمة أو خدش على النموذج ثلاثي الأبعاد، ويوقّع الاثنان. الضرر الجديد يفتح تحقيقاً: يُراجع من كانت معه المركبة، ويؤكد المشرف أو المدير، وتأكيد 'مسؤول' يخفض درجة العناية بالمركبة لذلك الشخص. تقرير PDF فيه التفاصيل والصور وملخص تراحم AI."),
        new("Supervisors", "المشرفون",
            "What is on the supervisors' to-do list?", "ما الذي في قائمة مهام المشرفين؟",
            "For fleet vans and Tarahum cars: papers running out (registration, insurance, permits), oil change and service due (the km is read from the workshop bills), weekly inspection and checklist due, and checklist items still to fix. Also driving licences running out, the monthly ENOC statement (by the 5th), the weekly fines and Salik check (Wednesday) and planning tomorrow's donors (by 3 pm). Each item closes by itself when the upload or record is made; the admin is told when one is 3 days overdue, and a day that came with no donors planned is kept as Missed.",
            "لمركبات الأسطول وسيارات تراحم: الأوراق التي تقترب من الانتهاء (الملكية، التأمين، التصاريح)، تغيير الزيت والصيانة المستحقة (تُقرأ الكيلومترات من فواتير الورشة)، الفحص والقائمة الأسبوعية المستحقة، وبنود القائمة التي لم تُصلح بعد. وأيضاً رخص القيادة التي تقترب من الانتهاء، كشف إينوك الشهري (قبل يوم 5)، فحص المخالفات وسالك الأسبوعي (الأربعاء)، وتخطيط متبرعي الغد (قبل الساعة 3 عصراً). كل مهمة تُغلق تلقائياً عند الرفع أو التسجيل، ويُبلّغ المدير إذا تأخرت 3 أيام، واليوم الذي يأتي دون تخطيط يبقى كـ\"فائت\"."),
        new("Supervisors", "المشرفون",
            "How are road fines given to a driver?", "كيف تُنسب المخالفات المرورية إلى السائق؟",
            "Upload the fine; Tarahum AI reads the plate, date and time, and the system suggests who had the vehicle then (the working days for vans; who took the car in the app, or the person it is assigned to, for Tarahum cars). A supervisor confirms the driver. Only confirmed fines count in the driver's score.",
            "ارفع المخالفة؛ يقرأ تراحم AI اللوحة والتاريخ والوقت، ويقترح النظام السائق الذي كانت معه المركبة حينها (من أيام العمل). يؤكد المشرف السائق. المخالفات المؤكدة فقط تُحتسب في درجة السائق."),
    };

    public static readonly string Text = string.Join("\n", Faq.Select(f => $"[{f.Topic}] Q: {f.Q} A: {f.A}")) + """

        More: Staff use their own or Tarahum cars with a Tarahum ENOC fuel card. Trips are started and ended in the app with an
        odometer photo. Fuel bills are scanned in the app (receipt + odometer). Top-ups are requested in the app; the request
        shows the statement first. Tolerance for checks: 3 L or 5 % of the fuel needed, whichever is bigger. Tarahum AI only
        recommends; people decide. Fuel reimbursement claims (fuel paid personally for work) are a separate request in the app.
        """;
}
