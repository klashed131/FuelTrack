using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace FuelTrack.Server.Services;

/// <summary>
/// Arabic versions of the messages the server writes (findings, notifications, top-up checks, summaries).
/// Used when the dashboard or app asks in Arabic (header "X-Lang: ar"). Names, numbers and notes typed by people stay as they are.
/// (c) 2026 Faraz Moula. All rights reserved.
/// </summary>
public static class ArabicText
{
    private static readonly Dictionary<string, string> Exact = new(StringComparer.Ordinal)
    {
        ["A fake-GPS (mock location) app was active during this trip, so the route cannot be trusted."] = "كان تطبيق موقع مزيّف يعمل أثناء هذه الرحلة، لذلك لا يمكن الاعتماد على المسار.",
        ["Above limits — explanation provided, please review."] = "فوق الحدود — تم تقديم توضيح، يرجى المراجعة.",
        ["Within limits."] = "ضمن الحدود.",
        ["New collection assigned"] = "تم إسناد جمع تبرع جديد", ["Collection changed"] = "تم تعديل جمع التبرع",
        ["Collection moved to another driver"] = "نُقل جمع التبرع إلى سائق آخر", ["Collection cancelled by the office"] = "ألغى المكتب جمع التبرع",
        ["New collections assigned"] = "تم إسناد تبرعات جديدة",
        ["Voice note saved, but Tarahum AI is not switched on yet: an admin adds the free Gemini key in the portal (Settings → Tarahum AI)."] =
            "تم حفظ الملاحظة الصوتية، لكن ذكاء تراحم الاصطناعي غير مفعّل بعد: يضيف المسؤول مفتاح Gemini المجاني في البوابة (الإعدادات ← ذكاء تراحم الاصطناعي).",
        ["Voice note saved. The text will appear shortly."] = "تم حفظ الملاحظة الصوتية. سيظهر النص قريباً.",
        ["Approved by your manager"] = "تم الاعتماد من مديرك",
        ["Account locked"] = "تم قفل الحساب",
        ["Missed trip to approve"] = "رحلة فائتة بانتظار الاعتماد", ["Missed trip approved"] = "تم اعتماد الرحلة الفائتة", ["Missed trip rejected"] = "تم رفض الرحلة الفائتة",
        ["Upload your car registration card (Mulkiya) before recording trips."] = "ارفع بطاقة تسجيل سيارتك (الملكية) قبل تسجيل الرحلات.",
        ["Please sign the staff agreement first."] = "يرجى توقيع اتفاقية الموظفين أولاً.",
        ["Choose one of your cars."] = "اختر إحدى سياراتك.", ["The end time must be after the start time."] = "يجب أن يكون وقت النهاية بعد وقت البداية.",
        ["The trip can't be in the future."] = "لا يمكن أن تكون الرحلة في المستقبل.", ["Enter where you went and the purpose of the trip."] = "أدخل وجهتك والغرض من الرحلة.",
        ["Say briefly why the trip wasn't recorded."] = "اذكر باختصار سبب عدم تسجيل الرحلة.", ["The odometer at the end must be higher than at the start."] = "يجب أن تكون قراءة العداد في النهاية أعلى من البداية.",
        ["Enter the distance in km (or the odometer at start and end)."] = "أدخل المسافة بالكيلومتر (أو قراءة العداد في البداية والنهاية).",
        ["That distance isn't possible in that time - check the km and the times."] = "هذه المسافة غير ممكنة في هذا الوقت — تحقق من الكيلومترات والأوقات.",
        ["You already have a trip at that time."] = "لديك رحلة أخرى في هذا الوقت.", ["You cannot approve your own trip."] = "لا يمكنك اعتماد رحلتك الخاصة.",
        ["Please give the reason for rejecting."] = "يرجى ذكر سبب الرفض.",
        ["Wrong username or password."] = "اسم المستخدم أو كلمة المرور غير صحيحة.",
        ["Daily backup failed"] = "فشل النسخ الاحتياطي اليومي",
        ["Data received"] = "تم استلام البيانات",
        ["Employee replied"] = "رد الموظف",
        ["Everything checked OK."] = "تم تدقيق كل شيء بنجاح.",
        ["Explanation needed"] = "مطلوب توضيح",
        ["More information needed"] = "مطلوب معلومات إضافية",
        ["Needs attention"] = "تحتاج متابعة",
        ["Review recommended"] = "يُنصح بالمراجعة",
        ["All clear"] = "لا ملاحظات",
        ["No activity"] = "لا نشاط",
        ["No direct manager set — sent straight to the procurement manager."] = "لا يوجد مدير مباشر — أُرسل مباشرة إلى مدير المشتريات.",
        ["Receipt details were corrected by hand (photo kept for checking)."] = "تم تصحيح بيانات الفاتورة يدوياً (الصورة محفوظة للتدقيق).",
        ["Same person as the direct manager - approved in one step."] = "نفس الشخص هو المدير المباشر — تم الاعتماد بخطوة واحدة.",
        ["The driver did not stop the trip; it was ended automatically after the idle alerts."] = "لم يُنهِ السائق الرحلة؛ أُنهيت تلقائياً بعد تنبيهات التوقف.",
        ["This receipt (same receipt number or same photo) was already submitted."] = "هذه الفاتورة (بنفس الرقم أو نفس الصورة) أُرسلت من قبل.",
        ["This request is not waiting for a decision."] = "هذا الطلب لا ينتظر قراراً.",
        ["Top-up approved"] = "تم اعتماد التعبئة",
        ["Top-up ready to process"] = "تعبئة جاهزة للتنفيذ",
        ["Top-up rejected"] = "تم رفض التعبئة",
        ["Top-up waiting for your approval"] = "طلب تعبئة بانتظار اعتمادك",
        ["Waiting for procurement to process."] = "بانتظار تنفيذ المشتريات.",
        ["Waiting for the employee's direct manager."] = "بانتظار المدير المباشر للموظف.",
        ["Waiting for the procurement manager."] = "بانتظار مدير المشتريات.",
        ["You cannot act on your own request."] = "لا يمكنك اتخاذ إجراء على طلبك.",
        ["Your top-up request is above the limits. Please add an explanation (and documents if you have them) so it can go to your manager."] = "طلب التعبئة فوق الحدود. يرجى إضافة توضيح (ومستندات إن وجدت) ليُرسل إلى مديرك.",
        ["An explanation was added to the top-up request. It is back with you."] = "تمت إضافة توضيح إلى طلب التعبئة، وقد عاد إليك.",
        ["Card loaded"] = "تمت تعبئة البطاقة",
        ["Receipt verified"] = "تم التحقق من الفاتورة",
        ["Receipt rejected"] = "تم رفض الفاتورة",
        ["Justification required before approval"] = "مطلوب توضيح قبل الاعتماد",
        ["Within limits — ready for approval"] = "ضمن الحدود — جاهز للاعتماد",
        ["Last top-up: none recorded"] = "آخر تعبئة: لا يوجد",
        ["Difference: cannot be calculated (no trip fuel expected)"] = "الفرق: لا يمكن حسابه (لا يوجد وقود متوقع للرحلات)",
        ["Fuel was bought but no trips were logged."] = "تم شراء وقود دون تسجيل رحلات.",
        ["No work trips were logged in this period."] = "لم تُسجّل رحلات عمل في هذه الفترة.",
        ["Procurement manager – not applicable (own request)"] = "مدير المشتريات – لا ينطبق (طلبه الشخصي)",
        ["The requester is the procurement manager, so the direct manager's approval is final."] = "مقدّم الطلب هو مدير المشتريات، لذلك تكون موافقة المدير المباشر نهائية.",
        ["Requested by the procurement manager - the direct manager's approval is final."] = "طلب من مدير المشتريات — اعتماد المدير المباشر نهائي.",
        ["please add more explanation or documents"] = "يرجى إضافة مزيد من التوضيح أو المستندات",
    };
    private static readonly (Regex re, string ar)[] Rules = new (string, string)[]
    {
        (@"^About (?<a>[\d.]+) L of card fuel \(≈ (?<b>\d+) AED\) seems to have been used for non-work driving \(estimate\)\.$", "يبدو أن نحو ${a} لتر من وقود البطاقة (≈ ${b} درهم) استُخدم في قيادة لغير العمل (تقديري)."),
        (@"^About (?<a>[\d.]+) L of card fuel \(≈ (?<b>\d+) AED\) since the last top-up seems to have been used for non-work driving \(estimate\)\.$", "يبدو أن نحو ${a} لتر من وقود البطاقة (≈ ${b} درهم) منذ آخر تعبئة استُخدم في قيادة لغير العمل (تقديري)."),
        (@"^About (?<a>[\d.]+) L of card fuel \(≈ (?<b>\d+) AED\) since the last top-up seems to have been used for non-work driving: the car holds (?<c>\d+) L and work trips used about (?<d>[\d.]+) L \(estimate\)\.$", "يبدو أن نحو ${a} لتر من وقود البطاقة (≈ ${b} درهم) منذ آخر تعبئة استُخدم في قيادة لغير العمل: سعة خزان السيارة ${c} لتر واستهلكت رحلات العمل نحو ${d} لتر (تقديري)."),
        (@"^Estimated Tarahum fuel in the car: (?<a>[\d.]+) L, enough for about (?<b>\d+) km of work driving \(a full (?<c>\d+) L tank covers about (?<d>\d+) km at (?<e>[\d.]+) L/100 km\)\.$", "الوقود التقديري لتراحم في السيارة: ${a} لتر، يكفي لنحو ${b} كم من قيادة العمل (الخزان الممتلئ ${c} لتر يكفي لنحو ${d} كم بمعدل ${e} لتر/100 كم)."),
        (@"^Added later without GPS \((?<a>[\d.]+) km\)\. Reason: (?<b>.*)\. Counts as work only after the manager approves it\.$", "أضيفت لاحقاً بدون GPS (${a} كم). السبب: ${b}. تُحتسب كعمل فقط بعد اعتماد المدير."),
        (@"^Added later without GPS\. Reason: (?<a>.*)\.$", "أضيفت لاحقاً بدون GPS. السبب: ${a}."),
        (@"^(?<a>.+) added a trip later: (?<b>.+), (?<c>[\d.]+) km on (?<d>.+)\. Please approve or reject it\.$", "أضاف ${a} رحلة لاحقاً: ${b}، ${c} كم بتاريخ ${d}. يرجى اعتمادها أو رفضها."),
        (@"^Your trip to (?<a>.+) \((?<b>[\d.]+) km\) was approved as a work trip\.$", "تم اعتماد رحلتك إلى ${a} (${b} كم) كرحلة عمل."),
        (@"^Your trip to (?<a>.+) was not approved: (?<b>.*)$", "لم تُعتمد رحلتك إلى ${a}: ${b}"),
        (@"^Missed trips can be added up to (?<a>\d+) days later\. Ask your manager about older trips\.$", "يمكن إضافة الرحلات الفائتة خلال ${a} أيام. اسأل مديرك عن الرحلات الأقدم."),
        (@"^Since the previous bill on (?<a>.+?): (?<b>\d+) km driven in (?<c>[\d.]+) days, (?<d>\d+) km logged as work trips, (?<e>[\d.]+) L/100 km \(normal for this car about (?<f>[\d.]+)\)\.$", "منذ الفاتورة السابقة بتاريخ ${a}: قُطعت ${b} كم خلال ${c} يوم، منها ${d} كم مسجلة كرحلات عمل، بمعدل ${e} لتر/100 كم (المعتاد لهذه السيارة نحو ${f})."),
        (@"^Since the previous bill on (?<a>.+?): (?<b>\d+) km driven in (?<c>[\d.]+) days, (?<d>\d+) km logged as work trips\.$", "منذ الفاتورة السابقة بتاريخ ${a}: قُطعت ${b} كم خلال ${c} يوم، منها ${d} كم مسجلة كرحلات عمل."),
        (@"^Odometer (?<a>\d+) km is lower than (?<b>\d+) km on the previous bill \((?<c>.+)\)\.$", "قراءة العداد ${a} كم أقل من ${b} كم في الفاتورة السابقة (${c})."),
        (@"^This fill works out at (?<a>[\d.]+) L/100 km over (?<b>\d+) km since the last full tank - normal for this car is about (?<c>[\d.]+)\.$", "هذه التعبئة تعادل ${a} لتر/100 كم على مدى ${b} كم منذ آخر تعبئة كاملة — المعتاد لهذه السيارة نحو ${c}."),
        (@"^The receipt is for vehicle (?<a>.+), but the bill was submitted for (?<b>.+)\.$", "الفاتورة للمركبة ${a}، لكنها قُدّمت للسيارة ${b}."),
        (@"^The receipt customer is ""(?<a>.+)"", not Tarahum Charity Foundation\.$", "العميل في الفاتورة هو \"${a}\" وليس مؤسسة تراحم الخيرية."),
        (@"^The receipt photo shows (?<a>[\d.]+) litres but (?<b>[\d.]+) litres were submitted\.$", "صورة الفاتورة تُظهر ${a} لتر بينما قُدّم ${b} لتر."),
        (@"^The receipt photo is dated (?<a>.+) but (?<b>.+) was submitted\.$", "تاريخ صورة الفاتورة ${a} بينما قُدّم ${b}."),
        (@"^Database backed up \((?<a>[\d.]+) MB\) to (?<b>.+?)\. Copied to (?<c>.+) \((?<d>\d+) new photo/document files?\)\.$", "تم النسخ الاحتياطي لقاعدة البيانات (${a} ميجابايت) إلى ${b}. ونُسخت إلى ${c} (${d} ملف صور/مستندات جديد)."),
        (@"^Database backed up \((?<a>[\d.]+) MB\) to (?<b>.+?)\. No copy folder is set - set one in Settings so a copy is kept off this PC\.$", "تم النسخ الاحتياطي لقاعدة البيانات (${a} ميجابايت) إلى ${b}. لم يُحدَّد مجلد نسخة إضافية — حدّده في الإعدادات للاحتفاظ بنسخة خارج هذا الجهاز."),
        (@"^Backup failed: (?<a>.+)$", "فشل النسخ الاحتياطي: ${a}"),
        (@"^Too many wrong passwords\. Try again in (?<a>\d+) min, or ask the admin to unlock your account\.$", "محاولات خاطئة كثيرة. حاول مرة أخرى بعد ${a} دقيقة، أو اطلب من المسؤول فتح حسابك."),
        (@"^Too many wrong passwords\. Your account is locked for (?<a>\d+) min, or ask the admin to unlock it\.$", "محاولات خاطئة كثيرة. تم قفل حسابك لمدة ${a} دقيقة، أو اطلب من المسؤول فتحه."),
        (@"^(?<a>.+) \((?<b>[^)]+)\) was locked for (?<c>\d+) minutes after (?<d>\d+) wrong passwords\.$", "تم قفل حساب ${a} (${b}) لمدة ${c} دقيقة بعد ${d} محاولات خاطئة."),
        (@"^Approved by (?<a>.+)$", "اعتمده ${a}"),
        // findings
        (@"^Marked personal by the driver\.$", "حدّدها السائق كرحلة شخصية."),
        (@"^\(No Salik-free route found; the shortest route was used\.\)$", "(لم يُعثر على طريق بدون سالك؛ استُخدم أقصر طريق.)"),
        (@"^Not going to work: Tarahum covers the way from the start back to Tarahum \((?<b>[\d.]+) km, Salik-free route\)\. The remaining (?<r>[\d.]+) km are personal\.$",
            "ليست رحلة عمل: تتحمّل تراحم المسافة من نقطة البداية حتى تراحم (${b} كم، طريق بدون سالك). الـ ${r} كم المتبقية شخصية."),
        (@"^Not going to work: Tarahum covers the way from the start back to Tarahum \((?<b>[\d.]+) km, Salik-free route\)\. The whole trip is within that distance\.$",
            "ليست رحلة عمل: تتحمّل تراحم المسافة من نقطة البداية حتى تراحم (${b} كم، طريق بدون سالك). الرحلة كلها ضمن هذه المسافة."),
        (@"^Route service unavailable — counted as work for now and will be rechecked\.$", "خدمة الطرق غير متاحة — تُحتسب عملاً مؤقتاً وسيُعاد التحقق منها."),
        (@"^Route service unavailable — the home part is counted as work for now and will be rechecked\.$", "خدمة الطرق غير متاحة — يُحتسب جزء المنزل عملاً مؤقتاً وسيُعاد التحقق منه."),
        (@"^No GPS route, so the home part could not be measured — counted as work\.$", "لا يوجد مسار GPS، لذلك تعذّر قياس جزء المنزل — احتُسب عملاً."),
        (@"^Drive home from Tarahum \((?<k>[\d.]+) km\) — personal, like a normal commute\.$", "العودة إلى المنزل من تراحم (${k} كم) — شخصية، مثل التنقل اليومي المعتاد."),
        (@"^To home: (?<l>[\d.]+) km after the last visit, within the (?<r>[\d.]+) km route back to Tarahum — all work\.$", "إلى المنزل: ${l} كم بعد آخر زيارة، ضمن مسافة العودة إلى تراحم (${r} كم) — كلها عمل."),
        (@"^To home: (?<l>[\d.]+) km driven after the last visit; (?<w>[\d.]+) km counted as work \(the route back to Tarahum is (?<r>[\d.]+) km\), (?<p>[\d.]+) km personal\.$", "إلى المنزل: ${l} كم بعد آخر زيارة؛ احتُسب ${w} كم عملاً (مسافة العودة إلى تراحم ${r} كم)، و${p} كم شخصية."),
        (@"^From home: (?<l>[\d.]+) km to the first visit, within the (?<r>[\d.]+) km route from Tarahum — all work\.$", "من المنزل: ${l} كم إلى أول زيارة، ضمن المسافة من تراحم (${r} كم) — كلها عمل."),
        (@"^From home: (?<l>[\d.]+) km driven to the first visit; (?<w>[\d.]+) km counted as work \(the route from Tarahum is (?<r>[\d.]+) km\), (?<p>[\d.]+) km personal\.$", "من المنزل: ${l} كم إلى أول زيارة؛ احتُسب ${w} كم عملاً (المسافة من تراحم ${r} كم)، و${p} كم شخصية."),
        (@"^From home to home with no work visit of (?<m>\d+) minutes or more — personal\.$", "من المنزل إلى المنزل دون زيارة عمل لمدة ${m} دقيقة أو أكثر — شخصية."),
        (@"^Start odometer (?<a>[\d,.]+) km is lower than the previous trip's end reading (?<b>[\d,.]+) km\.$", "قراءة العداد عند البداية ${a} كم أقل من قراءة نهاية الرحلة السابقة ${b} كم."),
        (@"^The odometer readings (?<a>[\d,.]+) → (?<b>[\d,.]+) give (?<k>[\d.]+) km in (?<m>\d+) minutes \((?<s>[\d,]+) km/h\)\. The readings must be wrong, so the GPS distance \((?<g>[\d.]+) km\) is used\.$", "قراءتا العداد ${a} ← ${b} تعطيان ${k} كم خلال ${m} دقيقة (${s} كم/س). القراءتان غير صحيحتين، لذلك تُستخدم مسافة GPS (${g} كم)."),
        (@"^The odometer readings (?<a>[\d,.]+) → (?<b>[\d,.]+) give (?<k>[\d.]+) km in (?<m>\d+) minutes \((?<s>[\d,]+) km/h\)\. The readings must be wrong, so no distance or fuel is counted until they are corrected\.$", "قراءتا العداد ${a} ← ${b} تعطيان ${k} كم خلال ${m} دقيقة (${s} كم/س). القراءتان غير صحيحتين، لذلك لا تُحتسب أي مسافة أو وقود حتى يتم تصحيحهما."),
        (@"^The odometer readings (?<a>[\d,.]+) → (?<b>[\d,.]+) give (?<k>[\d.]+) km while GPS recorded (?<g0>[\d.]+) km\. The readings must be wrong, so the GPS distance \((?<g>[\d.]+) km\) is used\.$", "قراءتا العداد ${a} ← ${b} تعطيان ${k} كم بينما سجّل GPS ${g0} كم فقط. القراءتان غير صحيحتين، لذلك تُستخدم مسافة GPS (${g} كم)."),
        (@"^Odometer shows (?<a>[\d.]+) km but the GPS route is (?<b>[\d.]+) km \((?<c>[+\-]?[\d.]+) km, (?<d>\d+)%\)(?: — GPS was off for (?<e>\d+) min)?\.?$", "العداد يُظهر ${a} كم بينما مسار GPS ${b} كم (${c} كم، ${d}%)"),
        (@"^GPS was off for (?<a>\d+) min and there is no odometer reading to confirm the distance\.$", "كان GPS متوقفاً لمدة ${a} دقيقة ولا توجد قراءة عداد لتأكيد المسافة."),
        (@"^Drove (?<a>[\d.]+) km for a route of about (?<b>[\d.]+) km \(\+(?<c>[\d.]+) km\)\.$", "قاد ${a} كم لمسار يبلغ نحو ${b} كم (+${c} كم)."),
        (@"^Trip on a weekend \((?<a>\w+)\)\.$", "رحلة في يوم عطلة (${a})."),
        (@"^Trip started outside work hours \((?<a>[\d:]+)\)\.$", "بدأت الرحلة خارج أوقات الدوام (${a})."),
        (@"^(?<a>[\d.]+) L filled but this car's tank holds only (?<b>[\d.]+) L — fuel may have gone into another vehicle or container\.$", "تمت تعبئة ${a} لتر بينما سعة خزان هذه السيارة ${b} لتر فقط — ربما ذهب الوقود إلى مركبة أو وعاء آخر."),
        (@"^Bought (?<a>.+) but the car is set up for (?<b>.+)\.$", "تم شراء ${a} بينما السيارة مسجلة على ${b}."),
        (@"^Receipt price (?<a>[\d.]+) AED/L differs from the official (?<b>[\d.]+) AED/L \((?<c>[+\-][\d.]+) AED on this bill\)\.$", "سعر الفاتورة ${a} درهم/لتر يختلف عن السعر الرسمي ${b} درهم/لتر (${c} درهم في هذه الفاتورة)."),
        (@"^Litres × price = (?<a>[\d.]+) AED, but the total on the bill is (?<b>[\d.]+) AED\.$", "اللترات × السعر = ${a} درهم، لكن إجمالي الفاتورة ${b} درهم."),
        (@"^(?<a>[\d.]+) L bought, but no work trips were logged in the 10 days before or 3 days after\.$", "تم شراء ${a} لتر دون تسجيل رحلات عمل خلال 10 أيام قبلها أو 3 أيام بعدها."),
        (@"^The receipt photo shows (?<a>[\d.]+) AED but (?<b>[\d.]+) AED was submitted\.$", "صورة الفاتورة تُظهر ${a} درهم بينما تم إدخال ${b} درهم."),
        // top-up checks
        (@"^Fuel bought is (?<a>[\d.]+) AED \((?<b>\d+)%\) more than the logged trips need(?: \(limit (?<c>\d+)%\)|\. The limit is (?<c2>\d+)%)\.?$", "الوقود المشترى أكثر بـ ${a} درهم (${b}%) مما تحتاجه الرحلات المسجلة (الحد ${c}${c2}%)."),
        (@"^(?<a>[\d.]+) AED of fuel was bought but no trips were logged(?: in this period)?\.$", "تم شراء وقود بقيمة ${a} درهم دون تسجيل رحلات."),
        (@"^The card should still have about (?<a>[\d.]+) AED(?: left)? from the last top-up\.$", "يُفترض أن يتبقى في البطاقة نحو ${a} درهم من آخر تعبئة."),
        (@"^(?<a>\d+) (?:open )?findings? on trips or bills still need an explanation\.$", "${a} ملاحظة على الرحلات أو الفواتير لا تزال تحتاج توضيحاً."),
        // notifications
        (@"^(?<a>.+) asks: (?<b>.+)\. Open the request to reply or upload documents\.$", "${a} يسأل: ${b}. افتح الطلب للرد أو رفع المستندات."),
        (@"^(?<a>.+) rejected your top-up request\.(?: Reason: (?<b>.+))?$", "رفض ${a} طلب التعبئة الخاص بك. ${b}"),
        (@"^Your top-up of (?<a>[\d.]+) AED is fully approved\. Procurement will load your card\.$", "تم اعتماد تعبئتك بقيمة ${a} درهم بالكامل. ستقوم المشتريات بتعبئة بطاقتك."),
        (@"^(?<a>.+): (?<b>[\d.]+) AED fully approved\. Please load the card and mark it as processed\.$", "${a}: ${b} درهم معتمدة بالكامل. يرجى تعبئة البطاقة وتعيينها كمُنفّذة."),
        (@"^(?<a>.+) approved your top-up\. It is now with the procurement manager\.$", "اعتمد ${a} طلب التعبئة، وهو الآن لدى مدير المشتريات."),
        (@"^(?<a>.+): (?<b>[\d.]+) AED, approved by (?<c>.+)\.$", "${a}: ${b} درهم، معتمد من ${c}."),
        (@"^(?<a>[\d.]+) AED has been loaded on your fuel card\.$", "تمت تعبئة ${a} درهم في بطاقة الوقود الخاصة بك."),
        (@"^(?<a>.+)'s card was loaded with (?<b>[\d.]+) AED\.$", "تمت تعبئة بطاقة ${a} بمبلغ ${b} درهم."),
        (@"^(?<a>.+) requests (?<b>[\d.]+) AED\. Above limits — explanation provided, please review\.$", "${a} يطلب ${b} درهم. فوق الحدود — تم تقديم توضيح، يرجى المراجعة."),
        (@"^(?<a>.+) requests (?<b>[\d.]+) AED\. Within limits\.$", "${a} يطلب ${b} درهم. ضمن الحدود."),
        (@"^(?<a>.+) synced$", "أرسل ${a} بياناته"),
        (@"^Received (?<a>.+?)\. Everything checked OK\.$", "تم استلام ${a}. تم تدقيق كل شيء بنجاح."),
        (@"^Received (?<a>.+?)\. (?<b>\d+) items? need checking\.$", "تم استلام ${a}. ${b} بند يحتاج تدقيقاً."),
        (@"^(?<a>[\d.]+) AED on (?<b>.+)$", "${a} درهم في ${b}"),
        // top-up summary lines
        (@"^(?<a>.+) — Card ••(?<b>\d+) — Top-up request$", "${a} — البطاقة ••${b} — طلب تعبئة"),
        (@"^Last top-up: (?<a>[\d.]+) AED on (?<b>.+)$", "آخر تعبئة: ${a} درهم في ${b}"),
        (@"^Receipts submitted: (?<a>[\d.]+) AED \((?<b>\d+) bills, (?<c>[\d.]+) L\)$", "الفواتير المقدمة: ${a} درهم (${b} فواتير، ${c} لتر)"),
        (@"^Trips logged: (?<a>\d+) trips, (?<b>[\d.]+) km → expected (?<c>[\d.]+) L ≈ (?<d>[\d.]+) AED$", "الرحلات المسجلة: ${a} رحلات، ${b} كم ← المتوقع ${c} لتر ≈ ${d} درهم"),
        (@"^Difference: (?<a>[+\-][\d.]+) AED \((?<b>[+\-]?\d+)%\)$", "الفرق: ${a} درهم (${b}%)"),
        (@"^Estimated card balance: (?<a>[\d.\-]+) AED$", "رصيد البطاقة التقديري: ${a} درهم"),
        (@"^Open findings: (?<a>\d+)$", "ملاحظات مفتوحة: ${a}"),
        (@"^Result: (?<a>[⚠✅] ?)(?<b>.+)$", "النتيجة: ${a}${b}"),
        // driver summary
        (@"^Spent (?<a>[\d.]+) AED \((?<b>\d+)%\) more on fuel than the logged trips need\.$", "أُنفق ${a} درهم (${b}%) على الوقود أكثر مما تحتاجه الرحلات المسجلة."),
        (@"^(?<a>\d+)% of odometer readings were corrected by hand\.$", "${a}% من قراءات العداد تم تصحيحها يدوياً."),
        (@"^Car uses (?<a>[\d.]+) L/100 km vs\. (?<b>[\d.]+) rated — check the car or the fill-ups\.$", "تستهلك السيارة ${a} لتر/100 كم مقابل ${b} حسب المصنّع — تحقق من السيارة أو التعبئات."),
        (@"^Made (?<a>\d+) work trips? covering (?<b>[\d.]+) km\. These should use about (?<c>[\d.]+) L of fuel \(≈ (?<d>[\d.]+) AED\)\.$", "قام بـ ${a} رحلة عمل بمسافة ${b} كم، تحتاج نحو ${c} لتر من الوقود (≈ ${d} درهم)."),
        (@"^Submitted (?<a>\d+) fuel bills?: (?<b>[\d.]+) L for (?<c>[\d.]+) AED\. Card top-ups in the period: (?<d>[\d.]+) AED\.$", "قدّم ${a} فاتورة وقود: ${b} لتر بقيمة ${c} درهم. تعبئات البطاقة في الفترة: ${d} درهم."),
        (@"^Fuel bought vs\. trips: (?<a>[+\-]?\d+)%\.$", "الوقود المشترى مقابل الرحلات: ${a}%."),
        (@"^Status: (?<a>.+)\.$", "الحالة: ${a}."),
        (@"^Tarahum AI could not recognise the items: (?<a>.+)\. Choose them from the list\.$", "لم يتعرّف ذكاء تراحم الاصطناعي على الأغراض (${a}). اخترها من القائمة."),
        (@"^Voice note saved, but it could not be turned into text: (?<a>.+)\. It will be tried again later\.$", "تم حفظ الملاحظة الصوتية، لكن تعذّر تحويلها إلى نص (${a}). ستتم المحاولة لاحقاً."),
    }.Select(r => (new Regex(r.Item1, RegexOptions.Compiled | RegexOptions.CultureInvariant), r.Item2)).ToArray();

