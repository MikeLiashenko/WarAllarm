package com.waralarm

import android.content.Context
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Path
import android.graphics.RectF
import org.json.JSONArray
import kotlin.math.cos
import kotlin.math.max
import kotlin.math.min

/**
 * 🗺 Map pictures for the home-screen map widgets — drawn by Android itself (Canvas), so they
 * stay fresh with the app closed. Same look as the app: official alarms (raion-level, light =
 * just began, dark = for hours), our «danger» spots around live targets, the targets and the
 * user's place. Geometry: assets/oblasts.json + raions.json (exported from the app's data).
 */
object MapRender {
    class Poly(val name: String, val rings: List<FloatArray>) { // interleaved lon,lat
        val box: RectF = RectF(999f, 999f, -999f, -999f).also { b ->
            for (r in rings) for (i in r.indices step 2) {
                b.left = min(b.left, r[i]); b.right = max(b.right, r[i])
                b.top = min(b.top, r[i + 1]); b.bottom = max(b.bottom, r[i + 1])
            }
        }
        fun contains(lon: Float, lat: Float): Boolean {
            if (lon < box.left || lon > box.right || lat < box.top || lat > box.bottom) return false
            var inside = false
            for (r in rings) {
                var j = r.size - 2
                var i = 0
                while (i < r.size) {
                    val xi = r[i]; val yi = r[i + 1]; val xj = r[j]; val yj = r[j + 1]
                    if ((yi > lat) != (yj > lat) && lon < (xj - xi) * (lat - yi) / (yj - yi) + xi) inside = !inside
                    j = i; i += 2
                }
            }
            return inside
        }
    }

    @Volatile private var oblasts: List<Poly>? = null
    @Volatile private var raions: List<Pair<Poly, String?>>? = null // raion + its oblast

    private fun load(c: Context, file: String): List<Poly> {
        val a = JSONArray(c.assets.open(file).bufferedReader().use { it.readText() })
        return (0 until a.length()).map { i ->
            val o = a.getJSONObject(i)
            val rs = o.getJSONArray("r")
            Poly(o.optString("n"), (0 until rs.length()).map { k ->
                val ring = rs.getJSONArray(k)
                FloatArray(ring.length() * 2).also { f ->
                    for (p in 0 until ring.length()) {
                        val pt = ring.getJSONArray(p); f[p * 2] = pt.getDouble(0).toFloat(); f[p * 2 + 1] = pt.getDouble(1).toFloat()
                    }
                }
            })
        }
    }

    @Synchronized private fun ensure(c: Context) {
        if (oblasts != null) return
        val obl = load(c, "oblasts.json")
        raions = load(c, "raions.json").map { r ->
            val f = r.rings.maxByOrNull { it.size }!!
            var sx = 0f; var sy = 0f
            for (i in f.indices step 2) { sx += f[i]; sy += f[i + 1] }
            val n = f.size / 2
            r to obl.firstOrNull { it.contains(sx / n, sy / n) }?.name
        }
        oblasts = obl
    }

    fun oblastAt(c: Context, lat: Double, lon: Double): String? {
        ensure(c); return oblasts!!.firstOrNull { it.contains(lon.toFloat(), lat.toFloat()) }?.name
    }

    class Data(
        val targets: List<Live.Target>,
        val raionLv: Map<String, String>,
        val wholeLv: Map<String, String>,
        val since: Map<String, Long>, // raion (norm) / oblast → start ms
        val place: PlacesWatchService.Companion.Place?,
    )

    private val alarmRed = Color.rgb(0xC0, 0x30, 0x3F)
    private val alarmYellow = Color.rgb(0xF2, 0xB7, 0x05)

    private fun mix(a: Int, b: Int, t: Float) = Color.rgb(
        (Color.red(a) + (Color.red(b) - Color.red(a)) * t).toInt(),
        (Color.green(a) + (Color.green(b) - Color.green(a)) * t).toInt(),
        (Color.blue(a) + (Color.blue(b) - Color.blue(a)) * t).toInt())

    /** Fill for a level and how long it has lasted: light — just began, dark — for hours. */
    private fun fill(level: String, sinceMs: Long?, now: Long): Int {
        val red = level == "red"
        val base = if (red) alarmRed else alarmYellow
        val m = if (sinceMs == null) 60.0 else (now - sinceMs) / 60000.0
        val (c, a) = when {
            m < 30 -> mix(base, Color.WHITE, 0.45f) to (if (red) 0.55f else 0.6f)
            m < 120 -> base to (if (red) 0.62f else 0.66f)
            m < 360 -> mix(base, Color.BLACK, 0.25f) to (if (red) 0.72f else 0.75f)
            else -> mix(base, Color.BLACK, 0.45f) to (if (red) 0.82f else 0.84f)
        }
        return Color.argb((a * 255).toInt(), Color.red(c), Color.green(c), Color.blue(c))
    }

    fun kindColor(label: String): Int {
        val l = label.lowercase()
        return when {
            "баліст" in l -> Color.rgb(0xFF, 0x2D, 0x55)
            "каб" in l -> Color.rgb(0xFF, 0xD6, 0x0A)
            "ракет" in l || "бандерол" in l || "крилат" in l -> Color.rgb(0xE0, 0x40, 0xFB)
            "фпв" in l || "fpv" in l -> Color.rgb(0x8B, 0xC3, 0x4A)
            "реактив" in l -> Color.rgb(0xFF, 0x5E, 0x3A)
            "шахед" in l || "бпла" in l -> Color.rgb(0xFF, 0x8A, 0x3D)
            else -> Color.rgb(0x9A, 0xA4, 0xB2)
        }
    }

