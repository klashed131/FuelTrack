// Arabic text for the FuelTrack app. (c) 2026 Faraz Moula. All rights reserved.

class ArPattern {
  final RegExp re;
  final String Function(RegExpMatch m) to;
  ArPattern(String pattern, this.to) : re = RegExp(pattern);
}

/// Phrases that contain numbers or names.
final arPatterns = <ArPattern>[
  ArPattern(r'^This receipt is for vehicle (.+), which is not your registered car\. It will be flagged for checking\.$',
      (m) => 'هذه الفاتورة للمركبة ${m[1]}، وهي ليست سيارتك المسجلة. سيتم تمييزها للتدقيق.'),
  ArPattern(r'^Vehicle on receipt: (.+)$', (m) => 'المركبة في الفاتورة: ${m[1]}'),
  ArPattern(r'^I, (.*), have read this notice and agree that my location is recorded during work trips\.$',
      (m) => 'أنا ${m[1]}، قرأت هذا الإشعار وأوافق على تسجيل موقعي أثناء رحلات العمل.'),
  ArPattern(r"^You haven't moved for (\d+) minutes\. If you have arrived and finished, open FuelTrack and stop the trip\.$",
      (m) => 'لم تتحرك منذ ${m[1]} دقائق. إذا وصلت وانتهيت، افتح FuelTrack وأنهِ الرحلة.'),
  ArPattern(r'^(\d+) trips · ([\d.,]+) km · ([\d.,]+) L$', (m) => '${m[1]} رحلة · ${m[2]} كم · ${m[3]} لتر'),
  ArPattern(r'^(\d+) people · (\d+) driving now$', (m) => '${m[1]} شخص · ${m[2]} يقودون الآن'),
  ArPattern(r'^(\d+) people$', (m) => '${m[1]} شخص'),
  ArPattern(r'^(\d+) to check$', (m) => '${m[1]} للتدقيق'),
  ArPattern(r'^(\d+) min ago$', (m) => 'قبل ${m[1]} دقيقة'),
  ArPattern(r'^(\d+) h ago$', (m) => 'قبل ${m[1]} ساعة'),
  ArPattern(r'^Driving now · (\d+) km/h$', (m) => 'يقود الآن · ${m[1]} كم/س'),
  ArPattern(r'^Driving now · updated (.+)$', (m) => 'يقود الآن · آخر تحديث ${_ago(m[1]!)}'),
  ArPattern(r'^Last trip (.+?)( · (.+))?$', (m) => 'آخر رحلة ${_ago(m[1]!)}${m[3] == null ? '' : ' · ${m[3]}'}'),
  ArPattern(r'^Last known place: (.+) · (.+)$', (m) => 'آخر مكان معروف: ${m[1]} · ${_ago(m[2]!)}'),
  ArPattern(r'^Connected to (.+)$', (m) => 'متصل بـ ${m[1]}'),
  ArPattern(r'^No connection: (.+)$', (m) => 'لا يوجد اتصال: ${m[1]}'),
  ArPattern(r'^Good (morning|afternoon|evening), (.+)$',
      (m) => '${m[1] == 'morning' ? 'صباح الخير' : 'مساء الخير'}، ${m[2]}'),
  ArPattern(r'^(\d+) item\(s\) waiting to send · tap to send now$', (m) => '${m[1]} عنصر بانتظار الإرسال · اضغط للإرسال الآن'),
  ArPattern(r'^All data sent · last sync (.+)$', (m) => 'تم إرسال كل البيانات · آخر مزامنة ${m[1]}'),
  ArPattern(r'^since (.*)$', (m) => 'منذ ${m[1]}'),
  ArPattern(r'^Odometer ([\d.,—]+) km · GPS ([\d.,—]+) km · (.+)$', (m) => 'العداد ${m[1]} كم · GPS ${m[2]} كم · ${_ar(m[3]!)}'),
  ArPattern(r'^Odometer ([\d.,—]+) km · GPS ([\d.,—]+) km · ([\d.,—]+) L/100 km · ([\d.,—]+) AED/L$',
      (m) => 'العداد ${m[1]} كم · GPS ${m[2]} كم · ${m[3]} لتر/100 كم · ${m[4]} درهم/لتر'),
  ArPattern(r'^(.+) km · (.+) L · (.+) AED$', (m) => '${m[1]} كم · ${m[2]} لتر · ${m[3]} درهم'),
  ArPattern(r'^of ([\d.,]+) AED loaded$', (m) => 'من ${m[1]} درهم معبأة'),
  ArPattern(r'^([\d.,—-]+) AED$', (m) => '${m[1]} درهم'),
  ArPattern(r'^([\d.,—-]+) km$', (m) => '${m[1]} كم'),
  ArPattern(r'^([\d.,—-]+) L$', (m) => '${m[1]} لتر'),
  ArPattern(r'^([\d.,—-]+) km/h$', (m) => '${m[1]} كم/س'),
  ArPattern(r'^This is far from the expected ~([\d.,]+) km\. Please check carefully\.$', (m) => 'هذه القراءة بعيدة عن المتوقع (~${m[1]} كم). يرجى التحقق جيداً.'),
  ArPattern(r'^Expected about ([\d.,]+) km\. Check carefully or retake the photo\.$', (m) => 'المتوقع نحو ${m[1]} كم. تحقق جيداً أو أعد التصوير.'),
  ArPattern(r'^Expected about ([\d.,]+) km$', (m) => 'المتوقع نحو ${m[1]} كم'),
  ArPattern(r'^Use “(.+)”$', (m) => 'استخدام «${m[1]}»'),
  ArPattern(r'^(\d+) item\(s\) have not been sent yet and will be deleted from this phone\. You can sign in again any time\.$',
      (m) => '${m[1]} عنصر لم يُرسل بعد وسيُحذف من هذا الهاتف. يمكنك تسجيل الدخول مرة أخرى في أي وقت.'),
  ArPattern(r'^about ([\d.,]+) L/100 km · (.+) L tank$', (m) => 'نحو ${m[1]} لتر/100 كم · خزان ${m[2]} لتر'),
  ArPattern(r'^(\d+) models$', (m) => '${m[1]} طراز'),
  ArPattern(r'^Card ••(\d+)$', (m) => 'البطاقة ••${m[1]}'),
  ArPattern(r'^(.+) model$', (m) => 'طراز ${m[1]}'),
];

