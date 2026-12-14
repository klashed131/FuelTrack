// FuelTrack text recognition for Android (Google ML Kit, on-device). (c) 2026 Faraz Moula. All rights reserved.
package ae.tarahum.ft_vision

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Matrix
import android.os.Handler
import android.os.Looper
import androidx.exifinterface.media.ExifInterface
import com.google.android.gms.tasks.Tasks
import com.google.mlkit.vision.common.InputImage
import com.google.mlkit.vision.text.TextRecognition
import com.google.mlkit.vision.text.latin.TextRecognizerOptions
import android.app.Activity
import android.content.Intent
import io.flutter.embedding.engine.plugins.FlutterPlugin
import io.flutter.embedding.engine.plugins.activity.ActivityAware
import io.flutter.embedding.engine.plugins.activity.ActivityPluginBinding
import io.flutter.plugin.common.MethodCall
import io.flutter.plugin.common.MethodChannel
import java.io.File
import java.io.FileOutputStream
import java.util.concurrent.Executors

class FtVisionPlugin : FlutterPlugin, MethodChannel.MethodCallHandler, ActivityAware {
    private var activity: Activity? = null
    private lateinit var channel: MethodChannel
    private lateinit var context: Context
    private val worker = Executors.newSingleThreadExecutor()
    private val main = Handler(Looper.getMainLooper())
    private val recognizer by lazy { TextRecognition.getClient(TextRecognizerOptions.DEFAULT_OPTIONS) }

    override fun onAttachedToEngine(binding: FlutterPlugin.FlutterPluginBinding) {
        context = binding.applicationContext
        channel = MethodChannel(binding.binaryMessenger, "ft_vision")
        channel.setMethodCallHandler(this)
    }

    override fun onDetachedFromEngine(binding: FlutterPlugin.FlutterPluginBinding) {
        channel.setMethodCallHandler(null)
    }

    override fun onAttachedToActivity(binding: ActivityPluginBinding) { activity = binding.activity }
    override fun onDetachedFromActivityForConfigChanges() { activity = null }
    override fun onReattachedToActivityForConfigChanges(binding: ActivityPluginBinding) { activity = binding.activity }
    override fun onDetachedFromActivity() { activity = null }

    /** Opens the live odometer scanner (same screen and rules as on iPhone). */
    private fun scanOdometer(call: MethodCall, result: MethodChannel.Result) {
        val a = activity ?: return result.success(null)
        var answered = false
        OdometerScannerActivity.onResult = { res -> if (!answered) { answered = true; main.post { result.success(res) } } }
        val i = Intent(a, OdometerScannerActivity::class.java)
        call.argument<Int>("minDigits")?.let { i.putExtra("minDigits", it) }
        call.argument<Int>("maxDigits")?.let { i.putExtra("maxDigits", it) }
        (call.argument<Any>("lastKm") as? Number)?.let { i.putExtra("lastKm", it.toDouble()) }
        (call.argument<Any>("expectedKm") as? Number)?.let { i.putExtra("expectedKm", it.toDouble()) }
        i.putExtra("title", call.argument<String>("title") ?: "Odometer")
        i.putExtra("lang", call.argument<String>("lang") ?: "en")
        i.putExtra("style", call.argument<String>("style") ?: "")
        a.startActivity(i)
    }

    /** Same answer as on iPhone (Android apps don't expire, so no "expires"). */
    private fun appInfo(): Map<String, Any?> {
        val pi = context.packageManager.getPackageInfo(context.packageName, 0)
        return mapOf("version" to (pi.versionName ?: ""),
            "build" to androidx.core.content.pm.PackageInfoCompat.getLongVersionCode(pi).toString(),
            "bundleId" to context.packageName)
    }

