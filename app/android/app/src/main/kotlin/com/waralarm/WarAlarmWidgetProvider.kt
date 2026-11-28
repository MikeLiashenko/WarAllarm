package com.waralarm

import android.appwidget.AppWidgetManager
import android.appwidget.AppWidgetProvider
import android.content.ComponentName
import android.content.Context
import android.content.SharedPreferences
import android.graphics.Color
import android.widget.RemoteViews
import org.json.JSONArray
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import kotlin.math.roundToInt

/**
 * 🏠 Home-screen widgets — plain Android RemoteViews, no plugin (home_widget crashed at
 * launch on a Galaxy Tab S10+). What they show is stored in «waralarm_widget» prefs by:
 *   • the app while it's open (exactly what «Зараз» shows),
 *   • the background alarm service every 30 s (when it's on),
 *   • the widget itself every 30 min (it reads the WarAlarm server for the first place).
 */
object Widgets {
    private const val PREFS = "waralarm_widget"
    private fun prefs(c: Context): SharedPreferences = c.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

    fun color(level: String) = when (level) {
        "alarm" -> Color.parseColor("#FF453A")
        "official" -> Color.parseColor("#FF8A3D")
        "warn" -> Color.parseColor("#FFB020")
        "stale" -> Color.parseColor("#8792A6")
        else -> Color.parseColor("#34D399")
    }

    /** From the app (Dart): level, title, place, detail, near («15 км»), lines (up to 4). */
    fun storeFromApp(c: Context, m: Map<*, *>) {
        val e = prefs(c).edit()
        e.putString("level", m["level"]?.toString() ?: "calm")
        e.putString("title", m["title"]?.toString() ?: "Спокійно")
        e.putString("place", m["place"]?.toString() ?: "")
        e.putString("detail", m["detail"]?.toString() ?: "")
        e.putString("near", m["near"]?.toString() ?: "")
        e.putString("lines", JSONArray((m["lines"] as? List<*>)?.map { it.toString() } ?: emptyList<String>()).toString())
        e.putLong("at", System.currentTimeMillis())
        e.apply()
        render(c)
    }

    /** From raw server data (background service / widget refresh) for [place]. */
    fun store(
        c: Context, place: PlacesWatchService.Companion.Place?, targets: List<Live.Target>, radius: Double,
        alarms: Pair<Map<String, String>, Map<String, String>>?, ball: Map<String, String>,
    ) {
        if (place == null) return
        val sorted = targets.map { it to GeoWatchService.km(place.lat, place.lon, it.lat, it.lon) }.sortedBy { it.second }
        val near = sorted.firstOrNull()
        val official = alarms?.let { (r, w) -> r.entries.firstOrNull { Live.norm(it.key) == Live.norm(place.raion) }?.value ?: w[place.oblast] }
        fun label(t: Live.Target, km: Double) =
            "${icon(t.label)} ${t.label}${if (t.n > 1) " ×${t.n}" else ""} — ${km.roundToInt()} км" + (if (t.place.isNotEmpty()) " · ${t.place}" else "")
        val (level, title) = when {
            near != null && near.second <= radius -> "alarm" to "🔴 ТРИВОГА поруч"
            ball.containsKey(place.oblast) -> "alarm" to "☄️ Загроза балістики"
            official != null -> "official" to (if (official == "red") "🟠 Повітряна тривога" else "🟡 Жовтий рівень")
            near != null && near.second <= radius * 1.7 -> "warn" to "⚠️ Загроза поруч"
            else -> "calm" to "🟢 Спокійно"
        }
        val e = prefs(c).edit()
        e.putString("level", level)
        e.putString("title", title)
        e.putString("place", place.name)
        e.putString("detail", near?.let { label(it.first, it.second) } ?: "Цілей у повітрі не видно")
        e.putString("near", near?.let { "${it.second.roundToInt()} км" } ?: "")
        e.putString("lines", JSONArray(sorted.take(4).map { label(it.first, it.second) }).toString())
        e.putLong("at", System.currentTimeMillis())
        e.apply()
        render(c)
    }

    private fun icon(label: String): String {
        val l = label.lowercase()
        return when {
            "баліст" in l -> "☄️"
            "каб" in l -> "💣"
            "ракет" in l || "бандерол" in l -> "🚀"
            "фпв" in l || "fpv" in l -> "🪖"
            "шахед" in l || "бпла" in l || "реактив" in l -> "🛵"
            else -> "🎯"
        }
    }