String _ago(String s) {
  if (s == 'just now') return 'الآن';
  final m = RegExp(r'^(\d+) (min|h) ago$').firstMatch(s);
  if (m != null) return m[2] == 'min' ? 'قبل ${m[1]} دقيقة' : 'قبل ${m[1]} ساعة';
  return s;
}

String _ar(String s) => arDict[s] ?? s;

const arDict = <String, String>{
  // v0.7 — consent, Android
  'Add missed trip': 'إضافة رحلة فائتة', 'Approve as work trip': 'اعتماد كرحلة عمل', 'Reject this trip': 'رفض هذه الرحلة', 'Reason for rejecting': 'سبب الرفض',
  'Added later by the driver, without GPS. It counts as work only after approval.': 'أضافها السائق لاحقاً بدون GPS. تُحتسب كعمل فقط بعد الاعتماد.',
  'Added later by the driver — rejected.': 'أضافها السائق لاحقاً — مرفوضة.', 'Added later by the driver — approved.': 'أضافها السائق لاحقاً — معتمدة.', 'Add a missed trip': 'إضافة رحلة فائتة',
  'Forgot to press Start? Add the trip here within 7 days. Your manager checks it, and it counts as work once approved.': 'نسيت الضغط على "ابدأ"؟ أضف الرحلة هنا خلال 7 أيام. سيتحقق منها مديرك، وتُحتسب كعمل بعد الاعتماد.',
  'Car': 'السيارة', 'Date': 'التاريخ', 'From (optional)': 'من (اختياري)', 'e.g. Office': 'مثال: المكتب',
  'To (where you went)': 'إلى (وجهتك)', 'Purpose': 'الغرض', 'e.g. Family visit, donation delivery': 'مثال: زيارة أسرة، توصيل تبرعات',
  'Distance (km, there and back)': 'المسافة (كم، ذهاباً وإياباً)', "Why wasn't it recorded?": 'لماذا لم تُسجَّل؟', 'e.g. Forgot to press Start': 'مثال: نسيت الضغط على ابدأ',
  'Send for approval': 'إرسال للاعتماد', 'Sending…': 'جارٍ الإرسال…', 'Add your car first.': 'أضف سيارتك أولاً.',
  'Enter where you went and the purpose of the trip.': 'أدخل وجهتك والغرض من الرحلة.', 'Enter the distance in km.': 'أدخل المسافة بالكيلومتر.',
  "Say briefly why the trip wasn't recorded.": 'اذكر باختصار سبب عدم تسجيل الرحلة.',
  'Sent to your manager. It counts as a work trip once approved.': 'أُرسلت إلى مديرك. تُحتسب رحلة عمل بعد الاعتماد.',
  'No connection. Try again when you are online.': 'لا يوجد اتصال. حاول مرة أخرى عند الاتصال بالإنترنت.',
  'Litres × price = total on the receipt ✓': 'اللترات × السعر = الإجمالي في الفاتورة ✓',
  'Location tracking notice': 'إشعار تتبّع الموقع',
  'Before your first trip, please read how FuelTrack uses your location.': 'قبل رحلتك الأولى، يرجى قراءة كيفية استخدام FuelTrack لموقعك.',
  'Your location is recorded only while a work trip is running — from when you press Start until you press Stop.': 'يُسجَّل موقعك فقط أثناء رحلة العمل — من لحظة الضغط على "ابدأ" حتى الضغط على "إنهاء".',
  'Nothing is recorded when no trip is running, even if the app is open.': 'لا يُسجَّل أي شيء عند عدم وجود رحلة، حتى لو كان التطبيق مفتوحاً.',
  'For each trip we keep the route, distance, speed, stops and the odometer photos.': 'نحتفظ لكل رحلة بالمسار والمسافة والسرعة والتوقفات وصور العداد.',
  'Fuel receipt photos and amounts are kept to check fuel card use.': 'نحتفظ بصور فواتير الوقود ومبالغها للتحقق من استخدام بطاقة الوقود.',
  'Your direct manager, procurement and the system admin can see your trips and bills. Nobody else.': 'يمكن لمديرك المباشر وقسم المشتريات ومسؤول النظام فقط رؤية رحلاتك وفواتيرك. لا أحد غيرهم.',
  "The data is kept on Tarahum's own server and used only to manage the fuel cards and work travel.": 'تُحفظ البيانات على خادم تراحم الخاص وتُستخدم فقط لإدارة بطاقات الوقود وتنقلات العمل.',
  'Questions about this notice: contact HR or the procurement department.': 'للاستفسار عن هذا الإشعار: تواصل مع الموارد البشرية أو قسم المشتريات.',
  'Accept and continue': 'موافق ومتابعة',
  "Not now (trips can't be recorded)": 'ليس الآن (لا يمكن تسجيل الرحلات)',
  'Please accept the location notice to record trips.': 'يرجى الموافقة على إشعار الموقع لتسجيل الرحلات.',
  'On Android, a "FuelTrack is recording your trip" notification stays visible while a trip is running.': 'على أندرويد، يبقى إشعار "FuelTrack يسجّل رحلتك" ظاهراً أثناء الرحلة.',
  'FuelTrack is recording your trip': 'FuelTrack يسجّل رحلتك',
  'Your route is recorded until you stop the trip.': 'يُسجَّل مسارك حتى تنهي الرحلة.',
  'Turn on Location in the phone settings.': 'فعّل الموقع من إعدادات الهاتف.',
  'FuelTrack needs location access to record trips. Open Settings → Apps → FuelTrack → Permissions → Location → "Allow only while using the app".': 'يحتاج FuelTrack إلى الوصول للموقع لتسجيل الرحلات. افتح الإعدادات ← التطبيقات ← FuelTrack ← الأذونات ← الموقع ← "السماح فقط أثناء استخدام التطبيق".',
  'Camera access is off. Open Settings → Apps → FuelTrack → Permissions → Camera.': 'الوصول إلى الكاميرا متوقف. افتح الإعدادات ← التطبيقات ← FuelTrack ← الأذونات ← الكاميرا.',
  'Too many wrong passwords.': 'محاولات خاطئة كثيرة.',
  // connection / errors
  '(blocked by Cloudflare)': '(محظور من Cloudflare)', 'no answer within 12 s': 'لا رد خلال 12 ثانية', 'No answer from': 'لا رد من',
  'Could not connect to': 'تعذّر الاتصال بـ', 'Login failed (': 'فشل تسجيل الدخول (', 'Server error (': 'خطأ في الخادم (', 'Upload failed (': 'فشل الرفع (',
  'Server not reachable. Connect to office Wi-Fi or the internet.': 'لا يمكن الوصول إلى الخادم. اتصل بشبكة المكتب أو بالإنترنت.',
  'The server took too long to answer. Your data is saved and will be sent later.': 'تأخر الخادم في الرد. بياناتك محفوظة وسيتم إرسالها لاحقاً.',
  'Server not reachable. Your data is saved on the phone and will be sent later.': 'لا يمكن الوصول إلى الخادم. بياناتك محفوظة على الهاتف وسيتم إرسالها لاحقاً.',
  'Please log in again.': 'يرجى تسجيل الدخول مرة أخرى.', 'Server not reachable.': 'لا يمكن الوصول إلى الخادم.',
  'Could not reach the server. Check the address and that your phone is on the office Wi-Fi.': 'تعذّر الوصول إلى الخادم. تحقق من اتصالك بالإنترنت.',
  'Failed host lookup': 'تعذّر العثور على الخادم',
  'Faraz Moula. All rights reserved.': 'فراز مولا. جميع الحقوق محفوظة.', 'All rights reserved.': 'جميع الحقوق محفوظة.',
  'Tarahum Charity Foundation': 'مؤسسة تراحم الخيرية', 'Developed by': 'تطوير',

  // fuel grades
  'E-Plus 91': 'إي-بلس 91', 'Special 95': 'سبيشال 95', 'Super 98': 'سوبر 98', 'Diesel': 'ديزل',

  // odometer reading
  'Type the odometer reading shown in the photo.': 'اكتب قراءة العداد الظاهرة في الصورة.',
  'This is lower than the last reading. Please check carefully.': 'هذه القراءة أقل من القراءة السابقة. يرجى التحقق جيداً.',
  'Read clearly. Please confirm.': 'تمت القراءة بوضوح. يرجى التأكيد.', 'Please check the number before confirming.': 'يرجى التحقق من الرقم قبل التأكيد.',
  'Could not read the odometer. Move closer, avoid glare, and keep the numbers inside the box — or type the reading.': 'تعذّرت قراءة العداد. اقترب وتجنب الانعكاس واجعل الأرقام داخل الإطار — أو اكتب القراءة.',
  'Reading looks correct. Please confirm.': 'القراءة تبدو صحيحة. يرجى التأكيد.', 'Not sure about this reading. Please check it or retake the photo.': 'القراءة غير مؤكدة. يرجى التحقق منها أو إعادة التصوير.',
  'Fit the odometer numbers inside the box': 'اجعل أرقام العداد داخل الإطار', 'Fit the whole fuel receipt inside the frame': 'اجعل فاتورة الوقود كاملة داخل الإطار',
  'Move and resize the box over the odometer (drag the corner)': 'حرّك الإطار وغيّر حجمه فوق العداد (اسحب الزاوية)',
  'Read clearly': 'قراءة واضحة', 'Please check': 'يرجى التحقق', 'Not sure': 'غير مؤكد', 'Could not read': 'تعذّرت القراءة',
  'Confirm odometer': 'تأكيد قراءة العداد', 'Expected about': 'المتوقع نحو', 'Confirm reading': 'تأكيد القراءة', 'Retake photo': 'إعادة التصوير',
  'Camera access is off. Open iPhone Settings → FuelTrack → Camera.': 'الوصول إلى الكاميرا متوقف. افتح إعدادات iPhone ← FuelTrack ← الكاميرا.',
  'Camera error:': 'خطأ في الكاميرا:', 'Could not take the photo:': 'تعذّر التقاط الصورة:', 'Fuel receipt': 'فاتورة الوقود',
  "Can't read it? Type the number": 'لا يمكن القراءة؟ اكتب الرقم', 'Take photo': 'التقاط صورة',

  // sync & location
  'Everything is up to date.': 'كل البيانات محدّثة.', 'Still on your trip?': 'هل ما زلت في رحلتك؟',
  'Turn on Location Services in iPhone Settings.': 'فعّل خدمات الموقع من إعدادات iPhone.',
  'FuelTrack needs location access to record trips. Open Settings → FuelTrack → Location → "Always".': 'يحتاج FuelTrack إلى الوصول للموقع لتسجيل الرحلات. افتح الإعدادات ← FuelTrack ← الموقع ← «دائماً».',
  'Could not get your location. Try again outside.': 'تعذّر تحديد موقعك. حاول مرة أخرى في الخارج.',

  // general
  'Active': 'نشط', 'Start': 'البداية', 'End': 'النهاية', 'Stop': 'توقف', 'Cancel': 'إلغاء', 'Saved': 'تم الحفظ', 'Save': 'حفظ', 'Send': 'إرسال',
  'Reply': 'رد', 'Search': 'بحث', 'Choose': 'اختر', 'High': 'عالية', 'Medium': 'متوسطة', 'Low': 'منخفضة', 'AED': 'درهم', 'Critical': 'حرج',
  'Documents': 'المستندات', 'Fuel': 'الوقود', 'Route': 'المسار', 'Distance': 'المسافة', 'Trip': 'رحلة', 'Findings': 'الملاحظات',
  'Settings': 'الإعدادات', 'Language': 'اللغة', 'Notifications': 'الإشعارات', 'Server': 'الخادم', 'Everyone': 'الجميع', 'ENOC': 'إينوك',
  'Nothing found': 'لا توجد نتائج', 'Not in the list': 'غير موجود في القائمة', 'just now': 'الآن', 'Saving…': 'جارٍ الحفظ…',

  // top-up statuses & approvals
  'Explanation needed': 'مطلوب توضيح', 'With direct manager': 'لدى المدير المباشر', 'Waiting for employee': 'بانتظار الموظف',
  'With procurement manager': 'لدى مدير المشتريات', 'Approved': 'معتمد', 'Ready to process': 'جاهز للتنفيذ', 'Processed': 'تم التنفيذ', 'Rejected': 'مرفوض',
  'Approvals': 'الاعتمادات', 'Needs my action': 'بانتظار إجرائي', 'All requests': 'كل الطلبات', 'Nothing waiting for you ✅': 'لا شيء بانتظارك ✅',
  'Above limits': 'فوق الحدود', 'Within limits': 'ضمن الحدود', 'waiting now': 'بانتظار الآن', 'Fuel bills': 'فواتير الوقود', 'Trips need': 'حاجة الرحلات',
  'Difference': 'الفرق', 'Card balance': 'رصيد البطاقة', 'last top-up': 'آخر تعبئة', 'Automatic check': 'التدقيق الآلي', 'Why this needs a check': 'لماذا يحتاج هذا إلى تدقيق',
  '✅ Fuel bills match the logged trips and there are no open findings.': '✅ فواتير الوقود مطابقة للرحلات المسجلة ولا توجد ملاحظات مفتوحة.',
  'Question from': 'سؤال من', 'Employee’s explanation': 'توضيح الموظف', 'Not written yet.': 'لم يُكتب بعد.', 'Not needed — within limits.': 'غير مطلوب — ضمن الحدود.',
  'Open findings': 'ملاحظات مفتوحة', 'Ask': 'استفسار', 'Reject': 'رفض', 'Approve': 'اعتماد', 'Mark processed': 'تعيين كمُنفّذ', 'Approve top-up': 'اعتماد التعبئة',
  'Reject top-up': 'رفض التعبئة', 'Ask the employee': 'استفسار من الموظف', 'Note (optional)': 'ملاحظة (اختياري)',
  'Reason (the employee will see this)': 'السبب (سيراه الموظف)', 'What should they explain or upload?': 'ما الذي يجب أن يوضحه أو يرفعه؟',
  'Amount (AED)': 'المبلغ (درهم)', 'Mark as processed': 'تعيين كمُنفّذ', 'Load the amount on ENOC card ••': 'قم بتعبئة المبلغ على بطاقة إينوك ••',
  'Amount loaded (AED)': 'المبلغ المعبأ (درهم)', 'Reference (ENOC / PO no.)': 'المرجع (إينوك / أمر الشراء)', 'Recorded — the employee has been notified': 'تم التسجيل — وتم إشعار الموظف',
  '✅ Loaded': '✅ تمت التعبئة',

  // car setup
  'Car make': 'الشركة المصنعة', 'Search make, e.g. Toyota': 'ابحث عن الشركة، مثال: Toyota', 'Search model': 'ابحث عن الطراز', 'Electric / no data': 'كهربائية / لا بيانات',
  'Typical fuel use and tank size filled in. Change them if your car is different.': 'تمت تعبئة الاستهلاك المعتاد وسعة الخزان. غيّرها إذا كانت سيارتك مختلفة.',
  'Model year': 'سنة الصنع', 'Search year, e.g. 2021': 'ابحث عن السنة، مثال: 2021', 'Enter the plate number, make and model.': 'أدخل رقم اللوحة والشركة المصنعة والطراز.',
  'Car saved. You can start trips now.': 'تم حفظ السيارة. يمكنك بدء الرحلات الآن.', 'Could not save (you need a connection for setup):': 'تعذّر الحفظ (يلزم اتصال لإعداد السيارة):',
  'Set up your car': 'إعداد سيارتك', 'Edit car': 'تعديل السيارة', 'Do this once. It helps the app read your odometer and calculate fuel correctly.': 'تتم هذه الخطوة مرة واحدة، وتساعد التطبيق على قراءة العداد وحساب الوقود بدقة.',
  'Plate number': 'رقم اللوحة', 'Make': 'الشركة المصنعة', 'Model': 'الطراز', 'Choose make first': 'اختر الشركة أولاً', 'Tank size (L)': 'سعة الخزان (لتر)',
  'L per 100 km': 'لتر لكل 100 كم', 'Filled in from the model; edit if needed': 'معبأة حسب الطراز؛ عدّلها عند الحاجة', 'Your odometer': 'عداد سيارتك',
  'Digital': 'رقمي', 'Screen': 'شاشة', 'Mechanical': 'ميكانيكي', 'Rolling': 'دوّار', 'Number of digits': 'عدد الأرقام', 'Save car': 'حفظ السيارة',
  'Count the digits on your odometer (for example 084354 has 6). This helps the scanner ignore the trip meter.': 'عُدّ أرقام العداد (مثلاً 084354 فيه 6 أرقام). يساعد ذلك الماسح على تجاهل عداد الرحلة.',
  'Which car?': 'أي سيارة؟',

  // home
  'Start: odometer': 'البداية: العداد', 'End: odometer': 'النهاية: العداد', 'Trip started. Drive safely — you can lock your phone.': 'بدأت الرحلة. قُد بأمان — يمكنك قفل هاتفك.',
  'Card & top-ups': 'البطاقة والتعبئة', 'No card assigned': 'لا توجد بطاقة', 'Request a top-up': 'طلب تعبئة', 'Fuel bill': 'فاتورة وقود', 'Add bill': 'إضافة فاتورة',
  'Photo of receipt': 'صورة الفاتورة', 'Top-up requests waiting for you': 'طلبات تعبئة بانتظارك', 'My team': 'فريقي',
  'Card balances, fuel used, locations and trips': 'أرصدة البطاقات والوقود المستخدم والمواقع والرحلات', 'Updates': 'التحديثات', 'Recent trips': 'آخر الرحلات',
  'No trips yet. Tap “Start trip” before you drive for work.': 'لا توجد رحلات بعد. اضغط «بدء الرحلة» قبل القيادة للعمل.',
  'Good morning': 'صباح الخير', 'Good afternoon': 'مساء الخير', 'Good evening': 'مساء الخير', 'GOING OUT FOR WORK?': 'خارج للعمل؟', 'Start a trip': 'ابدأ رحلة',
  'Scan the odometer to start. The app records the route by itself.': 'امسح العداد للبدء، ويسجّل التطبيق المسار تلقائياً.', 'Start trip': 'بدء الرحلة',
  'Trip running': 'الرحلة جارية', 'GPS distance': 'مسافة GPS', 'km/h now': 'كم/س الآن', 'top km/h': 'أعلى كم/س', 'Open live map': 'فتح الخريطة المباشرة',
  'Stop trip': 'إنهاء الرحلة', 'Cancel this trip?': 'إلغاء هذه الرحلة؟', 'Use this only if you started a trip by mistake. Nothing will be saved.': 'استخدم هذا فقط إذا بدأت الرحلة بالخطأ. لن يُحفظ شيء.',
  'Keep trip': 'متابعة الرحلة', 'Cancel trip': 'إلغاء الرحلة', 'Started by mistake?': 'بدأت بالخطأ؟', 'Low balance': 'رصيد منخفض',
  'card balance (top-ups minus fuel bills)': 'رصيد البطاقة (التعبئات ناقص فواتير الوقود)', 'Used since top-up': 'المستخدم منذ التعبئة', 'AED loaded': 'درهم معبأة',
  'This month': 'هذا الشهر', 'trips': 'رحلات', 'stops': 'توقفات', 'distance': 'المسافة', 'time': 'الوقت', 'km/h': 'كم/س',

  // trip purposes & summary
  'Client meeting': 'اجتماع مع عميل', 'Delivery / pickup': 'توصيل / استلام', 'Site visit': 'زيارة موقع', 'Bank / government': 'بنك / جهة حكومية', 'Other work': 'عمل آخر',
  'Trip summary': 'ملخص الرحلة', 'Top speed': 'أعلى سرعة', 'Average while moving': 'المتوسط أثناء الحركة',
  'The odometer and GPS distances are quite different. If you typed a reading, please make sure it matches the photo. Your manager may ask about it.': 'هناك فرق واضح بين مسافة العداد ومسافة GPS. إذا كتبت القراءة يدوياً فتأكد أنها تطابق الصورة. قد يستفسر مديرك عن ذلك.',
  'Purpose (optional)': 'الغرض (اختياري)', 'Confirm trip': 'تأكيد الرحلة', 'No trip running': 'لا توجد رحلة جارية', 'sent to office ✓': 'أُرسلت للمكتب ✓',
  'waiting to send': 'بانتظار الإرسال', '© OpenStreetMap contributors': '© مساهمو OpenStreetMap', 'No route recorded for this trip.': 'لم يُسجّل مسار لهذه الرحلة.',

  // sign in
  'Enter your username and password.': 'أدخل اسم المستخدم وكلمة المرور.', 'Choose your own password': 'اختر كلمة مرور خاصة بك',
  'For security, set a new password (at least 8 characters).': 'لأمانك، عيّن كلمة مرور جديدة (8 أحرف على الأقل).', 'New password': 'كلمة المرور الجديدة',
  'FUELTRACK': 'FUELTRACK', 'Fleet & Fuel Management': 'إدارة الوقود والمركبات', 'Sign in': 'تسجيل الدخول', 'Server address': 'عنوان الخادم',
  'Username': 'اسم المستخدم', 'Your employee ID, e.g. TCF007': 'رقمك الوظيفي، مثال: TCF007', 'Password': 'كلمة المرور', 'Remember me': 'تذكرني',
  'Stay signed in on this phone': 'البقاء مسجلاً على هذا الهاتف', 'Server settings': 'إعدادات الخادم',

  // notifications
  'Mark all read': 'تعيين الكل كمقروء', 'No notifications yet.': 'لا توجد إشعارات بعد.',

  // fuel bill
  'Left on your card after this bill': 'المتبقي في بطاقتك بعد هذه الفاتورة', 'Enter at least the litres and the total amount.': 'أدخل على الأقل عدد اللترات والمبلغ الإجمالي.',
  'Fuel bill saved and taken off your card balance. It will be sent to the office.': 'تم حفظ الفاتورة وخصمها من رصيد بطاقتك، وسيتم إرسالها إلى المكتب.',
  'Check the details read from the receipt. Tap the photo to retake it.': 'تحقق من البيانات المقروءة من الفاتورة. اضغط على الصورة لإعادة التصوير.',
  'Litres': 'اللترات', 'AED / litre': 'درهم / لتر', 'Total (AED)': 'الإجمالي (درهم)', 'Station': 'المحطة', 'Receipt number': 'رقم الفاتورة',
  'Odometer now (optional, helps learn your car’s real consumption)': 'قراءة العداد الآن (اختياري، تساعد في معرفة الاستهلاك الفعلي لسيارتك)',
  'Filled to a full tank': 'تعبئة كاملة للخزان', 'Date & time on the receipt': 'التاريخ والوقت في الفاتورة', 'Save fuel bill': 'حفظ فاتورة الوقود',

  // my requests
  'With your manager': 'لدى مديرك', 'Question for you': 'سؤال موجّه إليك', 'Approved · being processed': 'معتمد · قيد التنفيذ', 'Card loaded': 'تمت تعبئة البطاقة',
  '✅ Everything is within limits.': '✅ كل شيء ضمن الحدود.', 'Your explanation (required)': 'توضيحك (مطلوب)', 'Submit request': 'إرسال الطلب',
  'Please write a short explanation.': 'يرجى كتابة توضيح مختصر.', 'Request sent to your manager.': 'تم إرسال الطلب إلى مديرك.', 'Your explanation': 'توضيحك',
  'To upload documents, use the web portal (Settings → Open web portal).': 'لرفع المستندات استخدم البوابة الإلكترونية (الإعدادات ← فتح البوابة).',
  'Reply sent.': 'تم إرسال الرد.', 'Fuel card & top-ups': 'بطاقة الوقود والتعبئة', 'No fuel card is assigned to you yet.': 'لم تُخصص لك بطاقة وقود بعد.',
  'estimated balance': 'الرصيد التقديري', 'You have an open request (see below).': 'لديك طلب مفتوح (انظر أدناه).', 'My requests': 'طلباتي', 'No requests yet.': 'لا توجد طلبات بعد.',
  'Please explain:': 'يرجى التوضيح:', 'Since your last top-up: fuel bills': 'منذ آخر تعبئة: فواتير الوقود',

  // settings
  'Set up my car': 'إعداد سيارتي', 'Tap to test the connection': 'اضغط لاختبار الاتصال', 'Open web portal': 'فتح البوابة الإلكترونية',
  'Requests, documents and reports in the browser': 'الطلبات والمستندات والتقارير في المتصفح', 'Sign out': 'تسجيل الخروج', 'Stop the running trip first.': 'أنهِ الرحلة الجارية أولاً.',
  'Sign out?': 'تسجيل الخروج؟', 'You can sign in again any time.': 'يمكنك تسجيل الدخول مرة أخرى في أي وقت.', 'tank': 'خزان',

  // team
  'Search name or employee ID': 'ابحث بالاسم أو الرقم الوظيفي', 'Nobody to show.': 'لا يوجد أحد للعرض.', 'No trips yet': 'لا توجد رحلات بعد',
  'AED left': 'درهم متبقٍ', 'No card': 'لا توجد بطاقة', 'Location is only recorded during work trips.': 'يُسجّل الموقع أثناء رحلات العمل فقط.',
  'No fuel card assigned.': 'لا توجد بطاقة وقود مخصصة.', 'trips this month': 'رحلات هذا الشهر', 'km this month': 'كم هذا الشهر', 'AED used': 'درهم مستخدم',
  'Trips (last 60 days)': 'الرحلات (آخر 60 يوماً)', 'No trips in the last 60 days.': 'لا توجد رحلات في آخر 60 يوماً.', 'available on the card': 'متاح في البطاقة',
  'Last top-up': 'آخر تعبئة', 'Used by trips since': 'استخدام الرحلات منذها', 'Fuel bills since': 'فواتير الوقود منذها', 'Driving now': 'يقود الآن',
};
