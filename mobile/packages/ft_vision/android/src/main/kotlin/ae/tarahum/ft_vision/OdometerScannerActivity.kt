// Live odometer scanner for Android – the same screen and behaviour as the iPhone scanner.
// CameraX for the camera, Google ML Kit (on-device) for reading. (c) 2026 Faraz Moula. All rights reserved.
package ae.tarahum.ft_vision

import android.Manifest
import android.annotation.SuppressLint
import android.content.Context
import android.content.pm.PackageManager
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.ColorMatrix
import android.graphics.ColorMatrixColorFilter
import android.graphics.Matrix
import android.graphics.Paint
import android.graphics.Path
import android.graphics.RectF
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.util.Size
import android.util.TypedValue
import android.view.Gravity
import android.view.HapticFeedbackConstants
import android.view.MotionEvent
import android.view.ScaleGestureDetector
import android.view.View
import android.view.ViewGroup
import android.widget.Button
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.TextView
import androidx.activity.ComponentActivity
import androidx.camera.core.Camera
import androidx.camera.core.CameraSelector
import androidx.camera.core.FocusMeteringAction
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageProxy
import androidx.camera.core.Preview
import androidx.camera.core.resolutionselector.AspectRatioStrategy
import androidx.camera.core.resolutionselector.ResolutionSelector
import androidx.camera.core.resolutionselector.ResolutionStrategy
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.camera.view.PreviewView
import androidx.core.content.ContextCompat
import com.google.android.gms.tasks.Tasks
import com.google.mlkit.vision.common.InputImage
import com.google.mlkit.vision.text.TextRecognition
import com.google.mlkit.vision.text.latin.TextRecognizerOptions
import java.io.File
import java.io.FileOutputStream
import java.util.concurrent.Executors
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min

class OdometerScannerActivity : ComponentActivity(), android.hardware.SensorEventListener {
    /** How much the phone is turning right now (rad/s). Low = held still = sharp photo. */
    @Volatile private var shake = 0.0
    private val stillEnough = 0.35
    @Volatile private var readMotion = 99.0
    override fun onSensorChanged(e: android.hardware.SensorEvent) {
        val x = e.values[0]; val y = e.values[1]; val z = e.values[2]
        shake = Math.sqrt((x * x + y * y + z * z).toDouble())
    }
    override fun onAccuracyChanged(s: android.hardware.Sensor?, a: Int) {}


    companion object {
        /** Set by the plugin before starting; called once with the result (or null when cancelled). */
        var onResult: ((Map<String, Any?>?) -> Unit)? = null
    }

    // settings from the app
    private var minDigits = 4
    private var maxDigits = 7
    private var lastKm: Double? = null
    private var expectedKm: Double? = null
    private var titleText = "Odometer"
    private var arabic = false
    private var style = ""
    private fun L(en: String, ar: String) = if (arabic) ar else en

    // camera + reading
    private val analysisExecutor = Executors.newSingleThreadExecutor()
    private val recognizer by lazy { TextRecognition.getClient(TextRecognizerOptions.DEFAULT_OPTIONS) }
    private val main = Handler(Looper.getMainLooper())
    private var camera: Camera? = null
    private lateinit var previewView: PreviewView
    private lateinit var overlay: OverlayView

    // reading state (analysis thread)
    @Volatile private var finished = false
    @Volatile private var latestFrame: Bitmap? = null      // upright full frame
    @Volatile private var readFrame: Bitmap? = null        // the exact frame the current reading came from (saved as the photo)
    @Volatile private var readValue: Int? = null
    @Volatile private var boxInView: RectF? = null
    @Volatile private var viewW = 0
    @Volatile private var viewH = 0
    private var frameNo = 0
    private var missStreak = 0
    private var useInverted = false
    private var tripFrames = 0
    @Volatile private var milesSeen = false
    private var lastTop: Int? = null
    private var streak = 0
    /** The last few readings: a number seen twice among them is captured (a blurry frame in between doesn't reset it) */
    private val recent = ArrayDeque<Int?>()
    private var statusAt = 0L
    private var statusText = ""
    private val seenTexts = mutableListOf<String>()