    private static readonly Dictionary<string, string> Words = new(StringComparer.Ordinal)
    {
        ["Monday"] = "الاثنين", ["Tuesday"] = "الثلاثاء", ["Wednesday"] = "الأربعاء", ["Thursday"] = "الخميس", ["Friday"] = "الجمعة",
        ["Saturday"] = "السبت", ["Sunday"] = "الأحد", ["E-Plus 91"] = "إي-بلس 91", ["Special 95"] = "سبيشال 95", ["Super 98"] = "سوبر 98", ["Diesel"] = "ديزل",
        ["a trip"] = "رحلة", ["a fuel bill"] = "فاتورة وقود", [" and "] = " و",
        ["fuel bills"] = "فواتير وقود", ["fuel bill"] = "فاتورة وقود", ["odometer readings"] = "قراءات عداد", ["odometer reading"] = "قراءة عداد",
        ["trips"] = "رحلات", ["trip"] = "رحلة", ["photos"] = "صور", ["photo"] = "صورة",
        ["Jan"] = "يناير", ["Feb"] = "فبراير", ["Mar"] = "مارس", ["Apr"] = "أبريل", ["May"] = "مايو", ["Jun"] = "يونيو",
        ["Jul"] = "يوليو", ["Aug"] = "أغسطس", ["Sep"] = "سبتمبر", ["Oct"] = "أكتوبر", ["Nov"] = "نوفمبر", ["Dec"] = "ديسمبر",
    };

