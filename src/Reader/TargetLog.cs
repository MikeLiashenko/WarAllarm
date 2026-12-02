using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

// ── 🎯 Журнал цілей за днями (мапа «Підсумків» у застосунку) ───────────────────────
// areaLog знає лише офіційні сповіщення громад (БпЛА / КАБ / балістика / вибухи). Мапі періоду
// потрібні ВСІ типи цілей, як на карті ночі бота: шахеди, реактивні, крилаті, гіперзвук,
// балістика (з місцем пуску), КАБ, авіація, ФПВ, бандеролі, пуски шахедів.
// Джерело — журнал постів (journal/<день>.jsonl) і той самий розбір, що в NightSummary.FromJournal:
// тож і історія за всі дні журналу відновлюється сама, і типи збігаються з картою бота.
// Firebase targetLog/<yyyy-MM-dd> = {"p": [[хв, тип, N, місце, lat, lon, (oLat, oLon)]]}
//   хв — хвилини епохи Unix (UTC); тип: shahed|jet|cruise|hyper|balist|kab|avia|fpv|banderol|launch.
// Минулі дні — раз (і коли файл журналу змінився), сьогодні — раз на 10 хв.
public static class TargetLog
{
    const string JournalDir = "journal";
    const int KeepDays = 60;
    static readonly Dictionary<string, long> Sent = new(); // день → довжина файлу журналу, яку вже опублікували

    public static void Start(Func<FirebasePublisher?> fb) => _ = Task.Run(async () =>
    {
        await Task.Delay(TimeSpan.FromSeconds(40)); // правила вузла дописує NightMaps — після нього
        while (true)
        {
            try { if (fb() is { } p) await Sync(p); }
            catch (Exception ex) { Console.Error.WriteLine("⚠ targetLog: " + ex.Message); }
            await Task.Delay(TimeSpan.FromMinutes(10));
        }
    });

    static async Task Sync(FirebasePublisher pub)
    {
        if (!Directory.Exists(JournalDir)) return;
        int done = 0;
        foreach (var file in Directory.GetFiles(JournalDir, "*.jsonl").OrderByDescending(f => f))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (!DateTime.TryParseExact(name, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) continue;
            if (day < DateTime.Today.AddDays(-KeepDays)) break;
            var len = new FileInfo(file).Length;
            if (Sent.TryGetValue(name, out var was) && was == len) continue;
            var json = Build(file, day);
            if (await pub.Publish($"targetLog/{name}", json))
            {
                Sent[name] = len;
                done++;
            }
            await Task.Delay(300);
        }
        if (done > 1) Console.WriteLine($"🎯 Журнал цілей для «Підсумків»: опубліковано днів — {done}");
    }

    static long Min(DateTime local) => new DateTimeOffset(local).ToUnixTimeSeconds() / 60;
    static string N(double v) => Math.Round(v, 3).ToString(CultureInfo.InvariantCulture);
    static string J(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", " ");

    public static string Cat(NightSummary.Point p) => p switch
    {
        { Kind: ThreatKind.Aviation } => "avia",
        { Kind: ThreatKind.Missile, Weapon: { } w } when w.Contains("бандерол", StringComparison.OrdinalIgnoreCase) => "banderol",
        _ => NightSummary.Cat(p) is { Length: > 0 } c ? c : "",
    };

    /// День журналу → JSON точок (той самий розбір, що й карта ночі бота).
    public static string Build(string file, DateTime day)
    {
        var d = NightSummary.FromJournal(new[] { file }, day, day.AddDays(1).AddTicks(-1));
        var rows = new List<string>();
        // Та сама ціль у постах поспіль — раз на 20 хв (найбільше ×N), як «куди летіло» в боті.
        foreach (var g in d.Points.Select(p => (p, c: Cat(p))).Where(x => x.c != "")
                     .GroupBy(x => (x.c, x.p.Place, x.p.At.Ticks / TimeSpan.FromMinutes(20).Ticks)))
        {
            var (p, c) = g.OrderByDescending(x => x.p.N).First();
            rows.Add($"[{Min(g.Min(x => x.p.At))},\"{c}\",{p.N},\"{J(p.Place)}{(p.Approx ? "*" : "")}\",{N(p.Lat)},{N(p.Lon)}]");
        }
        foreach (var b in d.Ballistics)
            rows.Add($"[{Min(b.At)},\"balist\",{b.N},\"{J(b.Target)}\",{N(b.TLat)},{N(b.TLon)},{N(b.OLat)},{N(b.OLon)}]");
        // Пуски шахедів (канал пусків): час — час поста, місце — район запуску.
        foreach (var line in File.ReadLines(file))
        {
            if (!line.Contains("\"kind\":\"post\"") || !(line.Contains("\"ch\":\"ukraine_pyxx\"") || line.Contains("\"ch\":\"dnipro_pyxx\""))) continue;
            try
            {
                var e = System.Text.Json.JsonDocument.Parse(line).RootElement;
                var at = day + TimeSpan.Parse(e.GetProperty("t").GetString()!);
                if (LaunchFeed.ParseLaunch(e.GetProperty("text").GetString() ?? "") is not { } w) continue;
                foreach (var it in w.Items)
                    if (LaunchFeed.SiteCoords(it.Origin) is { } s)
                        rows.Add($"[{Min(at)},\"launch\",{it.N},\"{J(it.Origin)}{(it.Reactive ? " (реакт.)" : "")}\",{N(s.lat)},{N(s.lon)}]");
            }
            catch { }
        }
        return "{\"p\":[" + string.Join(",", rows) + "]}";
    }
}
