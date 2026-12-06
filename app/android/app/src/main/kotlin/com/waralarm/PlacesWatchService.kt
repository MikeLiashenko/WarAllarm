package com.waralarm

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.SharedPreferences
import android.content.pm.ServiceInfo
import android.media.AudioAttributes
import android.media.RingtoneManager
import android.os.Build
import android.os.IBinder
import android.os.PowerManager
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat
import org.json.JSONArray
import java.util.concurrent.Executors
import java.util.concurrent.ScheduledExecutorService
import java.util.concurrent.TimeUnit
import kotlin.math.roundToInt

/**
 * 🌙 «Фонова тривога» — the app's own background alarm for the user's places (no location needed).
 * Off by default; when turned on it keeps running with the app closed / phone locked (foreground
 * service), comes back after a reboot, and every 30 s reads the WarAlarm Firebase state itself:
 *   • 🔴 a target within the alarm radius of a place → alarm: «sound» — alarm sound + vibration,
 *     insistent until touched (wakes you at night); «vibrate» — ~5 s of vibration, no sound at all
 *     (nor on the info notifications) — fit for a meeting; all-clear after a quiet minute;
 *   • ☄ ballistic threat in a place's oblast → loud alarm too;
 *   • official alarm / all-clear in a place's raion → an ordinary notification.
 * These are WarAlarm's own notifications — no ntfy needed. While the app is open it stays
 * quiet (the in-app siren handles it), but keeps its state so nothing repeats on closing.
 */
class PlacesWatchService : Service() {

    companion object {
        const val PREFS = "waralarm_bg"
        const val K_ENABLED = "enabled"
        private const val CH_WATCH = "bg_watch"
        private const val CH_LOUD = "bg_alarm_sound_v1"
        // v2: ~5 s, not insistent (v1 buzzed for minutes, until touched).
        const val CH_VIBRO = "bg_alarm_vibro_v2"
        private const val CH_INFO = "bg_info"
        /** Офіційна тривога / відбій у режимі «лише вібрація» — без звуку сповіщення. */
        const val CH_INFO_QUIET = "bg_info_quiet_v1"
        /** Коротка вібрація тривоги «лише вібрація», ≈5 с. */
        val VIBRO_PATTERN = longArrayOf(0, 1000, 400, 1000, 400, 1000, 400, 800)
        val INFO_QUIET_PATTERN = longArrayOf(0, 300, 200, 300)
        private const val ID_WATCH = 5101

        @Volatile var running = false
        @Volatile var appForeground = false

        fun prefs(c: Context): SharedPreferences = c.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

        fun createQuietInfoChannel(nm: NotificationManager) {
            if (Build.VERSION.SDK_INT < 26) return
            nm.createNotificationChannel(NotificationChannel(CH_INFO_QUIET, "Тривоги й відбої (без звуку)", NotificationManager.IMPORTANCE_DEFAULT).apply {
                description = "Тривога й відбій у режимі «лише вібрація»"
                setSound(null, null)
                enableVibration(true)
                vibrationPattern = INFO_QUIET_PATTERN
            })
        }

        /** «Лише вібрація» — і для 🌙 місць, і для 🛰 геопозиції. */
        fun vibrateOnly(c: Context) = prefs(c).getString("mode", "sound") == "vibrate"

        /** Гасить фонові тривоги, що ще звучать / вібрують («Стоп» у застосунку, застосунок відкрили). */
        fun silence(c: Context) {
            val nm = c.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
            try {
                for (sbn in nm.activeNotifications)
                    if (sbn.id in 5200..5249 || sbn.id in 5400..5655) nm.cancel(sbn.id)
            } catch (_: Exception) {}
            GeoWatchService.silence(c)
        }

        fun start(c: Context): Boolean = try {
            ContextCompat.startForegroundService(c, Intent(c, PlacesWatchService::class.java)); true
        } catch (_: Exception) { false }

        fun stop(c: Context) {
            try { c.stopService(Intent(c, PlacesWatchService::class.java)) } catch (_: Exception) {}
        }

        /** User's places from the app: name, point, raion and oblast (polygon) names. */
        class Place(val name: String, val lat: Double, val lon: Double, val raion: String, val oblast: String)

        fun places(c: Context): List<Place> {
            val s = prefs(c).getString("places", null) ?: return emptyList()
            return try {
                val a = JSONArray(s)
                (0 until a.length()).mapNotNull { i ->
                    val o = a.optJSONObject(i) ?: return@mapNotNull null
                    Place(o.optString("n", "Місце"), o.optDouble("lat"), o.optDouble("lon"), o.optString("r"), o.optString("o"))
                }
            } catch (_: Exception) { emptyList() }
        }
    }

