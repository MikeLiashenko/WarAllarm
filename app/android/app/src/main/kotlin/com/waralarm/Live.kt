package com.waralarm

import org.json.JSONArray
import org.json.JSONObject
import java.net.HttpURLConnection
import java.net.URL

/**
 * Live WarAlarm data straight from the Firebase state (the same the app shows), for the
 * native background watchers and the home-screen widgets. Short blocking HTTP calls —
 * call them off the main thread.
 */
object Live {
    const val DB = "https://waralarm-c8c1f-default-rtdb.europe-west1.firebasedatabase.app"
    /** Server silent longer than this — no alarms on stale data. */
    const val STATE_STALE_MS = 10 * 60_000L

    class Target(val lat: Double, val lon: Double, val label: String, val n: Int, val place: String)

    fun getJson(url: String): String? = try {
        val c = URL(url).openConnection() as HttpURLConnection
        c.connectTimeout = 15_000; c.readTimeout = 20_000
        c.setRequestProperty("Accept", "application/json")
        try { if (c.responseCode == 200) c.inputStream.bufferedReader().use { it.readText() } else null } finally { c.disconnect() }
    } catch (_: Exception) { null }

    /** Server time of the last state write (ms), or null — no connection. */
    fun stateTs(): Long? = getJson("$DB/state/ts.json")?.trim()?.toLongOrNull()

    /** Live exact targets (compact «state/near», older server — full «state/threats»). null — no connection. */
    fun targets(): List<Target>? {
        val near = getJson("$DB/state/near.json") ?: return null
        val out = mutableListOf<Target>()
        if (near.trim() != "null") {
            val arr = try { JSONObject(near).optJSONArray("t") } catch (_: Exception) { null } ?: return out
            for (i in 0 until arr.length()) {
                val a = arr.optJSONArray(i) ?: continue
                out += Target(a.optDouble(0), a.optDouble(1), a.optString(2, "Ціль"), a.optInt(3, 1), a.optString(4, ""))
            }
            return out
        }
        val arr = try { JSONArray(getJson("$DB/state/threats.json")?.takeIf { it.trim() != "null" } ?: "[]") } catch (_: Exception) { return null }
        for (i in 0 until arr.length()) {
            val t = arr.optJSONObject(i) ?: continue
            if (t.optBoolean("down") || t.optBoolean("launch") || t.optBoolean("forecast") || t.optBoolean("approx")) continue
            if (t.optString("stage") == "Passed" || !t.has("lat") || !t.has("lon")) continue
            out += Target(t.getDouble("lat"), t.getDouble("lon"), t.optString("label", "Ціль"), t.optInt("n", 1), t.optString("place"))
        }
        return out
    }

    /** Official alarms: raion name → level, and oblasts alarmed as a whole (polygon name → level). */
    fun officialAlarms(): Pair<Map<String, String>, Map<String, String>>? {
        fun map(s: String?): Map<String, String>? {
            if (s == null) return null
            if (s.trim() == "null") return emptyMap()
            return try {
                val o = JSONObject(s); o.keys().asSequence().associateWith { o.optString(it) }
            } catch (_: Exception) { null }
        }
        val r = map(getJson("$DB/state/raions.json")) ?: return null
        val w = map(getJson("$DB/state/oblastWhole.json")) ?: return null
        return r to w
    }

    /** ☄ Oblasts (polygon names) with a ballistic threat now → launch area ('' — unknown). */
    fun ballistic(): Map<String, String>? {
        val s = getJson("$DB/state/ballThreat.json") ?: return null
        if (s.trim() == "null") return emptyMap()
        return try {
            val act = JSONObject(s).optJSONArray("active") ?: return emptyMap()
            val out = mutableMapOf<String, String>()
            for (i in 0 until act.length()) {
                val e = act.optJSONObject(i) ?: continue
                val o = e.optString("o"); if (o.isNotEmpty()) out[o] = e.optString("from", "")
            }
            out
        } catch (_: Exception) { null }
    }

    /** ⏱ When running alarms began: raion (normalized) → ms, and oblast polygon name → ms. */
    fun since(): Map<String, Long> {
        val s = getJson("$DB/state/alertsSince.json") ?: return emptyMap()
        if (s.trim() == "null") return emptyMap()
        return try {
            val o = JSONObject(s); val out = mutableMapOf<String, Long>()
            o.optJSONObject("r")?.let { r -> r.keys().forEach { k -> out[norm(k)] = r.optLong(k) } }
            o.optJSONObject("o")?.let { r -> r.keys().forEach { k -> out[k] = r.optLong(k) } }
            out
        } catch (_: Exception) { emptyMap() }
    }

    fun norm(s: String) = s.replace('’', '\'').replace('ʼ', '\'').replace('`', '\'').lowercase()
}
