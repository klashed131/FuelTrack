// FuelTrack - Arabic / English for the dashboard.
// The page is written in English; when Arabic is chosen, every piece of text on screen is translated
// as it appears (exact phrase first, then known phrases inside longer text). The choice is remembered.
// (c) 2026 Faraz Moula. All rights reserved.
'use strict';

const LANG = localStorage.getItem('ft_lang') === 'ar' ? 'ar' : 'en';
document.documentElement.lang = LANG;
document.documentElement.dir = LANG === 'ar' ? 'rtl' : 'ltr';
document.documentElement.setAttribute('translate', 'no');
document.documentElement.classList.add('notranslate');

/* eslint-disable quote-props */
const AR = {
  'Bill photo matches': 'صورة الفاتورة مطابقة',
  'Bill photo shows': 'صورة الفاتورة تُظهر',
  'Not a fuel receipt': 'ليست فاتورة وقود',
  'Could not read the photo': 'تعذّرت قراءة الصورة',
  'Photo matches': 'الصورة مطابقة',
  'Reads': 'يقرأ',
  'Photo of a screen or printout?': 'صورة لشاشة أو مطبوعة؟',
  'out': 'الخروج',
  'in': 'العودة',
  '✦ Tarahum AI: odometer differs': '✦ ذكاء تراحم: العداد مختلف',
  '✦ Tarahum AI: suspicious photo': '✦ ذكاء تراحم: صورة مشبوهة',
  '✦ Tarahum AI: bill differs': '✦ ذكاء تراحم: الفاتورة مختلفة',
  '✦ Tarahum AI: not a fuel receipt': '✦ ذكاء تراحم: ليست فاتورة وقود',
  '✦ Tarahum AI: registration differs': '✦ ذكاء تراحم: الملكية مختلفة',
  'Recognised by Tarahum AI': 'تعرّف عليه ذكاء تراحم الاصطناعي',
  'Spoken note turned into text and translated by Tarahum AI': 'ملاحظة صوتية حوّلها ذكاء تراحم الاصطناعي إلى نص وترجمها',
  'Item types, counts, condition and values are read from the photos by Tarahum AI; spoken notes are turned into text and translated by Tarahum AI.': 'يقرأ ذكاء تراحم الاصطناعي أنواع الأغراض وأعدادها وحالتها وقيمها من الصور، ويحوّل الملاحظات الصوتية إلى نص ويترجمها.',
  'Not right? Read every photo again with the newest Tarahum AI model. Items the team already checked by hand are kept.': 'غير صحيح؟ أعد قراءة كل الصور بأحدث نموذج من ذكاء تراحم الاصطناعي. تُحفظ الأغراض التي راجعها الفريق يدوياً.',
  'Read all photos again with Tarahum AI': 'أعد قراءة كل الصور بذكاء تراحم الاصطناعي',
  '(taken before Tarahum AI was set up, or it did not answer).': '(التُقطت قبل إعداد ذكاء تراحم الاصطناعي، أو لم يُجب).',
  'Recognise with Tarahum AI': 'تعرّف عليها بذكاء تراحم الاصطناعي',
  'settings': 'الإعدادات',
  'Test Tarahum AI': 'اختبار ذكاء تراحم الاصطناعي',
  'Voice notes waiting for text': 'ملاحظات صوتية بانتظار النص',
  'Turn them into text now': 'حوّلها إلى نص الآن',
  'Voice notes: all turned into text.': 'الملاحظات الصوتية: تم تحويلها كلها إلى نص.',
  'Recognised by AI': 'تم التعرف عليه بالذكاء الاصطناعي',
  'Spoken note turned into text and translated by AI': 'ملاحظة صوتية حوّلها الذكاء الاصطناعي إلى نص وترجمها',
  'AI-assisted': 'بمساعدة الذكاء الاصطناعي',
  'Item types, counts, condition and values are read from the photos by AI; spoken notes are turned into text and translated by AI.': 'أنواع الأغراض وأعدادها وحالتها وقيمها يقرؤها الذكاء الاصطناعي من الصور؛ والملاحظات الصوتية يحوّلها إلى نص ويترجمها.',
  'Not right? Read every photo again with the newest AI model. Items the team already checked by hand are kept.': 'غير صحيح؟ أعد قراءة كل الصور بأحدث نموذج ذكاء اصطناعي. تُحفظ الأغراض التي راجعها الفريق يدوياً.',
  'Read all photos again with AI': 'أعد قراءة كل الصور بالذكاء الاصطناعي',
  'Gemini model (auto = newest and best)': 'نموذج Gemini (تلقائي = الأحدث والأفضل)',
  'That does not look like a Gemini key (too short or has spaces). Copy it again from aistudio.google.com.': 'لا يبدو هذا مفتاح Gemini (قصير جداً أو يحتوي مسافات). انسخه مرة أخرى من aistudio.google.com.',
  'Time out – in': 'الخروج – العودة',
  'Distance': 'المسافة',
  'collected': 'تم جمعها',
  'rejected': 'مرفوض',
  'Estimated value': 'القيمة التقديرية',
  'low end of UAE second-hand prices': 'الحد الأدنى لأسعار المستعمل في الإمارات',
  'At donors': 'عند المتبرعين',
  'waiting': 'انتظار',
  'loading': 'تحميل',
  'calls': 'مكالمات',
  'not at a donor': 'ليست عند متبرع',
  'Not recognised': 'لم يتم التعرف عليه',
  'Download report (PDF)': 'تنزيل التقرير (PDF)',
  'Some item photos were not recognised': 'بعض صور الأغراض لم يتم التعرف عليها',
  '(taken before the AI key was added, or the AI did not answer).': '(التُقطت قبل إضافة مفتاح الذكاء الاصطناعي، أو لم يجب).',
  'Recognise the items now': 'تعرّف على الأغراض الآن',
  'Reading the photos…': 'جارٍ قراءة الصور…',
  'No PDF printer on the server: the report was downloaded as a page. Open it and choose Print → Save as PDF.': 'لا توجد طابعة PDF على الخادم: تم تنزيل التقرير كصفحة. افتحها واختر طباعة ← حفظ PDF.',
  'Test the AI key': 'اختبار مفتاح الذكاء الاصطناعي',
  'Working': 'يعمل',
  'Not working': 'لا يعمل',

  'Google Gemini API key (free — photos, voice notes, documents, translation)': 'مفتاح Google Gemini (مجاني — الصور، الملاحظات الصوتية، المستندات، الترجمة)',
  'Gemini model': 'نموذج Gemini',
  'Optional paid services (used instead of Gemini when set):': 'خدمات مدفوعة اختيارية (تُستخدم بدل Gemini عند إضافتها):',

  // ---- v0.11 usage & driving
  'Usage & driving': 'الاستخدام والقيادة',
  'Yesterday': 'أمس',
  'Tarahum use': 'استخدام تراحم',
  'Personal use': 'الاستخدام الشخصي',
  'Petrol used': 'الوقود المستهلك',
  'Average speed': 'متوسط السرعة',
  'To check': 'للتدقيق',
  'Driving behaviour': 'سلوك القيادة',
  'Over 120 km/h': 'أكثر من 120 كم/س',
  'Harsh braking': 'فرملة قوية',
  'Harsh acceleration': 'تسارع قوي',
  'Idling over 5 minutes': 'توقف المحرك يعمل أكثر من 5 دقائق',
  'Driving after 10 pm': 'القيادة بعد 10 مساءً',
  "From the phone's GPS. Speeding, idling and night driving are measured; harsh braking and acceleration are estimates.": 'من GPS الهاتف. السرعة والتوقف والقيادة الليلية مقاسة؛ الفرملة والتسارع القويان تقديريان.',
  'Tarahum vs personal': 'تراحم مقابل الشخصي',
  'qualifying trips (10 km or more)': 'رحلات مؤهلة (10 كم أو أكثر)',
  'times': 'مرات',
  'By staff': 'حسب الموظف',
  'Split': 'التقسيم',
  'Tarahum km': 'كم تراحم',
  'Avg km/h': 'متوسط كم/س',
  'Day by day': 'يوماً بيوم',
  'Places (time there)': 'الأماكن (المدة هناك)',
  'Most visited places': 'أكثر الأماكن زيارة',
  'Visits': 'الزيارات',
  'Average time there': 'متوسط المدة هناك',
  'Download PDF statement': 'تنزيل كشف PDF',
  'Tarahum vs personal by staff': 'تراحم مقابل الشخصي حسب الموظف',
  'Open report': 'فتح التقرير',
  'Out on trips now': 'في رحلات الآن',
  'Nobody is on a trip right now.': 'لا أحد في رحلة الآن.',
  'driving': 'يقود',
  'stopped': 'متوقف',
  'visits': 'زيارات',
  'avg': 'متوسط',
  'Name places in the app (or Setup → Places) to see them here.': 'سمِّ الأماكن في التطبيق (أو الإعداد ← الأماكن) لتظهر هنا.',
  'all staff you can see': 'كل الموظفين المتاحين لك',
  'Good': 'جيد',
  'Fair': 'مقبول',
  'Places': 'الأماكن',
  'Named places show on trips and reports instead of coordinates. Staff can also name them in the app.': 'تظهر أسماء الأماكن في الرحلات والتقارير بدل الإحداثيات. يمكن للموظفين تسميتها من التطبيق أيضاً.',
  '+ Add place': '+ إضافة مكان',
  'Location': 'الموقع',
  'Radius': 'النطاق',
  'Remove': 'إزالة',
  'No places yet.': 'لا توجد أماكن بعد.',
  'Add place': 'إضافة مكان',
  'Google Maps link or "lat, lng"': 'رابط خرائط جوجل أو "خط العرض، خط الطول"',
  'Radius (m)': 'النطاق (م)',
  'Give a name and a location.': 'أدخل اسماً وموقعاً.',
  'Remove this place?': 'إزالة هذا المكان؟',
  'Before this trip: stayed at': 'قبل هذه الرحلة: بقي في',
  'the start place': 'مكان البداية',
  'for': 'لمدة',
  'moving': 'حركة',
  'idle': 'توقف',
  'harsh acceleration': 'تسارع قوي',
  'after 10 pm': 'بعد 10 مساءً',
  'Home': 'المنزل',
  'Place': 'المكان',
  'back to Tarahum': 'عودة إلى تراحم', 'to another work place': 'إلى مكان عمل آخر', 'not work: way back to Tarahum covered': 'ليست عملاً: تُغطّى مسافة العودة إلى تراحم',
  // ---- fleet (v0.10)
  'Fleet': 'الأسطول',
  'Vans and pickups: live view, donor collections and daily logs': 'الشاحنات والفانات: العرض المباشر واستلام التبرعات والسجلات اليومية',
  'Your donor collections and working days': 'استلامات التبرعات وأيام عملك',
  'Live': 'مباشر',
  'Donors / schedule': 'المتبرعون / الجدول',
  'Working days': 'أيام العمل',
  'Vehicles': 'المركبات',
  'My schedule': 'جدولي',
  'My working days': 'أيام عملي',
  'Vehicles out now': 'المركبات الخارجة الآن',
  'Donors done today': 'المتبرعون المنجزون اليوم',
  'Collected': 'تم الاستلام',
  'Where they are': 'أين هم الآن',
  'Updates every minute. Grey = no signal for over 10 minutes.': 'يتحدث كل دقيقة. الرمادي = لا إشارة منذ أكثر من 10 دقائق.',
  'Driver / helpers': 'السائق / المساعدون',
  'Vehicle': 'المركبة',
  'Out since': 'خرج منذ',
  'Donors': 'المتبرعون',
  'GPS km': 'كم GPS',
  'Last seen': 'آخر ظهور',
  'No vehicle is out right now.': 'لا توجد مركبة في الخارج الآن.',
  'Stopped': 'متوقف',
  'just now': 'الآن',
  'no helpers': 'بدون مساعدين',
  'Today': 'اليوم',
  'Past day': 'يوم سابق',
  'Upcoming': 'قادم',
  '+ Add donor': '+ إضافة متبرع',
  'Donor': 'المتبرع',
  'Items': 'الأغراض',
  'Arrived': 'الوصول',
  'Time there': 'المدة هناك',
  'Map': 'الخريطة',
  'Photo': 'صورة',
  'No donors planned for this day.': 'لا يوجد متبرعون مخططون لهذا اليوم.',
  'No collections planned for you on this day.': 'لا توجد استلامات مخططة لك في هذا اليوم.',
  'Planned': 'مخطط',
  'At donor now': 'عند المتبرع الآن',
  'Not available': 'غير متوفر',
  'Rescheduled': 'أعيدت جدولته',
  'Cancelled': 'ملغى',
  'Vehicle full': 'المركبة ممتلئة',
  'Add donor': 'إضافة متبرع',
  'Donor name': 'اسم المتبرع',
  'Donor mobile': 'جوال المتبرع',
  'Address / area': 'العنوان / المنطقة',
  'Google Maps link (or "lat, lng")': 'رابط خرائط جوجل (أو "خط العرض، خط الطول")',
  'Note for the driver': 'ملاحظة للسائق',
  'Order in the day': 'الترتيب في اليوم',
  'Delete': 'حذف',
  'Donor name is needed.': 'اسم المتبرع مطلوب.',
  'Days': 'الأيام',
  'From': 'من',
  'to': 'إلى',
  'Km (odometer)': 'الكيلومترات (العداد)',
  'Driving time': 'وقت القيادة',
  'Donors collected': 'المتبرعون المستلم منهم',
  'Fuel (est.)': 'الوقود (تقديري)',
  'Day': 'اليوم',
  'Time out → in': 'وقت الخروج ← العودة',
  'Km out → in': 'عداد الخروج ← العودة',
  'Driving / stopped': 'قيادة / توقف',
  'Fuel AED': 'الوقود درهم',
  'Out now': 'في الخارج الآن',
  'No working days in this period.': 'لا توجد أيام عمل في هذه الفترة.',
  '‹ Working days': '‹ أيام العمل',
  'Finished': 'منتهٍ',
  'Driving': 'القيادة',
  'Odometer out': 'عداد الخروج',
  'Odometer in': 'عداد العودة',
  'Route and stops': 'المسار والتوقفات',
  'All stops': 'كل التوقفات',
  'To': 'إلى',
  'Where': 'المكان',
  'Not at a donor': 'ليس عند متبرع',
  'Stops are worked out when the day ends.': 'تُحسب التوقفات عند انتهاء اليوم.',
  'No stops.': 'لا توجد توقفات.',
  'No donors on this day.': 'لا يوجد متبرعون في هذا اليوم.',
  '+ Add vehicle': '+ إضافة مركبة',
  'Type': 'النوع',
  'Capacity': 'الحمولة',
  'Cargo (L × W × H m)': 'صندوق الحمولة (ط × ع × ار م)',
  'VIP tag': 'بطاقة VIP',
  'Last km': 'آخر قراءة',
  'No vehicles yet. Add the vans and pickups.': 'لا توجد مركبات بعد. أضف الفانات والشاحنات.',
  'Add vehicle': 'إضافة مركبة',
  'Vehicle (make / model)': 'المركبة (الماركة / الطراز)',
  'Load capacity (tons)': 'الحمولة (طن)',
  'Cargo length (m)': 'طول الصندوق (م)',
  'Cargo width (m)': 'عرض الصندوق (م)',
  'Cargo height (m)': 'ارتفاع الصندوق (م)',
  'ENOC VIP tag no.': 'رقم بطاقة إينوك VIP',
  'Fuel use L/100 km (until measured)': 'استهلاك الوقود ل/100 كم (حتى يُقاس)',
  'Odometer display': 'نوع العداد',
  'Not sure': 'غير متأكد',
  'LCD (segment digits)': 'شاشة LCD (أرقام مقطعية)',
  'Screen (TFT)': 'شاشة ملونة',
  'Rolling numbers': 'أرقام دوّارة',
  'Plate number is needed.': 'رقم اللوحة مطلوب.',
  'Petrol': 'بنزين',
  'Pickup': 'بيك أب',
  'Van': 'فان',
  'Truck': 'شاحنة',
  'Other': 'أخرى',
  'Fleet (vans / pickups)': 'الأسطول (الفانات / البيك أب)',
  'Not in the fleet': 'ليس من الأسطول',
  'Helper': 'مساعد',
  'Fleet supervisor': 'مشرف الأسطول',
  'Fleet driver': 'سائق الأسطول',
  'Fleet helper': 'مساعد الأسطول',
  'helpers: ': 'المساعدون: ',
  'in total': 'إجمالاً',
  'min ago': 'دقيقة مضت',
  'January': 'يناير', 'February': 'فبراير', 'March': 'مارس', 'April': 'أبريل', 'May': 'مايو', 'June': 'يونيو', 'July': 'يوليو',
  'August': 'أغسطس', 'September': 'سبتمبر', 'October': 'أكتوبر', 'November': 'نوفمبر', 'December': 'ديسمبر',
  'none': 'لا يوجد', 'estimated': 'تقديري', 'ToppedUp': 'تمت التعبئة', 'Seed': 'أولي',
  'Files over 100 MB must be uploaded from the server PC (open http://localhost:5080 there), or copied into': 'الملفات الأكبر من 100 ميغابايت تُرفع من جهاز الخادم (افتح http://localhost:5080 هناك)، أو تُنسخ إلى',
  // ---- general
  'Loading…': 'جارٍ التحميل…', 'Cancel': 'إلغاء', 'Save': 'حفظ', 'Close': 'إغلاق', 'Done': 'تم', 'Edit': 'تعديل', 'Open': 'فتح',
  'Open →': 'فتح ←', 'Saved': 'تم الحفظ', 'Submit': 'إرسال', 'Upload': 'رفع', 'Uploaded': 'تم الرفع', 'Import': 'استيراد',
  'Yes': 'نعم', 'No': 'لا', 'All': 'الكل', 'Now': 'الآن', 'Note': 'ملاحظة', 'Notes': 'ملاحظات', 'Note (optional)': 'ملاحظة (اختياري)',
  'Optional note': 'ملاحظة اختيارية', 'Name': 'الاسم', 'Date': 'التاريخ', 'Month': 'الشهر', 'Year': 'السنة', 'Status': 'الحالة',
  'Summary': 'الملخص', 'Total': 'الإجمالي', 'Price': 'السعر', 'Cost': 'التكلفة', 'Fuel': 'الوقود', 'Route': 'المسار', 'Start': 'البداية',
  'Stop': 'توقف', 'End': 'النهاية', 'Speed': 'السرعة', 'Info': 'معلومة', 'Critical': 'حرج', 'Warning': 'تحذير', 'High': 'عالية',
  'Medium': 'متوسطة', 'Low': 'منخفض', 'OK': 'سليم', 'Ok': 'سليم', 'Active': 'نشط', 'Inactive': 'غير نشط', 'Pending': 'قيد الانتظار',
  'Reviewed': 'تمت المراجعة', 'Flagged': 'عليها ملاحظات', 'Flagged (needs review)': 'عليها ملاحظات (تحتاج مراجعة)', 'Any status': 'كل الحالات',
  'AED': 'درهم', 'AED.': 'درهم.', 'AED ·': 'درهم ·', 'AED/L': 'درهم/لتر', 'L/100 km': 'لتر/100 كم', 'Km': 'كم', 'km': 'كم', 'km ·': 'كم ·',
  'KB': 'ك.ب', 'Litres': 'لترات', 'Cost (AED)': 'التكلفة (درهم)', 'Total (AED)': 'الإجمالي (درهم)', 'Amount (AED)': 'المبلغ (درهم)',
  'Something went wrong (error': 'حدث خطأ (رمز', 'Your session expired. Please log in again.': 'انتهت الجلسة. يرجى تسجيل الدخول مرة أخرى.',
  'You do not have permission for this.': 'ليست لديك صلاحية لهذا الإجراء.', 'Nothing here.': 'لا يوجد شيء هنا.', 'Working… (up to a minute)': 'جارٍ العمل… (حتى دقيقة)',
  'Searching…': 'جارٍ البحث…', 'not reachable': 'غير متاح', 'learning…': 'قيد التعلّم…', 'Not yet': 'ليس بعد', 'Set up': 'تم الإعداد',
  '— none —': '— لا يوجد —', '— choose —': '— اختر —', '— not assigned —': '— غير مخصصة —', 'Print / Save as PDF': 'طباعة / حفظ PDF',
  'Export to Excel (CSV)': 'تصدير إلى Excel (CSV)', '(showing': '(المعروض', 'Language': 'اللغة',

  // ---- fuel grades & roles
  'E-Plus 91': 'إي-بلس 91', 'Special 95': 'سبيشال 95', 'Super 98': 'سوبر 98', 'Diesel': 'ديزل',
  'Staff': 'موظف', 'Employee': 'موظف', 'Direct manager': 'المدير المباشر', 'direct manager': 'المدير المباشر', 'Manager': 'مدير',
  'Procurement manager': 'مدير المشتريات', 'procurement manager': 'مدير المشتريات', 'Procurement (processes top-ups)': 'المشتريات (تنفيذ التعبئة)',
  'Finance (view)': 'المالية (عرض)', 'Admin': 'مسؤول النظام', 'Procurement': 'المشتريات', 'Finance': 'المالية',

  // ---- finding names
  'Odometer ≠ GPS': 'العداد ≠ GPS', 'Odometer went backwards': 'العداد رجع للخلف', 'GPS gap': 'انقطاع GPS', 'Fake GPS': 'موقع مزيّف',
  'After hours': 'خارج الدوام', 'Weekend trip': 'رحلة في عطلة', 'Auto-ended': 'انتهت تلقائياً', 'Odometer corrected': 'تم تصحيح العداد',
  'Detour': 'انحراف عن المسار', 'Unclear photo': 'صورة غير واضحة', 'Duplicate receipt': 'فاتورة مكررة', 'More than tank': 'أكثر من سعة الخزان',
  'Wrong fuel grade': 'نوع وقود غير مطابق', 'Price mismatch': 'سعر غير مطابق', 'No trips around fill': 'لا رحلات حول التعبئة',
  'Receipt corrected': 'تم تصحيح الفاتورة', 'Totals don’t add up': 'المجاميع غير متطابقة', 'Frequent corrections': 'تصحيحات متكررة',
  'High consumption': 'استهلاك مرتفع', 'Spend above expected': 'إنفاق أعلى من المتوقع', 'Early top-up': 'تعبئة مبكرة', 'Price missing': 'السعر غير متوفر',
  'Needs attention': 'تحتاج متابعة', 'Review recommended': 'يُنصح بالمراجعة', 'All clear': 'لا ملاحظات', 'No activity': 'لا نشاط',

  // ---- top-up statuses
  'With direct manager': 'لدى المدير المباشر', 'With procurement manager': 'لدى مدير المشتريات', 'Ready to process': 'جاهز للتنفيذ',
  'Processed': 'تم التنفيذ', 'Explanation needed': 'مطلوب توضيح', 'More info requested': 'مطلوب معلومات إضافية', 'Approved': 'معتمد',
  'Rejected': 'مرفوض', 'Submitted': 'مُرسلة', 'Verified': 'تم التحقق', 'Waiting for check': 'بانتظار التدقيق',

  // ---- navigation
  'My dashboard': 'لوحتي', 'Overview': 'نظرة عامة', 'Trips': 'الرحلات', 'Fuel bills': 'فواتير الوقود', 'Top-up requests': 'طلبات التعبئة',
  'Findings': 'الملاحظات', 'Setup': 'الإعدادات الأساسية', 'Employees': 'الموظفون', 'Cars': 'السيارات', 'Fuel cards': 'بطاقات الوقود',
  'Fuel prices': 'أسعار الوقود', 'Settings': 'الإعدادات', 'Signed in as': 'مسجّل الدخول بصفة', 'Sign out': 'تسجيل الخروج',
  'Password': 'كلمة المرور', 'No notifications': 'لا توجد إشعارات', 'Fuel & trip control': 'إدارة الوقود والرحلات',

  // ---- sign in
  'Welcome': 'مرحباً', 'Sign in with your employee ID to continue.': 'سجّل الدخول برقمك الوظيفي للمتابعة.', 'Employee ID': 'الرقم الوظيفي',
  'Remember me': 'تذكرني', 'Sign in': 'تسجيل الدخول', 'For authorised Tarahum Charity Foundation staff only.': 'للموظفين المصرّح لهم في مؤسسة تراحم الخيرية فقط.',
  'Fleet & Fuel Management Portal': 'بوابة إدارة الوقود والمركبات', 'Tarahum Charity Foundation': 'مؤسسة تراحم الخيرية',
  'Please set your own password': 'يرجى تعيين كلمة مرور خاصة بك', 'Change password': 'تغيير كلمة المرور',
  'For security, choose a new password before continuing.': 'لأمانك، اختر كلمة مرور جديدة قبل المتابعة.', 'Current password': 'كلمة المرور الحالية',
  'New password (min 8 characters)': 'كلمة المرور الجديدة (8 أحرف على الأقل)', 'Repeat new password': 'أعد كتابة كلمة المرور الجديدة',
  'Save password': 'حفظ كلمة المرور', 'The two new passwords do not match.': 'كلمتا المرور الجديدتان غير متطابقتين.', 'Password changed': 'تم تغيير كلمة المرور',
  'Faraz Moula. All rights reserved.': 'فراز مولا. جميع الحقوق محفوظة.', 'All rights reserved.': 'جميع الحقوق محفوظة.',
  '· FuelTrack report': '· تقرير FuelTrack', '· FuelTrack, developed by': '· FuelTrack، من تطوير', 'Developed by': 'تطوير',

  // ---- overview & reports
  '· all drivers you can see': '· جميع السائقين المتاحين لك', 'Drivers': 'السائقون', 'Driver': 'السائق', 'Fuel the trips need': 'الوقود الذي تحتاجه الرحلات',
  '% vs trips': '% مقارنة بالرحلات', 'Card top-ups': 'تعبئة البطاقات', 'to review': 'للمراجعة', 'Department': 'القسم', 'Trips need (AED)': 'حاجة الرحلات (درهم)',
  'Bills (AED)': 'الفواتير (درهم)', 'Difference': 'الفرق', 'Top-ups': 'التعبئات',
  'No drivers yet. Add employees (tick “Uses the app / drives for work”) under Setup → Employees': 'لا يوجد سائقون بعد. أضف الموظفين (فعّل «يستخدم التطبيق / يقود للعمل») من الإعدادات الأساسية ← الموظفون',
  ', or create demo data under Settings': '',
  'Fuel cards — balance & usage': 'بطاقات الوقود — الرصيد والاستخدام', 'Card': 'البطاقة', 'Last top-up': 'آخر تعبئة', 'Used by trips since': 'استخدام الرحلات منذ ذلك',
  'Fuel bills since': 'فواتير الوقود منذ ذلك', 'Card balance': 'رصيد البطاقة', 'This month used': 'المستخدم هذا الشهر', 'trips ·': 'رحلات ·', 'trips': 'رحلات',
  'No fuel cards assigned yet (Setup → Fuel cards).': 'لم تُخصص بطاقات وقود بعد (الإعدادات الأساسية ← بطاقات الوقود).', '› Driver report': '› تقرير السائق',
  'Trips need': 'حاجة الرحلات', 'bills vs trips': 'الفواتير مقابل الرحلات', 'Car consumption': 'استهلاك السيارة', '(learned)': '(مُتعلَّم)', '(rated × city)': '(المصنّع × المدينة)',
  'Open findings (': 'ملاحظات مفتوحة (', 'Trips (': 'الرحلات (', 'Fuel bills (': 'فواتير الوقود (', 'Nothing needs checking ✅': 'لا شيء يحتاج إلى تدقيق ✅',
  'open trip': 'فتح الرحلة', 'open bill': 'فتح الفاتورة', 'Resolve': 'معالجة', 'No trips in this period.': 'لا توجد رحلات في هذه الفترة.', 'Car': 'السيارة',
  'Purpose / destination': 'الغرض / الوجهة', 'Source': 'المصدر', 'Top speed': 'أعلى سرعة', 'Odometer': 'العداد', 'GPS': 'GPS', 'Gps': 'GPS',
  'fast': 'سريع', 'All drivers': 'كل السائقين',

  // ---- trip
  '› Trip details': '› تفاصيل الرحلة', 'No purpose given': 'لم يُذكر الغرض', 'Query driver': 'استفسار من السائق', 'Mark as reviewed': 'تعيين كمُراجَعة',
  'Distance used': 'المسافة المعتمدة', 'GPS track': 'مسار GPS', '% odometer vs GPS': '% العداد مقابل GPS', 'top · average': 'الأعلى · المتوسط',
  'min above the limit': 'دقيقة فوق الحد', 'GPS gaps': 'انقطاعات GPS', 'idle alerts': 'تنبيهات توقف', 'Review note:': 'ملاحظة المراجعة:',
  'Odometer photos': 'صور العداد', 'No photo uploaded': 'لم تُرفع صورة', 'No photo yet': 'لا توجد صورة بعد', 'Photo not uploaded yet': 'لم تُرفع الصورة بعد',
  'Read by OCR': 'قراءة آلية', 'Confirmed': 'مؤكد', 'corrected by hand': 'تم التصحيح يدوياً', 'Expected': 'المتوقع',
  'No odometer photos for this trip.': 'لا توجد صور عداد لهذه الرحلة.', 'Mark trip as reviewed': 'تعيين الرحلة كمُراجَعة', 'Query this trip': 'استفسار عن هذه الرحلة',
  'This closes the open findings on this trip and locks it.': 'سيؤدي ذلك إلى إغلاق الملاحظات المفتوحة لهذه الرحلة وقفلها.',
  'The trip stays flagged. Your note is saved with the trip.': 'تبقى الرحلة عليها ملاحظة، وتُحفظ ملاحظتك معها.',
  'What should the driver explain?': 'ما الذي يجب أن يوضحه السائق؟', 'Save query': 'حفظ الاستفسار',
  'Map unavailable (no internet connection for map tiles).': 'الخريطة غير متاحة (لا يوجد اتصال بالإنترنت).', '© OpenStreetMap contributors': '© مساهمو OpenStreetMap',
  'Start:': 'البداية:', 'End:': 'النهاية:',

  // ---- bills
  'No fuel bills in this period.': 'لا توجد فواتير وقود في هذه الفترة.', 'Station': 'المحطة', 'No.': 'رقم', '(full)': '(ممتلئ)', 'Bill not found': 'الفاتورة غير موجودة',
  'Reject': 'رفض', 'Verify': 'تحقق', 'Fuel bill ·': 'فاتورة وقود ·', 'No photo uploaded yet': 'لم تُرفع صورة بعد', 'Receipt no.': 'رقم الفاتورة',
  '(full tank)': '(تعبئة كاملة)', 'edited by hand': 'عُدّلت يدوياً', 'None ✅': 'لا شيء ✅', 'Bill verified': 'تم التحقق من الفاتورة', 'Bill rejected': 'تم رفض الفاتورة',
  'bills ·': 'فواتير ·', 'bills': 'فواتير',

  // ---- card box
  'Low balance': 'رصيد منخفض', 'AED balance': 'درهم الرصيد', 'paid with the card': 'مدفوعة بالبطاقة', 'This month': 'هذا الشهر',

  // ---- top-ups
  'Needs my action': 'بانتظار إجرائي', 'In progress': 'قيد الإجراء', 'Staff → Direct manager → Procurement manager → Processed by procurement': 'الموظف ← المدير المباشر ← مدير المشتريات ← التنفيذ من المشتريات',
  '+ Request a top-up': '+ طلب تعبئة', 'Waiting for the employee to reply': 'بانتظار رد الموظف', 'Waiting for the employee’s explanation': 'بانتظار توضيح الموظف',
  'Ask employee': 'استفسار من الموظف', 'Mark as processed': 'تعيين كمُنفّذ', 'Approve': 'اعتماد', 'Reply / upload documents': 'الرد / رفع مستندات',
  'Add document': 'إضافة مستند', '· Card ••': '· البطاقة ••', '· requested': '· مطلوب', 'Above limits': 'فوق الحدود', 'Within limits': 'ضمن الحدود',
  'Rejected by': 'رُفض من قبل', 'Since the last top-up': 'منذ آخر تعبئة', 'Open findings': 'ملاحظات مفتوحة', 'need explanation': 'تحتاج توضيحاً',
  'Why this needs a check': 'لماذا يحتاج هذا إلى تدقيق', 'Automatic check': 'التدقيق الآلي',
  '✅ Fuel bills match the logged trips and there are no open findings.': '✅ فواتير الوقود مطابقة للرحلات المسجلة ولا توجد ملاحظات مفتوحة.',
  'trip →': 'الرحلة ←', 'bill →': 'الفاتورة ←', 'Question from': 'سؤال من', 'Employee’s explanation': 'توضيح الموظف', 'Not written yet.': 'لم يُكتب بعد.',
  'Not needed — within limits.': 'غير مطلوب — ضمن الحدود.', 'Supporting documents': 'المستندات الداعمة', 'None uploaded.': 'لم يُرفع شيء.', '✅ Loaded': '✅ تمت التعبئة',
  '’s monthly report →': ' — التقرير الشهري ←', 'Approve as': 'اعتماد بصفة', 'Reject top-up request': 'رفض طلب التعبئة',
  'Reason for rejecting (the employee will see this)': 'سبب الرفض (سيراه الموظف)', 'Ask the employee for more information': 'طلب معلومات إضافية من الموظف',
  'Send request': 'إرسال الطلب', 'What should the employee explain or upload?': 'ما الذي يجب أن يوضحه الموظف أو يرفعه؟',
  'This request is above the limits and has no explanation. Please write why you approve it.': 'هذا الطلب فوق الحدود ولا يتضمن توضيحاً. يرجى كتابة سبب الاعتماد.',
  'The request goes back to the employee. When they reply or upload documents, it comes back to you.': 'سيعود الطلب إلى الموظف، وعندما يرد أو يرفع المستندات يعود إليك.',
  'After your approval it goes to the procurement manager.': 'بعد اعتمادك ينتقل إلى مدير المشتريات.', 'After your approval, procurement will load the card.': 'بعد اعتمادك ستقوم المشتريات بتعبئة البطاقة.',
  'Mark as processed (card loaded)': 'تعيين كمُنفّذ (تمت تعبئة البطاقة)', 'Load': 'قم بتعبئة', 'on ENOC card ••': 'على بطاقة إينوك ••',
  ', then record it here. This adds the amount to the card balance and closes the request.': '، ثم سجّلها هنا. يُضاف المبلغ إلى رصيد البطاقة ويُغلق الطلب.',
  'Amount loaded (AED)': 'المبلغ المعبأ (درهم)', 'Reference (ENOC transaction / PO no.)': 'المرجع (رقم عملية إينوك / أمر الشراء)',
  'Recorded — the employee has been notified': 'تم التسجيل — وتم إشعار الموظف', 'Add a supporting document': 'إضافة مستند داعم',
  'Reply and upload documents': 'الرد ورفع المستندات', 'Please explain:': 'يرجى التوضيح:', 'Your explanation': 'توضيحك',
  'Documents (photos or PDF — receipts, approvals, emails)': 'المستندات (صور أو PDF — فواتير، موافقات، رسائل)', 'Send reply': 'إرسال الرد',
  'Please write a short explanation (at least 10 characters).': 'يرجى كتابة توضيح مختصر (10 أحرف على الأقل).',
  'Reply sent — the request is back with the approver': 'تم إرسال الرد — عاد الطلب إلى المعتمِد',
  'You already have an open top-up request for this card.': 'لديك طلب تعبئة مفتوح لهذه البطاقة بالفعل.', 'Request a fuel card top-up': 'طلب تعبئة بطاقة الوقود',
  'This is the automatic check your manager and procurement will see.': 'هذا هو التدقيق الآلي الذي سيراه مديرك والمشتريات.', 'balance ≈': 'الرصيد ≈',
  'An explanation is needed:': 'مطلوب توضيح:', '✅ Everything is within limits.': '✅ كل شيء ضمن الحدود.', 'Your explanation (required)': 'توضيحك (مطلوب)',
  'Supporting documents (optional)': 'المستندات الداعمة (اختياري)', 'Submit request': 'إرسال الطلب',
  'Request submitted — your manager has been notified': 'تم إرسال الطلب — وتم إشعار مديرك', 'top-up request': 'طلب تعبئة',
  'Waiting for the employee\'s direct manager.': 'بانتظار المدير المباشر للموظف.', 'Waiting for the procurement manager.': 'بانتظار مدير المشتريات.',
  'Waiting for procurement to process.': 'بانتظار تنفيذ المشتريات.', 'You cannot act on your own request.': 'لا يمكنك اتخاذ إجراء على طلبك.',
  'This request is not waiting for a decision.': 'هذا الطلب لا ينتظر قراراً.',

  // ---- my dashboard
  'Hello,': 'مرحباً،', '· your trips, fuel and requests': '· رحلاتك ووقودك وطلباتك', 'need': 'تحتاج', 'your reply.': 'ردّك.',
  'Trips this month': 'رحلات هذا الشهر', 'Fuel your trips need': 'الوقود الذي تحتاجه رحلاتك', 'Items to explain': 'بنود تحتاج توضيحاً',
  'see below': 'انظر أدناه', 'all good': 'كل شيء جيد', 'My fuel card': 'بطاقة الوقود الخاصة بي', 'My top-up requests': 'طلبات التعبئة الخاصة بي',
  'No requests yet.': 'لا توجد طلبات بعد.', 'Nothing — all your trips and bills checked OK ✅': 'لا شيء — تم تدقيق جميع رحلاتك وفواتيرك ✅',
  'Recent trips': 'آخر الرحلات', 'Updates': 'التحديثات', 'No updates.': 'لا توجد تحديثات.',

  // ---- findings page
  'critical ·': 'حرجة ·', 'need checking ·': 'تحتاج تدقيقاً ·', 'minor notes (not counted)': 'ملاحظات بسيطة (غير محتسبة)', 'Needs checking': 'تحتاج تدقيقاً',
  'Minor notes': 'ملاحظات بسيطة', 'Resolved': 'تمت المعالجة', 'Dismissed': 'تم التجاهل',
  'Minor notes are context only (weekend trip, auto-ended trip, higher fuel grade…). They are not counted as findings and never block a top-up.': 'الملاحظات البسيطة للعلم فقط (رحلة في عطلة، رحلة انتهت تلقائياً، وقود أعلى درجة…). لا تُحتسب ولا تمنع طلب التعبئة.',
  'No notes.': 'لا توجد ملاحظات.', 'Resolve finding': 'معالجة الملاحظة', 'Note (what was the explanation?)': 'ملاحظة (ما هو التوضيح؟)', 'Dismiss (not a problem)': 'تجاهل (ليست مشكلة)',

  // ---- employees
  'people ·': 'شخص ·', 'drivers using the app': 'سائقون يستخدمون التطبيق', 'Import from Excel': 'استيراد من Excel', '+ Add employee': '+ إضافة موظف',
  'Employee no.': 'الرقم الوظيفي', 'Department / position': 'القسم / المسمى الوظيفي', 'Role': 'الدور', 'Last phone sync': 'آخر مزامنة للهاتف',
  'No employees.': 'لا يوجد موظفون.', 'Add employee': 'إضافة موظف', 'Full name': 'الاسم الكامل', 'Employee number (used to log in)': 'الرقم الوظيفي (لتسجيل الدخول)',
  'Email': 'البريد الإلكتروني', 'Mobile': 'الجوال', 'Job position': 'المسمى الوظيفي', 'Manager (approves their top-ups)': 'المدير (يعتمد طلبات التعبئة)',
  'First password (they change it on first login)': 'كلمة المرور الأولى (تُغيّر عند أول دخول)', 'Reset password (leave empty to keep)': 'إعادة تعيين كلمة المرور (اتركه فارغاً للإبقاء)',
  'Uses the app / drives for work': 'يستخدم التطبيق / يقود للعمل', 'never': 'لم تتم',
  'Could not load the Excel reader. Check the internet connection.': 'تعذّر تحميل قارئ Excel. تحقق من الاتصال بالإنترنت.',
  'No employees found. The file needs the columns "Employee ID" and "Employee Name".': 'لم يُعثر على موظفين. يجب أن يحتوي الملف على العمودين "Employee ID" و"Employee Name".',
  'Import employees': 'استيراد الموظفين', 'employees found in': 'موظفاً في', 'new,': 'جديد،', 'already in FuelTrack (their details will be updated).': 'موجودون مسبقاً (سيتم تحديث بياناتهم).',
  'Procurement manager (2nd approval)': 'مدير المشتريات (الاعتماد الثاني)', 'Procurement (loads the card)': 'المشتريات (تعبئة البطاقة)',
  'Each person is linked to the manager named in the file, so their top-up requests go to that manager first. New staff sign in with their employee ID and the first password': 'يُربط كل موظف بالمدير المذكور في الملف، فتذهب طلبات التعبئة إليه أولاً. يسجّل الموظفون الجدد الدخول برقمهم الوظيفي وكلمة المرور الأولى',
  '+ their first name (e.g.': '+ الاسم الأول (مثال:', '), and must choose their own password at first sign-in.': ')، ويجب عليهم اختيار كلمة مرور خاصة عند أول دخول.',
  'Also remove the sample (demo) data': 'حذف البيانات التجريبية أيضاً', 'Import finished': 'اكتمل الاستيراد', 'added ·': 'أضيف ·', 'updated ·': 'حُدّث ·',
  'managers linked.': 'مديراً تم ربطهم.', 'Manager not found for:': 'لم يُعثر على المدير لـ:', 'Every employee is linked to their direct manager.': 'تم ربط كل موظف بمديره المباشر.',
  'Download the list of first passwords to give to new staff.': 'نزّل قائمة كلمات المرور الأولى لتسليمها للموظفين الجدد.', 'Download first passwords': 'تنزيل كلمات المرور الأولى',

  // ---- cars
  'cars · staff can also add their own car from the app': 'سيارات · يمكن للموظفين إضافة سياراتهم من التطبيق', '+ Add car': '+ إضافة سيارة',
  'Plate': 'اللوحة', 'Owner / driver': 'المالك / السائق', 'Tank (L)': 'الخزان (لتر)', 'Rated L/100': 'المصنّع لتر/100', 'Real L/100': 'الفعلي لتر/100',
  'Last odometer': 'آخر قراءة عداد', 'Odometer camera': 'كاميرا العداد', 'No cars yet.': 'لا توجد سيارات بعد.', 'Rated L/100 km': 'استهلاك المصنّع لتر/100 كم',
  'is the manufacturer’s figure; the system adds 15% for city driving until it learns the car’s': 'هو رقم الشركة المصنعة؛ يضيف النظام 15% للقيادة في المدينة حتى يتعلم الاستهلاك',
  'real': 'الفعلي', 'consumption from full-tank fills.': 'للسيارة من التعبئات الكاملة.', 'Add car': 'إضافة سيارة', 'Plate number': 'رقم اللوحة',
  'Fuel grade': 'نوع الوقود', 'Make': 'الشركة المصنعة', 'Model': 'الطراز', 'Model year': 'سنة الصنع', 'Tank size (litres)': 'سعة الخزان (لتر)',
  'Rated consumption (L/100 km)': 'استهلاك المصنّع (لتر/100 كم)', 'City driving factor': 'معامل القيادة في المدينة', 'Odometer digits': 'عدد أرقام العداد',
  'Choose the owner / driver.': 'اختر المالك / السائق.', 'Choose the make and model.': 'اختر الشركة المصنعة والطراز.', 'Type to search, e.g. Toyota': 'اكتب للبحث، مثال: Toyota',
  'Type to search, e.g. Corolla': 'اكتب للبحث، مثال: Corolla', 'Typical figures for': 'تم تعبئة الأرقام المعتادة لـ',
  'filled in — change them if the car is different.': '— غيّرها إذا كانت السيارة مختلفة.',

  // ---- cards
  'cards · only the last 4 digits are stored': 'بطاقات · تُحفظ آخر 4 أرقام فقط', '+ Add card': '+ إضافة بطاقة', 'Assigned to': 'مخصصة لـ',
  'Standard top-up': 'التعبئة المعتادة', 'Total loaded': 'إجمالي المعبأ', 'Spent (bills)': 'المصروف (فواتير)', 'Est. balance': 'الرصيد التقديري',
  'Used by trips since top-up': 'استخدام الرحلات منذ التعبئة', 'Record top-up': 'تسجيل تعبئة',
  'No cards yet. Add each ENOC card and assign it to an employee.': 'لا توجد بطاقات بعد. أضف كل بطاقة إينوك وخصصها لموظف.', 'ENOC': 'إينوك',
  'Add fuel card': 'إضافة بطاقة وقود', 'Edit card ••': 'تعديل البطاقة ••', 'Provider': 'المزوّد', 'Last 4 digits of the card': 'آخر 4 أرقام من البطاقة',
  'Label (optional)': 'وصف (اختياري)', 'Standard top-up (AED)': 'التعبئة المعتادة (درهم)', 'Record top-up · ••': 'تسجيل تعبئة · ••',
  'Use this for loads outside the request flow, e.g. the first': 'استخدم هذا للتعبئات خارج مسار الطلبات، مثل أول تعبئة بقيمة', 'Top-up recorded': 'تم تسجيل التعبئة',

  // ---- prices
  'Official UAE prices in AED per litre · checked automatically each month': 'الأسعار الرسمية في الإمارات بالدرهم لكل لتر · تُحدّث تلقائياً كل شهر',
  'Check online now': 'تحقق الآن عبر الإنترنت', 'Automatic:': 'تلقائياً:',
  'the UAE announces next month’s prices on the last day of each month. FuelTrack searches trusted UAE news outlets every hour around the change of month and saves the prices only when': 'تعلن الإمارات أسعار الشهر التالي في آخر يوم من كل شهر. يبحث FuelTrack في مصادر الأخبار الإماراتية الموثوقة كل ساعة حول بداية الشهر ويحفظ الأسعار فقط عندما',
  'two independent sources agree': 'يتفق مصدران مستقلان', '. Otherwise it asks you to confirm below. Trips and bills are re-calculated automatically when a price is saved.': '. وإلا يطلب منك التأكيد أدناه. يُعاد حساب الرحلات والفواتير تلقائياً عند حفظ السعر.',
  'Please confirm prices for': 'يرجى تأكيد أسعار', 'Found online but not confirmed by two sources:': 'تم العثور عليها لكن لم يؤكدها مصدران:', 'Confirm these prices': 'تأكيد هذه الأسعار',
  'No prices.': 'لا توجد أسعار.', 'Set a price by hand': 'إدخال سعر يدوياً', 'Price (AED/L)': 'السعر (درهم/لتر)', 'Save price': 'حفظ السعر',
  'Trips use the price of the month they happened in. If a month’s price is missing, last month’s price is used until it is entered.': 'تُحسب الرحلات بسعر الشهر الذي تمت فيه. إذا لم يتوفر سعر الشهر يُستخدم سعر الشهر السابق حتى يُدخل.',
  'Enter the price': 'أدخل السعر', 'Price saved ·': 'تم حفظ السعر ·', 'trips/bills re-calculated': 'رحلة/فاتورة أعيد حسابها', 'Online price check': 'التحقق من الأسعار عبر الإنترنت',
  'Prices confirmed and trips re-calculated': 'تم تأكيد الأسعار وإعادة حساب الرحلات',

  // ---- settings
  'Monday': 'الاثنين', 'Tuesday': 'الثلاثاء', 'Wednesday': 'الأربعاء', 'Thursday': 'الخميس', 'Friday': 'الجمعة', 'Saturday': 'السبت', 'Sunday': 'الأحد',
  'Limits used for findings and top-up checks': 'الحدود المستخدمة في الملاحظات وتدقيق التعبئة', 'Checks & limits': 'التدقيق والحدود',
  'Odometer vs GPS difference allowed': 'الفرق المسموح بين العداد وGPS', 'Bills vs trips difference before justification': 'فرق الفواتير عن الرحلات قبل طلب التوضيح',
  'Idle alert after': 'تنبيه التوقف بعد', 'GPS gap counts after': 'يُحتسب انقطاع GPS بعد', 'Detour allowed vs road route': 'الانحراف المسموح عن مسار الطريق',
  'Receipt price tolerance': 'هامش سعر الفاتورة', 'Odometer corrections flagged above': 'تُسجّل ملاحظة على تصحيحات العداد فوق',
  'High consumption flagged above': 'تُسجّل ملاحظة على الاستهلاك المرتفع فوق', 'Early top-up if card still has more than': 'تعبئة مبكرة إذا كان في البطاقة أكثر من',
  'Ignore money differences below': 'تجاهل فروق المبالغ الأقل من', 'Ignore odometer vs GPS differences below': 'تجاهل فروق العداد وGPS الأقل من',
  'Ignore small fills below': 'تجاهل التعبئات الصغيرة الأقل من', 'Speed shown as “above limit” over': 'تُعرض السرعة «فوق الحد» عند تجاوز',
  'Notify direct managers each time an employee’s phone sends new trips or bills': 'إشعار المديرين المباشرين في كل مرة يرسل فيها هاتف الموظف رحلات أو فواتير جديدة',
  'Work day starts': 'بداية الدوام', 'Work day ends': 'نهاية الدوام', 'Weekend days': 'أيام العطلة',
  'Server addresses for the phone app (one per line, office first)': 'عناوين الخادم لتطبيق الهاتف (عنوان في كل سطر، المكتب أولاً)', 'Save settings': 'حفظ الإعدادات',
  'Only Admin can change settings.': 'يمكن لمسؤول النظام فقط تغيير الإعدادات.', 'Branding': 'الهوية', 'No logo yet': 'لا يوجد شعار بعد', 'Organisation name': 'اسم المؤسسة',
  'Logo (PNG with transparent background works best)': 'الشعار (يفضّل PNG بخلفية شفافة)', 'Save branding': 'حفظ الهوية',
  'Shown on the login page, the dashboard and printed reports. The developer credit (': 'يظهر في صفحة الدخول ولوحة التحكم والتقارير المطبوعة. حقوق المطوّر (',
  ') is part of the software.': ') جزء من البرنامج.', 'Sample data': 'البيانات التجريبية',
  'Sample staff, cars, trips and bills from testing are still in the system. Remove them before real use. Your real staff and data are not touched.': 'لا تزال بيانات تجريبية (موظفون، سيارات، رحلات، فواتير) في النظام. احذفها قبل الاستخدام الفعلي. لن تتأثر بياناتك الحقيقية.',
  'Remove sample data': 'حذف البيانات التجريبية', 'About': 'حول النظام', 'Dashboard': 'لوحة التحكم', 'Health': 'الحالة', 'OK · server v': 'يعمل · الخادم الإصدار',
  'Branding saved': 'تم حفظ الهوية', 'Settings saved': 'تم حفظ الإعدادات',
  'Remove all sample staff, cars, cards, trips and bills? Your real data is not touched.': 'حذف جميع البيانات التجريبية من موظفين وسيارات وبطاقات ورحلات وفواتير؟ لن تتأثر بياناتك الحقيقية.',

  // ---- units used in settings hints
  '%': '%', 'minutes': 'دقائق', 'AED/L)': 'درهم/لتر)', 'km)': 'كم)', 'litres)': 'لتر)', 'km/h)': 'كم/س)', 'minutes)': 'دقائق)', '% of last load)': '% من آخر تعبئة)',
  'km/h': 'كم/س', 'stops': 'توقفات', 'distance': 'المسافة', 'time': 'الوقت',

  // ---- sign in (v0.6)
  'Username': 'اسم المستخدم', 'Sign in to continue.': 'سجّل الدخول للمتابعة.', 'Your employee ID, e.g. TCF007': 'رقمك الوظيفي، مثال: TCF007',

  // ---- reports
  'Reports': 'التقارير', 'Staff summary': 'ملخص الموظفين', 'Fuel bills (audit)': 'فواتير الوقود (تدقيق)', 'Top-up history': 'سجل التعبئة',
  'Card balances': 'أرصدة البطاقات', 'This week': 'هذا الأسبوع', 'Last week': 'الأسبوع الماضي', 'Last month': 'الشهر الماضي',
  'Last 3 months': 'آخر 3 أشهر', 'This year': 'هذه السنة', 'Last year': 'السنة الماضية', 'Custom dates': 'تواريخ محددة', 'All staff': 'كل الموظفين',
  'All findings': 'كل الملاحظات', 'Open (need checking)': 'مفتوحة (تحتاج تدقيقاً)', 'Resolved (OK)': 'تمت معالجتها (سليمة)', 'Critical only': 'الحرجة فقط',
  'All top-ups': 'كل التعبئات', 'Download bills pack (photos + audit)': 'تنزيل حزمة الفواتير (الصور + التدقيق)', 'Preparing…': 'جارٍ التجهيز…',
  'current balances': 'الأرصدة الحالية', 'Nothing in this period.': 'لا شيء في هذه الفترة.', 'Total ·': 'الإجمالي ·', 'Employee': 'الموظف',
  'Trips': 'الرحلات', 'Bills': 'الفواتير', 'Top-ups (AED)': 'التعبئات (درهم)', 'Resolved (OK)': 'تمت معالجتها', 'Result': 'النتيجة',
  'From → to': 'من ← إلى', 'Purpose': 'الغرض', 'Station / receipt': 'المحطة / الفاتورة', 'Official AED/L': 'السعر الرسمي درهم/لتر', 'official': 'الرسمي',
  'Photo check (OCR)': 'مطابقة الصورة (OCR)', 'OCR total (AED)': 'إجمالي الصورة (درهم)', 'Rule checks': 'نتائج القواعد', 'photo:': 'الصورة:',
  'Matches photo': 'مطابقة للصورة', 'Differs from photo': 'مختلفة عن الصورة', 'Photo not readable': 'الصورة غير مقروءة', 'No photo': 'لا توجد صورة',
  'All checks passed': 'اجتازت كل الفحوص', 'Check': 'تحتاج تدقيق', 'Finding': 'الملاحظة', 'Details': 'التفاصيل', 'Severity': 'الخطورة',
  'Resolution note': 'ملاحظة المعالجة', 'Requested (AED)': 'المطلوب (درهم)', 'Loaded (AED)': 'المعبأ (درهم)', 'Recorded load': 'تعبئة مسجلة',
  'Direct manager': 'المدير المباشر', 'Procurement manager': 'مدير المشتريات', 'Above limits': 'فوق الحدود', 'Employee ID': 'الرقم الوظيفي',
  '[resolved]': '[تمت المعالجة]', 'ManualLoad': 'تعبئة مسجلة', 'Rejected': 'مرفوض', 'Open': 'مفتوحة', 'Resolved': 'تمت المعالجة',

  'Only the Admin account can change employee details. Sign in as admin to edit.': 'يمكن لحساب مسؤول النظام فقط تعديل بيانات الموظفين. سجّل الدخول كمسؤول للتعديل.',
  'Developer (super user)': 'المطوّر (مستخدم خارق)', 'Only the developer can change settings.': 'يمكن للمطوّر فقط تغيير الإعدادات.',
  'Super user': 'مستخدم خارق', 'Super user (developer access: settings, branding, system) — keeps the role above for approvals': 'مستخدم خارق (صلاحيات المطوّر: الإعدادات والهوية والنظام) — مع الإبقاء على الدور أعلاه للاعتمادات',
  'Daily backup': 'النسخ الاحتياطي اليومي', 'Last backup': 'آخر نسخة احتياطية', 'Result': 'النتيجة', 'Saved in': 'محفوظة في',
  'Copy folder (optional)': 'مجلد النسخة الإضافية (اختياري)', 'Save folder': 'حفظ المجلد', 'Back up now': 'نسخ احتياطي الآن', 'Backing up…': 'جارٍ النسخ…',
  'Backup folder saved': 'تم حفظ مجلد النسخ', 'not yet': 'ليس بعد',
  'The database is backed up every night at 02:00 (the last 14 days are kept). Set a copy folder on another drive, a file server or a OneDrive folder so a copy is kept off this PC — photos and receipts are copied there too.': 'تُنسخ قاعدة البيانات احتياطياً كل ليلة الساعة 02:00 (مع الاحتفاظ بآخر 14 يوماً). حدّد مجلداً على قرص آخر أو خادم ملفات أو OneDrive للاحتفاظ بنسخة خارج هذا الجهاز — وتُنسخ الصور والإيصالات إليه أيضاً.',
  'Work vs personal use': 'استخدام العمل مقابل الاستخدام الشخصي', 'Total km (odometer)': 'إجمالي الكيلومترات (العداد)', 'Work km': 'كم العمل',
  'Personal km': 'كم شخصي', 'Work share': 'نسبة العمل', 'Added later': 'أضيفت لاحقاً', 'Fuel bought (AED)': 'الوقود المشترى (درهم)',
  'Fuel for work (AED)': 'وقود العمل (درهم)', 'Difference (AED)': 'الفرق (درهم)', 'Not enough odometer readings in this period': 'قراءات العداد غير كافية في هذه الفترة',
  'Card fuel is more than the work trips needed': 'وقود البطاقة أكثر مما تحتاجه رحلات العمل', 'Added later · no GPS': 'أضيفت لاحقاً · بدون GPS',
  'Approve as work trip': 'اعتماد كرحلة عمل', 'Reject this trip': 'رفض هذه الرحلة', 'Reject': 'رفض', 'Approve': 'اعتماد', 'Reason for rejecting': 'سبب الرفض',
  'Added later by the driver': 'أضافها السائق لاحقاً',
  'The trip will count as work: its fuel is included in the next top-up check.': 'ستُحتسب الرحلة كعمل: يُضاف وقودها إلى فحص التعبئة القادم.',
  'The trip will not count. The driver sees your reason.': 'لن تُحتسب الرحلة. سيرى السائق سببك.',
  'Tarahum fuel in car (est.)': 'وقود تراحم في السيارة (تقديري)', 'Non-work fuel (est.)': 'وقود لغير العمل (تقديري)', 'Non-work fuel': 'وقود لغير العمل',
  'Tarahum fuel in car (L)': 'وقود تراحم في السيارة (لتر)', 'Non-work fuel (AED)': 'وقود لغير العمل (درهم)',
  // ---- v0.8 first sign-in, tour, allowance, agreements, reimbursement
  '1. Agreement': '1. الاتفاقية', '2. Your car': '2. سيارتك', '3. Start': '3. البدء', '1. Agreement ✓': '1. الاتفاقية ✓',
  'Please read the agreement, tick each statement and sign at the end.': 'يرجى قراءة الاتفاقية، ووضع علامة على كل إقرار، ثم التوقيع في النهاية.',
  'Employee name': 'اسم الموظف', 'Employee ID': 'الرقم الوظيفي', 'Job title': 'المسمى الوظيفي',
  'Declaration of interests (write "None" if there is nothing to declare)': 'الإقرار بالمصالح (اكتب "لا يوجد" إذا لم يكن هناك ما يُفصح عنه)',
  'Your signature': 'توقيعك', 'Clear': 'مسح', 'Sign with your mouse or finger inside the box.': 'وقّع بالفأرة أو بإصبعك داخل المربع.',
  'Sign and continue': 'التوقيع والمتابعة', 'Signing…': 'جارٍ التوقيع…',
  'Register your car': 'سجّل سيارتك',
  'Enter the car you use for Tarahum work, and upload a clear photo of its registration card (Mulkiya). The fuel card is linked to this plate.': 'أدخل السيارة التي تستخدمها لعمل تراحم، وارفع صورة واضحة لبطاقة تسجيلها (الملكية). تُربط بطاقة الوقود بهذه اللوحة.',
  'Plate number (e.g. DXB P 44291)': 'رقم اللوحة (مثال: DXB P 44291)', 'Make': 'الشركة المصنّعة', 'Model': 'الطراز', 'Year': 'سنة الصنع', 'Fuel': 'الوقود',
  'Tank size (litres)': 'سعة الخزان (لتر)', 'Fuel use (L/100 km, from the car model)': 'استهلاك الوقود (لتر/100 كم، حسب طراز السيارة)',
  'Registration card (Mulkiya) photo': 'صورة بطاقة التسجيل (الملكية)', "I don't use my car for Tarahum work": 'لا أستخدم سيارتي لعمل تراحم',
  'Save and continue': 'حفظ ومتابعة', 'Saving…': 'جارٍ الحفظ…', 'Car registered': 'تم تسجيل السيارة', 'Add a photo of the registration card.': 'أضف صورة بطاقة التسجيل.',
  'Enter the plate number, make and model.': 'أدخل رقم اللوحة والشركة المصنّعة والطراز.',
  'Without a registered car you cannot record trips or use a fuel card. Continue?': 'بدون سيارة مسجّلة لا يمكنك تسجيل الرحلات أو استخدام بطاقة الوقود. هل تريد المتابعة؟',
  'This file is not a photo. Choose a JPG or PNG photo of the registration card.': 'هذا الملف ليس صورة. اختر صورة JPG أو PNG لبطاقة التسجيل.',
  'Skip': 'تخطّي', 'Back': 'رجوع', 'Next': 'التالي', 'Finish': 'إنهاء', 'Show the tour': 'عرض الجولة', 'Fuel reimbursements': 'استرداد مبالغ الوقود', '+ New reimbursement claim': '+ طلب استرداد جديد', 'New fuel reimbursement claim': 'طلب استرداد مبلغ وقود جديد', 'Tax invoice photo': 'صورة الفاتورة الضريبية', 'Invoice date and time': 'تاريخ ووقت الفاتورة', 'Plate number on the invoice': 'رقم اللوحة في الفاتورة', 'Invoice / transaction number': 'رقم الفاتورة / المعاملة', 'Price per litre': 'سعر اللتر', 'Total incl. VAT (AED)': 'الإجمالي شامل الضريبة (درهم)', 'Why was the fuel card not used?': 'لماذا لم تُستخدم بطاقة الوقود؟', 'Submit for approval': 'إرسال للموافقة', 'Register your car first (My dashboard).': 'سجّل سيارتك أولاً (لوحتي).', 'Fuel paid by staff with their own money · claimed within 30 days with the tax invoice · same approvals as top-ups, then paid with salary': 'وقود دفعه الموظف من ماله الخاص · يُطلب خلال 30 يوماً مع الفاتورة الضريبية · نفس موافقات التعبئة، ثم يُدفع مع الراتب', 'Take a photo of the fuel tax invoice.': 'التقط صورة للفاتورة الضريبية للوقود.', 'Enter the total amount.': 'أدخل المبلغ الإجمالي.', 'Explain why the fuel card was not used.': 'اشرح لماذا لم تُستخدم بطاقة الوقود.', 'Accept the terms to continue.': 'اقبل الشروط للمتابعة.', 'Please sign inside the box.': 'يرجى التوقيع داخل المربع.', 'Claim sent for approval. You will be notified of each step.': 'تم إرسال الطلب للموافقة. ستصلك إشعارات بكل مرحلة.', 'Other (type new)…': 'أخرى (اكتب قيمة جديدة)…', 'Type the new value': 'اكتب القيمة الجديدة', 'Fuel card': 'بطاقة الوقود', '— no card —': '— بدون بطاقة —', 'Staff agreement': 'اتفاقية الموظفين', 'Does not use own car for Tarahum work (no car registration needed)': 'لا يستخدم سيارته الخاصة لعمل تراحم (لا يلزم تسجيل سيارة)', 'Eligible trips': 'الرحلات المستحقة', 'Not eligible': 'غير مستحقة', 'Eligible': 'مستحقة', 'Allowance': 'البدل', 'Reason': 'السبب', 'Trip cancelled': 'تم إلغاء الرحلة', 'Missed trip not approved by the manager': 'رحلة فائتة لم يعتمدها المدير', 'Missed trip waiting for manager approval': 'رحلة فائتة بانتظار موافقة المدير', 'Open finding: paid once it is resolved': 'ملاحظة مفتوحة: يُدفع عند حلّها', 'Agreement not signed yet: counted once signed': 'لم تُوقّع الاتفاقية بعد: تُحتسب عند التوقيع', 'No trips for this month.': 'لا توجد رحلات لهذا الشهر.', 'No trips this month.': 'لا توجد رحلات هذا الشهر.', '(added later)': '(أُضيفت لاحقاً)', 'Earlier eligible trips not yet approved (included in this month\'s approval)': 'رحلات سابقة مستحقة لم تُعتمد بعد (تُضاف إلى اعتماد هذا الشهر)', 'My signed agreement': 'اتفاقيتي الموقّعة', 'App downloads': 'تنزيل التطبيقات', 'Copy link': 'نسخ الرابط', 'Link copied': 'تم نسخ الرابط', 'Android app': 'تطبيق أندرويد', 'Available': 'متاح', 'Not uploaded yet': 'لم يُرفع بعد', 'New Android file (FuelTrack.apk from the latest GitHub release)': 'ملف أندرويد جديد (FuelTrack.apk من آخر إصدار على GitHub)', 'Version label (optional)': 'رقم الإصدار (اختياري)', 'Upload Android app': 'رفع تطبيق أندرويد', 'Uploading…': 'جارٍ الرفع…', 'Android app uploaded': 'تم رفع تطبيق أندرويد', 'Save iPhone details': 'حفظ بيانات آيفون', 'iPhone link (Apple TestFlight public link, when available)': 'رابط آيفون (رابط TestFlight العام عند توفره)', 'iPhone note shown on the page (optional)': 'ملاحظة آيفون على الصفحة (اختياري)', 'Choose the FuelTrack.apk file first': 'اختر ملف FuelTrack.apk أولاً', 'iPhone app (installed with AltStore)': 'تطبيق آيفون (يُثبّت عبر AltStore)', 'New iPhone file (FuelTrack.ipa from the latest GitHub release). The version is read from the file.': 'ملف آيفون جديد (FuelTrack.ipa من آخر إصدار على GitHub). يُقرأ رقم الإصدار من الملف تلقائياً.', 'Upload iPhone app': 'رفع تطبيق آيفون', 'How it was calculated': 'طريقة الحساب', 'Completed': 'مكتملة', 'from odometer': 'من العداد', 'from GPS': 'من GPS', 'personal': 'شخصي', 'measured': 'مقاس', 'provisional': 'مؤقت', 'Tarahum work vs personal': 'عمل تراحم مقابل الاستخدام الشخصي', 'Tarahum work': 'عمل تراحم',
 'Personal': 'شخصي', 'incl.': 'منها', 'without a trip': 'دون تسجيل رحلة', 'bills': 'فواتير', 'Car consumption': 'استهلاك السيارة',
 'Work km': 'كم العمل', 'Work AED': 'درهم العمل', 'Personal km': 'كم شخصي', 'Personal AED': 'درهم شخصي', 'No-trip km': 'كم دون رحلة', 'Bills L': 'لترات الفواتير', 'Bills AED': 'دراهم الفواتير',
 'Personal = trips marked personal, the extra part of drives to/from home, and km driven without a trip (gaps between odometer readings).': 'الشخصي = الرحلات المحددة كشخصية، والجزء الزائد من الذهاب من المنزل أو العودة إليه، والكيلومترات المقطوعة دون رحلة (الفرق بين قراءات العداد).',
 'Trip type': 'نوع الرحلة', 'from home': 'من المنزل', 'to home': 'إلى المنزل', "measured from this car's bills": 'مقاس من فواتير هذه السيارة', 'over': 'على مدى',
 'full-tank bills': 'فواتير خزان كامل', 'provisional figure for': 'رقم مؤقت لـ', 'traffic': 'حركة المرور', "learned from this car's fuel bills": 'محسوب من فواتير وقود هذه السيارة', 'city driving': 'قيادة داخل المدينة', 'AED/L': 'درهم/لتر', 'Version (staff see "New version available" when it is newer than theirs)': 'رقم الإصدار (يظهر للموظفين «يتوفر إصدار جديد» إذا كان أحدث من إصدارهم)', 'iPhone app uploaded': 'تم رفع تطبيق آيفون', 'AltStore updates list address (add once in AltStore → Sources on each iPhone)': 'عنوان قائمة التحديثات في AltStore (يُضاف مرة واحدة في AltStore ← Sources على كل آيفون)', 'Copy': 'نسخ', 'Choose the FuelTrack.ipa file first': 'اختر ملف FuelTrack.ipa أولاً', "Driver's note:": 'ملاحظة السائق:', 'Add the registration card later': 'إضافة بطاقة التسجيل لاحقاً', 'Upload registration card (needed before trips)': 'رفع بطاقة التسجيل (مطلوبة قبل الرحلات)', 'You can upload the registration card later. Trips can only be recorded after it is uploaded.': 'يمكنك رفع بطاقة التسجيل لاحقاً. لا يمكن تسجيل الرحلات إلا بعد رفعها.',
  'My dashboard: your trips, the Tarahum fuel in your car, your allowance and your requests at a glance.': 'لوحتي: رحلاتك ووقود تراحم في سيارتك وبدلك وطلباتك في لمحة واحدة.',
  'Overview: every driver you are responsible for, with anything that needs attention first.': 'نظرة عامة: كل السائقين الذين تتابعهم، مع ما يحتاج إلى انتباه أولاً.',
  'Trips: every work trip recorded in the app, with its route, distance and fuel.': 'الرحلات: كل رحلة عمل مسجّلة في التطبيق مع مسارها ومسافتها ووقودها.',
  'Fuel bills: the receipts photographed in the app, with what was read from each one.': 'فواتير الوقود: الفواتير المصوّرة في التطبيق مع ما قُرئ من كل منها.',
  'Top-up requests: card top-ups and fuel reimbursements waiting for you. Open one to see the trips, bills, invoice and history before you decide.': 'طلبات التعبئة: تعبئات البطاقة وطلبات استرداد الوقود بانتظارك. افتح أي طلب لرؤية الرحلات والفواتير والفاتورة والسجل قبل اتخاذ القرار.',
  'Top-up requests: ask for a card top-up and follow each approval step. Fuel you paid yourself is claimed in the app under Fuel reimbursement.': 'طلبات التعبئة: اطلب تعبئة البطاقة وتابع كل مرحلة اعتماد. الوقود الذي دفعته بنفسك يُطالب به في التطبيق من خلال استرداد مبلغ الوقود.',
  "Vehicle allowance: AED 10 per qualifying work trip. Approve each person's monthly total here.": 'بدل استخدام السيارة: 10 دراهم لكل رحلة عمل مؤهلة. اعتمد المجموع الشهري لكل موظف من هنا.',
  'Vehicle allowance: AED 10 for every qualifying work trip, paid monthly with your salary.': 'بدل استخدام السيارة: 10 دراهم عن كل رحلة عمل مؤهلة، يُصرف شهرياً مع راتبك.',
  'Findings: anything the system flagged that needs an explanation.': 'الملاحظات: كل ما رصده النظام ويحتاج إلى توضيح.',
  'Reports: export trips, bills, work vs personal use, top-ups and the audit pack for any period.': 'التقارير: صدّر الرحلات والفواتير واستخدام العمل مقابل الشخصي والتعبئات وحزمة التدقيق لأي فترة.',
  'Notifications: approvals, top-ups and messages appear here.': 'الإشعارات: تظهر هنا الاعتمادات والتعبئات والرسائل.',
  'Switch between English and Arabic at any time.': 'بدّل بين العربية والإنجليزية في أي وقت.',
  'You are ready. Record trips and fuel bills with the FuelTrack app on your phone. Press ? to see this tour again.': 'أنت جاهز. سجّل الرحلات وفواتير الوقود بتطبيق FuelTrack على هاتفك. اضغط ؟ لعرض هذه الجولة مرة أخرى.',
  'Vehicle allowance': 'بدل استخدام السيارة', 'Agreements': 'الاتفاقيات', 'Staff agreements': 'اتفاقيات الموظفين',
  'Mark approved as paid': 'تعيين المعتمد كمدفوع', 'Export (CSV)': 'تصدير (CSV)', 'This month so far': 'هذا الشهر حتى الآن', 'Waiting': 'بانتظار',
  'trips with an open finding': 'رحلات عليها ملاحظة مفتوحة', 'Amount (AED)': 'المبلغ (درهم)', 'Not approved': 'غير معتمد', 'Paid': 'مدفوع',
  'No qualifying trips for this month.': 'لا توجد رحلات مؤهلة لهذا الشهر.', 'Total': 'الإجمالي',
  'Edit and publish a new version': 'تعديل ونشر إصدار جديد', 'Signed': 'موقّع', 'Not signed yet': 'لم يوقّع بعد', 'Reference': 'المرجع',
  'HR verified': 'تحقق الموارد البشرية', 'Verify': 'تحقق', 'Verified': 'تم التحقق', 'Open signed form': 'فتح النموذج الموقّع',
  'Publishing a new version asks every employee to read and sign it again at their next sign-in.': 'نشر إصدار جديد يطلب من كل موظف قراءته وتوقيعه مجدداً عند تسجيل الدخول التالي.',
  'Agreement text (English)': 'نص الاتفاقية (الإنجليزية)', 'Agreement text (Arabic)': 'نص الاتفاقية (العربية)',
  'Statements to tick (English, one per line)': 'الإقرارات (الإنجليزية، سطر لكل إقرار)', 'Statements to tick (Arabic, one per line)': 'الإقرارات (العربية، سطر لكل إقرار)',
  'Publish new version': 'نشر الإصدار الجديد', 'Fuel reimbursement': 'استرداد مبلغ الوقود', 'Fuel paid personally': 'وقود مدفوع شخصياً',
  'Invoice date': 'تاريخ الفاتورة', 'Station': 'المحطة', 'Invoice no.': 'رقم الفاتورة', 'Plate on invoice': 'اللوحة في الفاتورة',
  'Reason card not used': 'سبب عدم استخدام البطاقة', 'Terms accepted': 'قبول الشروط', 'Signature': 'التوقيع', 'does not match': 'لا تطابق',
  'First reimbursement claim in 12 months.': 'أول طلب استرداد خلال 12 شهراً.',
  'Reimbursement should be an exception: top-ups are not being requested in time.': 'يجب أن يكون الاسترداد استثناءً: لا تُطلب التعبئة في الوقت المناسب.',
  'Mark processed for payment': 'تعيين كمُعالج للصرف', 'Mark processed': 'تعيين كمُعالج', 'Processed': 'تمت المعالجة',
  "The claim goes to finance to be paid with the employee's next salary.": 'يُحال الطلب إلى المالية لصرفه مع الراتب التالي للموظف.',
  'Processed for payment with salary': 'عولج للصرف مع الراتب', 'No invoice photo': 'لا توجد صورة للفاتورة',
  'Usage since the previous bill': 'الاستهلاك منذ الفاتورة السابقة', 'Km driven': 'المسافة المقطوعة', 'Work trips logged': 'رحلات العمل المسجلة',
  'Consumption': 'الاستهلاك', 'Shown when this and the previous bill are both full-tank fills': 'يظهر عندما تكون هذه الفاتورة والسابقة تعبئة كاملة',
  'Receipt for another vehicle': 'فاتورة لمركبة أخرى', 'Not a Tarahum card': 'ليست بطاقة تراحم', 'Photo differs from bill': 'الصورة تختلف عن الفاتورة',
  'Read from the receipt photo': 'المقروء من صورة الفاتورة', 'Plate on receipt': 'اللوحة في الفاتورة', 'Sale transaction': 'رقم عملية البيع',
  'Amount before VAT': 'المبلغ قبل الضريبة', 'Auth code': 'رمز التفويض', 'Site / pump': 'المحطة / المضخة', 'Customer': 'العميل', 'Payment': 'الدفع',
  'Receipt maths checks out': 'حسابات الفاتورة صحيحة', 'Locked': 'مقفل', 'No consent yet': 'لم يوافق بعد', 'Has not accepted the location notice in the app yet': 'لم يوافق على إشعار تتبّع الموقع في التطبيق بعد',
  'Wrong username or password.': 'اسم المستخدم أو كلمة المرور غير صحيحة.',
  // ---- team & live (new pages)
  'My team': 'فريقي', 'Team': 'الفريق',
  // ---- v0.12 fleet collections (office portal)
  '+ Add record': '+ إضافة سجل', 'Add record': 'إضافة سجل', 'Edit record': 'تعديل السجل', 'Acquired by Tarahum': 'تاريخ امتلاك تراحم', 'Acquired on': 'تاريخ الامتلاك',
  'All rejected items': 'كل المواد المرفوضة', 'All stops on the route': 'كل المحطات على المسار', 'All vehicles': 'كل المركبات', 'Area': 'المنطقة', 'Areas': 'المناطق',
  'By donor': 'حسب المتبرع', 'By item type': 'حسب نوع المادة', 'Calls': 'المكالمات', 'Collections': 'عمليات الجمع', 'Condition': 'الحالة', 'Count': 'العدد',
  'Cost AED (incl. VAT)': 'التكلفة بالدرهم (شاملة الضريبة)', 'Cost and history report': 'تقرير التكاليف والسجل', 'Cost per km': 'التكلفة لكل كم',
  'Document': 'المستند', 'Documents and records': 'المستندات والسجلات', 'Donor visits': 'زيارات المتبرعين', 'Donors uploaded': 'تم رفع المتبرعين',
  'Drive': 'القيادة', 'Driven km': 'الكيلومترات المقطوعة', 'Due': 'مستحق', 'Due in 30 days': 'مستحق خلال 30 يوماً', 'Due soon': 'مستحق قريباً', 'Overdue': 'متأخر',
  'ENOC VIP statement': 'كشف ENOC VIP', 'Upload ENOC VIP statement': 'رفع كشف ENOC VIP',
  "Each vehicle's fuel figure is measured from these litres once it has 500 km of odometer readings.": 'يُقاس معدل استهلاك كل مركبة من هذه اللترات بعد توفر قراءات عداد لمسافة 500 كم.',
  'Estimated value (low end)': 'القيمة التقديرية (الحد الأدنى)', 'Estimated value of in-kind donations collected': 'القيمة التقديرية للتبرعات العينية المجموعة',
  'Everything was read.': 'تمت قراءة كل شيء.', 'Excel template': 'نموذج Excel', 'Upload Excel': 'رفع ملف Excel',
  'Filled in from the document. Correct anything that is wrong, then confirm.': 'تمت التعبئة من المستند. صحّح أي خطأ ثم أكّد.',
  'From ENOC VIP statements where uploaded, otherwise estimated from the working days.': 'من كشوف ENOC VIP عند رفعها، وإلا فهو تقديري من أيام العمل.',
  'Fuel cost by month (AED)': 'تكلفة الوقود حسب الشهر (درهم)', 'Fuel figure': 'معدل الاستهلاك', 'Generate report': 'إنشاء التقرير', 'View report': 'عرض التقرير',
  'Insurance expires': 'انتهاء التأمين', 'Registration expires': 'انتهاء التسجيل', 'Item': 'المادة', 'Items by type': 'المواد حسب النوع', 'Items collected': 'المواد المجموعة',
  'Last 12 months spend': 'الإنفاق في آخر 12 شهراً', 'Loading': 'التحميل', 'Locations visited': 'المواقع التي تمت زيارتها', 'Maintenance': 'الصيانة',
  'Map unavailable.': 'الخريطة غير متاحة.', 'Market value (estimate)': 'القيمة السوقية (تقديرية)', 'Next service at (km)': 'الصيانة القادمة عند (كم)',
  'Next service date': 'تاريخ الصيانة القادمة', 'No item photos on this day.': 'لا توجد صور مواد في هذا اليوم.', 'No items in this period.': 'لا توجد مواد في هذه الفترة.',
  'No rejected items in this period.': 'لا توجد مواد مرفوضة في هذه الفترة.', 'No vehicles.': 'لا توجد مركبات.', 'None': 'لا شيء', 'None yet': 'لا شيء بعد',
  "Nothing yet. Upload the vehicle's documents to build its history.": 'لا شيء بعد. ارفع مستندات المركبة لبناء سجلها.', 'Odometer km': 'قراءة العداد (كم)',
  'Other stops': 'توقفات أخرى', 'Outcome': 'النتيجة', 'Petrol grade': 'نوع البنزين', 'Pin corrected': 'تم تصحيح الموقع', 'Planned km': 'الكيلومترات المخططة',
  'Purchase price AED': 'سعر الشراء (درهم)', 'Reference no.': 'الرقم المرجعي', 'Register': 'سجل المركبة', 'Save register': 'حفظ سجل المركبة',
  'Regular donors (2 or more collections)': 'متبرعون منتظمون (عمليتا جمع أو أكثر)', 'Rejected items': 'المواد المرفوضة',
  'Renewals and services (next 60 days)': 'التجديدات والصيانة (الأيام الستون القادمة)', 'Renewals and services due': 'التجديدات والصيانة المستحقة', 'Due soon': 'مستحق قريباً',
  'Saved reports': 'التقارير المحفوظة', 'Service': 'صيانة دورية', 'Repair': 'إصلاح', 'Tyres': 'إطارات', 'Registration': 'التسجيل', 'Insurance': 'التأمين', 'Permit': 'تصريح',
  'Purchase': 'شراء', 'Fine': 'مخالفة', 'Accident': 'حادث', 'Service every (km)': 'الصيانة كل (كم)', 'Service every (months)': 'الصيانة كل (شهر)', 'Share': 'مشاركة',
  'Spend per vehicle (costliest first)': 'الإنفاق لكل مركبة (الأعلى تكلفة أولاً)', 'Stops: planned against actual': 'المحطات: المخطط مقابل الفعلي',
  'The pin was moved to where the van stopped on an earlier visit': 'نُقل الموقع إلى حيث توقفت المركبة في زيارة سابقة', 'Timeline': 'السجل الزمني', 'Title': 'العنوان',
  'To confirm': 'بانتظار التأكيد', 'Top donors': 'أكثر المتبرعين', 'Total AED': 'الإجمالي (درهم)', 'Upload document': 'رفع مستند', 'Value AED': 'القيمة (درهم)',
  'Value AED (est.)': 'القيمة (درهم، تقديرية)', 'Valid until (registration, insurance, permit)': 'صالح حتى (التسجيل، التأمين، التصريح)',
  "Values are estimates at the low end of typical UAE second-hand prices for each item's condition.": 'القيم تقديرية عند الحد الأدنى لأسعار المستعمل المعتادة في الإمارات حسب حالة كل مادة.',
  'What': 'البند', '‹ Vehicles': '‹ المركبات', '▶ recording': '▶ تسجيل صوتي', 'In use': 'قيد الاستخدام', 'In the workshop': 'في الورشة', 'Off the road': 'خارج الخدمة',
  'Waiting for donor': 'بانتظار المتبرع', 'Driving': 'في الطريق', 'Nearby': 'بالقرب', 'Waiting': 'انتظار', 'Done here': 'تم هنا', 'Reports': 'التقارير', 'Costs': 'التكاليف',
  'Confirm and save': 'تأكيد وحفظ', 'Check what the document says': 'راجع ما في المستند', 'Estimate now': 'التقدير الآن', 'Try again': 'حاول مرة أخرى', 'Reading…': 'جارٍ القراءة…',
  'Delete this record? The document file is kept on the server.': 'حذف هذا السجل؟ يبقى ملف المستند محفوظاً على الخادم.',
  'Add the VIP tag number to the vehicle and upload again.': 'أضف رقم شريحة VIP إلى المركبة ثم ارفع الملف مرة أخرى.',
  'AED · low end of UAE second-hand prices': 'درهم · الحد الأدنى لأسعار المستعمل في الإمارات',
  'Workshop / company': 'الورشة / الشركة', 'Details': 'التفاصيل', 'Wait': 'الانتظار', 'Waited': 'مدة الانتظار',
  // ---- v0.12 settings, cars and own-pocket fuel
  'AI services': 'خدمات الذكاء الاصطناعي', 'Anthropic (Claude) API key': 'مفتاح Anthropic (Claude)', 'Claude model': 'نموذج Claude', 'Speech-to-text model': 'نموذج تحويل الكلام إلى نص',
  'OpenAI API key (voice notes to text)': 'مفتاح OpenAI (تحويل الرسائل الصوتية إلى نص)', 'Google Maps key (optional, road distances)': 'مفتاح Google Maps (اختياري، مسافات الطرق)',
  'Save AI settings': 'حفظ إعدادات الذكاء الاصطناعي', 'Saved keys': 'المفاتيح المحفوظة', 'Leave a key empty to keep the saved one.': 'اترك المفتاح فارغاً للإبقاء على المفتاح المحفوظ.',
  'Used for item photos, reading vehicle documents, market values, translating notes and turning voice notes into text. Keys stay on this server and are never sent to the phones. Without them the app still works, and the office fills those details in by hand.':
    'تُستخدم لصور المواد وقراءة مستندات المركبات والقيم السوقية وترجمة الملاحظات وتحويل الرسائل الصوتية إلى نص. تبقى المفاتيح على هذا الخادم ولا تُرسل إلى الهواتف أبداً. يعمل التطبيق بدونها، ويُدخل المكتب هذه التفاصيل يدوياً.',
  "Maker's L/100": 'معدل الشركة لكل 100 كم', 'Figure used': 'المعدل المستخدم', 'Measured (check)': 'المقاس (للتحقق)', 'not enough bills yet': 'لا توجد فواتير كافية بعد',
  'Where the maker’s figure comes from (needed when you change it)': 'مصدر معدل الشركة المصنّعة (مطلوب عند تغييره)',
  'Recalculate trips from (when the figure changes)': 'إعادة حساب الرحلات من (عند تغيير المعدل)', 'Say where the new maker’s figure comes from.': 'اذكر مصدر معدل الشركة المصنّعة الجديد.',
  'trips recalculated': 'رحلة أعيد حسابها', 'Maker’s figure (car list)': 'معدل الشركة المصنّعة (قائمة السيارات)', 'Estimate from engine size': 'تقدير حسب سعة المحرك',
  'Set by the office': 'حدده المكتب', 'Own pocket': 'على حسابه', 'Paid from own pocket': 'مدفوعة على حسابه الخاص', 'paid back from own pocket': 'سُدّدت على الحساب الخاص',
  'paid from own pocket': 'مدفوعة على الحساب الخاص', 'Own fuel in car (est.)': 'الوقود الخاص في السيارة (تقديري)', 'used for personal driving': 'استُخدمت للقيادة الشخصية', 'own': 'خاص',
};