    /** Redraw every placed WarAlarm widget from the stored state. */
    fun render(c: Context) {
        val am = AppWidgetManager.getInstance(c)
        val p = prefs(c)
        val at = p.getLong("at", 0)
        val stale = at == 0L || System.currentTimeMillis() - at > 45 * 60_000L
        val level = if (stale) "stale" else p.getString("level", "calm") ?: "calm"
        val title = if (at == 0L) "WarAlarm" else p.getString("title", "Спокійно") ?: ""
        val place = p.getString("place", "") ?: ""
        val detail = if (at == 0L) "Відкрий застосунок, щоб віджет ожив" else p.getString("detail", "") ?: ""
        val near = p.getString("near", "") ?: ""
        val lines = try { JSONArray(p.getString("lines", "[]")).let { a -> (0 until a.length()).map { a.optString(it) } } } catch (_: Exception) { emptyList() }
        val upd = if (at == 0L) "WarAlarm" else
            "оновлено ${SimpleDateFormat("HH:mm", Locale.getDefault()).format(Date(at))}" + (if (stale) " · дані застарілі" else "")
        val col = color(level)
        val open = GeoWatchService.openAppIntent(c, 21)

        for (id in am.getAppWidgetIds(ComponentName(c, WarAlarmWidgetProvider::class.java))) {
            val v = RemoteViews(c.packageName, R.layout.waralarm_widget)
            v.setTextViewText(R.id.w_title, title); v.setTextColor(R.id.w_title, col)
            v.setTextViewText(R.id.w_percent, near); v.setTextColor(R.id.w_percent, col)
            v.setTextViewText(R.id.w_place, place)
            v.setTextViewText(R.id.w_detail, detail)
            v.setTextViewText(R.id.w_updated, upd)
            v.setOnClickPendingIntent(R.id.widget_root, open)
            try { am.updateAppWidget(id, v) } catch (_: Exception) {}
        }
        for (id in am.getAppWidgetIds(ComponentName(c, WarAlarmSmallWidgetProvider::class.java))) {
            val v = RemoteViews(c.packageName, R.layout.waralarm_widget_small)
            v.setTextViewText(R.id.w_title, title); v.setTextColor(R.id.w_title, col)
            v.setTextViewText(R.id.w_detail, if (near.isNotEmpty()) "$near · $place" else place.ifEmpty { "WarAlarm" })
            v.setOnClickPendingIntent(R.id.widget_root, open)
            try { am.updateAppWidget(id, v) } catch (_: Exception) {}
        }
        val lineIds = intArrayOf(R.id.w_l1, R.id.w_l2, R.id.w_l3, R.id.w_l4)
        for (id in am.getAppWidgetIds(ComponentName(c, WarAlarmListWidgetProvider::class.java))) {
            val v = RemoteViews(c.packageName, R.layout.waralarm_widget_list)
            v.setTextViewText(R.id.w_title, title); v.setTextColor(R.id.w_title, col)
            v.setTextViewText(R.id.w_place, place)
            for ((i, lid) in lineIds.withIndex()) {
                v.setTextViewText(lid, lines.getOrNull(i) ?: if (i == 0 && lines.isEmpty()) "Цілей у повітрі не видно" else "")
            }
            v.setTextViewText(R.id.w_updated, upd)
            v.setOnClickPendingIntent(R.id.widget_root, open)
            try { am.updateAppWidget(id, v) } catch (_: Exception) {}
        }
    }

    /** Every 30 min (and when placed): read the server ourselves for the first place. */
    fun refresh(c: Context, done: () -> Unit) {
        render(c)
        val place = PlacesWatchService.places(c).firstOrNull()
        if (place == null) { done(); return }
        Thread {
            try {
                val targets = Live.targets()
                if (targets != null) {
                    val radius = PlacesWatchService.prefs(c).getFloat("radius", 25f).toDouble()
                    store(c, place, targets, radius, Live.officialAlarms(), Live.ballistic() ?: emptyMap())
                }
            } catch (_: Throwable) {
            } finally { done() }
        }.start()
    }
}

open class WarAlarmWidgetProvider : AppWidgetProvider() {
    override fun onUpdate(context: Context, appWidgetManager: AppWidgetManager, appWidgetIds: IntArray) {
        val pending = goAsync()
        Widgets.refresh(context) { try { pending.finish() } catch (_: Exception) {} }
    }
}

/** 2×1: status + nearest distance. */
class WarAlarmSmallWidgetProvider : WarAlarmWidgetProvider()

/** 4×2: status + four nearest targets. */
class WarAlarmListWidgetProvider : WarAlarmWidgetProvider()
