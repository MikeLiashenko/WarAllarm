using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

// ── 🎯 Полігон: пости каналів → що програма МАЄ видати → звірка → звіт про баги ──────────────
//   dotnet run -- polygon [файл.txt|тека] [--show] [--out звіт.md]
// Кейси — src/Reader/polygon/*.txt. Кожен кейс прогоняється з нуля (свій хаб, трекер, балістика)
// тим самим шляхом, що й наживо: хаб → трекер, «чисто/вибухи» (Journal.BallisticStatus), загроза
// балістики по областях (як BallisticWatch), розмір хвилі ракет; щохвилини Tick, як на сервері.
// Розбіжність = баг: друкуємо й пишемо у polygon-bugs.md (пости, що очікували, що вийшло, карта).
//
// Формат кейсу (усе, що не команда, — текст поста; пост може бути в кілька рядків):
//   === Назва кейсу
//   дата 2026-12-12                  (необов'язково)
//   02:10 @kpszsu                    ← пост: час і канал (із каталогу SourceHub або nebo_raketa/chyste_neboo)
//   ‼️Пуск 8 ракет Х-22 в напрямку Київщини
//   ? Ракета <= 8                    ← перевірка одразу після цього поста
//   ? 02:30 нема Ракета              ← перевірка о 02:30 (трекер тікає щохвилини до цього часу)
//   // коментар
//   \? рядок поста, що починається з «?», «//», «===» — з «\» спереду
//
// Перевірки карти (мітки, що видно: не збиті, не «лише пуск», не накриті обласною):
//   ? Шахед = 3 · ? Ракета >= 1 · ? всього <= 10 · ? є Балістика біля Київ · ? нема КАБ біля Харків 30 км
//   ? Ракета ~Х-22 = 8               ← ~фільтр: підрядок у підписі цілі («Ракета (Х-22/32)»)
//   ? швидкість Ракета >= 3000       ← кожна така мітка (км/г, як на карті)
// Загроза балістики по областях:   ? загроза балістики Київ   · ? нема загрози балістики Харків
// Розбір останнього поста:
//   ? вердикт Confirmed / не Confirmed ← вердикт хабу (Noise News AllClear Ballistic Pending Confirmed Unplaced Status)
//   ? пуск / ? не пуск               ← детектор пусків (сирена «ПУСКИ …»)
//   ? заголовок ОЧІКУЮТЬСЯ ПУСКИ     ← заголовок посту про пуск містить
//   ? хвиля 8 / ? хвиля -            ← розмір хвилі ракет із поста
//   ? мінус 2 / ? мінус -            ← «мінус» (збито) з поста
//   ? клас Threat                    ← BallisticAlert.Classify (None Threat Cancel EnemyPpo Lower)
//   ? показати                       ← не перевірка: надрукувати карту (для написання кейсів)
// Літаки-носії (AirFleet):
//   ? літак Ту-22М3 >= 3             ← бортів цього типу (×N), без типу — усіх
//   ? літак Ту-22М3 біля Орел 150 км ← група зараз біля місця (за замовчуванням 150 км)
//   ? літак Ту-160 фаза пуски        ← фаза: у повітрі / летять / на пускових рубежах / пуски / повертаються / сіли / переліт
//   ? нема літаків                   ← жодної групи (можна з типом)
public static class Polygon
{
    public sealed record Post(DateTime At, string Ch, string Text, int Line);
    public sealed record Check(DateTime? At, string Expr, int Line, Post? After);
    public sealed class Case
    {
        public string Title = "", File = ""; public int Line;
        public DateTime Day = DateTime.Today;
        public List<object> Steps = new(); // Post | Check у порядку файлу
    }
    public sealed record Fail(Case C, Check K, string Expected, string Actual, string Map);

    static readonly Regex PostHead = new(@"^(\d{1,2}:\d{2}(?::\d{2})?)\s+@([\w\d_]+)\s*$");
    static readonly Regex CheckHead = new(@"^\?\s*(?:(\d{1,2}:\d{2}(?::\d{2})?)\s+)?(.+?)\s*$");