    /** «Danger» radius around a target: where it's better not to be now. */
    fun dangerKm(label: String): Double {
        val l = label.lowercase()
        return when {
            "баліст" in l -> 20.0
            "ракет" in l || "бандерол" in l || "крилат" in l -> 15.0
            "реактив" in l -> 12.0
            "каб" in l -> 10.0
            "фпв" in l || "fpv" in l -> 5.0
            else -> 10.0
        }
    }

    /** [oblast] null — all Ukraine. */
    fun render(c: Context, w: Int, h: Int, oblast: String?, d: Data): Bitmap {
        ensure(c)
        val obl = oblasts!!; val rai = raions!!
        val bmp = Bitmap.createBitmap(w, h, Bitmap.Config.RGB_565)
        val cv = Canvas(bmp)
        cv.drawColor(Color.rgb(0x0B, 0x12, 0x1E))
        // View box: Ukraine, or the oblast with a margin.
        val focus = oblast?.let { o -> obl.firstOrNull { it.name == o } }
        val box = RectF(focus?.box ?: RectF(22.1f, 44.3f, 40.3f, 52.4f))
        val mx = (box.right - box.left) * if (focus != null) 0.12f else 0.02f
        val my = (box.bottom - box.top) * if (focus != null) 0.12f else 0.02f
        box.set(box.left - mx, box.top - my, box.right + mx, box.bottom + my)
        val k = cos(Math.toRadians(((box.top + box.bottom) / 2).toDouble())).toFloat()
        val pad = 8f
        val s = min((w - 2 * pad) / ((box.right - box.left) * k), (h - 2 * pad) / (box.bottom - box.top))
        val ox = (w - (box.right - box.left) * k * s) / 2
        val oy = (h - (box.bottom - box.top) * s) / 2
        fun x(lon: Float) = ox + (lon - box.left) * k * s
        fun y(lat: Float) = oy + (box.bottom - lat) * s
        fun path(p: Poly) = Path().also { pa ->
            for (r in p.rings) {
                pa.moveTo(x(r[0]), y(r[1]))
                var i = 2; while (i < r.size) { pa.lineTo(x(r[i]), y(r[i + 1])); i += 2 }
                pa.close()
            }
        }
        val pxPerKm = s / 111f
        val now = System.currentTimeMillis()
        val fillP = Paint(Paint.ANTI_ALIAS_FLAG)
        val strokeP = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE }

        // Land.
        for (p in obl) {
            fillP.color = if (focus == null || p.name == focus.name) Color.rgb(0x1C, 0x25, 0x34) else Color.rgb(0x14, 0x1B, 0x27)
            cv.drawPath(path(p), fillP)
        }
        // Official alarms: whole oblasts, then raions.
        val rlv = d.raionLv.mapKeys { Live.norm(it.key) }
        for (p in obl) {
            val lv = d.wholeLv[p.name] ?: continue
            fillP.color = fill(lv, d.since[p.name], now); cv.drawPath(path(p), fillP)
        }
        for ((p, o) in rai) {
            val lv = rlv[Live.norm(p.name)] ?: continue
            if (o != null && d.wholeLv[o] == lv) continue
            fillP.color = fill(lv, d.since[Live.norm(p.name)] ?: o?.let { d.since[it] }, now)
            cv.drawPath(path(p), fillP)
        }
        // Raion borders (oblast view only), oblast borders.
        if (focus != null) {
            strokeP.strokeWidth = 1f; strokeP.color = Color.argb(70, 0x82, 0x96, 0xB4)
            for ((p, o) in rai) if (o == focus.name) cv.drawPath(path(p), strokeP)
        }
        strokeP.strokeWidth = if (focus != null) 1.6f else 1f; strokeP.color = Color.argb(150, 0x3A, 0x7B, 0xF2)
        for (p in obl) cv.drawPath(path(p), strokeP)

        // 🔴 Our alarm: red spots where it's dangerous now (one layer — overlaps don't darken).
        if (d.targets.isNotEmpty()) {
            val layer = cv.saveLayerAlpha(0f, 0f, w.toFloat(), h.toFloat(), 80)
            fillP.color = Color.rgb(0xFF, 0x3B, 0x30)
            for (t in d.targets) cv.drawCircle(x(t.lon.toFloat()), y(t.lat.toFloat()), (dangerKm(t.label) * pxPerKm).toFloat().coerceAtLeast(5f), fillP)
            cv.restoreToCount(layer)
        }
        // Targets.
        val dot = if (focus != null) 5.5f else 3.6f
        for (t in d.targets) {
            val px = x(t.lon.toFloat()); val py = y(t.lat.toFloat())
            if (px < -10 || py < -10 || px > w + 10 || py > h + 10) continue
            fillP.color = kindColor(t.label); cv.drawCircle(px, py, dot, fillP)
            strokeP.strokeWidth = 1.2f; strokeP.color = Color.WHITE; cv.drawCircle(px, py, dot, strokeP)
        }
        // My place.
        d.place?.let { pl ->
            val px = x(pl.lon.toFloat()); val py = y(pl.lat.toFloat())
            fillP.color = Color.rgb(0x4C, 0x93, 0xFF); cv.drawCircle(px, py, 5f, fillP)
            strokeP.strokeWidth = 2f; strokeP.color = Color.WHITE; cv.drawCircle(px, py, 5f, strokeP)
            val tp = Paint(Paint.ANTI_ALIAS_FLAG).apply {
                color = Color.WHITE; textSize = 11f * c.resources.displayMetrics.density / 1.4f
                setShadowLayer(3f, 0f, 0f, Color.BLACK)
            }
            cv.drawText(pl.name, px + 8, py + 4, tp)
        }
        return bmp
    }
}