    override fun onMethodCall(call: MethodCall, result: MethodChannel.Result) {
        when (call.method) {
            // Live odometer scanner: same as iPhone. (The document scanner is iPhone-only; Android uses the app camera.)
            "scannerSupported" -> result.success(activity != null)
            "scanDocument" -> result.success(null)
            "appInfo" -> result.success(appInfo())
            "scanOdometer" -> scanOdometer(call, result)
            "recognize" -> background(result) {
                recognize(call.argument<String>("path")!!,
                    call.argument<Double>("x") ?: 0.0, call.argument<Double>("y") ?: 0.0,
                    call.argument<Double>("w") ?: 1.0, call.argument<Double>("h") ?: 1.0)
            }
            "shrink" -> background(result) { shrink(call.argument<String>("path")!!, call.argument<Int>("maxSide") ?: 1600) }
            else -> result.notImplemented()
        }
    }

    private fun background(result: MethodChannel.Result, work: () -> Any?) {
        worker.execute {
            try {
                val value = work()
                main.post { result.success(value) }
            } catch (e: Throwable) {
                main.post { result.error("ft_vision", e.message ?: e.toString(), null) }
            }
        }
    }

    /** Loads a photo the right way up (camera photos are often stored sideways with an EXIF rotation tag). */
    private fun loadUpright(path: String, maxSide: Int = 3000): Bitmap {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeFile(path, bounds)
        var sample = 1
        while (maxOf(bounds.outWidth, bounds.outHeight) / (sample * 2) >= maxSide) sample *= 2
        val bmp = BitmapFactory.decodeFile(path, BitmapFactory.Options().apply { inSampleSize = sample })
            ?: throw IllegalArgumentException("Cannot read photo")
        val degrees = when (ExifInterface(path).getAttributeInt(ExifInterface.TAG_ORIENTATION, ExifInterface.ORIENTATION_NORMAL)) {
            ExifInterface.ORIENTATION_ROTATE_90 -> 90f
            ExifInterface.ORIENTATION_ROTATE_180 -> 180f
            ExifInterface.ORIENTATION_ROTATE_270 -> 270f
            else -> 0f
        }
        if (degrees == 0f) return bmp
        val m = Matrix().apply { postRotate(degrees) }
        return Bitmap.createBitmap(bmp, 0, 0, bmp.width, bmp.height, m, true)
    }

    private fun recognize(path: String, x: Double, y: Double, w: Double, h: Double): List<Map<String, Any>> {
        var bmp = loadUpright(path)
        if (x > 0.0 || y > 0.0 || w < 1.0 || h < 1.0) {
            val left = (x.coerceIn(0.0, 1.0) * bmp.width).toInt()
            val top = (y.coerceIn(0.0, 1.0) * bmp.height).toInt()
            val cw = (w * bmp.width).toInt().coerceIn(1, bmp.width - left)
            val ch = (h * bmp.height).toInt().coerceIn(1, bmp.height - top)
            bmp = Bitmap.createBitmap(bmp, left, top, cw, ch)
        }
        val text = Tasks.await(recognizer.process(InputImage.fromBitmap(bmp, 0)))
        // Lines top to bottom, like Apple Vision returns them
        val lines = text.textBlocks.flatMap { it.lines }.sortedBy { it.boundingBox?.top ?: 0 }
        return lines.mapIndexed { i, line ->
            mapOf("text" to line.text, "confidence" to 0.9, "rank" to 0, "line" to i)
        }
    }

    private fun shrink(path: String, maxSide: Int): String {
        val bmp = loadUpright(path, maxSide * 2)
        val scale = maxSide.toDouble() / maxOf(bmp.width, bmp.height)
        val out = if (scale < 1.0) Bitmap.createScaledBitmap(bmp, (bmp.width * scale).toInt(), (bmp.height * scale).toInt(), true) else bmp
        val dest = File(context.cacheDir, "upload-" + File(path).nameWithoutExtension + ".jpg")
        FileOutputStream(dest).use { out.compress(Bitmap.CompressFormat.JPEG, 82, it) }
        return dest.absolutePath
    }
}