    public static List<Case> Load(string path)
    {
        var files = Directory.Exists(path) ? Directory.GetFiles(path, "*.txt").OrderBy(f => f).ToArray() : new[] { path };
        var all = new List<Case>();
        foreach (var file in files)
        {
            Case? c = null; DateTime? lastAt = null; string? ch = null; DateTime at = default; int postLine = 0;
            var buf = new List<string>();
            Post? lastPost = null;
            void Flush()
            {
                if (ch is null || c is null) return;
                var text = string.Join("\n", buf).Trim();
                if (text.Length > 0) { lastPost = new Post(at, ch, text, postLine); c.Steps.Add(lastPost); }
                ch = null; buf.Clear();
            }
            DateTime Time(string hhmm)
            {
                var t = c!.Day + TimeSpan.Parse(hhmm, CultureInfo.InvariantCulture);
                if (lastAt is { } la) while (t < la - TimeSpan.FromHours(6)) t = t.AddDays(1); // через північ
                return t;
            }
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                var raw = lines[i].TrimEnd('\r'); var l = raw.Trim();
                if (l.StartsWith("//")) continue;
                if (l.StartsWith("==="))
                {
                    Flush();
                    c = new Case { Title = l.TrimStart('=').Trim(), File = Path.GetFileName(file), Line = i + 1 };
                    all.Add(c); lastAt = null; lastPost = null;
                    continue;
                }
                if (c is null) continue;
                if (ch is null && Regex.Match(l, @"^дата\s+(\d{4}-\d{2}-\d{2})$") is { Success: true } dm)
                { c.Day = DateTime.Parse(dm.Groups[1].Value, CultureInfo.InvariantCulture); continue; }
                if (PostHead.Match(l) is { Success: true } pm)
                {
                    Flush();
                    at = Time(pm.Groups[1].Value); lastAt = at; ch = pm.Groups[2].Value; postLine = i + 1;
                    continue;
                }
                if (CheckHead.Match(l) is { Success: true } cm && l.StartsWith('?'))
                {
                    Flush();
                    DateTime? when = cm.Groups[1].Success ? Time(cm.Groups[1].Value) : null;
                    c.Steps.Add(new Check(when, cm.Groups[2].Value, i + 1, lastPost));
                    continue;
                }
                if (ch is not null) buf.Add(l.StartsWith('\\') ? raw.Remove(raw.IndexOf('\\'), 1) : raw); // «\?…» — текст поста, не перевірка
                else if (l.Length > 0) Console.WriteLine($"⚠ {Path.GetFileName(file)}:{i + 1}: рядок поза постом — пропущено: {l}");
            }
            Flush();
        }
        return all;
    }

    /// Стан одного кейсу (наживо це живе в Program).
    sealed class Run
    {
        public readonly SourceHub Hub = new();
        public readonly ThreatTracker Tr = new((49.99, 36.23));
        public DateTime Now;
        public HubResult? LastHub;
        public void TickTo(DateTime t)
        {
            if (Now == default) { Now = t; return; }
            for (var m = Now.AddMinutes(1); m <= t; m = m.AddMinutes(1)) Tr.Tick(m, Hub.ListCaps(m), Hub.LastListAt, Hub.ListTimes(m));
            if (t > Now) Now = t;
        }
        /// Наживо трекер тікає кожні кілька секунд — перевіряємо карту вже після цього, а не посеред поста.
        public void Settle() { Tr.Tick(Now, Hub.ListCaps(Now), Hub.LastListAt, Hub.ListTimes(Now)); AirFleet.Sweep(Now); }
    }

    public static int RunAll(string path, bool show, string outPath, Func<string, bool> launchMention, Func<string, int?> launchCount)
    {
        var cases = Load(path);
        var fails = new List<Fail>();
        int checks = 0, okCases = 0;
        foreach (var c in cases)
        {
            BallisticAlert.Reset();
            AirFleet.Reset();
            var run = new Run();
            var mine = new List<Fail>();
            foreach (var step in c.Steps)
            {
                if (step is Post p)
                {
                    run.TickTo(p.At);
                    run.LastHub = Feed(run, p, show);
                    continue;
                }
                var k = (Check)step;
                if (k.At is { } ka) run.TickTo(ka);
                run.Settle();
                if (k.Expr.Equals("показати", StringComparison.OrdinalIgnoreCase)) { Console.WriteLine(MapText(run, "      ")); continue; }
                checks++;
                var (ok, exp, act) = Eval(run, k, launchMention, launchCount);
                if (!ok) mine.Add(new Fail(c, k, exp, act, MapText(run, "    ")));
            }
            if (mine.Count == 0) { okCases++; Console.WriteLine($"✅ {c.Title}"); }
            else
            {
                Console.WriteLine($"❌ {c.Title}   ({c.File}:{c.Line})");
                foreach (var f in mine) Console.WriteLine($"     ✗ {f.K.Line}: ? {f.K.Expr}\n         очікували: {f.Expected}\n         вийшло:    {f.Actual}");
            }
            fails.AddRange(mine);
        }
        Console.WriteLine($"\n🎯 Полігон: кейсів {cases.Count}, пройшло {okCases}, з багами {cases.Count - okCases}; перевірок {checks}, провалено {fails.Count}");
        File.WriteAllText(outPath, Report(cases, fails, checks));
        if (fails.Count > 0) Console.WriteLine($"📝 Звіт про баги: {Path.GetFullPath(outPath)}");
        return fails.Count;
    }

    // ── один пост, як наживо (Program.OnUpdate → BallisticWatch → HandleHub) ──
    static HubResult? Feed(Run run, Post p, bool show)
    {
        var (tr, hub, at, ch, text) = (run.Tr, run.Hub, p.At, p.Ch, p.Text);
        var si = SourceCatalog.Get(ch);
        Journal.BallisticStatus(tr, ch, text, at); // Х-22, «чисто по ракетах/балістиці», «вибухи у …»
        AirFleet.Sweep(at);
        AirFleet.Ingest(text, ch, at);
        BallisticWatch(si, text, at);
        if (Slang.MissileWave(text) is { } wave) tr.NoteMissileLaunch(wave, at);
        if (show) Console.WriteLine($"   {at:HH:mm:ss} @{ch}: {text.Replace("\n", " ⏎ ")}");
        if (ch is "nebo_raketa" or "chyste_neboo")
        {
            var ke = KyivMonitor.Analyze(text);
            if (ke.Signal == KhSignal.Threat && !(ke.Kind == ThreatKind.Ballistic && Slang.BallisticThreat(ke.Raw)))
                tr.Ingest(ke, "Київ", at);
            return null;
        }
        if (si is null) { Console.WriteLine($"   ⚠ @{ch} нема в каталозі джерел (SourceHub) — пост пропущено"); return null; }
        var r = hub.Process(si, text, at);
        foreach (var s in r.Statuses)
            if (s.Circling) tr.MarkCircling(s.Pos, s.Kind, at); else tr.MarkShot(s.Pos, s.Kind, s.Shot, at, si.User, s.Lost);
        if (r.MissilesDone) tr.SweepWhere(t => t.Kind == ThreatKind.Missile && at - t.LastUpdate > TimeSpan.FromMinutes(1));
        if (r.Verdict == HubVerdict.AllClear && r.ClearOblast is { } co && co != "*")
            tr.SweepWhere(t => t.Zone == "UA" && t.Oblast != null && string.Equals(t.Oblast, co, StringComparison.OrdinalIgnoreCase) && at - t.LastUpdate > TimeSpan.FromMinutes(2));
        if (r.Verdict == HubVerdict.Confirmed)
            foreach (var he in r.Confirmed)
            {
                if (he.Ev.Kind != ThreatKind.Target)
                    tr.SweepWhere(t => t.Zone == "UA" && t.Kind == ThreatKind.Target && t.LastPlace == he.Place);
                if (tr.IngestUa(he.Ev, at, (he.Place, he.Pos.lat, he.Pos.lon)) is { } up)
                    foreach (var s0 in he.Sources) up.Threat.Srcs.Add(s0);
            }
        if (r.FullList) tr.SweepWhere(t => ListStale(hub, t, at));
        if (show) Console.WriteLine($"        хаб: {r.Verdict} {(r.Verdict == HubVerdict.Confirmed ? string.Join("; ", r.Confirmed.Select(e => $"{e.Ev.Kind} {e.Place}×{e.Ev.Count}")) : r.Note)}");
        return r;
    }

    /// Шахед / ціль, яких нове повне зведення каналу-джерела вже не називає (див. SourceHub.ListOutdated).
    public static bool ListStale(SourceHub hub, Threat t, DateTime at) =>
        t.Zone == "UA" && t.Kind is ThreatKind.Drone or ThreatKind.Target && !t.Launch && !t.Down && !t.Approx
        && at - t.LastUpdate > TimeSpan.FromMinutes(1) && t.Pos is { } p && hub.ListOutdated(t.Srcs, t.LastUpdate, p, at);

    // Як Program.BallisticWatch (без постів у канали).
    static void BallisticWatch(SourceInfo? si, string text, DateTime now)
    {
        var local = si is { Tier: not SourceTier.Aggregator } ? si.Oblasts : Array.Empty<string>();
        var cancelLocal = si is { Oblasts.Length: > 0 and <= 4 } ? si.Oblasts : local;
        var kind = BallisticAlert.Classify(text);
        if (kind == BallisticAlert.Kind.None) { BallisticAlert.Restore(text, now); return; }
        if (kind == BallisticAlert.Kind.Threat)
        {
            var scope = BallisticAlert.ScopeOf(local, text, now);
            if (scope.Length > 0) BallisticAlert.Raise(scope, BallisticAlert.SiteOf(text)?.name, si?.User ?? "?", now, text);
            return;
        }
        var cs = BallisticAlert.CancelScope(cancelLocal, text);
        if (kind == BallisticAlert.Kind.Lower) { BallisticAlert.Lower(cs, now); return; }
        BallisticAlert.Cancel(cs, kind == BallisticAlert.Kind.EnemyPpo, now, text);
    }

    // ── перевірки ──
    static readonly Regex CountRe = new(
        @"^(?:(?<neg>нема|немає)\s+|(?<yes>є)\s+)?(?<speed>швидкість\s+)?(?<kind>\S+)(?:\s+~(?<f>\S+))?(?:\s+біля\s+(?<place>.+?)(?:\s+(?<km>\d+)\s*км)?)?(?:\s*(?<op>>=|<=|=|>|<|≥|≤)\s*(?<n>\d+))?$",
        RegexOptions.IgnoreCase);

    static readonly Regex PlaneRe = new(
        @"^(?:(?<neg>нема|немає)\s+)?літак\w*(?:\s+(?<type>(?!біля|фаза)[^\s<>=]+))?(?:\s+біля\s+(?<place>.+?)(?:\s+(?<km>\d+)\s*км)?)?(?:\s+фаза\s+(?<ph>.+?))?(?:\s*(?<op>>=|<=|=|>|<)\s*(?<n>\d+))?$",
        RegexOptions.IgnoreCase);

    static ThreatKind? KindOf(string w) => w.ToLowerInvariant() switch
    {
        "шахед" or "шахеди" or "шахедів" or "бпла" or "дрон" => ThreatKind.Drone,
        "ракета" or "ракети" or "ракет" => ThreatKind.Missile,
        "балістика" => ThreatKind.Ballistic,
        "каб" => ThreatKind.Kab,
        "ціль" or "цілі" => ThreatKind.Target,
        "авіація" => ThreatKind.Aviation,
        "фпв" => ThreatKind.Fpv,
        _ => null,
    };
    static bool AnyKind(string w) => w.ToLowerInvariant() is "всього" or "усього" or "все" or "усе" or "мітки" or "міток";

    static IEnumerable<Threat> Visible(Run run) =>
        run.Tr.Active.Where(t => !t.Down && !t.Launch && !t.Covered && t.DrawPos(run.Now) is not null);

    static (bool ok, string exp, string act) Eval(Run run, Check k, Func<string, bool> launchMention, Func<string, int?> launchCount)
    {
        var e = k.Expr.Trim();
        var post = k.After?.Text ?? "";
        string Bad(string why) => $"⚠ {why}";

        // ── розбір останнього поста ──
        if (Regex.Match(e, @"^вердикт\s+(не\s+)?(\w+)$", RegexOptions.IgnoreCase) is { Success: true } vm)
        {
            var act = run.LastHub?.Verdict.ToString() ?? "(пост не йшов у хаб)";
            var note = run.LastHub is { } h ? (h.Verdict == HubVerdict.Confirmed ? string.Join("; ", h.Confirmed.Select(x => $"{x.Ev.Kind} {x.Place}×{x.Ev.Count}")) : h.Note) : "";
            bool not = vm.Groups[1].Success, same = act.Equals(vm.Groups[2].Value, StringComparison.OrdinalIgnoreCase);
            return (same != not, (not ? "не " : "") + vm.Groups[2].Value, $"{act} {note}".Trim());
        }
        if (Regex.IsMatch(e, @"^(не\s+)?пуск$", RegexOptions.IgnoreCase))
        {
            bool want = !e.StartsWith("не", StringComparison.OrdinalIgnoreCase), got = launchMention(post);
            return (want == got, want ? "пуск (сирена «ПУСКИ»)" : "не пуск", got ? "пуск: " + Slang.LaunchInfo(post, launchCount(post)).head : "не пуск");
        }
        if (Regex.Match(e, @"^заголовок\s+(.+)$", RegexOptions.IgnoreCase) is { Success: true } hm)
        {
            if (!launchMention(post)) return (false, $"пуск із заголовком «{hm.Groups[1].Value}»", "не пуск");
            var head = Slang.LaunchInfo(post, launchCount(post)).head;
            return (head.Contains(hm.Groups[1].Value.Trim(), StringComparison.OrdinalIgnoreCase), $"заголовок містить «{hm.Groups[1].Value}»", head);
        }
        if (Regex.Match(e, @"^хвиля\s+(\d+|-)$", RegexOptions.IgnoreCase) is { Success: true } wm)
        {
            var got = Slang.MissileWave(post)?.ToString() ?? "-";
            return (got == wm.Groups[1].Value, wm.Groups[1].Value, got);
        }
        if (Regex.Match(e, @"^мінус\s+(\d+|-)$", RegexOptions.IgnoreCase) is { Success: true } mm)
        {
            var got = Slang.ShotCount(post)?.ToString() ?? "-";
            return (got == mm.Groups[1].Value, mm.Groups[1].Value, got);
        }
        if (Regex.Match(e, @"^клас\s+(\w+)$", RegexOptions.IgnoreCase) is { Success: true } clm)
        {
            var got = BallisticAlert.Classify(post).ToString();
            return (got.Equals(clm.Groups[1].Value, StringComparison.OrdinalIgnoreCase), clm.Groups[1].Value, got);
        }

        // ── загроза балістики по областях ──
        if (Regex.Match(e, @"^(нема\s+|немає\s+)?загроз[аи]\s+балістики\s+(.+)$", RegexOptions.IgnoreCase) is { Success: true } bm)
        {
            bool want = !bm.Groups[1].Success;
            if (ThreatGeo.Resolve(bm.Groups[2].Value) is not { } pl) return (false, e, Bad($"не знаю місця «{bm.Groups[2].Value}»"));
            var (on, from) = BallisticAlert.At(pl.lat, pl.lon, run.Now);
            var all = Regex.Matches(BallisticAlert.Json(run.Now), "\"o\":\"([^\"]+)\"").Select(x => OblastGeo.Short(x.Groups[1].Value)).ToList();
            return (on == want, want ? $"загроза балістики в {pl.name}" : $"без загрози балістики в {pl.name}",
                (on ? $"загроза є{(from is null ? "" : $" (з {from})")}" : "загрози нема") + $" · діє в: {(all.Count == 0 ? "—" : string.Join(", ", all))}");
        }

        // ── літаки-носії ──
        if (PlaneRe.Match(e) is { Success: true } pm)
        {
            var gs = AirFleet.Active.Where(g => !pm.Groups["type"].Success || g.Type.Contains(pm.Groups["type"].Value, StringComparison.OrdinalIgnoreCase)).ToList();
            string pWhere = "";
            if (pm.Groups["place"].Success)
            {
                var name = pm.Groups["place"].Value.Trim();
                var pl = AirFleet.FindPlace(name) ?? (ThreatGeo.Resolve(name) is { } r ? (r.name, r.lat, r.lon) : null);
                if (pl is not { } pp) return (false, e, Bad($"не знаю місця «{name}»"));
                double km = pm.Groups["km"].Success ? double.Parse(pm.Groups["km"].Value, CultureInfo.InvariantCulture) : 150;
                gs = gs.Where(g => g.PosAt_(run.Now) is { } q && ThreatGeo.Km(q, (pp.lat, pp.lon)) <= km).ToList();
                pWhere = $" біля {pp.name} ≤{km:0} км";
            }
            if (pm.Groups["ph"].Success) gs = gs.Where(g => AirFleet.PhaseText(g).Contains(pm.Groups["ph"].Value.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            int got = gs.Sum(g => Math.Max(1, g.N));
            string pOp = pm.Groups["op"].Success ? pm.Groups["op"].Value : pm.Groups["neg"].Success ? "=" : ">=";
            int want = pm.Groups["n"].Success ? int.Parse(pm.Groups["n"].Value) : pm.Groups["neg"].Success ? 0 : 1;
            var all = AirFleet.Active.Select(g => AirFleet.Line(g, run.Now)).ToList();
            return (Cmp(got, pOp, want), $"літаків {(pm.Groups["type"].Success ? pm.Groups["type"].Value : "")}{pWhere}{(pm.Groups["ph"].Success ? " фаза " + pm.Groups["ph"].Value : "")} {pOp} {want}",
                $"{got}: {(all.Count == 0 ? "нема груп" : string.Join("; ", all))}");
        }

        // ── мітки на карті ──
        if (CountRe.Match(e) is not { Success: true } cm) return (false, e, Bad("не розумію перевірку"));
        var kw = cm.Groups["kind"].Value;
        var kind = KindOf(kw);
        if (kind is null && !AnyKind(kw)) return (false, e, Bad($"невідомий тип «{kw}» (Шахед Ракета Балістика КАБ Ціль Авіація ФПВ всього)"));
        var q = Visible(run).Where(t => kind is null || t.Kind == kind);
        if (cm.Groups["f"].Success) q = q.Where(t => ThreatTracker.Label(t).Contains(cm.Groups["f"].Value, StringComparison.OrdinalIgnoreCase)
                                                    || (t.Ammo ?? "").Contains(cm.Groups["f"].Value, StringComparison.OrdinalIgnoreCase));
        string where = "";
        if (cm.Groups["place"].Success)
        {
            var name = cm.Groups["place"].Value.Trim();
            if (ThreatGeo.Resolve(name) is not { } pl) return (false, e, Bad($"не знаю місця «{name}»"));
            double km = cm.Groups["km"].Success ? double.Parse(cm.Groups["km"].Value, CultureInfo.InvariantCulture) : 40;
            q = q.Where(t => ThreatGeo.Km(t.DrawPos(run.Now)!.Value, (pl.lat, pl.lon)) <= km || ThreatGeo.Km(t.Pos!.Value, (pl.lat, pl.lon)) <= km);
            where = $" біля {pl.name} ≤{km:0} км";
        }
        var list = q.ToList();
        string Desc(IEnumerable<Threat> ts) => ts.Any() ? string.Join("; ", ts.Select(t => $"{ThreatTracker.Label(t)} «{t.LastPlace}» ×{t.Amount} {ThreatGeo.SpeedKmh(t.Kind, t.Ammo):0} км/г")) : "нічого";
        if (cm.Groups["speed"].Success)
        {
            if (!cm.Groups["op"].Success) return (false, e, Bad("швидкість без «>= N»"));
            if (list.Count == 0) return (false, e, $"нема міток {kw}{where}");
            var bad = list.Where(t => !Cmp(ThreatGeo.SpeedKmh(t.Kind, t.Ammo), cm.Groups["op"].Value, int.Parse(cm.Groups["n"].Value))).ToList();
            return (bad.Count == 0, $"швидкість {kw}{where} {cm.Groups["op"].Value} {cm.Groups["n"].Value} км/г", bad.Count == 0 ? Desc(list) : "не так: " + Desc(bad));
        }
        int n = list.Sum(t => t.Amount);
        string op = cm.Groups["op"].Success ? cm.Groups["op"].Value : cm.Groups["neg"].Success ? "=" : ">=";
        int want2 = cm.Groups["n"].Success ? int.Parse(cm.Groups["n"].Value) : cm.Groups["neg"].Success ? 0 : 1;
        return (Cmp(n, op, want2), $"{kw}{(cm.Groups["f"].Success ? " ~" + cm.Groups["f"].Value : "")}{where} {op} {want2}", $"{n}: {Desc(list)}");
    }

    static bool Cmp(double a, string op, int b) => op switch
    {
        "=" => Math.Abs(a - b) < 0.5, ">=" or "≥" => a >= b, "<=" or "≤" => a <= b, ">" => a > b, "<" => a < b, _ => false,
    };

    static string MapText(Run run, string pad)
    {
        var sb = new StringBuilder();
        var vis = Visible(run).ToList();
        sb.AppendLine($"{pad}карта о {run.Now:HH:mm}: міток {vis.Count}, бортів {vis.Sum(t => t.Amount)}");
        foreach (var t in vis.OrderBy(t => t.Kind).ThenBy(t => t.LastPlace))
        {
            var p = t.DrawPos(run.Now)!.Value;
            sb.AppendLine($"{pad}  {ThreatTracker.Label(t)} «{t.LastPlace}» ×{t.Amount} · {ThreatGeo.SpeedKmh(t.Kind, t.Ammo):0} км/г · {OblastGeo.Region(p.lat, p.lon)} {p.lat:0.00},{p.lon:0.00}"
                          + $" · {(run.Now - t.LastUpdate).TotalMinutes:0} хв тому{(t.CourseTo is { } c ? $" · курс на {c.name}" : "")}");
        }
        var ball = Regex.Matches(BallisticAlert.Json(run.Now), "\"o\":\"([^\"]+)\"").Select(x => OblastGeo.Short(x.Groups[1].Value)).ToList();
        if (ball.Count > 0) sb.AppendLine($"{pad}☄ загроза балістики: {string.Join(", ", ball)}");
        foreach (var g in AirFleet.Active) sb.AppendLine($"{pad}{AirFleet.Line(g, run.Now)}");
        return sb.ToString().TrimEnd();
    }

    static string Report(List<Case> cases, List<Fail> fails, int checks)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# 🎯 Полігон — {(fails.Count == 0 ? "багів нема" : $"баги: {fails.Count}")}");
        sb.AppendLine();
        sb.AppendLine($"Кейсів {cases.Count}, з багами {fails.Select(f => f.C).Distinct().Count()}, перевірок {checks}, провалено {fails.Count}. Прогін {DateTime.Now:yyyy-MM-dd HH:mm}.");
        foreach (var g in fails.GroupBy(f => f.C))
        {
            var c = g.Key;
            sb.AppendLine().AppendLine($"## ❌ {c.Title}").AppendLine().AppendLine($"`src/Reader/polygon/{c.File}:{c.Line}`").AppendLine();
            sb.AppendLine("Пости:").AppendLine("```");
            foreach (var p in c.Steps.OfType<Post>())
                sb.AppendLine($"{p.At:HH:mm:ss} @{p.Ch}: {p.Text.Replace("\n", " ⏎ ")}");
            sb.AppendLine("```");
            foreach (var f in g)
            {
                sb.AppendLine().AppendLine($"**Рядок {f.K.Line}:** `? {(f.K.At is { } a ? a.ToString("HH:mm ") : "")}{f.K.Expr}`{(f.K.After is { } ap ? $" (після поста {ap.At:HH:mm:ss} @{ap.Ch})" : "")}");
                sb.AppendLine().AppendLine($"- очікували: {f.Expected}").AppendLine($"- вийшло: {f.Actual}");
                sb.AppendLine().AppendLine("```").AppendLine(f.Map).AppendLine("```");
            }
        }
        return sb.ToString();
    }
}
