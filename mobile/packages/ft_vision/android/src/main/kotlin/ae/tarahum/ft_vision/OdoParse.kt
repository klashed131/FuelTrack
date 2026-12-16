// Odometer number picking – the same rules as the iPhone scanner (FtVisionPlugin.swift, OdoParse).
// (c) 2026 Faraz Moula. All rights reserved.
package ae.tarahum.ft_vision

import android.graphics.RectF
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min

/** One line of text found, with where it is (0..1, origin bottom-left like Apple Vision). */
data class OdoObs(val texts: List<String>, val conf: Float, val box: RectF)

object OdoParse {
    /** LCD segment digits: a 7 whose thin top bar is faint reads as 1. When two readings differ only
     *  in one digit and it is 1 in one and 7 in the other, the 7 is the real digit. */
    fun sevenNotOne(a: Int, b: Int): Int? {
        val x = a.toString(); val y = b.toString()
        if (x.length != y.length) return null
        val d = x.indices.filter { x[it] != y[it] }
        if (d.size != 1) return null
        val i = d[0]
        return if (setOf(x[i], y[i]) == setOf('1', '7')) (if (x[i] == '7') a else b) else null
    }

    private val unitRe = Regex("(?i)(^|[^A-Z])(KM|KMS|MI|MILES|ODO)(?![A-Z/])")
    private val speedRe = Regex("(?i)(KM\\s*/\\s*H|KMH|MPH|KM/L|L/100|/H)")
    private val rejectRe = Regex("(?i)(TRIP|RANGE|AVG|AVE|DTE|FUEL|TEMP|°|%|:|ECO)")
    private val numRe = Regex("[0-9]+(?:[.,][0-9]+)?")
    private val fixes = mapOf('O' to '0', 'D' to '0', 'Q' to '0', 'U' to '0', 'I' to '1', 'L' to '1', '|' to '1', '!' to '1',
        'S' to '5', 'B' to '8', 'Z' to '2', 'G' to '6', 'T' to '7')
    private val lookAlike = mapOf('1' to "7", '7' to "1", '0' to "8", '8' to "0693", '6' to "58", '5' to "6", '9' to "8", '3' to "8")

    fun hasUnit(s: String) = unitRe.containsMatchIn(s.uppercase()) && !speedRe.containsMatchIn(s)

    /** Numbers in one piece of text that could be the odometer: (value, unit written next to it). */
    fun numbers(raw: String, minDigits: Int, maxDigits: Int): List<Pair<Int, Boolean>> {
        var t = raw.uppercase()
        if (speedRe.containsMatchIn(t) || rejectRe.containsMatchIn(t)) return emptyList()
        val withUnit = unitRe.containsMatchIn(t)
        for (w in listOf("ODOMETER", "ODO", "TOTAL", "KMS", "KM", "MILES", "MI")) t = t.replace(w, " ")
        t = t.replace(Regex("(?<=[0-9]) (?=[0-9])"), "")              // "84 354" → "84354"
        val chars = t.toCharArray()
        for (k in chars.indices) {
            val f = fixes[chars[k]] ?: continue
            val prev = k > 0 && chars[k - 1].isDigit()
            val next = k + 1 < chars.size && chars[k + 1].isDigit()
            if (prev || next) chars[k] = f
        }
        t = String(chars)
        val out = mutableListOf<Pair<Int, Boolean>>()
        for (m in numRe.findAll(t)) {
            var n = m.value
            val sep = n.indexOfFirst { it == '.' || it == ',' }
            if (sep >= 0) {
                if (n.length - sep - 1 == 3) n = n.replace(",", "").replace(".", "")   // 84,354
                else continue                                                            // 312.4 = trip meter
            }
            var digits = n
            while (digits.length > maxDigits && digits.startsWith("0")) digits = digits.substring(1)
            if (digits.length < minDigits || digits.length > maxDigits) continue
            val v = digits.toIntOrNull() ?: continue
            out.add(v to withUnit)
        }
        return out
    }

    fun tolerance(expected: Double, lastKm: Double?): Double {
        if (lastKm == null || lastKm <= 0 || expected < lastKm) return 30.0
        return max(15.0, (expected - lastKm) * 0.2)
    }

    /** An odometer never goes back, and cannot jump more than 20,000 km between two readings. */
    fun plausible(v: Double, lastKm: Double?): Boolean {
        if (lastKm == null || lastKm <= 0) return true
        return v >= lastKm - 1 && v <= lastKm + 20000
    }

