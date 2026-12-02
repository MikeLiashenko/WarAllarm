using System.Text.Json;

// ── ⏱ Коли почалась кожна тривога, що триває (для відтінків карти: світлий — щойно, темний — давно) ──
// Своя пам'ять: район уперше видно в офіційному фіді → запам'ятали час (або раніший початок з AreaLog,
// якщо історія його знає). Зник із фіду двічі поспіль — забули. Зберігаємо на диск, щоб оновлення
// сервера посеред тривоги не робило всі тривоги «щойно почались».
public static class AlarmSince
{
    const string File_ = "alarm_since.json";
    static readonly Dictionary<string, DateTime> Raion = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, int> Miss = new(StringComparer.OrdinalIgnoreCase);
    // Область цілком під тривогою (районів у фіді нема): раніше початок не запам'ятовувався — щоопитування «зараз»,
    // і Крим із Луганщиною на карті завжди «щойно почались» (1.12). Тепер — як і райони.
    static readonly Dictionary<string, DateTime> Oblast = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, int> MissO = new(StringComparer.OrdinalIgnoreCase);
    // Окуповані — тривога не знімається з 2022 року (дати з alerts.in.ua).
    static readonly Dictionary<string, DateTime> Permanent = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Luhans'k"] = new DateTime(2022, 4, 4, 19, 45, 0),
        ["Crimea"] = new DateTime(2022, 12, 11, 0, 22, 0),
        ["Sevastopol'"] = new DateTime(2022, 12, 11, 0, 22, 0),
    };
    static bool _loaded;
    static DateTime _saved = DateTime.MinValue;

    static long Ms(DateTime t) => new DateTimeOffset(t).ToUnixTimeMilliseconds();

    /// Оновити за знімком фіду; повертає JSON {"r": {район: мс}, "o": {область-полігон: мс}}.
    public static string Update(OfficialAlerts.Snapshot snap, DateTime now)
    {
        lock (Raion)
        {
            if (!_loaded) Load(now);
            var (logR, logO) = AreaLog.OpenSince();
            var cur = snap.ByRaion ?? new();
            foreach (var r in cur.Keys)
            {
                Miss.Remove(r);
                var start = Raion.TryGetValue(r, out var was) ? was : now;
                if (snap.RaionObl?.TryGetValue(r, out var pob) == true && pob is not null && Permanent.TryGetValue(pob, out var perm) && perm < start)
                    start = perm;
                if (logR.TryGetValue(r, out var lm) && DateTimeOffset.FromUnixTimeMilliseconds(lm).LocalDateTime < start)
                    start = DateTimeOffset.FromUnixTimeMilliseconds(lm).LocalDateTime;
                Raion[r] = start;
            }
            foreach (var r in Raion.Keys.Where(r => !cur.ContainsKey(r)).ToList())
            {
                Miss[r] = Miss.GetValueOrDefault(r) + 1;
                if (Miss[r] >= 2) { Raion.Remove(r); Miss.Remove(r); }
            }
            var o = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var (r, t) in Raion)
                if (snap.RaionObl?.TryGetValue(r, out var obl) == true && obl is not null && (!o.TryGetValue(obl, out var ot) || Ms(t) < ot))
                    o[obl] = Ms(t);
            // Область цілком під тривогою, а районів у фіді нема — з AreaLog або «щойно».
            var whole = snap.ByOblastWhole ?? new();
            foreach (var obl in whole.Keys)
            {
                MissO.Remove(obl);
                var start = Oblast.TryGetValue(obl, out var was) ? was : now;
                if (logO.TryGetValue(obl, out var lo) && DateTimeOffset.FromUnixTimeMilliseconds(lo).LocalDateTime < start)
                    start = DateTimeOffset.FromUnixTimeMilliseconds(lo).LocalDateTime;
                if (Permanent.TryGetValue(obl, out var perm) && perm < start) start = perm;
                Oblast[obl] = start;
                if (!o.TryGetValue(obl, out var ot) || Ms(start) < ot) o[obl] = Ms(start);
            }
            foreach (var obl in Oblast.Keys.Where(k => !whole.ContainsKey(k)).ToList())
            {
                MissO[obl] = MissO.GetValueOrDefault(obl) + 1;
                if (MissO[obl] >= 2) { Oblast.Remove(obl); MissO.Remove(obl); }
            }
            if (now - _saved > TimeSpan.FromMinutes(1)) Save(now);
            return JsonSerializer.Serialize(new { r = Raion.ToDictionary(kv => kv.Key, kv => Ms(kv.Value)), o });
        }
    }

    /// Початок тривоги району, що триває (для відтінків картинки каналів/бота); null — невідомо.
    public static DateTime? RaionStart(string raion) { lock (Raion) return Raion.TryGetValue(raion, out var t) ? t : null; }

    /// Початок тривоги на всю область (полігон англ.); окуповані — з 2022.
    public static DateTime? OblastStart(string obl)
    {
        lock (Raion) return Oblast.TryGetValue(obl, out var t) ? t : Permanent.TryGetValue(obl, out var p) ? p : null;
    }

    /// Офлайн (mappng з WA_STATE): початки з `alertsSince` знімка Firebase {"r":{…},"o":{…}}.
    public static void Seed(string json)
    {
        lock (Raion)
        {
            _loaded = true;
            using var doc = JsonDocument.Parse(json);
            foreach (var (key, dict) in new[] { ("r", Raion), ("o", Oblast) })
                if (doc.RootElement.TryGetProperty(key, out var e))
                    foreach (var p in e.EnumerateObject())
                        dict[p.Name] = DateTimeOffset.FromUnixTimeMilliseconds(p.Value.GetInt64()).LocalDateTime;
        }
    }

    static void Load(DateTime now)
    {
        _loaded = true;
        try
        {
            if (!File.Exists(File_)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(File_));
            var at = DateTimeOffset.FromUnixTimeMilliseconds(doc.RootElement.GetProperty("at").GetInt64()).LocalDateTime;
            if (now - at > TimeSpan.FromMinutes(30)) return; // сервер довго стояв — що триває, не знаємо
            foreach (var p in doc.RootElement.GetProperty("r").EnumerateObject())
                Raion[p.Name] = DateTimeOffset.FromUnixTimeMilliseconds(p.Value.GetInt64()).LocalDateTime;
            if (doc.RootElement.TryGetProperty("o", out var oo))
                foreach (var p in oo.EnumerateObject())
                    Oblast[p.Name] = DateTimeOffset.FromUnixTimeMilliseconds(p.Value.GetInt64()).LocalDateTime;
        }
        catch (Exception ex) { Console.Error.WriteLine("⚠ alarm_since: " + ex.Message); }
    }

    static void Save(DateTime now)
    {
        _saved = now;
        try
        {
            File.WriteAllText(File_, JsonSerializer.Serialize(new { at = Ms(now), r = Raion.ToDictionary(kv => kv.Key, kv => Ms(kv.Value)),
                                                                     o = Oblast.ToDictionary(kv => kv.Key, kv => Ms(kv.Value)) }));
        }
        catch (Exception ex) { Console.Error.WriteLine("⚠ alarm_since save: " + ex.Message); }
    }
}