    private var exec: ScheduledExecutorService? = null
    private var wake: PowerManager.WakeLock? = null
    private val smartOn = mutableMapOf<String, Boolean>()
    private val calmSince = mutableMapOf<String, Long>()
    private val officialOn = mutableMapOf<String, String>()
    private var ballOn = setOf<String>()
    private var first = true

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        createChannels()
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        try {
            val type = when {
                Build.VERSION.SDK_INT >= 34 -> ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE
                Build.VERSION.SDK_INT >= 29 -> ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC
                else -> 0
            }
            ServiceCompat.startForeground(this, ID_WATCH, watchNotification("Підключаюсь до сервера…"), type)
        } catch (e: Exception) {
            stopSelf(); return START_NOT_STICKY // Android refused — never crash the app over it
        }
        running = true
        if (wake == null) wake = (getSystemService(POWER_SERVICE) as PowerManager)
            .newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "WarAlarm:placesWatch").apply { setReferenceCounted(false); acquire() }
        if (exec == null) {
            exec = Executors.newSingleThreadScheduledExecutor().also {
                it.scheduleWithFixedDelay({ try { tick() } catch (_: Throwable) {} }, 2, 30, TimeUnit.SECONDS)
            }
        }
        return START_STICKY
    }

    override fun onDestroy() {
        running = false
        exec?.shutdownNow(); exec = null
        try { wake?.release() } catch (_: Exception) {}
        wake = null
        super.onDestroy()
    }

    // ── Every 30 s ──────────────────────────────────────────────────────────
    private fun tick() {
        val p = prefs(this)
        if (!p.getBoolean(K_ENABLED, false)) { stopSelf(); return }
        val places = places(this)
        if (places.isEmpty()) { updateWatch("Немає місць — додай їх у «Мої місця» й увімкни 🔔"); return }
        val now = System.currentTimeMillis()
        val radius = p.getFloat("radius", 25f).toDouble()
        val loudMode = !vibrateOnly(this)
        val official = p.getBoolean("official", true)
        val quiet = appForeground // the app is open: its own siren speaks

        val ts = Live.stateTs()
        if (ts == null || now - ts > Live.STATE_STALE_MS) { updateWatch("📡 Немає свіжих даних з сервера — чекаю"); return }
        val targets = Live.targets() ?: run { updateWatch("📡 Немає зв'язку з сервером"); return }
        val alarms = if (official) Live.officialAlarms() else null
        val ball = Live.ballistic() ?: emptyMap()

        val lines = mutableListOf<String>()
        for ((i, pl) in places.withIndex()) {
            var nearest = Double.MAX_VALUE
            var top: Live.Target? = null
            for (t in targets) {
                val d = GeoWatchService.km(pl.lat, pl.lon, t.lat, t.lon)
                if (d < nearest) { nearest = d; top = t }
            }
            val what = top?.let { t ->
                "${t.label}${if (t.n > 1) " ×${t.n}" else ""} ~${nearest.roundToInt()} км" + (if (t.place.isNotEmpty()) " · ${t.place}" else "")
            } ?: ""
            // 🔴 Наша тривога: ціль ближче за радіус.
            val alarm = nearest <= radius
            if (alarm) {
                calmSince.remove(pl.name)
                if (smartOn[pl.name] != true) {
                    smartOn[pl.name] = true
                    if (!quiet) notifyLoud(5200 + i, "🔴 ТРИВОГА поруч — ${pl.name}",
                        (if (what.isNotEmpty()) "🎯 $what\n" else "") + "Ціль ближче ${radius.roundToInt()} км. В укриття! Подалі від вікон.", loudMode)
                }
            } else if (smartOn[pl.name] == true) {
                val since = calmSince.getOrPut(pl.name) { now }
                if (now - since >= 60_000) { // ціль на межі зони «блимає» — відбій після хвилини тиші
                    smartOn[pl.name] = false; calmSince.remove(pl.name)
                    cancel(5200 + i)
                    if (!quiet) notifyInfo(5250 + i, "🟢 Відбій — ${pl.name}", "Поруч чисто. До офіційного відбою — уважно.", loudMode)
                }
            }
            // 🔴/🟢 Офіційна тривога в районі місця.
            if (alarms != null) {
                val (raions, whole) = alarms
                val lvl = raions.entries.firstOrNull { Live.norm(it.key) == Live.norm(pl.raion) }?.value ?: whole[pl.oblast]
                val was = officialOn[pl.name]
                if (lvl != null && was == null) {
                    officialOn[pl.name] = lvl
                    if (!quiet && !first) notifyInfo(5300 + i, "${if (lvl == "red") "🔴 Повітряна тривога" else "🟡 Жовтий рівень"} — ${pl.name}",
                        "${pl.raion.ifEmpty { "Твій район" }}: прямуй в укриття.", loudMode)
                } else if (lvl == null && was != null) {
                    officialOn.remove(pl.name)
                    if (!quiet) notifyInfo(5300 + i, "🟢 Відбій тривоги — ${pl.name}", "${pl.raion.ifEmpty { "Твій район" }}: відбій. Бережи себе 💙", loudMode)
                }
            }
            lines += "${pl.name}: " + when {
                alarm -> "🔴 $what"
                officialOn[pl.name] != null -> "🟠 офіційна тривога" + (if (what.isNotEmpty()) " · $what" else "")
                what.isNotEmpty() -> "найближча $what"
                else -> "поруч чисто"
            }
        }
        // ☄ Загроза балістики в області місця.
        val myBall = places.filter { ball.containsKey(it.oblast) }.map { it.oblast }.toSet()
        for (o in myBall - ballOn) {
            val names = places.filter { it.oblast == o }.joinToString(", ") { it.name }
            val from = ball[o].orEmpty()
            if (!quiet) notifyLoud(5400 + (o.hashCode() and 0xff), "☄️ ЗАГРОЗА БАЛІСТИКИ — $names",
                (if (from.isNotEmpty()) "Район пуску: $from\n" else "") + "Пуску ще немає, але ракета летить лічені хвилини. Будь ближче до укриття.", loudMode)
        }
        for (o in ballOn - myBall) cancel(5400 + (o.hashCode() and 0xff))
        ballOn = myBall
        first = false

        updateWatch(lines.joinToString("\n") + " · зона ${radius.roundToInt()} км")
        Widgets.store(this, places.firstOrNull(), targets, radius, alarms, ball)
        if (Widgets.hasMaps(this)) {
            val (r, w) = alarms ?: (Live.officialAlarms() ?: (emptyMap<String, String>() to emptyMap()))
            Widgets.refreshMaps(this, MapRender.Data(targets, r, w, Live.since(), places.firstOrNull()))
        }
    }

    // ── Notifications ───────────────────────────────────────────────────────
    private fun createChannels() {
        if (Build.VERSION.SDK_INT < 26) return
        val nm = getSystemService(NOTIFICATION_SERVICE) as NotificationManager
        nm.createNotificationChannel(NotificationChannel(CH_WATCH, "Фонова тривога працює", NotificationManager.IMPORTANCE_LOW).apply {
            description = "Постійне сповіщення: WarAlarm стежить за твоїми місцями"
            setShowBadge(false)
        })
        nm.createNotificationChannel(NotificationChannel(CH_LOUD, "Тривога (звук і вібрація)", NotificationManager.IMPORTANCE_HIGH).apply {
            description = "Ціль поруч або загроза балістики — гучно, навіть уночі"
            setSound(RingtoneManager.getDefaultUri(RingtoneManager.TYPE_ALARM),
                AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_ALARM)
                    .setContentType(AudioAttributes.CONTENT_TYPE_SONIFICATION).build())
            enableVibration(true)
            vibrationPattern = longArrayOf(0, 800, 400, 800, 400, 800)
            lockscreenVisibility = Notification.VISIBILITY_PUBLIC
            setBypassDnd(true)
        })
        try { nm.deleteNotificationChannel("bg_alarm_vibro_v1") } catch (_: Exception) {}
        nm.createNotificationChannel(NotificationChannel(CH_VIBRO, "Тривога (лише вібрація)", NotificationManager.IMPORTANCE_HIGH).apply {
            description = "Ціль поруч або загроза балістики — коротка вібрація (~5 с), без звуку"
            setSound(null, null)
            enableVibration(true)
            vibrationPattern = VIBRO_PATTERN
            lockscreenVisibility = Notification.VISIBILITY_PUBLIC
        })
        createQuietInfoChannel(nm)
        nm.createNotificationChannel(NotificationChannel(CH_INFO, "Тривоги й відбої", NotificationManager.IMPORTANCE_DEFAULT).apply {
            description = "Офіційна тривога й відбій у районах твоїх місць"
        })
    }

    private fun watchNotification(text: String): Notification =
        NotificationCompat.Builder(this, CH_WATCH)
            .setSmallIcon(R.mipmap.ic_launcher)
            .setContentTitle("🌙 WarAlarm стежить за твоїми місцями")
            .setContentText(text.lineSequence().firstOrNull() ?: text)
            .setStyle(NotificationCompat.BigTextStyle().bigText(text))
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setPriority(NotificationCompat.PRIORITY_LOW)
            .setContentIntent(GeoWatchService.openAppIntent(this, 11))
            .build()

    private fun updateWatch(text: String) {
        val nm = getSystemService(NOTIFICATION_SERVICE) as NotificationManager
        try { nm.notify(ID_WATCH, watchNotification(text)) } catch (_: Exception) {}
    }

    private fun cancel(id: Int) {
        try { (getSystemService(NOTIFICATION_SERVICE) as NotificationManager).cancel(id) } catch (_: Exception) {}
    }

    private fun notifyLoud(id: Int, title: String, text: String, sound: Boolean) {
        val nm = getSystemService(NOTIFICATION_SERVICE) as NotificationManager
        val b = NotificationCompat.Builder(this, if (sound) CH_LOUD else CH_VIBRO)
            .setSmallIcon(R.mipmap.ic_launcher)
            .setContentTitle(title)
            .setContentText(text)
            .setStyle(NotificationCompat.BigTextStyle().bigText(text))
            .setCategory(NotificationCompat.CATEGORY_ALARM)
            .setPriority(NotificationCompat.PRIORITY_MAX)
            .setVisibility(NotificationCompat.VISIBILITY_PUBLIC)
            .setAutoCancel(true)
            .setContentIntent(GeoWatchService.openAppIntent(this, 12))
            .setFullScreenIntent(GeoWatchService.openAppIntent(this, 13), true)
        if (sound) b.setSound(RingtoneManager.getDefaultUri(RingtoneManager.TYPE_ALARM)).setVibrate(longArrayOf(0, 800, 400, 800, 400, 800))
        else b.setSound(null).setVibrate(VIBRO_PATTERN)
        val n = b.build()
        // Звук — повторюється, доки не торкнешся (щоб розбудило вночі). «Лише вібрація» — один раз, ~5 с:
        // FLAG_INSISTENT тут вібрував хвилинами.
        if (sound) n.flags = n.flags or Notification.FLAG_INSISTENT
        try { nm.notify(id, n) } catch (_: Exception) {}
    }

    private fun notifyInfo(id: Int, title: String, text: String, sound: Boolean) {
        val nm = getSystemService(NOTIFICATION_SERVICE) as NotificationManager
        val b = NotificationCompat.Builder(this, if (sound) CH_INFO else CH_INFO_QUIET)
        if (!sound) b.setSound(null).setVibrate(INFO_QUIET_PATTERN)
        val n = b
            .setSmallIcon(R.mipmap.ic_launcher)
            .setContentTitle(title)
            .setContentText(text)
            .setAutoCancel(true)
            .setContentIntent(GeoWatchService.openAppIntent(this, 14))
            .build()
        try { nm.notify(id, n) } catch (_: Exception) {}
    }
}
