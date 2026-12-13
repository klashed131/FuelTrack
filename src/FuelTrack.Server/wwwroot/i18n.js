// FuelTrack - Arabic / English for the dashboard.
// The page is written in English; when Arabic is chosen, every piece of text on screen is translated
// as it appears (exact phrase first, then known phrases inside longer text). The choice is remembered.
// (c) 2026 Faraz Moula. All rights reserved.
'use strict';

const LANG = localStorage.getItem('ft_lang') === 'ar' ? 'ar' : 'en';
document.documentElement.lang = LANG;
document.documentElement.dir = LANG === 'ar' ? 'rtl' : 'ltr';

/* eslint-disable quote-props */
const AR = {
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
  'Usage since the previous bill': 'الاستهلاك منذ الفاتورة السابقة', 'Km driven': 'المسافة المقطوعة', 'Work trips logged': 'رحلات العمل المسجلة',
  'Consumption': 'الاستهلاك', 'Shown when this and the previous bill are both full-tank fills': 'يظهر عندما تكون هذه الفاتورة والسابقة تعبئة كاملة',
  'Receipt for another vehicle': 'فاتورة لمركبة أخرى', 'Not a Tarahum card': 'ليست بطاقة تراحم', 'Photo differs from bill': 'الصورة تختلف عن الفاتورة',
  'Read from the receipt photo': 'المقروء من صورة الفاتورة', 'Plate on receipt': 'اللوحة في الفاتورة', 'Sale transaction': 'رقم عملية البيع',
  'Amount before VAT': 'المبلغ قبل الضريبة', 'Auth code': 'رمز التفويض', 'Site / pump': 'المحطة / المضخة', 'Customer': 'العميل', 'Payment': 'الدفع',
  'Receipt maths checks out': 'حسابات الفاتورة صحيحة', 'Locked': 'مقفل', 'No consent yet': 'لم يوافق بعد', 'Has not accepted the location notice in the app yet': 'لم يوافق على إشعار تتبّع الموقع في التطبيق بعد',
  'Wrong username or password.': 'اسم المستخدم أو كلمة المرور غير صحيحة.',
  // ---- team & live (new pages)
  'My team': 'فريقي', 'Team': 'الفريق',
};

// Phrases with numbers in them: [pattern, Arabic]
const AR_PATTERNS = [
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
];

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
  for (const [re, to] of AR_PATTERNS) if (re.test(core)) return str.replace(core, core.replace(re, to));
  // known phrases inside longer text (longest first, whole words only)
  let out = core;
  for (const k of _arKeys) {
    if (out.indexOf(k) < 0) continue;
    const re = _arRe[k] || (_arRe[k] = new RegExp('(^|[^A-Za-z])' + _esc(k) + '(?=$|[^A-Za-z])', 'g'));
    out = out.replace(re, (m, pre) => pre + AR[k]);
    if (!/[A-Za-z]{3}/.test(out)) break;
  }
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
