using System.Text.RegularExpressions;

// ── Запасний довідник сіл (GeoNames, geonames.org, CC BY 4.0) ─────────────────────
// Cities.cs — ~5 тис. міст і великих сіл; монітори ж пишуть про будь-яке село: «Завертає до Любимівки курс
// Георгіївське», «Відвернув на Скелювате» (18.12 08:51–08:55, Вільнянськ) — усе «місце не знайдено», і шахед,
// що кружляв пів години, зникав з карти. villages.tsv — ~45 тис. назв (укр. і рос.), яких нема в Cities.cs.
// Лише запасний шлях: коли нічого іншого не знайшлось. Тезок багато («Петрівське» — 80 сіл), тож беремо село,
// тільки якщо воно одне поруч із попередньою міткою каналу (≤ 45 км) або одне в області каналу.
public static class Villages
{
    sealed record V(string Name, double Lat, double Lon);
    static readonly Dictionary<string, List<V>> ByCore = Load();

    // Загальні слова, що випадково є назвами хуторів: «над островом», «біля вокзалу», «на кордоні», «Центр».
    static readonly HashSet<string> Stop = new[] { "Острів", "Селище", "Схід", "Захід", "Річка", "Поле", "Кордон", "Граница", "Город", "Берег",
        "Затока", "Порт", "Вокзал", "Центр", "Набережна", "Аеропорт", "Місто", "Район", "Область", "Північ", "Південь", "Море", "Ліс" }
        .Select(Core).ToHashSet();

    public static int Count => ByCore.Values.Sum(l => l.Count);

    static Dictionary<string, List<V>> Load()
    {
        var res = new Dictionary<string, List<V>>(StringComparer.Ordinal);
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "villages.tsv");
            if (!File.Exists(path)) path = "villages.tsv";
            if (!File.Exists(path)) return res;
            foreach (var line in File.ReadLines(path))
            {
                if (line.Length == 0 || line[0] == '#') continue;
                var p = line.Split('\t');
                if (p.Length < 3 || !double.TryParse(p[1], System.Globalization.CultureInfo.InvariantCulture, out var lat)
                    || !double.TryParse(p[2], System.Globalization.CultureInfo.InvariantCulture, out var lon)) continue;
                var core = Core(p[0]);
                if (core.Length < 4) continue;
                if (!res.TryGetValue(core, out var l)) res[core] = l = new();
                // Одне село буває двома записами за кілометр одне від одного.
                if (!l.Any(v => ThreatGeo.Km((v.Lat, v.Lon), (lat, lon)) < 3)) l.Add(new V(p[0], lat, lon));
            }
        }
        catch { /* без довідника — як раніше */ }
        return res;
    }

    // «Любимівки»/«Любимівку»/«Любимівка» → «любимівк»; «Георгіївського»/«Георгіївське» → «георгіївськ».
    static string Core(string s)
    {
        var t = PlaceFinder.Norm(s);
        t = Regex.Replace(t, @"(?:ого|ому|ими|ій|ий|ої|ою|ою|ам|ах|ів)$", "");
        return Regex.Replace(t, "[аеєиіїоуюяь]+$", "");
    }

    /// Село з довідника з такою назвою в межах km від точки (найближче), або null.
    public static (string name, double lat, double lon)? Near(string phrase, (double lat, double lon) at, double km)
    {
        var core = Core(phrase);
        if (core.Length < 4 || !ByCore.TryGetValue(core, out var list)) return null;
        var v = list.MinBy(x => ThreatGeo.Km((x.Lat, x.Lon), at));
        return v is not null && ThreatGeo.Km((v.Lat, v.Lon), at) <= km ? (v.Name, v.Lat, v.Lon) : null;
    }

    /// Скільки сіл з такою назвою в цих областях.
    public static int CountIn(string phrase, IReadOnlyCollection<string> region)
    {
        var core = Core(phrase);
        if (core.Length < 4 || region.Count == 0 || !ByCore.TryGetValue(core, out var list)) return 0;
        return list.Count(v => region.Any(o => PlaceFinder.InOblast((v.Lat, v.Lon), o, 10)));
    }

    /// Село з довідника: одне в межах <paramref name="nearKm"/> від <paramref name="anchor"/> (попередня мітка каналу)
    /// або одне в області <paramref name="region"/>. Інакше null — краще «місце не знайдено», ніж тезка за 300 км.
    public static (string name, double lat, double lon)? Find(string phrase, (double lat, double lon)? anchor,
        IReadOnlyCollection<string> region, double nearKm = 45)
    {
        var core = Core(phrase);
        if (core.Length < 4 || Stop.Contains(core) || !ByCore.TryGetValue(core, out var list)) return null;
        // Назва має бути словом-назвою, а не загальним словом із довідника («Поле», «Гай»): лише 5+ літер.
        if (PlaceFinder.Norm(phrase).Replace(" ", "").Length < 5) return null;
        if (anchor is { } a)
        {
            var near = list.Where(v => ThreatGeo.Km((v.Lat, v.Lon), a) <= nearKm).OrderBy(v => ThreatGeo.Km((v.Lat, v.Lon), a)).ToList();
            if (near.Count == 1) return (near[0].Name, near[0].Lat, near[0].Lon);
            // Дві тезки поруч: «Любимівка» за 6 км від Вільнянська й за 38 км — найближча, якщо вона явно ближча.
            if (near.Count > 1)
            {
                double d0 = ThreatGeo.Km((near[0].Lat, near[0].Lon), a), d1 = ThreatGeo.Km((near[1].Lat, near[1].Lon), a);
                return d0 <= 20 && d1 >= 2 * d0 + 5 ? (near[0].Name, near[0].Lat, near[0].Lon) : null;
            }
        }
        if (region.Count > 0)
        {
            var inReg = list.Where(v => region.Any(o => PlaceFinder.InOblast((v.Lat, v.Lon), o, 10))).ToList();
            if (inReg.Count == 1) return (inReg[0].Name, inReg[0].Lat, inReg[0].Lon);
        }
        return null;
    }
}
