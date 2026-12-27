using System.Text.Json;

// ── WarAlarm · журнал постів каналів ─────────────────────────────────────────
// Кожен пост із каналів + що ми з нього зрозуміли (ціль/місце/«місце не знайдено»), по
// рядку JSON у journal/РРРР-ММ-ДД.jsonl. Щоб виправляти точність не наосліп: після ночі
// видно кожну помилку з її справжнім текстом, і виправлення перевіряються на тих самих
// постах (`dotnet run -- journal [дата]` — звіт).

public static class Journal
{
    const string Dir = "journal";
    static readonly object Gate = new();
    static readonly JsonSerializerOptions Opt = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    static void Write(object row)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Dir);
                File.AppendAllText(Path.Combine(Dir, $"{DateTime.Now:yyyy-MM-dd}.jsonl"), JsonSerializer.Serialize(row, Opt) + "\n");
            }
        }
        catch { /* журнал не критичний */ }
    }

    /// Сирий пост каналу (усі канали, до будь-якого розбору).
    public static void Post(string ch, int id, DateTime at, string text) =>
        Write(new { t = at.ToString("HH:mm:ss"), ch, id, kind = "post", text });

    static readonly System.Text.RegularExpressions.Regex HeadTime = new(@"^\{""t"":""(\d\d:\d\d:\d\d)""");
    /// Час рядка журналу — без розбору JSON (файли великі, сервер слабкий).
    public static TimeSpan? TimeOf(string line) =>
        HeadTime.Match(line) is { Success: true } m && TimeSpan.TryParse(m.Groups[1].Value, out var t) ? t : null;

    /// Рядки файлу, у який саме зараз може писати живий потік.
    public static IEnumerable<string> Lines(string file)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs);
        while (sr.ReadLine() is { } l) yield return l;
    }

    /// Дописати пропущені пости в журнал дня — за часом, без повторів (GapFill).
    public static void Merge(DateTime day, IEnumerable<(DateTime at, string ch, int id, string text)> posts)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(Dir);
            var path = Path.Combine(Dir, $"{day:yyyy-MM-dd}.jsonl");
            var old = File.Exists(path) ? File.ReadAllLines(path) : [];
            var have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var id = new System.Text.RegularExpressions.Regex(@"""ch"":""([^""]+)"",""id"":(\d+),""kind"":""post""");
            foreach (var l in old) if (id.Match(l) is { Success: true } m) have.Add(m.Groups[1].Value + "/" + m.Groups[2].Value);
            var rows = new List<(TimeSpan t, string line)>(old.Length);
            var last = TimeSpan.Zero;
            foreach (var l in old) { last = TimeOf(l) ?? last; rows.Add((last, l)); }
            foreach (var p in posts)
                if (have.Add(p.ch + "/" + p.id))
                    rows.Add((p.at.TimeOfDay, JsonSerializer.Serialize(new { t = p.at.ToString("HH:mm:ss"), ch = p.ch, id = p.id, kind = "post", text = p.text }, Opt)));
            File.WriteAllLines(path + ".tmp", rows.OrderBy(r => r.t).Select(r => r.line)); // OrderBy стабільний
            File.Move(path + ".tmp", path, true);
        }
    }

    /// Що хаб зрозумів із поста: вердикт, примітка, цілі з місцями.
    public static void Hub(string ch, int id, HubResult r) =>
        Write(new
        {
            t = DateTime.Now.ToString("HH:mm:ss"), ch, id, kind = "hub", verdict = r.Verdict.ToString(), note = r.Note,
            targets = r.Confirmed.Select(e => new { k = e.Ev.Kind.ToString(), place = e.Place, lat = Math.Round(e.Pos.lat, 3), lon = Math.Round(e.Pos.lon, 3), n = e.Ev.Count, toward = e.Ev.Toward }),
        });

    /// Прогнати пости журналу через ТЕПЕРІШНІЙ хаб (з реальним часом постів): кожен пост,
    /// що він зрозумів тоді і що розуміє зараз. Щоб правки сортувальника перевірялись на
    /// справжній ночі, а не на вигаданих прикладах.   `dotnet run -- replay [дата|файл] [вихід.txt]`
    /// Як цілі рухались наживо: пости журналу → хаб → трекер; друкує кожне оновлення цілей,
    /// де згадано [filter] (місце, тип). dotnet run -- trace 2026-10-31.jsonl 17:10 17:25 Краснопавлівка
    public static void Trace(string file, TimeSpan from, TimeSpan to, string? filter)
    {
        var day = DateTime.TryParse(Path.GetFileNameWithoutExtension(file), out var dd) ? dd : DateTime.Today;
        var posts = new List<(string ch, DateTime at, string text)>();
        var inHub = new HashSet<(string, int)>();
        foreach (var line in File.ReadLines(file))
        {
            try
            {
                var e = JsonDocument.Parse(line).RootElement;
                var ch = e.GetProperty("ch").GetString()!; var id = e.GetProperty("id").GetInt32();
                if (e.GetProperty("kind").GetString() == "post")
                    posts.Add((ch + "#" + id, day + TimeSpan.Parse(e.GetProperty("t").GetString()!), e.GetProperty("text").GetString() ?? ""));
                else inHub.Add((ch, id));
            }
            catch { }
        }
        var hub = new SourceHub();
        var tr = new ThreatTracker((49.99, 36.23));
        bool sumEvery = Environment.GetEnvironmentVariable("WA_TRACE_SUM") == "1";
        var lastSum = DateTime.MinValue;
        foreach (var (key, at, text) in posts.OrderBy(p => p.at))
        {
            var ch = key[..key.LastIndexOf('#')];
            tr.Tick(at, hub.ListCaps(at), hub.LastListAt);
            if (at.TimeOfDay > to) break;
            // WA_TRACE_SUM=1: раз на хвилину — скільки ракет разом на карті (як у застосунку: ×N = Amount).
            if (sumEvery && at.TimeOfDay >= from && (at - lastSum).TotalSeconds >= 60)
            {
                lastSum = at;
                var ms = tr.Active.Where(t => t.Kind == ThreatKind.Missile && !t.Launch && !t.Down && !t.Covered && t.Pos is not null).ToList();
                if (ms.Count > 0) Console.WriteLine($"Σ {at:HH:mm} ракет {ms.Sum(t => t.Amount)} (×N {ms.Sum(t => t.Count)}) · {string.Join(", ", ms.Select(t => $"{t.PlaceLabel}×{t.Amount}{(Environment.GetEnvironmentVariable("WA_TRACE_POS") == "1" && t.Pos is { } tp ? $"@{tp.lat:0.00},{tp.lon:0.00}" : "")}"))}");
            }
            BallisticStatus(tr, ch, text, at);
            if (Slang.MissileWave(text) is { } wave) tr.NoteMissileLaunch(wave, at); // як наживо в обробнику пусків
            // Два київські канали йдуть не в хаб, а через місцевий монітор.
            if (ch is "nebo_raketa" or "chyste_neboo")
            {
                var ke = KyivMonitor.Analyze(text);
                if (ke.Signal == KhSignal.Threat && !(ke.Kind == ThreatKind.Ballistic && Slang.BallisticThreat(ke.Raw))
                    && tr.Ingest(ke, "Київ", at) is { } ku && at.TimeOfDay >= from)
                    Console.WriteLine($"{at:HH:mm:ss} @{ch} [монітор]: {Describe(ku.Threat, at)}");
                continue;
            }
            if (SourceCatalog.Get(ch) is not { } si || inHub.Count > 0 && !inHub.Contains((ch, int.Parse(key[(key.LastIndexOf('#') + 1)..])))) continue;
            var r = hub.Process(si, text, at);
            bool show = at.TimeOfDay >= from && at.TimeOfDay <= to;
            foreach (var s in r.Statuses)
            {
                var hit = s.Circling ? tr.MarkCircling(s.Pos, s.Kind, at) : tr.MarkShot(s.Pos, s.Kind, s.Shot, at, ch);
                if (show) Console.WriteLine($"{at:HH:mm:ss} @{ch} «{text.Replace("\n", " ⏎ ")}» → {(s.Circling ? "кружляє" : $"мінус {s.Shot}")} біля {s.Place}: {(hit is null ? "цілі нема" : Describe(hit, at))}");
            }
            foreach (var e in r.Confirmed)
            {
                var t = tr.IngestUa(e.Ev, at, (e.Place, e.Pos.lat, e.Pos.lon))?.Threat;
                if (!show || t is null) continue;
                var line = $"{at:HH:mm:ss} @{ch} {e.Place}: {Describe(t, at)}{(Environment.GetEnvironmentVariable("WA_TRACE_EXTRA") is null ? "" : $" ‹{e.Ev.Kind}/{e.Ev.Extra}›")}";
                if (filter is null || line.Contains(filter, StringComparison.OrdinalIgnoreCase)) Console.WriteLine(line);
            }
        }
        var flying = tr.Active.Where(t => t.Pos is not null && !t.Launch && !t.Down).ToList();
        Console.WriteLine($"── цілі наприкінці ({to}): міток {flying.Count}, бортів {flying.Sum(t => t.Amount)}");
        foreach (var t in tr.Active.Where(t => t.Pos is not null && (filter is null || Describe(t, day + to).Contains(filter, StringComparison.OrdinalIgnoreCase))))
            Console.WriteLine("   " + Describe(t, day + to));
    }

    // Як наживо (Program.OnUpdate): «чисто по балістиці» знімає балістику, «вибухи у Києві» — вона долетіла.
    public static void BallisticStatus(ThreatTracker tr, string ch, string text, DateTime at)
    {
        var si = SourceCatalog.Get(ch);
        var local = si is { Oblasts.Length: > 0 and <= 4 } ? si.Oblasts : null;
        if (Slang.Kh22Mention(text)) tr.NoteKh22(at);
        if (ThreatTracker.MissileClearNow(text)) tr.ClearFastMissiles(at);
        if (ThreatTracker.BallisticClearNow(text)) tr.ClearBallistic(local);
        else if (System.Text.RegularExpressions.Regex.Match(text, @"вибух\w*\s+(?:у|в|на)\s+([А-ЯІЇЄҐ][\p{L}'’ʼ\-]+)") is { Success: true } vm
                 && ThreatGeo.ResolveLocative(vm.Groups[1].Value) is { } vp)
            tr.LandBallistic((vp.lat, vp.lon), at);
        else if (System.Text.RegularExpressions.Regex.IsMatch(text, @"вибух\w*\s+(?:у|в)\s+столиц", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            tr.LandBallistic(TypicalRoutes.Kyiv, at);
    }

    /// Прогнати весь журнал через хаб і [tr] мовчки, як наживо (для навчання потоків).
    public static void Drive(string file, ThreatTracker tr, TimeSpan? until = null)
    {
        var day = DateTime.TryParse(Path.GetFileNameWithoutExtension(file), out var dd) ? dd : DateTime.Today;
        var posts = new List<(string ch, int id, DateTime at, string text)>();
        var inHub = new HashSet<(string, int)>();
        foreach (var line in File.ReadLines(file))
        {
            try
            {
                var e = JsonDocument.Parse(line).RootElement;
                var ch = e.GetProperty("ch").GetString()!; var id = e.GetProperty("id").GetInt32();
                if (e.GetProperty("kind").GetString() == "post")
                    posts.Add((ch, id, day + TimeSpan.Parse(e.GetProperty("t").GetString()!), e.GetProperty("text").GetString() ?? ""));
                else inHub.Add((ch, id));
            }
            catch { }
        }
        var hub = new SourceHub();
        DateTime last = default;
        foreach (var (ch, id, at, text) in posts.OrderBy(p => p.at))
        {
            // Пости попереднього дня в кінці журналу (23:59) — не стрибаємо в часі назад/вперед.
            if (last != default && at - last > TimeSpan.FromHours(3)) break;
            if (until is { } u && at.TimeOfDay > u) break;
            last = at;
            tr.Tick(at, hub.ListCaps(at), hub.LastListAt);
            BallisticStatus(tr, ch, text, at);
            if (ch is "nebo_raketa" or "chyste_neboo")
            {
                var ke = KyivMonitor.Analyze(text);
                if (ke.Signal == KhSignal.Threat && !(ke.Kind == ThreatKind.Ballistic && Slang.BallisticThreat(ke.Raw)))
                    tr.Ingest(ke, "Київ", at);
                continue;
            }
            if (SourceCatalog.Get(ch) is not { } si || inHub.Count > 0 && !inHub.Contains((ch, id))) continue; // журнал з публічних стрічок — без рядків хабу
            var r = hub.Process(si, text, at);
            foreach (var s in r.Statuses)
                _ = s.Circling ? tr.MarkCircling(s.Pos, s.Kind, at) : tr.MarkShot(s.Pos, s.Kind, s.Shot, at, ch);
            foreach (var e in r.Confirmed) tr.IngestUa(e.Ev, at, (e.Place, e.Pos.lat, e.Pos.lon));
        }
    }

    static string Describe(Threat t, DateTime at) =>
        $"[{t.Id}] {ThreatTracker.Label(t)} ×{t.Amount} {t.PlaceLabel} · {ThreatGeo.SpeedKmh(t.Kind, t.Ammo):0} км/г"
        + (t.Pos is { } p && t.DrawPos(at) is { } d ? $" · мітка за {ThreatGeo.Km(d, p):0} км" : "") + (t.Down ? " · збито" : "");

    public static void Replay(string? date, string? outPath)
    {
        var file = date is { } d && File.Exists(d) ? d : Path.Combine(Dir, $"{date ?? DateTime.Now.ToString("yyyy-MM-dd")}.jsonl");
        if (!File.Exists(file)) { Console.WriteLine($"Немає журналу {file}"); return; }
        var day = DateTime.TryParse(Path.GetFileNameWithoutExtension(file), out var dd) ? dd : DateTime.Today;
        var posts = new List<(string ch, int id, DateTime at, string text)>();
        var was = new Dictionary<(string, int), string>();
        foreach (var line in File.ReadLines(file))
        {
            try
            {
                var e = JsonDocument.Parse(line).RootElement;
                var ch = e.GetProperty("ch").GetString()!; var id = e.GetProperty("id").GetInt32();
                if (e.GetProperty("kind").GetString() == "post")
                    posts.Add((ch, id, day + TimeSpan.Parse(e.GetProperty("t").GetString()!), e.GetProperty("text").GetString() ?? ""));
                else was[(ch, id)] = e.GetProperty("verdict").GetString() ?? "";
            }
            catch { }
        }
        var hub = new SourceHub();
        var sb = new System.Text.StringBuilder();
        var now = new Dictionary<HubVerdict, int>();
        int changed = 0;
        foreach (var (ch, id, at, text) in posts.OrderBy(p => p.at))
        {
            if (SourceCatalog.Get(ch) is not { } si) continue;
            // Лише пости, що й наживо йшли в хаб (харківські/київські канали має свій парсер).
            if (was.Count > 0 && !was.ContainsKey((ch, id))) continue;
            var r = hub.Process(si, text, at);
            now[r.Verdict] = now.GetValueOrDefault(r.Verdict) + 1;
            var old = was.GetValueOrDefault((ch, id), "?");
            if (old != r.Verdict.ToString()) changed++;
            var what = r.Verdict switch
            {
                HubVerdict.Confirmed => string.Join("; ", r.Confirmed.Select(e => $"{e.Ev.Kind} {e.Place}×{e.Ev.Count}")),
                HubVerdict.AllClear => "відбій " + (r.ClearOblast ?? ""),
                _ => r.Note,
            };
            sb.AppendLine($"{at:HH:mm:ss}\t@{ch}\t{old}→{r.Verdict}\t{what}\t{text.Replace("\n", " ⏎ ")}");
        }
        if (outPath != null) File.WriteAllText(outPath, sb.ToString()); else Console.Write(sb);
        Console.WriteLine($"📒 {file}: постів каталогу {now.Values.Sum()}, вердикт змінився у {changed}");
        foreach (var (v, n) in now.OrderByDescending(p => p.Value)) Console.WriteLine($"   {v,-10} {n}");
        Console.WriteLine("\n" + hub.Report(15));
    }

    /// Звіт за день: скільки постів, що не розібрано (з текстами), які місця найчастіші.
    public static void Report(string? date)
    {
        var file = Path.Combine(Dir, $"{date ?? DateTime.Now.ToString("yyyy-MM-dd")}.jsonl");
        if (!File.Exists(file)) { Console.WriteLine($"Немає журналу {file}"); return; }
        var posts = new Dictionary<(string, int), string>();
        var rows = new List<JsonElement>();
        foreach (var line in File.ReadLines(file))
        {
            try
            {
                var e = JsonDocument.Parse(line).RootElement.Clone();
                if (e.GetProperty("kind").GetString() == "post")
                    posts[(e.GetProperty("ch").GetString()!, e.GetProperty("id").GetInt32())] = e.GetProperty("text").GetString() ?? "";
                else rows.Add(e);
            }
            catch { }
        }
        Console.WriteLine($"📒 {file}: постів {posts.Count}, розборів хабу {rows.Count}");
        foreach (var g in rows.GroupBy(r => r.GetProperty("verdict").GetString()).OrderByDescending(g => g.Count()))
            Console.WriteLine($"   {g.Key,-10} {g.Count()}");
        Console.WriteLine("\n❓ «Місце не знайдено» (останні 25, з текстом):");
        foreach (var r in rows.Where(r => r.GetProperty("verdict").GetString() == "Unplaced").TakeLast(25))
        {
            var key = (r.GetProperty("ch").GetString()!, r.GetProperty("id").GetInt32());
            var text = posts.TryGetValue(key, out var t) ? t.Replace("\n", " ⏎ ") : "?";
            Console.WriteLine($"  [{r.GetProperty("t").GetString()}] @{key.Item1}: {(text.Length > 140 ? text[..140] + "…" : text)}");
        }
        Console.WriteLine("\n📍 Найчастіші місця цілей:");
        foreach (var g in rows.SelectMany(r => r.GetProperty("targets").EnumerateArray())
                              .GroupBy(x => x.GetProperty("place").GetString()).OrderByDescending(g => g.Count()).Take(20))
            Console.WriteLine($"   {g.Count(),4} × {g.Key}");
    }
}
