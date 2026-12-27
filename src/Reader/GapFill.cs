using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

/// 🩹 Дірка в аналітиці. Сервер лежав 25.12 20:28 – 27.12 12:33: ні тривог, ні цілей за ці дні в «Аналітиці» й «Підсумках».
/// Після старту шукаємо в журналі постів паузи понад [MinHole] за останній тиждень і дочитуємо їх із публічних сторінок
/// t.me/s/<канал> (не через акаунт — свіжу сесію не навантажуємо). Лише канали, на яких стоїть аналітика:
/// офіційні тривоги (AreaLog) і радар / пуски / ПС ЗСУ (TargetLog, карти «Підсумків» — самі перечитають журнал).
/// На карту й у канали старі пости НЕ йдуть.
public static class GapFill
{
    const string Dir = "journal", DoneFile = "gapfill.json";
    static readonly TimeSpan MinHole = TimeSpan.FromMinutes(40);
    static readonly string[] Channels = { AreaLog.Channel, "rozvidkaneba", "ukraine_pyxx", "kpszsu" };
    static readonly HttpClient Http = Make();
    static HttpClient Make()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");
        return h;
    }

    public static void Start() => _ = Task.Run(async () =>
    {
        await Task.Delay(TimeSpan.FromSeconds(90)); // AreaLog завантажено, живі пости пішли
        for (int i = 0; i < 6; i++)
        {
            try { if (await Run(DateTime.Now)) return; }
            catch (Exception ex) { Console.Error.WriteLine("⚠ gapfill: " + ex.Message); }
            await Task.Delay(TimeSpan.FromMinutes(20));
        }
    });

    /// true — усі дірки закрито (або їх немає).
    public static async Task<bool> Run(DateTime now)
    {
        var done = LoadDone();
        bool all = true;
        foreach (var (from, to) in Holes(now).Where(h => !done.Contains(Key(h.from, h.to))).ToList())
        {
            Console.WriteLine($"🩹 У журналі дірка {from:dd.MM HH:mm} – {to:dd.MM HH:mm}: дочитую канали …");
            var posts = new List<(DateTime at, string ch, int id, string text)>();
            bool full = true;
            foreach (var ch in Channels)
            {
                var (rows, ok) = await Fetch(ch, from, to);
                posts.AddRange(rows);
                if (!ok) { full = false; Console.Error.WriteLine($"⚠ gapfill: @{ch} не дочитався до {from:dd.MM HH:mm}"); }
            }
            // Неповне не пишемо: половина дірки в журналі виглядала б як закрита.
            if (!full) { all = false; continue; }
            foreach (var g in posts.GroupBy(p => p.at.Date)) Journal.Merge(g.Key, g.Select(p => (p.at, p.ch, p.id, p.text)));
            int n = AreaLog.FillHole(from, to, posts.Where(p => p.ch == AreaLog.Channel).OrderBy(p => p.at).Select(p => (p.at, p.text)));
            done.Add(Key(from, to));
            File.WriteAllText(DoneFile, JsonSerializer.Serialize(done));
            Console.WriteLine($"🩹 Відновлено: постів {posts.Count}, тривог {n}. «Аналітика» й «Підсумки» оновляться за ~15 хв.");
        }
        return all;
    }

    static string Key(DateTime a, DateTime b) => $"{a:yyyy-MM-dd HH:mm}|{b:yyyy-MM-dd HH:mm}";
    static HashSet<string> LoadDone()
    {
        try { return File.Exists(DoneFile) ? JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(DoneFile)) ?? new() : new(); }
        catch { return new(); }
    }

    /// Паузи між сусідніми постами журналу (усі канали разом — у тиху ніч пишуть бодай раз на кілька хвилин).
    static List<(DateTime from, DateTime to)> Holes(DateTime now)
    {
        var res = new List<(DateTime, DateTime)>();
        if (!Directory.Exists(Dir)) return res;
        DateTime? prev = null;
        foreach (var file in Directory.GetFiles(Dir, "*.jsonl").OrderBy(f => f))
        {
            if (!DateTime.TryParseExact(Path.GetFileNameWithoutExtension(file), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                || day < now.Date.AddDays(-7)) continue;
            var times = new List<DateTime>();
            foreach (var line in Journal.Lines(file))
                if (Journal.TimeOf(line) is { } t) times.Add(day + t);
            foreach (var at in times.Order())
            {
                if (at > now) break;
                if (prev is { } p && at - p > MinHole) res.Add((p, at));
                prev = at;
            }
        }
        return res;
    }

    static readonly Regex Block = new(@"<div class=""tgme_widget_message_wrap.*?(?=<div class=""tgme_widget_message_wrap|\z)", RegexOptions.Singleline);
    static readonly Regex PostId = new(@"data-post=""[^""/]+/(\d+)""");
    static readonly Regex Text = new(@"<div class=""tgme_widget_message_text[^""]*""[^>]*>(.*?)</div>", RegexOptions.Singleline);
    static readonly Regex When = new(@"<time[^>]*datetime=""([^""]+)""");

    static string Clean(string h)
    {
        h = Regex.Replace(h, @"<br\s*/?>", "\n");
        h = Regex.Replace(h, @"<img[^>]*alt=""([^""]*)""[^>]*>", "$1");
        return WebUtility.HtmlDecode(Regex.Replace(h, @"<[^>]+>", "")).Trim();
    }

    /// Сторінка — 20 постів до id [before]. Кілька сусідніх беремо разом: id ростуть на 1, видалені пости дають лише перекриття.
    const int Together = 4, PageSize = 20;

    static async Task<string> Page(string ch, int? before)
    {
        for (int i = 0; i < 4; i++)
        {
            try { return await Http.GetStringAsync($"https://t.me/s/{ch}" + (before is { } b ? $"?before={b}" : "")); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { await Task.Delay(3000 * (i + 1)); }
        }
        return "";
    }

    static async Task<(List<(DateTime at, string ch, int id, string text)> rows, bool ok)> Fetch(string ch, DateTime from, DateTime to)
    {
        var rows = new Dictionary<int, (DateTime, string, int, string)>();
        (int min, DateTime oldest) Read(string html)
        {
            int min = int.MaxValue; var oldest = DateTime.MaxValue;
            foreach (Match m in Block.Matches(html))
            {
                if (PostId.Match(m.Value) is not { Success: true } pm || When.Match(m.Value) is not { Success: true } wm) continue;
                int id = int.Parse(pm.Groups[1].Value);
                var at = DateTimeOffset.Parse(wm.Groups[1].Value, CultureInfo.InvariantCulture).LocalDateTime;
                min = Math.Min(min, id);
                if (at < oldest) oldest = at;
                if (at < from || at > to || Text.Match(m.Value) is not { Success: true } tm) continue;
                var text = Clean(tm.Groups[1].Value);
                if (text.Length > 0) rows[id] = (at, ch, id, text);
            }
            return (min, oldest);
        }
        var (before, old) = Read(await Page(ch, null));
        for (int round = 0; round < 300; round++)
        {
            if (before == int.MaxValue) return (rows.Values.ToList(), false); // порожньо — t.me не віддав
            if (old <= from || before <= 1) return (rows.Values.ToList(), true);
            var html = await Task.WhenAll(Enumerable.Range(0, Together).Select(i => before - i * PageSize).Where(b => b > 1).Select(b => Page(ch, b)));
            var got = html.Select(Read).ToList();
            if (got.Any(g => g.min == int.MaxValue)) return (rows.Values.ToList(), false);
            if (got.Min(g => g.min) >= before) return (rows.Values.ToList(), false);
            (before, old) = (got.Min(g => g.min), got.Min(g => g.oldest));
            await Task.Delay(200);
        }
        return (rows.Values.ToList(), false);
    }
}