// Phrases with numbers in them: [pattern, Arabic]
const AR_PATTERNS = [
  [/^while moving · top ([\d,—]+)$/, (m) => `أثناء الحركة · الأعلى ${m[1]}`],
  [/^([\d,]+) trips · \+ (.+) idling$/, (m) => `${m[1]} رحلات · + ${m[2]} توقف`],
  [/^([\d.,]+) L \/ 100 km · AED ([\d.,]+)$/, (m) => `${m[1]} ل / 100 كم · ${m[2]} درهم`],
  [/^([\d]+) h ([\d]+) m$/, (m) => `${m[1]} س ${m[2]} د`],
  [/^([\d]+) m$/, (m) => `${m[1]} د`],
  // fleet (v0.10)
  [/^([\d,]+) m from donor$/, (m) => `${m[1]} م من المتبرع`],
  [/^Driving ([\d,]+) km\/h$/, (m) => `يقود ${m[1]} كم/س`],
  [/^At (.+)$/, (m) => `عند ${m[1]}`],
  [/^Out with (.+)$/, (m) => `في الخارج مع ${m[1]}`],
  [/^(\d+) collected \/ (\d+)$/, (m) => `${m[1]} مستلم / ${m[2]}`],
  [/^([\d,]+) min ago$/, (m) => `قبل ${m[1]} دقيقة`],
  [/^([\d,]+) vehicles$/, (m) => `${m[1]} مركبات`],
  [/^Edit (.+)$/, (m) => `تعديل ${m[1]}`],
  [/^Approved in (\d{4}-\d{2})$/, (m) => `اعتُمدت في ${m[1]}`],
  [/^Shorter than (\d+) km \(([\d.]+) km\)$/, (m) => `أقصر من ${m[1]} كم (${m[2]} كم)`],
  [/^More than (\d+) trips that day$/, (m) => `أكثر من ${m[1]} رحلات في ذلك اليوم`],

  [/^Version (\d+)\.0 · Please read the agreement, tick each statement and sign at the end\.$/, 'الإصدار $1.0 · يرجى قراءة الاتفاقية، ووضع علامة على كل إقرار، ثم التوقيع في النهاية.'],
  [/^Welcome to FuelTrack, (.+)\. This short tour shows where everything is\.$/, 'مرحباً بك في FuelTrack يا $1. تُريك هذه الجولة القصيرة مكان كل شيء.'],
  [/^Signed · reference (.+)$/, 'تم التوقيع · المرجع $1'],
  [/^Version (\d+)\.0 · (\d+) of (\d+) signed$/, 'الإصدار $1.0 · وقّع $2 من $3'],
  [/^Publish version (\d+)\.0$/, 'نشر الإصدار $1.0'],
  [/^Version (\d+)\.0 published$/, 'تم نشر الإصدار $1.0'],
  [/^AED (\d+) per qualifying work trip \(at least 2 km, max 4 a day\), approved monthly by the direct manager\.$/, '$1 درهم لكل رحلة عمل مؤهلة (10 كم على الأقل، وبحد أقصى 4 رحلات يومياً)، يعتمدها المدير المباشر شهرياً.'],
  [/^qualifying trips · AED ([\d,.]+)$/, 'رحلات مؤهلة · $1 درهم'],
  [/^(\d+) marked as paid$/, 'تم تعيين $1 كمدفوع'],
  [/^\(claimed (\d+) days later, limit 30\)$/, '(طُلب بعد $1 يوم، والحد 30)'],
  [/^matches (.+)$/, 'تطابق $1'],
  [/^(\d+) earlier claims? in 12 months \(([\d,.]+) AED\)\.$/, '$1 طلبات سابقة خلال 12 شهراً ($2 درهم).'],
  [/^≈ ([\d,]+) km of work driving · full tank ([\d,]+) L ≈ ([\d,]+) km at ([\d.]+) L\/100 km$/, '≈ $1 كم من قيادة العمل · الخزان الممتلئ $2 لتر ≈ $3 كم بمعدل $4 لتر/100 كم'],
  [/^≈ ([\d,]+) km of work driving$/, '≈ $1 كم من قيادة العمل'],
  [/^([\d,.]+) AED of card fuel used outside work trips$/, '$1 درهم من وقود البطاقة استُخدم خارج رحلات العمل'],
  [/^([\d,.]+) AED since last top-up$/, '$1 درهم منذ آخر تعبئة'],
  [/^\+([\d,.]+) awaiting approval$/, '+$1 بانتظار الاعتماد'],
  [/^([\d,.]+) km not logged as work$/, '$1 كم غير مسجلة كعمل'],
  [/^Vehicle on receipt: (.+)$/, 'المركبة في الفاتورة: $1'],
  [/^Locked after 5 wrong passwords until (.+)\. Press Save to unlock now \(reset the password too if they forgot it\)\.$/, 'مقفل بعد 5 محاولات خاطئة حتى $1. اضغط حفظ لفتحه الآن (وأعد تعيين كلمة المرور إن نسيها).'],
  [/^Accepted the location-tracking notice on (.+)\.$/, 'وافق على إشعار تتبّع الموقع بتاريخ $1.'],
  [/^Too many wrong passwords\. Try again in (\d+) min, or ask the admin to unlock your account\.$/, 'محاولات خاطئة كثيرة. حاول مرة أخرى بعد $1 دقيقة، أو اطلب من المسؤول فتح حسابك.'],
  [/^Too many wrong passwords\. Your account is locked for (\d+) min, or ask the admin to unlock it\.$/, 'محاولات خاطئة كثيرة. تم قفل حسابك لمدة $1 دقيقة، أو اطلب من المسؤول فتحه.'],
  [/^(\d+) trips? · ([\d.,]+) km$/, '$1 رحلة · $2 كم'],
  [/^(\d+) trips · ([\d.,]+) km · ([\d.,]+) L$/, '$1 رحلة · $2 كم · $3 لتر'],
  [/^([\d.,]+) km · ([\d.,]+) L$/, '$1 كم · $2 لتر'],
  [/^(\d+) people · (\d+) drivers using the app$/, '$1 شخص · $2 سائق يستخدمون التطبيق'],
  [/^(\d+) to review$/, '$1 للمراجعة'],
  [/^(\d+) bills?$/, '$1 فاتورة'],
  [/^(\d+) trips?$/, '$1 رحلة'],
  [/^(\d+) min$/, '$1 د'],
  [/^Approve as (.+)$/, 'اعتماد بصفة $1'],
  [/^⚠ (\d+) top-up requests? needs? your reply\.$/, '⚠ $1 طلب تعبئة بانتظار ردّك.'],
  [/^Open (.+)’s monthly report →$/, 'فتح التقرير الشهري لـ $1 ←'],
  [/^ENOC card — (.+)$/, 'بطاقة إينوك — $1'],
  [/^Processed by procurement$/, 'تمت المعالجة من المشتريات'],
  [/^([\d.]+) L filled but (?:the|this) car's tank holds only ([\d.]+) L(.*)$/, (m) => `تمت تعبئة ${m[1]} لتر بينما سعة خزان السيارة ${m[2]} لتر فقط${m[3] ? ' — قد يكون الوقود ذهب إلى مركبة أو وعاء آخر.' : '.'}`],
  [/^Odometer shows ([\d.]+) km but (?:GPS recorded|the GPS route is) ([\d.]+) km(?: \((\d+)% difference\))?\.?$/, (m) => `العداد يُظهر ${m[1]} كم بينما سجّل GPS ${m[2]} كم${m[3] ? ` (فرق ${m[3]}%)` : ''}.`],
  [/^Fuel bought is ([\d.,]+) AED \((\d+)%\) more than the logged trips need(?:\. The limit is | \(limit )(\d+)%\)?\.$/, 'الوقود المشترى أكثر بـ $1 درهم ($2%) مما تحتاجه الرحلات المسجلة. الحد المسموح $3%.'],
  [/^The card should still have about ([\d.,]+) AED(?: left)? from the last top-up\.$/, 'يُفترض أن يتبقى في البطاقة نحو $1 درهم من آخر تعبئة.'],
  [/^(\d+) findings? on trips or bills still needs? an explanation\.$/, '$1 ملاحظة على الرحلات أو الفواتير ما زالت بحاجة إلى توضيح.'],
  [/^(.+) requests ([\d.,]+) AED\.$/, '$1 يطلب $2 درهم.'],
  [/^Public page where staff and reviewers download the apps:$/, 'الصفحة العامة التي ينزّل منها الموظفون والمراجعون التطبيقات:'],
];

// Words that stay in English inside Arabic text (product and technical names)
const _keepLatin = /\b(FuelTrack|Tarahum|ENOC|GPS|Excel|CSV|PDF|AED|km|AltStore|TestFlight|GitHub|Android|iPhone|iOS|Wi-Fi|Mulkiya|Sources|Refresh|All|My|Apps|Update|OCR|ID|VIP|L)\b/g;

const _arKeys = Object.keys(AR).filter((k) => k.length > 1 && /[A-Za-z]/.test(k)).sort((a, b) => b.length - a.length);
const _arRe = {};
const _esc = (s) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

/** English text -> Arabic (when Arabic is selected). Unknown words stay as they are. */
function tr(text) {
  if (LANG !== 'ar' || text == null) return text;
  const str = String(text);
  const core = str.trim();
  if (!core || !/[A-Za-z]/.test(core)) return str;
  if (Object.prototype.hasOwnProperty.call(AR, core)) return str.replace(core, AR[core]);
  for (const [re, to] of AR_PATTERNS) if (re.test(core)) return str.replace(core, typeof to === 'function' ? to(core.match(re)) : core.replace(re, to));
  // known phrases inside longer text (longest first, whole words only)
  let out = core;
  for (const k of _arKeys) {
    if (out.indexOf(k) < 0) continue;
    const re = _arRe[k] || (_arRe[k] = new RegExp('(^|[^A-Za-z])' + _esc(k) + '(?=$|[^A-Za-z])', 'g'));
    out = out.replace(re, (m, pre) => pre + AR[k]);
    if (!/[A-Za-z]{3}/.test(out)) break;
  }
  // Never show half-translated sentences ("needs ردّك"): if ordinary English words are left, keep the whole sentence in English
  if (/\b[a-z][a-z'’]{2,}\b/.test(out.replace(_keepLatin, ''))) return str;
  return out === core ? str : str.replace(core, out);
}

/** Translates every text node and visible attribute under root. */
function translateTree(root) {
  if (LANG !== 'ar' || !root) return;
  if (root.nodeType === Node.TEXT_NODE) { const t = tr(root.nodeValue); if (t !== root.nodeValue) root.nodeValue = t; return; }
  if (root.nodeType !== Node.ELEMENT_NODE) return;
  const skip = (el) => el.closest && el.closest('script,style,textarea,[data-noi18n],.leaflet-container .leaflet-tile-pane');
  const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT, null);
  const nodes = [];
  while (walker.nextNode()) nodes.push(walker.currentNode);
  for (const n of nodes) {
    if (n.parentElement && skip(n.parentElement)) continue;
    const t = tr(n.nodeValue); if (t !== n.nodeValue) n.nodeValue = t;
  }
  const els = root.querySelectorAll ? [root, ...root.querySelectorAll('[placeholder],[title],[aria-label],input[type=button],input[type=submit]')] : [];
  for (const el of els) {
    if (!el.getAttribute) continue;
    for (const a of ['placeholder', 'title', 'aria-label']) {
      const v = el.getAttribute(a); if (v) { const t = tr(v); if (t !== v) el.setAttribute(a, t); }
    }
  }
}

if (LANG === 'ar') {
  const obs = new MutationObserver((muts) => {
    for (const m of muts) {
      if (m.type === 'characterData') translateTree(m.target);
      else m.addedNodes.forEach((n) => translateTree(n));
    }
  });
  document.addEventListener('DOMContentLoaded', () => {
    translateTree(document.body);
    obs.observe(document.body, { childList: true, subtree: true, characterData: true });
  });
  const _confirm = window.confirm.bind(window), _alert = window.alert.bind(window);
  window.confirm = (m) => _confirm(tr(m));
  window.alert = (m) => _alert(tr(m));
}

/** "English | العربية" switch; the page reloads in the chosen language and remembers it. */
function langSwitch() {
  return `<div class="lang-switch" data-noi18n><button type="button" data-lang="en" class="${LANG === 'en' ? 'on' : ''}">English</button><button type="button" data-lang="ar" class="${LANG === 'ar' ? 'on' : ''}">العربية</button></div>`;
}
function wireLangSwitch(root = document) {
  root.querySelectorAll('[data-lang]').forEach((b) => b.onclick = () => {
    localStorage.setItem('ft_lang', b.dataset.lang);
    location.reload();
  });
}
/** Locale for dates and numbers (Western digits, Arabic month names in Arabic). */
const LOCALE = LANG === 'ar' ? 'ar-AE-u-nu-latn' : 'en-GB';