    /** A leading digit missed (e.g. the narrow "1" on rolling odometers): 44969 with the car last at 144,900 → 144969. */
    fun restoreLeading(v: Int, lastKm: Double?): Int? {
        if (lastKm == null || lastKm <= 0 || v <= 0) return null
        val last = lastKm.toLong()
        val dv = v.toString().length
        if (last.toString().length <= dv) return null
        var base = 1L; repeat(dv) { base *= 10 }
        for (c in listOf((last / base) * base + v, (last / base + 1) * base + v))
            if (c <= Int.MAX_VALUE && plausible(c.toDouble(), lastKm)) return c.toInt()
        return null
    }

    /** A "km" label in the box (not "km/h" on the speed dial). */
    fun showsKm(obs: List<OdoObs>) = obs.any { o ->
        val t = o.texts.firstOrNull()?.lowercase() ?: return@any false
        Regex("(^|[^a-z])km(?!\\s*/\\s*h)([^a-z]|$)").containsMatchIn(t)
    }

    fun oneDigitRepairs(v: Int): List<Int> {
        val chars = v.toString().toCharArray()
        val out = mutableListOf<Int>()
        for (k in chars.indices) for (alt in lookAlike[chars[k]] ?: "") {
            val x = chars.copyOf(); x[k] = alt; x.concatToString().toIntOrNull()?.let { out.add(it) }
        }
        return out
    }

    /** Scores every possible odometer value in one frame. Higher = more likely. */
    fun score(obs: List<OdoObs>, minDigits: Int, maxDigits: Int, lastKm: Double?, expected: Double?, style: String): Map<Int, Double> {
        val unitBoxes = obs.filter { o -> o.texts.take(2).any { hasUnit(it) } }.map { it.box }
        val best = HashMap<Int, Double>()
        for (o in obs) {
            o.texts.take(3).forEachIndexed { rank, text ->
                val w = listOf(1.0, 0.6, 0.4)[rank]
                val found = mutableListOf<Triple<Int, Boolean, Double>>()
                for ((v, u) in numbers(text, minDigits, maxDigits + if (style == "Mechanical") 1 else 0)) {
                    found.add(Triple(v, u, 0.0))
                    // rolling drums: the right-most (coloured) drum is tenths – also try the number without it
                    if (style == "Mechanical" && v >= 10) found.add(Triple(v / 10, u, 0.15))
                }
                if (expected != null) {
                    val tol = tolerance(expected, lastKm)
                    for ((v, u, _) in found.toList()) if (abs(v - expected) > tol)
                        for (r in oneDigitRepairs(v)) if (abs(r - expected) <= tol) found.add(Triple(r, u, 0.35))
                }
                for ((v, withUnit, penalty) in found) {
                    val dv = v.toDouble()
                    var s = o.conf.toDouble() * w
                    if (!plausible(dv, lastKm)) s -= 1.0
                    if (withUnit) s += 1.0
                    if (!withUnit && unitBoxes.any { u ->
                            val vOverlap = min(u.bottom, o.box.bottom) - max(u.top, o.box.top)   // RectF: top = min y, bottom = max y
                            val beside = vOverlap > min(u.height(), o.box.height()) * 0.4 && u.left >= o.box.right - 0.03f && u.left <= o.box.right + 0.35f
                            val below = u.bottom <= o.box.top + 0.02f && u.bottom >= o.box.top - 0.35f && abs(u.centerX() - o.box.centerX()) < 0.3f
                            beside || below
                        }) s += 0.8
                    if (expected != null) {
                        val tol = tolerance(expected, lastKm)
                        s += max(0.0, 1 - abs(dv - expected) / (tol * 3)) * 1.2
                    } else if (lastKm != null && lastKm > 0) {
                        s += max(0.0, 1 - (dv - lastKm) / 3000) * 0.6
                    }
                    s += min(o.box.height().toDouble() * 2, 0.3)
                    s -= penalty
                    if (s > (best[v] ?: -1.0)) best[v] = s
                }
            }
        }
        return best
    }

    fun tripShowing(obs: List<OdoObs>) = obs.any { o ->
        val t = o.texts.firstOrNull()?.uppercase() ?: return@any false
        t.contains("TRIP") || Regex("^\\s*[0-9]{1,5}[.,][0-9]\\s*(KM|MI)?\\s*$").matches(t)
    }

    fun showsMiles(obs: List<OdoObs>) = obs.any { o ->
        val t = o.texts.firstOrNull()?.uppercase() ?: return@any false
        Regex("[0-9 ]\\s*(MI|MILES)\\b").containsMatchIn(t) && !t.contains("MIN")
    }
}