    // screen (main thread)
    private var current: Int? = null
    private var didFinish = false
    private var torchOn = false
    private lateinit var statusLabel: TextView
    private lateinit var valueLabel: TextView
    private lateinit var seeingLabel: TextView
    private lateinit var useButton: Button
    private lateinit var shutter: Button
    private lateinit var torchButton: TextView

    private val blue = Color.rgb(56, 158, 255)
    private val green = Color.rgb(33, 199, 115)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        intent.extras?.let { e ->
            minDigits = e.getInt("minDigits", 4)
            maxDigits = e.getInt("maxDigits", 7)
            if (e.containsKey("lastKm")) lastKm = e.getDouble("lastKm")
            if (e.containsKey("expectedKm")) expectedKm = e.getDouble("expectedKm")
            titleText = e.getString("title") ?: "Odometer"
            arabic = e.getString("lang") == "ar"
            style = e.getString("style") ?: ""
        }
        window.statusBarColor = Color.BLACK
        (getSystemService(SENSOR_SERVICE) as? android.hardware.SensorManager)?.let { sm ->
            sm.getDefaultSensor(android.hardware.Sensor.TYPE_GYROSCOPE)?.let { sm.registerListener(this, it, android.hardware.SensorManager.SENSOR_DELAY_GAME) }
        }
        buildScreen()
        if (ContextCompat.checkSelfPermission(this, Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED) startCamera()
        else requestPermissions(arrayOf(Manifest.permission.CAMERA), 7)
    }

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        if (grantResults.firstOrNull() == PackageManager.PERMISSION_GRANTED) startCamera()
        else { deliver(null); finish() }
    }

    @Deprecated("Back closes the scanner")
    override fun onBackPressed() { cancel() }

    override fun onDestroy() {
        super.onDestroy()
        (getSystemService(SENSOR_SERVICE) as? android.hardware.SensorManager)?.unregisterListener(this)
        finished = true
        analysisExecutor.shutdown()
        if (!didFinish) deliver(null)
    }

    private fun deliver(res: Map<String, Any?>?) {
        val cb = onResult
        onResult = null
        cb?.invoke(res)
    }

    private fun dp(v: Float) = TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_DIP, v, resources.displayMetrics)

    // ---------------------------------------------------------------- camera

    private fun startCamera() {
        val future = ProcessCameraProvider.getInstance(this)
        future.addListener({
            val provider = future.get()
            val selector = ResolutionSelector.Builder()
                .setAspectRatioStrategy(AspectRatioStrategy.RATIO_16_9_FALLBACK_AUTO_STRATEGY)
                .setResolutionStrategy(ResolutionStrategy(Size(1920, 1080), ResolutionStrategy.FALLBACK_RULE_CLOSEST_LOWER_THEN_HIGHER))
                .build()
            val preview = Preview.Builder().setResolutionSelector(selector).build()
            preview.setSurfaceProvider(previewView.surfaceProvider)
            val analysis = ImageAnalysis.Builder()
                .setResolutionSelector(selector)
                .setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST)
                .setOutputImageFormat(ImageAnalysis.OUTPUT_IMAGE_FORMAT_RGBA_8888)
                .build()
            analysis.setAnalyzer(analysisExecutor) { proxy -> analyze(proxy) }
            try {
                provider.unbindAll()
                val cam = provider.bindToLifecycle(this, CameraSelector.DEFAULT_BACK_CAMERA, preview, analysis)
                camera = cam
                cam.cameraControl.setZoomRatio(1.5f)
                focusOnBox()
            } catch (e: Exception) {
                status(L("Camera could not start", "تعذّر تشغيل الكاميرا"), true)
            }
        }, ContextCompat.getMainExecutor(this))
    }

    private fun focusOnBox() {
        val b = boxInView ?: return
        val point = previewView.meteringPointFactory.createPoint(b.centerX(), b.centerY())
        camera?.cameraControl?.startFocusAndMetering(FocusMeteringAction.Builder(point).build())
    }

    // ---------------------------------------------------------------- reading (analysis thread)

    private fun analyze(proxy: ImageProxy) {
        try {
            if (finished) return
            val box = boxInView ?: return
            if (viewW == 0) return
            // upright frame
            val raw = proxy.toBitmap()
            val rot = proxy.imageInfo.rotationDegrees
            val frame = if (rot == 0) raw else Bitmap.createBitmap(raw, 0, 0, raw.width, raw.height, Matrix().apply { postRotate(rot.toFloat()) }, true)
            latestFrame = frame
            val crop = cropFor(box, frame.width, frame.height)
            frameNo++
            val probe = useInverted || (missStreak >= 4 && frameNo % 4 == 0)
            val obs = read(frame, crop, if (probe) 2 else 0)
            val scores = OdoParse.score(obs, minDigits, maxDigits, lastKm, expectedKm, style)
            var top = scores.maxByOrNull { it.value }?.key
            // LCD displays: read a second, high-contrast copy of the same frame. Faint segments (the top
            // bar of a 7) show clearly there. Only when both copies agree is the number trusted.
            var agree: Boolean? = null
            if (lcd && !probe && top != null) {
                val top2 = OdoParse.score(read(frame, crop, 1), minDigits, maxDigits, lastKm, expectedKm, style).maxByOrNull { it.value }?.key
                val fixed = if (top2 != null && top2 != top) top?.let { OdoParse.sevenNotOne(it, top2) } else null
                when {
                    top2 == top -> agree = true
                    fixed != null -> { top = fixed; agree = true }
                    else -> agree = false
                }
            }
            // keep the frame this number was read from at the stillest moment, as the odometer photo (box area only)
            if (top != null) {
                val m = shake
                if (top != readValue || readFrame == null || m < readMotion * 0.8) { readFrame = photoCrop(frame, crop); readValue = top; readMotion = m }
            }
            if (top == null) missStreak++ else { missStreak = 0; if (probe) useInverted = true }
            if (OdoParse.showsMiles(obs)) milesSeen = true
            tripFrames = if (top == null && OdoParse.tripShowing(obs)) tripFrames + 1 else 0
            synchronized(seenTexts) {
                for (o in obs) o.texts.firstOrNull()?.let { if (!seenTexts.contains(it)) seenTexts.add(it) }
                while (seenTexts.size > 60) seenTexts.removeAt(0)
            }
            var unit = false
            if (top != null) for (o in obs) o.texts.firstOrNull()?.let { f ->
                if (OdoParse.numbers(f, minDigits, maxDigits + 1).any { it.first == top && it.second }) unit = true
            }
            if (!unit && top != null && OdoParse.showsKm(obs)) unit = true
            decide(top, unit, obs.mapNotNull { it.texts.firstOrNull() }.joinToString("  "), agree)
        } catch (_: Throwable) {
        } finally {
            proxy.close()
        }
    }

    /** Box on screen → rectangle in the upright frame (the preview fills the screen, cropping the edges). */
    private fun cropFor(b0: RectF, fw: Int, fh: Int): RectF {
        val s = max(viewW.toFloat() / fw, viewH.toFloat() / fh)
        val offX = (viewW - fw * s) / 2f
        val offY = (viewH - fh * s) / 2f
        val b = RectF(b0.left - b0.width() * 0.06f, b0.top - b0.height() * 0.3f, b0.right + b0.width() * 0.06f, b0.bottom + b0.height() * 0.3f)
        return RectF(((b.left - offX) / s).coerceIn(0f, fw.toFloat()), ((b.top - offY) / s).coerceIn(0f, fh.toFloat()),
            ((b.right - offX) / s).coerceIn(0f, fw.toFloat()), ((b.bottom - offY) / s).coerceIn(0f, fh.toFloat()))
    }

    /** The part of the frame kept as the odometer photo: the box plus a little around it. */
    private fun photoCrop(frame: Bitmap, crop: RectF): Bitmap {
        val l = (crop.left - crop.width() * 0.06f).coerceAtLeast(0f); val t = (crop.top - crop.height() * 0.25f).coerceAtLeast(0f)
        val r = (crop.right + crop.width() * 0.06f).coerceAtMost(frame.width.toFloat()); val b = (crop.bottom + crop.height() * 0.25f).coerceAtMost(frame.height.toFloat())
        return Bitmap.createBitmap(frame, l.toInt(), t.toInt(), max(1, (r - l).toInt()), max(1, (b - t).toInt()))
    }

    /** Done once when saving: enlarge and make the odometer photo clearer. */
    private fun enhance(src: Bitmap): Bitmap {
        var area = src
        if (area.width < 1400) { val k = 1400f / area.width; area = Bitmap.createScaledBitmap(area, 1400, max(1, (area.height * k).toInt()), true) }
        val out = Bitmap.createBitmap(area.width, area.height, Bitmap.Config.ARGB_8888)
        val c = 1.15f; val off = (1f - c) * 128f + 5f
        val cm = ColorMatrix(floatArrayOf(c, 0f, 0f, 0f, off, 0f, c, 0f, 0f, off, 0f, 0f, c, 0f, off, 0f, 0f, 0f, 1f, 0f))
        Canvas(out).drawBitmap(area, 0f, 0f, Paint(Paint.FILTER_BITMAP_FLAG).apply { colorFilter = ColorMatrixColorFilter(cm) })
        return out
    }

    /** How sharp a picture is (average brightness change between neighbouring pixels). Keeps the clearest frame. */
    private fun sharpness(bmp: Bitmap): Double {
        val w = 240; val h = max(1, bmp.height * w / bmp.width)
        val small = Bitmap.createScaledBitmap(bmp, w, h, true)
        val px = IntArray(w * h); small.getPixels(px, 0, w, 0, 0, w, h)
        fun lum(p: Int) = ((p shr 16 and 255) * 3 + (p shr 8 and 255) * 6 + (p and 255)) / 10
        var sum = 0L
        for (y in 0 until h - 1) for (x in 0 until w - 1) {
            val i = y * w + x; val v = lum(px[i])
            sum += abs(v - lum(px[i + 1])) + abs(v - lum(px[i + w]))
        }
        return sum.toDouble() / (w * h)
    }

    /** Reads the box: variant 0 = as is, 2 = grey high-contrast inverted (light digits on a dark display). */
    private fun read(frame: Bitmap, crop: RectF, variant: Int, wholeFrame: Boolean = false): List<OdoObs> {
        if (crop.width() < 10 || crop.height() < 10) return emptyList()
        var area = Bitmap.createBitmap(frame, crop.left.toInt(), crop.top.toInt(), crop.width().toInt(), crop.height().toInt())
        if (area.width < 1000) {
            val k = min(2.5f, 1000f / area.width)
            area = Bitmap.createScaledBitmap(area, (area.width * k).toInt(), (area.height * k).toInt(), true)
        }
        if (variant > 0) {
            val out = Bitmap.createBitmap(area.width, area.height, Bitmap.Config.ARGB_8888)
            val cm = ColorMatrix().apply { setSaturation(0f) }
            val c = 1.8f; val t = (-0.5f * c + 0.5f) * 255f
            cm.postConcat(ColorMatrix(floatArrayOf(c, 0f, 0f, 0f, t, 0f, c, 0f, 0f, t, 0f, 0f, c, 0f, t, 0f, 0f, 0f, 1f, 0f)))
            if (variant == 2) cm.postConcat(ColorMatrix(floatArrayOf(-1f, 0f, 0f, 0f, 255f, 0f, -1f, 0f, 0f, 255f, 0f, 0f, -1f, 0f, 255f, 0f, 0f, 0f, 1f, 0f)))
            Canvas(out).drawBitmap(area, 0f, 0f, Paint().apply { colorFilter = ColorMatrixColorFilter(cm) })
            area = out
        }
        val text = Tasks.await(recognizer.process(InputImage.fromBitmap(area, 0)))
        val w = area.width.toFloat(); val h = area.height.toFloat()
        return text.textBlocks.flatMap { it.lines }.mapNotNull { line ->
            val r = line.boundingBox ?: return@mapNotNull null
            // same coordinates as Apple Vision: 0..1, origin bottom-left
            OdoObs(listOf(line.text), 0.9f, RectF(r.left / w, 1f - r.bottom / h, r.right / w, 1f - r.top / h))
        }.let { if (wholeFrame) it else insideBox(it) }
    }

    /** Only text whose centre is inside the drawn box (the area read has a margin around it:
     *  6% each side, 30% above and below). Text in that margin is never taken as the odometer. */
    private fun insideBox(obs: List<OdoObs>): List<OdoObs> {
        val l = 0.06f / 1.12f; val r = 1f - l; val b = 0.3f / 1.6f; val t = 1f - b
        return obs.filter { val cx = (it.box.left + it.box.right) / 2f; val cy = (it.box.top + it.box.bottom) / 2f
            cx in l..r && cy in b..t }
    }

    private val lcd get() = style == "DigitalSegment"

    /** No warnings about the car's last reading: the driver points, it captures, he confirms.
     *  Odd readings (another car, a big jump) are noted on the trip for the office instead. */
    private fun decide(raw: Int?, unit: Boolean, seeing: String, agree: Boolean? = null) {
        var v = raw
        if (v != null && !OdoParse.plausible(v.toDouble(), lastKm)) {
            val fixed = OdoParse.restoreLeading(v, lastKm)
            if (fixed != null) { if (readValue == v) readValue = fixed; v = fixed }
        }
        // a reading the two LCD copies disagree on never counts towards capturing
        recent.addLast(if (agree == false) null else v)
        while (recent.size > 6) recent.removeFirst()
        val votes = if (v == null) 0 else recent.count { it == v } + (if (agree == true) 1 else 0)
        if (v != null) { streak = if (v == lastTop) streak + 1 else 1; lastTop = v }
        val plausible = v?.let { OdoParse.plausible(it.toDouble(), lastKm) } ?: false
        var sure = false
        if (v != null && agree != false) {
            // the same number twice (or both LCD copies agreeing) = sure, whatever the car's last reading
            sure = votes >= 2
            // one clear reading is enough when it also fits this car
            if (!sure && plausible) {
                if (unit) sure = true
                val e = expectedKm
                if (!sure && e != null && abs(v - e) <= OdoParse.tolerance(e, lastKm)) sure = true
                val last = lastKm
                if (!sure && last != null && v >= last && v - last <= 1500) sure = true
            }
        }
        if (v == null) {
            if (tripFrames >= 6) status(L("Trip meter showing – press the ODO/TRIP button until ODO shows", "عداد الرحلة ظاهر – اضغط ODO/TRIP حتى يظهر ODO"), true)
            else status(if (seeing.isEmpty()) L("Point the box at the odometer numbers", "وجّه المربع إلى أرقام العداد")
                        else L("Looking for the odometer number…", "جارٍ البحث عن رقم العداد…"))
        } else {
            status(if (shake < stillEnough) L("Got it – hold still", "تمت القراءة – ثبّت الهاتف") else L("Hold the phone still…", "ثبّت الهاتف…"), true)
        }
        main.post {
            seeingLabel.text = if (seeing.isEmpty()) " " else L("Seeing: ", "المقروء: ") + seeing
            if (v != null && current != v) { current = v; showValue(v, true) }
            if (sure && v != null && shake < stillEnough) finishWith(v, true)
        }
    }

    private fun status(text: String, important: Boolean = false) {
        val now = System.currentTimeMillis()
        if (text == statusText || (!important && now - statusAt < 2000)) return
        statusText = text
        statusAt = now
        main.post { statusLabel.text = text }
    }

    // ---------------------------------------------------------------- screen

    private fun showValue(v: Int, plausible: Boolean) {
        valueLabel.text = v.toString()
        valueLabel.setTextColor(if (plausible) Color.WHITE else Color.rgb(255, 204, 102))
        useButton.visibility = View.VISIBLE
        useButton.text = L("Use $v km", "استخدم $v كم")
        overlay.cornerColor = if (plausible) green else Color.rgb(255, 214, 10)
        overlay.invalidate()
        overlay.performHapticFeedback(HapticFeedbackConstants.CLOCK_TICK)
    }

    private fun pill(color: Int, radius: Float) = GradientDrawable().apply { setColor(color); cornerRadius = radius }

    @SuppressLint("ClickableViewAccessibility")
    private fun buildScreen() {
        val root = FrameLayout(this).apply { setBackgroundColor(Color.BLACK) }
        previewView = PreviewView(this).apply { scaleType = PreviewView.ScaleType.FILL_CENTER; implementationMode = PreviewView.ImplementationMode.COMPATIBLE }
        root.addView(previewView, FrameLayout.LayoutParams(-1, -1))
        overlay = OverlayView(this)
        root.addView(overlay, FrameLayout.LayoutParams(-1, -1))

        // top bar
        val top = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL; setPadding(dp(16f).toInt(), dp(14f).toInt(), dp(16f).toInt(), 0) }
        val cancel = TextView(this).apply { text = L("Cancel", "إلغاء"); setTextColor(Color.WHITE); textSize = 17f; typeface = Typeface.DEFAULT_BOLD; setOnClickListener { cancel() } }
        val title = TextView(this).apply { text = titleText; setTextColor(Color.WHITE); textSize = 17f; typeface = Typeface.DEFAULT_BOLD; gravity = Gravity.CENTER }
        torchButton = TextView(this).apply { text = "🔦"; textSize = 22f; setOnClickListener { toggleTorch() } }
        top.addView(cancel, LinearLayout.LayoutParams(-2, -2))
        top.addView(title, LinearLayout.LayoutParams(0, -2, 1f))
        top.addView(torchButton, LinearLayout.LayoutParams(-2, -2))
        root.addView(top, FrameLayout.LayoutParams(-1, -2, Gravity.TOP))

        // status pill + tip under the box (positioned in onLayout of the overlay)
        statusLabel = TextView(this).apply {
            text = L("Point the box at the odometer numbers", "وجّه المربع إلى أرقام العداد")
            setTextColor(Color.WHITE); textSize = 15f; typeface = Typeface.DEFAULT_BOLD; gravity = Gravity.CENTER
            background = pill(Color.argb(170, 20, 20, 24), dp(18f)); setPadding(dp(16f).toInt(), dp(9f).toInt(), dp(16f).toInt(), dp(9f).toInt())
            maxLines = 2
        }
        val tip = TextView(this).apply {
            text = if (style == "Mechanical") L("Fit all the number drums in the box · pinch to zoom · tap to focus", "اجعل كل الأسطوانات داخل المربع · قرّب بإصبعين · اضغط للتركيز")
                   else L("Show ODO (not TRIP) · pinch to zoom · tap to focus", "اعرض ODO (وليس TRIP) · قرّب بإصبعين · اضغط للتركيز")
            setTextColor(Color.argb(160, 255, 255, 255)); textSize = 12f; gravity = Gravity.CENTER
        }
        val mid = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER_HORIZONTAL }
        mid.addView(statusLabel, LinearLayout.LayoutParams(-2, -2))
        mid.addView(tip, LinearLayout.LayoutParams(-1, -2).apply { topMargin = dp(10f).toInt() })
        root.addView(mid, FrameLayout.LayoutParams(-1, -2, Gravity.TOP).apply { leftMargin = dp(20f).toInt(); rightMargin = dp(20f).toInt() })

        // bottom reading card
        val card = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            background = GradientDrawable().apply { setColor(Color.argb(225, 18, 20, 26)); cornerRadii = floatArrayOf(dp(26f), dp(26f), dp(26f), dp(26f), 0f, 0f, 0f, 0f) }
            setPadding(dp(22f).toInt(), dp(18f).toInt(), dp(22f).toInt(), dp(18f).toInt())
        }
        val caption = TextView(this).apply { text = L("ODOMETER READING", "قراءة العداد"); setTextColor(Color.argb(150, 255, 255, 255)); textSize = 12f; typeface = Typeface.DEFAULT_BOLD }
        val row = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.BOTTOM }
        valueLabel = TextView(this).apply { text = "– – – – – –"; setTextColor(Color.argb(90, 255, 255, 255)); textSize = 42f; typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD) }
        val km = TextView(this).apply { text = L("km", "كم"); setTextColor(Color.argb(150, 255, 255, 255)); textSize = 20f; setPadding(dp(8f).toInt(), 0, 0, dp(8f).toInt()) }
        row.addView(valueLabel); row.addView(km)
        seeingLabel = TextView(this).apply { text = " "; setTextColor(Color.argb(140, 255, 255, 255)); textSize = 12f; maxLines = 1; ellipsize = android.text.TextUtils.TruncateAt.END }
        useButton = Button(this).apply {
            visibility = View.INVISIBLE; setTextColor(Color.WHITE); textSize = 18f; typeface = Typeface.DEFAULT_BOLD; isAllCaps = false
            background = pill(green, dp(16f)); setOnClickListener { current?.let { finishWith(it, false) } }
        }
        val bottomRow = FrameLayout(this)
        shutter = Button(this).apply {
            text = "📷"; textSize = 24f
            background = GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor(Color.WHITE); setStroke(dp(6f).toInt(), Color.argb(90, 255, 255, 255)) }
            setOnClickListener { finishWith(current, false) }
        }
        val type = TextView(this).apply { text = "⌨  " + L("Type it", "اكتبه"); setTextColor(Color.WHITE); textSize = 15f; typeface = Typeface.DEFAULT_BOLD; setOnClickListener { finishWith(null, false, readPhoto = false) } }
        bottomRow.addView(type, FrameLayout.LayoutParams(-2, -2, Gravity.CENTER_VERTICAL or Gravity.START))
        bottomRow.addView(shutter, FrameLayout.LayoutParams(dp(68f).toInt(), dp(68f).toInt(), Gravity.CENTER))
        card.addView(caption)
        card.addView(row)
        card.addView(seeingLabel)
        card.addView(useButton, LinearLayout.LayoutParams(-1, dp(56f).toInt()).apply { topMargin = dp(12f).toInt() })
        card.addView(bottomRow, LinearLayout.LayoutParams(-1, dp(76f).toInt()).apply { topMargin = dp(12f).toInt() })
        root.addView(card, FrameLayout.LayoutParams(-1, -2, Gravity.BOTTOM))

        setContentView(root)

        // place the box and the status under it once sizes are known
        root.viewTreeObserver.addOnGlobalLayoutListener {
            val w = root.width.toFloat()
            val boxTop = top.bottom + dp(70f)
            val box = RectF(w * 0.06f, boxTop, w * 0.94f, boxTop + dp(128f))
            if (overlay.box != box) {
                overlay.box = box
                overlay.invalidate()
                boxInView = box
                viewW = root.width; viewH = root.height
                (mid.layoutParams as FrameLayout.LayoutParams).topMargin = (box.bottom + dp(16f)).toInt()
                mid.requestLayout()
                focusOnBox()
            }
        }

        // pinch to zoom, tap to focus
        val scaler = ScaleGestureDetector(this, object : ScaleGestureDetector.SimpleOnScaleGestureListener() {
            override fun onScale(d: ScaleGestureDetector): Boolean {
                val cam = camera ?: return true
                val z = cam.cameraInfo.zoomState.value?.zoomRatio ?: 1f
                cam.cameraControl.setZoomRatio(z * d.scaleFactor)
                return true
            }
        })
        previewView.setOnTouchListener { _, ev ->
            scaler.onTouchEvent(ev)
            if (ev.action == MotionEvent.ACTION_UP && !scaler.isInProgress) {
                val p = previewView.meteringPointFactory.createPoint(ev.x, ev.y)
                camera?.cameraControl?.startFocusAndMetering(FocusMeteringAction.Builder(p).build())
            }
            true
        }
    }

    private fun toggleTorch() {
        torchOn = !torchOn
        camera?.cameraControl?.enableTorch(torchOn)
        torchButton.alpha = if (torchOn) 1f else 0.7f
    }

    private fun cancel() {
        finished = true
        didFinish = true
        deliver(null)
        finish()
    }

    // ---------------------------------------------------------------- finish

    private fun finishWith(value: Int?, steady: Boolean, readPhoto: Boolean = true) {
        if (didFinish) return
        didFinish = true
        finished = true
        overlay.performHapticFeedback(HapticFeedbackConstants.LONG_PRESS)
        overlay.cornerColor = green; overlay.invalidate()
        statusLabel.text = if (value == null && readPhoto) L("Reading the photo…", "جارٍ قراءة الصورة…") else L("Got it", "تم")
        useButton.isEnabled = false
        shutter.isEnabled = false
        Thread {
            // a number is on screen: the clearest photo kept while reading it; otherwise the latest frame
            val kept = readFrame
            val frame = if ((value != null || !readPhoto) && kept != null) null else latestFrame
            val box0 = boxInView
            val photo = (kept?.takeIf { value != null || !readPhoto }
                ?: frame?.let { fr -> if (box0 != null) photoCrop(fr, cropFor(box0, fr.width, fr.height)) else fr })?.let { enhance(it) }
            var path: String? = null
            var finalValue = value
            val photoTexts = mutableListOf<String>()
            if (photo != null) {
                try {
                    val f = File(cacheDir, "odometer-${System.currentTimeMillis()}.jpg")
                    FileOutputStream(f).use { photo.compress(Bitmap.CompressFormat.JPEG, 90, it) }
                    path = f.absolutePath
                } catch (_: Throwable) {}
            }
            if (frame != null) {
                if (finalValue == null && readPhoto) {
                    try {
                        val box = boxInView
                        var obs = if (box != null) {
                            val crop = cropFor(box, frame.width, frame.height)
                            (read(frame, crop, 0) + read(frame, crop, 1)).ifEmpty { read(frame, crop, 2) }
                        } else emptyList()
                        // never fall back to reading the whole photo: that is where wrong numbers came from
                        if (obs.isEmpty() && box == null) obs = read(frame, RectF(0f, 0f, frame.width.toFloat(), frame.height.toFloat()), 0, wholeFrame = true)
                        photoTexts.addAll(obs.mapNotNull { it.texts.firstOrNull() })
                        finalValue = OdoParse.score(obs, minDigits, maxDigits, lastKm, expectedKm, style).maxByOrNull { it.value }?.key
                        if (OdoParse.showsMiles(obs)) milesSeen = true
                    } catch (_: Throwable) {}
                }
            }
            val texts = synchronized(seenTexts) { seenTexts.toList() } + photoTexts
            val res = hashMapOf<String, Any?>("texts" to texts, "steady" to steady, "miles" to milesSeen)
            if (path != null) res["path"] = path
            if (finalValue != null) res["value"] = finalValue.toString()
            main.post {
                deliver(res)
                finish()
            }
        }.start()
    }

    /** Darkens everything except the box and draws rounded corner marks on it. */
    private inner class OverlayView(ctx: Context) : View(ctx) {
        var box: RectF? = null
        var cornerColor = Color.WHITE
        private val dimPaint = Paint().apply { color = Color.argb(140, 0, 0, 0) }
        private val cornerPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE; strokeWidth = dp(5f); strokeCap = Paint.Cap.ROUND }

        override fun onDraw(canvas: Canvas) {
            val b = box ?: return
            val r = dp(18f)
            val p = Path().apply {
                fillType = Path.FillType.EVEN_ODD
                addRect(0f, 0f, width.toFloat(), height.toFloat(), Path.Direction.CW)
                addRoundRect(b, r, r, Path.Direction.CW)
            }
            canvas.drawPath(p, dimPaint)
            cornerPaint.color = cornerColor
            val l = dp(28f)
            val c = Path()
            c.moveTo(b.left, b.top + l); c.lineTo(b.left, b.top + r); c.quadTo(b.left, b.top, b.left + r, b.top); c.lineTo(b.left + l, b.top)
            c.moveTo(b.right - l, b.top); c.lineTo(b.right - r, b.top); c.quadTo(b.right, b.top, b.right, b.top + r); c.lineTo(b.right, b.top + l)
            c.moveTo(b.right, b.bottom - l); c.lineTo(b.right, b.bottom - r); c.quadTo(b.right, b.bottom, b.right - r, b.bottom); c.lineTo(b.right - l, b.bottom)
            c.moveTo(b.left + l, b.bottom); c.lineTo(b.left + r, b.bottom); c.quadTo(b.left, b.bottom, b.left, b.bottom - r); c.lineTo(b.left, b.bottom - l)
            canvas.drawPath(c, cornerPaint)
        }
    }
}