    private static readonly (Regex Re, string Ar)[] WordsLongestFirst = Words.OrderByDescending(w => w.Key.Length)
        .Select(w => (new Regex(@"(?<![A-Za-z])" + Regex.Escape(w.Key) + @"(?![A-Za-z])", RegexOptions.Compiled | RegexOptions.CultureInvariant), w.Value.Replace("$", "$$"))).ToArray();

    // Same texts come back on every page (statuses, labels): remember the answers.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Cache = new();
    private static readonly Regex NotText = new(@"^(\{?[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-|\d{4}-\d\d-\d\dT|[A-Z]{2,5}-[A-Z]{2,5}-\d{4}-\d+$|https?://|data:)", RegexOptions.Compiled);

    /// <summary>Arabic for one server message (each line separately); unchanged if it is not a known message.</summary>
    public static string Translate(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Any(char.IsAsciiLetter) || NotText.IsMatch(text)) return text;
        if (text.Length > 400) return Do(text);
        if (Cache.TryGetValue(text, out var hit)) return hit;
        var r = Do(text);
        if (Cache.Count > 50000) Cache.Clear();
        Cache[text] = r;
        return r;
    }

    private static string Do(string text)
    {
        if (text.Contains('\n')) return string.Join("\n", text.Split('\n').Select(TranslateLine));
        return TranslateLine(text);
    }

    private static string TranslateLine(string line)
    {
        var lead = line.Length - line.TrimStart().Length;
        var prefix = line[..lead];
        var core = line.Trim();
        var bullet = "";
        if (core.StartsWith("• ")) { bullet = "• "; core = core[2..]; }
        if (Exact.TryGetValue(core, out var ex)) return prefix + bullet + ex;
        foreach (var (re, ar) in Rules)
        {
            var m = re.Match(core);
            if (!m.Success) continue;
            var outp = re.Replace(core, ar).Trim();
            foreach (var (wre, a) in WordsLongestFirst) outp = wre.Replace(outp, a);
            // translate embedded known phrases (e.g. a status or verdict inside a line)
            foreach (var (en, a) in Exact) if (en.Length > 8 && outp.Contains(en)) outp = outp.Replace(en, a);
            return prefix + bullet + outp;
        }
        return line;
    }

    public static bool WantsArabic(HttpRequest req) =>
        string.Equals(req.Headers["X-Lang"].ToString(), "ar", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(req.Query["lang"].ToString(), "ar", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Translates server-written messages in every JSON answer when the caller asked for Arabic.</summary>
public class ArabicResultFilter : IAsyncResultFilter
{
    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        if (ArabicText.WantsArabic(context.HttpContext.Request) && context.Result is ObjectResult { Value: not null and not string } obj)
        {
            try
            {
                // same JSON settings as normal answers (names, enums), so only the message texts change
                var opts = context.HttpContext.RequestServices
                    .GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Mvc.JsonOptions>>().Value.JsonSerializerOptions;
                var node = JsonSerializer.SerializeToNode(obj.Value, obj.Value.GetType(), opts);
                if (node is not null) { Walk(node); obj.Value = node; obj.DeclaredType = typeof(JsonNode); }
            }
            catch { /* keep the English answer */ }
        }
        await next();
    }

    private static void Walk(JsonNode node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var key in o.Select(p => p.Key).ToList())
                {
                    var v = o[key];
                    if (v is JsonValue jv && jv.TryGetValue<string>(out var s)) { var t = ArabicText.Translate(s); if (!ReferenceEquals(t, s) && t != s) o[key] = t; }
                    else if (v is not null) Walk(v);
                }
                break;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++)
                {
                    var v = a[i];
                    if (v is JsonValue jv && jv.TryGetValue<string>(out var s)) { var t = ArabicText.Translate(s); if (t != s) a[i] = t; }
                    else if (v is not null) Walk(v);
                }
                break;
        }
    }
}
