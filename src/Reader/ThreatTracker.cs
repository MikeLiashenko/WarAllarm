using System.Text.RegularExpressions;

// ── WarAlarm · Трекер жизненного цикла угрозы ────────────────────────────────
// Держит «живые» угрозы и ведёт каждую по стадиям, как её видит человек:
//   Approaching  — летит к тебе, далеко → пикает РЕДКО, ближе → ЧАЩЕ (обратный отсчёт);
//   Imminent     — на подлёте (ETA ≤ ~1.5 мин или ≤ 4 км) → непрерывный вой;
//   Overhead     — прямо над твоим районом → пик;
//   Impact       — «вибух/приліт/влучання» → звук взрыва;
//   Passed       — «пролетів/далі на <дальше>» или удаляется → отбой этой цели;
//   Gone         — давно нет обновлений → снимаем с карты.
// Трекер НЕ трогает звук/сеть сам — он возвращает «что произошло», а Program.cs решает,
// что сыграть и что показать. Так его легко гонять в демо (`dotnet run -- track`).

public enum TrackStage { Approaching, Imminent, Overhead, Impact, Passed, Gone }

// Что проиграть по этому обновлению (звук выбирает Program через SirenSound).
public enum TrackSound { None, Ping, Imminent, Overhead, Impact, Passed }

public sealed class Threat
{
    public required string Id;
    public required string Zone;          // "Харків" / "Київ"
    public ThreatKind Kind;
    public string? Ammo;
    public bool Recon;                    // «розвідка/дорозвідка» — низький пріоритет: не виє, не будить
    // Приблизна точка: місто не знайдено → центр ОБЛАСТІ (для Київщини це сам Київ!).
    // На карті показуємо, але тривогу/підліт/пікання від неї НЕ рахуємо.
    public bool Approx => LastPlace.EndsWith("(обл.)");
    public string? Oblast;                // область із заголовка поста радара (для заміни «кусками»)
    public (double lat, double lon)? Pos; // последняя геопривязка
    public string LastPlace = "";
    public double? DistKm;                // до дома
    public double? PrevDistKm;
    public string Dir = "";               // компас от дома («ПнСх»)
    public double? Heading;               // куда летит, градусы (0=Пн) — для стрелки на карте
    public double? EtaMin;                // подлёт до дома
    public DateTime FirstSeen;
    public DateTime LastUpdate;
    public DateTime LastPing;             // когда последний раз пикнули (для каденции)
    public TrackStage Stage = TrackStage.Approaching;
    public bool MyArea;                   // назван ТВОЙ район
    public HashSet<string> Hits = new();  // названные места по этой цели (для истории/траектории)
    public int Count;                     // явная к-сть из текста поста («2 БпЛА»)
    public HashSet<string> Srcs = new(StringComparer.OrdinalIgnoreCase); // канали, що бачили ціль (хаб джерел)
    public List<(string place, double? dist, DateTime t)> Trail = new();
    public List<(double lat, double lon)> Track = new(); // реальні точки шляху (для лінії на карті)
    // Курс із РЕАЛЬНОГО руху (дві точки / «з X на Y»), а не здогадка «вглиб країни».
    // Лише по такому курсу застосунок рухає маркер між постами.
    public bool HeadingKnown;
    public (string name, double lat, double lon)? CourseTo; // «курсом на Полтаву» — куди летить за текстом
    // ── Висота / падіння з тексту каналу (Altitude.Parse) ──
    public double? AltM;                    // «на висоті ~100 м»
    public string? AltNote;                 // «низько» / «знижується» / «набирає висоту» / «падає» / «збито»
    public DateTime AltAt;
    public bool Down;                       // падає / збито → знімаємо за кілька хвилин
    public DateTime DownAt;
    // ── Траєкторія (балістика / КАБ / «з X на Y»): звідки → куди, коли пуск ──
    public (double lat, double lon)? From;  // район пуску / точка скиду КАБ / звідки летить
    public string? FromName;
    public (double lat, double lon)? To;    // ціль польоту (для балістики/КАБ)
    public DateTime LaunchAt;               // коли почався політ (перше повідомлення)
    public bool Launch;                     // лише пуск (ціль невідома): коло досяжності з точки пуску
    public bool FromGuess;                  // звідки — наша оцінка, а не з тексту
    /// Тривалість польоту від From до To з швидкістю засобу, хв.
    public double? FlightMin => From is { } f && To is { } to
        ? ThreatGeo.Km(f, to) / ThreatGeo.SpeedKmh(Kind, Ammo) * 60 : null;
    // ×N = число целей строго из текста поста («2 БпЛА»), не раздувая по числу упомянутых мест
    public int Amount => Math.Max(1, Count - Trim);
    public int Trim; // скільки з ×N — ті самі борти, що вже пораховані на сусідніх мітках (ReconcileCounts)
    public bool Covered; // мітка «центр області», усі борти якої вже стоять точними мітками — знімається

    // «БпЛА на Харків» — ціль ЛЕТИТЬ туди, а не вже над містом. Pos лишається містом (на ньому
    // тримаються тривога, дистанція й ETA — сирена не запізнюється), а Approach — звідки вона
    // летить: мітка малюється там і рухається до міста з реальною швидкістю.
    public (double lat, double lon)? Approach;
    /// У тексті прямо сказано, що це ракета («ракета», «КР», «бандероль», «Калібр»…), а не «ціль», що
    /// успадкувала тип із попереднього поста каналу. Лише про такі канали пишуть окремим гучним постом.
    public bool MissileNamed;
    /// Скільки постів назвали цю «ракету» балістикою і скільки — прямо крилатою (10.12 20:25: «Ціль на Запоріжжя»
    /// з контексту каналу стала «Ракета (крилата)», а за нею два десятки «Балістика на Запоріжжя / Дніпро»).
    public int BallVotes, CruiseVotes;
    public int Posts; // скільки постів поставили / оновили цю мітку
    public bool NamedBall; // хоч один канал прямо сказав «балістика / Іскандер», а не лише «швидкісна»
    // Approach — не «летить до міста», а плавний переліт мітки з того місця, де її видно, до
    // щойно названого: без телепортів між районами, далі — потоком.
    public bool Glide;

    // «Кружляє над Харковом»: ціль нікуди не летить — застосунок водить її колом над містом.
    public bool Orbit;
    public string? DownBy; // який канал написав останній «мінус» про цю ціль
    /// Кружляє над містом або вже долетіла до міста, куди летіла.
    public bool OrbitingAt(DateTime now) => Orbit || (Approach is { } a && !Glide && Pos is { } p
        && ThreatGeo.SpeedKmh(Kind, Ammo) * 0.85 / 60 * Math.Min(20, (now - LastUpdate).TotalMinutes) >= ThreatGeo.Km(a, p));

    /// Де малювати ціль зараз: на шляху Approach → місто, інакше просто Pos.
    public (double lat, double lon)? DrawPos(DateTime now)
    {
        if (Approach is not { } a || Pos is not { } p) return Pos;
        double dist = ThreatGeo.Km(a, p);
        if (dist < 0.1) return p;
        double mins = Math.Clamp((now - LastUpdate).TotalMinutes, 0, 20);
        double f = Math.Min(1, ThreatGeo.SpeedKmh(Kind, Ammo) * 0.85 / 60 * mins / dist);
        return (a.lat + (p.lat - a.lat) * f, a.lon + (p.lon - a.lon) * f);
    }

    /// Підпис для людей: «на Харків», якщо ще летить туди.
    public string PlaceLabel => Approach is null || Glide ? LastPlace : "на " + LastPlace;
}

public readonly record struct TrackUpdate(Threat Threat, bool StageChanged, TrackSound Sound, string Note);

public sealed class ThreatTracker
{
    readonly (double lat, double lon) _home;
    readonly Dictionary<string, Threat> _active = new();
    readonly Dictionary<string, string> _alias = new(); // ключ нового міста → Id цілі, що туди долетіла
    readonly object _gate = new(); // Ingest (поток updates) и Tick (фоновый Task) — разные потоки

    public ThreatTracker((double lat, double lon) home) => _home = home;

    /// Для навчання потоків (Flows.Learn): ціль переїхала a → b за [хв], або канал назвав курс a → b.
    public Action<Threat, (double lat, double lon), (double lat, double lon), double, bool>? FlowSink;

    // Снимок (копия списка) — безопасно перечислять из карты, пока Tick меняет словарь.
    public IReadOnlyCollection<Threat> Active { get { lock (_gate) return _active.Values.ToList(); } }
    public (double lat, double lon) Home => _home;

    // ── приход события от монитора ────────────────────────────────────────────
    // Возвращает обновление (что показать/сыграть) либо null, если событие не по теме.
    public TrackUpdate? Ingest(KhEvent e, string zone, DateTime now)
    {
        var low = e.Raw.ToLowerInvariant();
        // Київський монітор: «Ракета», «крилата» під час атаки Х-22 (12.12 10:53–11:11) — це Х-22 (3500 км/г), а не 800.
        // («балістика» в ракети від монітора — теж не тип: FitAmmo її відкидає, і лишалось 800.)
        if (e.Kind == ThreatKind.Missile && (GuessedAmmo(e.Extra) || FitAmmo(e.Kind, e.Extra) is null)
            && !Regex.IsMatch(low, @"калібр|калибр|х-?101|х-?555|х-?59|х-?69|бандерол|балісти|баллист|іскандер|искандер|кинджал|кинжал|циркон"))
            lock (_gate) if (Kh22Context(now) is { } kam) e = e with { Extra = kam };
        // «Вишгород та Макарів/Наливайківка, реагуємо!» (@nebo_raketa, 12.12 10:58) без типу посеред атаки Х-22 — це вона, а не «ціль» 250 км/г.
        if (e.Kind == ThreatKind.Target && !Regex.IsMatch(low, ThreatParser.DroneRe + @"|реактив|ударн|каб|балісти|баллист"))
            lock (_gate)
                if (Kh22Context(now) is { } kam2 && _active.Values.Any(c => Kh22Any(c) && now - c.LastUpdate <= TimeSpan.FromMinutes(4)))
                    e = e with { Kind = ThreatKind.Missile, Extra = kam2 };

        // Отбой по городу — гасим все цели этой зоны (это делает Program через Sweep/clear).
        if (e.Signal is KhSignal.AlarmOff)
            return null;

        bool impact = Regex.IsMatch(low, @"вибух|влучанн|приліт|прил[её]т");
        bool passed = Regex.IsMatch(low, @"пролет|пройш|вийш|мину[вл]|подал[іи]|далі на|дальше на|далее на|транзит");

        // Не угроза (чисто/новость) без импакта — пропускаем.
        if (e.Signal != KhSignal.Threat && !impact) return null;

        // Ближайшее к дому из названных мест = «где сейчас цель».
        (double lat, double lon)? pos = null;
        string place = "";
        double best = double.MaxValue;
        foreach (var name in e.Places)
        {
            var c = ThreatGeo.Of(name);
            if (c is not { } cc) continue;
            double d = ThreatGeo.Km(cc, _home);
            if (d < best) { best = d; pos = cc; place = name; }
        }

        lock (_gate)
        {
        // Ключ цели: зона+место+тип — каждое НАЗВАННОЕ место = своя стрелка на карте.
        // Обобщённый пост БЕЗ места («вибух…», «тривога») цепляем к самой свежей цели этой зоны.
        var placeKey = place.Length > 0 ? place : zone;
        string key;
        // Лише ціль ТОГО Ж типу: «бандероль…» без місця не має оновлювати реактивний шахед.
        if (place.Length == 0
            && _active.Values.Where(a => a.Zone == zone && (e.Kind is ThreatKind.Target or ThreatKind.Unknown || a.Kind == e.Kind))
                   .OrderByDescending(a => a.LastUpdate).FirstOrDefault() is { } recent)
            key = recent.Id;
        else
            key = $"{zone}:{placeKey}:{e.Kind}";

        bool isNew = !_active.TryGetValue(key, out var t);
        // Цю ціль уже веде всеукраїнський трекер: той самий дрон не малюємо вдруге.
        if (isNew && pos is { } mp0 && e.Kind is ThreatKind.Drone or ThreatKind.Target
            && _active.Values.Where(a => a.Zone == "UA" && a.Kind is ThreatKind.Drone or ThreatKind.Target && !a.Down && !a.Launch
                                         && a.Pos is { } ap0 && ThreatGeo.Km(ap0, mp0) <= NearSameKm && now - a.LastUpdate <= TimeSpan.FromMinutes(5))
                   .OrderBy(a => ThreatGeo.Km(a.Pos!.Value, mp0)).FirstOrDefault() is { } ua)
        {
            ua.MyArea |= e.Tier == KhTier.MyArea;
            return new TrackUpdate(ua, false, TrackSound.None, Note(ua));
        }
        // Ракети/балістика: місцевий монітор («Ціль 🚀», «4 цілі») пише про ту саму атаку, що й усі
        // («Балістика на Київ ×6») — одна група, а не дві (25.11: на карті «×6» і «×8» одних і тих самих).
        // Одиночна швидкісна ціль, яку веде всеукраїнський трекер (6.12: «Ціль на Чернігівщині» у київського монітора
        // стала ще однією «крилатою» над Черніговом), або щойно зникла — не нова мітка.
        if (e.Kind is ThreatKind.Missile or ThreatKind.Ballistic && !AnotherRocket.IsMatch(e.Raw)
            && !Regex.IsMatch(e.Raw, @"(?<!\d)(?:[2-9]|\d{2})\s*(?:ракет|ціл|балістик)", RegexOptions.IgnoreCase))
        {
            var zp = pos ?? ZoneCenter(zone);
            if (Deep(zp) && FastJustGone(zp, now) && !NewWave(zp, e.Raw, "zone:" + zone, now)) return null;
            // «Ціль на Чернігівщині» у київського монітора — про ту саму ракету, де б над областю вона не була.
            if (isNew && Deep(zp) && LoneFast(zp, now, nearOk: true, anyDir: e.Tier == KhTier.FarOblast) is { } loneZ)
            {
                loneZ.MyArea |= e.Tier == KhTier.MyArea;
                loneZ.LastUpdate = now;
                return new TrackUpdate(loneZ, false, TrackSound.None, Note(loneZ));
            }
        }
        // «КР рухаються повз Чернігівщину та Полтавщину» (23.12 10:43 @nebo_raketa) — про ракети, що їх уже ведуть усі: окрема мітка над
        // Полтавою стояла 9 хв і росла до ×4, хоча там ніхто не летів.
        if (isNew && e.Kind == ThreatKind.Missile && e.Tier == KhTier.FarOblast
            && _active.Values.Any(a => a.Zone == "UA" && a.Kind is ThreatKind.Missile or ThreatKind.Ballistic && !a.Down && !a.Launch && now - a.LastUpdate <= TimeSpan.FromMinutes(5)
                                       && (a.DrawPos(now) ?? a.Pos) is { } fp && ThreatGeo.Km(fp, pos ?? ZoneCenter(zone)) <= 200))
            return null;
        if (isNew && e.Kind is ThreatKind.Missile or ThreatKind.Ballistic
            && NearRocketUa(pos ?? ZoneCenter(zone), now) is { } uaR)
        {
            var cm0 = Regex.Match(e.Raw, @"(\d+)\s*(?:ракет|ціл|балістик)", RegexOptions.IgnoreCase);
            if (cm0.Success && int.TryParse(cm0.Groups[1].Value, out var c0) && c0 <= 30) uaR.Count = Math.Max(uaR.Count, c0);
            uaR.MyArea |= e.Tier == KhTier.MyArea;
            return new TrackUpdate(uaR, false, TrackSound.None, Note(uaR));
        }
        if (isNew)
        {
            t = new Threat { Id = key, Zone = zone, Kind = e.Kind, FirstSeen = now };
            // Монітор перелічує, куди веде той самий дрон («Гостомель / Буча / Чайки», «Глеваха, Васильків»):
            // нова точка без типу поруч зі свіжою ціллю зони — той самий тип, а не «🎯 Ціль» (27.11 03:16).
            if (e.Kind is ThreatKind.Target or ThreatKind.Unknown && pos is { } np0
                && _active.Values.Where(a => a.Zone == zone && a.Kind is not (ThreatKind.Target or ThreatKind.Unknown)
                        && !a.Down && now - a.LastUpdate < TimeSpan.FromMinutes(4) && a.Pos is { } ap0 && ThreatGeo.Km(ap0, np0) <= 40)
                    .OrderByDescending(a => a.LastUpdate).FirstOrDefault() is { } kin)
            { t.Kind = kin.Kind; t.Ammo = kin.Ammo; }
            _active[key] = t;
        }
        // Ціль без типу («Курсом на Вишгород»), а тепер монітор назвав її («Реактивний на Гостомель») — уточнюємо.
        if (t!.Kind is ThreatKind.Target or ThreatKind.Unknown && e.Kind is not (ThreatKind.Target or ThreatKind.Unknown or ThreatKind.AllClear)) t.Kind = e.Kind;
        t!.Ammo ??= FitAmmo(t.Kind, e.Extra);
        // Розвідка/дорозвідка — низький пріоритет (не виє, не будить). Якщо в апдейті
        // з'явилось слово удару — знімаємо позначку (ціль ескалювала з розвідки в удар).
        t.Recon = Regex.IsMatch(low, @"розвід|дорозвід")
                  && !Regex.IsMatch(low, @"вибух|влучанн|приліт|удар|шахед на|каб|ракет");
        UpdateOrbit(t, e.Raw, pos is { } np && t.Pos is { } op && ThreatGeo.Km(np, op) <= 3, now, false);
        t.LastUpdate = now;
        foreach (var pn in e.Places) t.Hits.Add(pn);
        if (place.Length > 0) t.Hits.Add(place);
        var cm = Regex.Match(e.Raw, @"(\d+)\s*(шахед|шахід|дрон|бпла|ракет|ціл|каб)", RegexOptions.IgnoreCase);
        if (cm.Success && int.TryParse(cm.Groups[1].Value, out var cnt)) t.Count = cnt;
        else if (t.Count == 0) t.Count = 1;
        if (e.Tier == KhTier.MyArea) t.MyArea = true;

        if (pos is { } p)
        {
            t.PrevDistKm = t.DistKm;
            t.Pos = p;
            t.LastPlace = place;
            t.DistKm = ThreatGeo.Km(p, _home);
            t.Dir = ThreatGeo.Compass(ThreatGeo.Bearing(_home, p));
            t.EtaMin = ThreatGeo.EtaMin(p, _home, t.Kind, t.Ammo);
            if (t.Trail.Count == 0 || t.Trail[^1].place != place)
                t.Trail.Add((place, t.DistKm, now));
            AddTrack(t, p);
            // Направление стрелки: по движению (если есть 2 точки), иначе — вглубь страны.
            if (t.Trail.Count >= 2 && ThreatGeo.Of(t.Trail[^2].place) is { } prevPos)
            {
                t.Heading = ThreatGeo.Bearing(prevPos, p);
                t.HeadingKnown = true;
            }
            else if (!t.HeadingKnown)
                t.Heading = ThreatGeo.Bearing(p, ThreatGeo.UACenter);
        }
        ApplyAltitude(t, Altitude.Parse(e.Raw), now);

        var prev = t.Stage;
        if (impact) t.Stage = TrackStage.Impact;
        else if (passed && (t.PrevDistKm is null || (t.DistKm ?? 0) >= (t.PrevDistKm ?? 0))) t.Stage = TrackStage.Passed;
        else t.Stage = Classify(t);

        var sound = SoundFor(t.Stage, prev, isNew);
        if (t.Recon) sound = TrackSound.None; // разведка — тихо (только карта/консоль)
        var note = Note(t);
        if (t.Stage is TrackStage.Approaching && sound == TrackSound.Ping) t.LastPing = now;
        return new TrackUpdate(t, t.Stage != prev || isNew, sound, note);
        }
    }

    // ── приход всеукраинского события (@raketa_trevoga): «N ТИП на Місто» ──────
    // Геолокуем город по справочнику всей Украины и ставим стрелку на карте.
    public TrackUpdate? IngestUa(ThreatEvent ev, DateTime now, (string name, double lat, double lon)? at = null)
    {
        if (ev.Kind == ThreatKind.AllClear) return null;
        // Хаб уже знайшов точку з урахуванням області каналу — беремо її (пошук лише за назвою
        // плутає тезок: «Новоселівка» на Чернігівщині ≠ Новоселівка на Полтавщині).
        // Інакше: точне місто; якщо нема в довіднику — центр області (з заголовка поста).
        // Область названо в пості — місто лише в ній (інакше далі піде центр області).
        (string name, double lat, double lon)? Find(string? city) =>
            ev.Oblast is { } eo0 && city is { } cc0 ? PlaceFinder.FindIn(cc0, eo0) ?? PlaceFinder.Unique(cc0)
            : ThreatGeo.Resolve(city) ?? (city is { } cc ? PlaceFinder.Find(cc, Array.Empty<string>()) : null);
        var g = at ?? Find(ev.City) ?? (ev.Fallback is { } fb ? Find(fb) : null);
        bool approx = false;
        // «на півночі Сумщини, курсом на Полтаву» — у тій частині області, а не над містом курсу.
        if (g is null && ev.Toward is not null && ev.Oblast is not null && OblastGeo.PartPoint(ev.Oblast, ev.Side) is { } part)
        { g = (OblastGeo.Region(part.lat, part.lon), part.lat, part.lon); approx = true; }
        if (g is null) { g = ThreatGeo.ResolveOblast(ev.Oblast); approx = true; }
        if (g is not { } gp) return null; // ни города, ни области — не ставим
        var pos = (gp.lat, gp.lon);
        // Приблизительные цели (по области) сливаем в одну метку области с ×N; точные — по городу.
        var place = approx ? gp.name + " (обл.)" : gp.name;
        lock (_gate)
        {
            // «Ще 2х🚀→Дніпро», «2 ракети на Дніпро» за хвилини після «Балістика на Дніпро» — це наступні балістичні,
            // а не крилаті з контексту каналу (10.12 20:28: «Ракета (крилата) ×2 на Дніпро» поруч із балістикою).
            // Прямо названа крилата / Х-101 / Калібр — лишається ракетою.
            // Лише точне місце: «×5 на Черкащину» (центр області) — не та сама точка, що й балістика «по області» (5.12 08:30).
            if (ev.Kind == ThreatKind.Missile && GuessedAmmo(ev.Extra) && !CruiseWord.IsMatch(ev.Raw) && !approx && !gp.name.EndsWith("(обл.)", StringComparison.Ordinal)
                && _active.Values.Any(b => b.Kind == ThreatKind.Ballistic && b.Zone == "UA" && !b.Launch && !b.Down && !b.Approx
                                           && !b.LastPlace.EndsWith("(обл.)", StringComparison.Ordinal)
                                           && now - b.LastUpdate <= TimeSpan.FromMinutes(3)
                                           && (b.Pos is { } bp && ThreatGeo.Km(bp, pos) <= 5 || b.Hits.Contains(gp.name))))
                ev = ev with { Kind = ThreatKind.Ballistic, Extra = null };
            // «2 швидкісні на Богодухів» стали балістикою, а за хвилину ПС: «Крилаті ракети в р-ні Богодухова» (20.11 06:44) —
            // мітка, про яку жоден канал не сказав «балістика», — це вони.
            if (ev.Kind == ThreatKind.Missile && !approx && CruiseWord.IsMatch(ev.Raw) && !Hyper.IsMatch(ev.Raw))
                foreach (var b in _active.Values.Where(b => b.Kind == ThreatKind.Ballistic && !b.NamedBall && !b.Launch && !b.Down && b.Zone == "UA"
                                                            && now - b.LastUpdate <= TimeSpan.FromMinutes(5) && b.Pos is { } bp1 && ThreatGeo.Km(bp1, pos) <= 40))
                { b.Kind = ThreatKind.Missile; b.Ammo = "крилата"; }
            // Атака Х-22/32 (12.12 10:54–11:01): «2х Ракети на Городню», «Ракета курсом на Чернігівщину» (@kpszsu),
            // «крылатые РАКЕТЫ на Черниговскую», «2 🚀 на Гончарівське» — ті самі Х-22, а не окремі «крилаті 800 км/г»:
            // на карті було 23 ракети замість ~8. Тип без назви + поруч (≤300 км, ≤4 хв) летить Х-22/32 → це вона.
            // Після «чисто» мітки Х-22 вже нема, а «Ракета на Чернігівщину з Брянщини» за 2 хв — друга хвиля тих самих Х-22.
            bool kh22Recent = now - _kh22At <= TimeSpan.FromMinutes(15);
            // «страхолісся», «на бородянку» (@kyiv_airdef), «На Наливайківку» з типом із контексту каналу (@monikppy) — ті самі Х-22,
            // що летять ~1 км/с: мітка на карті відстає, тож радіус росте з часом від її оновлення (12.12 10:57: «Ціль» за 153 км).
            if (ev.Kind is ThreatKind.Missile or ThreatKind.Target or ThreatKind.Drone && (ev.Kind != ThreatKind.Missile || GuessedAmmo(ev.Extra))
                && !Regex.IsMatch(ev.Raw, ThreatParser.DroneRe + @"|реактив|ударн|розвід|fpv|фпв|каб|авіабомб|балісти|баллист|іскандер|искандер|кинджал|кинжал|циркон|калібр|калибр|х-?101|х-?555|х-?59|х-?69|бандерол", RegexOptions.IgnoreCase)
                && (ev.Kind == ThreatKind.Missile || Regex.IsMatch(ev.Raw, @"🚀|ракет|швидкісн", RegexOptions.IgnoreCase) || ev.Raw.Trim().Length <= 40)
                && !_active.Values.Any(c => CruiseTrack(c) && c.Zone == "UA" && NamedCruise.IsMatch(c.Ammo ?? "") && now - c.LastUpdate <= TimeSpan.FromMinutes(10))
                && (_active.Values.Where(c => Kh22Any(c) && now - c.LastUpdate <= TimeSpan.FromMinutes(4)
                                             && (c.DrawPos(now) ?? c.Pos) is { } kp && ThreatGeo.Km(kp, pos) <= (ev.Kind == ThreatKind.Missile ? 300
                                                 : Math.Min(300, 150 + 60 * (now - c.LastUpdate).TotalMinutes)))
                                 .MaxBy(c => c.LastUpdate)?.Ammo ?? (kh22Recent && ev.Kind == ThreatKind.Missile ? Kh22Context(now) : null)) is { } khAmmo)
                ev = ev with { Kind = ThreatKind.Missile, Extra = khAmmo };
            if (ev.Kind == ThreatKind.Missile && Kh22Ammo.IsMatch(ev.Extra ?? ""))
            {
                // «Чисто по ракетах» щойно було — перепости старих постів («2х Ракети на Чернігів», «…у напрямку Макарова»
                // через 1–2 хв) не повертають першу хвилю; нова — лише «ще / знову / новий пуск».
                if (now - _fastClearAt < TimeSpan.FromMinutes(3) && !Again.IsMatch(ev.Raw)) return null;
                _kh22At = now; _kh22Ammo = ev.Extra!;
            }
            // «18 груп повертають на Черкащину», «Всі групи тримають курс на Черкащину», «Йдуть транзитом повз Черкащину»
            // посеред хвилі крилатих (11.12 10:49–10:54) — це ракети, а не «Шахед ×18» / «Ціль ×18» з контексту каналу.
            // Лише без слова про дрон і коли поруч (≤200 км, ≤5 хв) уже летить крилата.
            if (ev.Kind is ThreatKind.Target or ThreatKind.Drone && !Regex.IsMatch(ev.Raw, ThreatParser.DroneRe + @"|реактив|ударн|розвід|fpv|фпв|каб|авіабомб", RegexOptions.IgnoreCase)
                && Regex.IsMatch(ev.Raw, @"груп|транзит", RegexOptions.IgnoreCase)
                && _active.Values.Any(c => CruiseTrack(c) && c.Zone == "UA"
                                           && now - c.LastUpdate <= TimeSpan.FromMinutes(5) && (c.DrawPos(now) ?? c.Pos) is { } cp && ThreatGeo.Km(cp, pos) <= 200))
                ev = ev with { Kind = ThreatKind.Missile, Extra = null };
            // «На Гатне» без типу, а в каналу щойно була мова про ракети Х-22 (22.12 21:33): над Гатним летіла «Герань-5», про яку
            // писали всі, а на карті ще й «ракета на Гатне» з-під Городні за 170 км. Тип лише з контексту каналу + свіжий (≤4 хв)
            // реактивний дрон поруч (≤20 км) + жодної ракети в небі поблизу — це він. Названу ракету не чіпаємо ніколи.
            if (ev.Kind == ThreatKind.Missile && !approx && !MissileWord.IsMatch(ev.Raw) && !Regex.IsMatch(ev.Raw, @"швидкісн|скоростн|балісти|баллист|циркон|кинджал|пуск|🚀", RegexOptions.IgnoreCase)
                && _active.Values.Any(c => c.Zone == "UA" && c.Kind == ThreatKind.Drone && IsJet(c.Ammo) && !c.Down && now - c.LastUpdate <= TimeSpan.FromMinutes(4)
                                           && (c.DrawPos(now) ?? c.Pos) is { } jp && Math.Min(ThreatGeo.Km(jp, pos), ThreatGeo.Km(c.Pos!.Value, pos)) <= 20)
                && !_active.Values.Any(c => c.Zone == "UA" && c.Kind is ThreatKind.Missile or ThreatKind.Ballistic && !c.Down && now - c.LastUpdate <= TimeSpan.FromMinutes(5)
                                            && (c.DrawPos(now) ?? c.Pos) is { } rp && ThreatGeo.Km(rp, pos) <= 300))
                ev = ev with { Kind = ThreatKind.Drone, Extra = "реакт. шахед" };
            // «Ракета / швидкісна на Гатне» від одного каналу, а інші за ≤2 хв уточнили: «реактивний БпЛА на Гатне» — помилкова
            // ракета знімається. Лише мітка з єдиного поста й без типу: справжню називають одразу багато каналів.
            if (ev.Kind == ThreatKind.Drone && IsJet(ev.Extra) && !approx
                && _active.Values.FirstOrDefault(c => c.Zone == "UA" && c.Kind is ThreatKind.Missile or ThreatKind.Ballistic && !c.Launch && !c.Down && !c.Approx
                                                      && c.Posts <= 1 && c.LastUpdate == c.FirstSeen && c.Count <= 1 && !c.NamedBall && !IsHyper(c.Ammo)
                                                      && (c.Ammo is null || GuessedAmmo(c.Ammo)) && !WholeCity.IsMatch(c.LastPlace)
                                                      && now - c.LastUpdate <= TimeSpan.FromMinutes(2) && c.Pos is { } wp && ThreatGeo.Km(wp, pos) <= 3) is { } wrong)
                _active.Remove(wrong.Id);
            // «Шахед на Київщину», «з Чернігівщини в бік Київщини» — це область, КУДИ летить, а не де він:
            // та сама ціль із сусідньої області перелітає межу (нова мітка в центрі Київщини — ні).
            if ((approx || gp.name.EndsWith("(обл.)")) && ev.Kind is ThreatKind.Drone or ThreatKind.Target or ThreatKind.Missile
                && IntoOblast.Match(ev.Raw) is { Success: true } im && OblastGeo.OblastWordEn(im.Groups["o"].Value) is { } destEn
                && OblastGeo.PolyName(gp.lat, gp.lon) == destEn
                && CrossInto(ev, destEn, im.Groups["o"].Value, now, im.Groups["side"].Value) is { } crossed)
                return crossed;
            // Приблизні (місто не знайдено → центр області): ключ із НАЗВОЮ міста, щоб
            // «Літин» і «Гнівань» не злипались в одну ціль із останнім ×N (губились дрони).
            // На карті вони все одно в одній точці — кластер МapWriter підсумує ×N.
            // «Циркон на Канів» і «КР на Канів» — різні мітки: окремий ключ, щоб псевдонім місця не злив їх (5.12 08:28).
            var kseg = ev.Kind == ThreatKind.Missile && IsHyper(ev.Extra) ? "Hyper"
                : ev.Kind == ThreatKind.Missile && (ev.Extra ?? "").StartsWith("РСЗВ", StringComparison.OrdinalIgnoreCase) ? "Rszv" : ev.Kind.ToString();
            var key = approx ? $"UA:обл:{gp.name}:{(ev.City ?? "").ToLowerInvariant()}:{kseg}" : $"UA:{gp.name}:{kseg}";
            var placeKey = key;
            bool fastEv = FastEvent(ev, pos, now), fastMerged = false;
            // Одиночна швидкісна ціль щойно зникла / збита — це запізнілий перепост про неї, а не нова ракета.
            if (fastEv && FastJustGone(pos, now) && !NewWave(pos, ev.Raw, ev.Source, now)) return null;
            if (_alias.TryGetValue(key, out var aliased) && _active.ContainsKey(aliased)) key = aliased;
            // Х-22 летить ~1 км/с: «Городня» → «Чернігів» → «Пакуль» за 2 хв — та сама ракета, а не три мітки
            // (12.12 11:07–11:10: 2 ракети стали 7). «Ще ракета», «новий пуск» — нова.
            // Лише точні місця: «на Київщину» (центр області) не ковтає «Макарів» — її й так перекриває точна мітка.
            if (!_active.ContainsKey(key) && ev.Kind == ThreatKind.Missile && Kh22Ammo.IsMatch(ev.Extra ?? "") && !Again.IsMatch(ev.Raw)
                && !approx && !gp.name.EndsWith("(обл.)", StringComparison.Ordinal)
                && _active.Values.Where(c => Kh22Track(c) && !c.Launch && !c.Approx && !c.LastPlace.EndsWith("(обл.)", StringComparison.Ordinal)
                                             && now - c.LastUpdate <= TimeSpan.FromMinutes(2)
                                             && (c.DrawPos(now) ?? c.Pos) is { } kp && ThreatGeo.Km(kp, pos) <= 150)
                                 .MinBy(c => ThreatGeo.Km(c.DrawPos(now) ?? c.Pos!.Value, pos)) is { } same)
                key = same.Id;
            bool isNew = !_active.TryGetValue(key, out var t);
            // КАБ / «ціль» з таким ключем уже є, але це та сама швидкісна ціль, що летить далі (не нова мітка).
            if (!isNew && fastEv && t!.Kind is ThreatKind.Kab or ThreatKind.Target && LoneFast(pos, now, true, raw: ev.Raw) is { } lone0 && lone0 != t)
            { isNew = true; key = placeKey + "#fast"; }
            // Ціль з цього місця вже полетіла далі. Пост услід від іншого каналу (до 90 с) її не
            // повертає назад; пізніший чи «нова шаболда» — це вже інша ціль, а не та сама мітка.
            if (!isNew && !approx && t!.LastPlace is { Length: > 0 } was && was != place)
            {
                bool fresh = Slang.NewTarget(ev.Raw);
                // «+2 на Бровари» (@kyiv_airdef) за 11 с після «+ 2 на Велику Димерку» (@eRadarrua) про ту саму пару:
                // «+» — новий для ЦЬОГО каналу, а не для карти (28.11 16:50: пара стала двома парами). Свіжа (≤2 хв)
                // мітка з не меншим ×N поруч (≤30 км) — це вона.
                if (fresh && PlusEcho.IsMatch(ev.Raw) && now - t.LastUpdate <= TimeSpan.FromMinutes(2) && ev.Count <= Math.Max(1, t.Count)
                    && ThreatGeo.Km(t.DrawPos(now) ?? t.Pos ?? pos, pos) <= 30)
                    fresh = false;
                if (!fresh && now - t.LastUpdate < TimeSpan.FromMinutes(4))
                {
                    // Група ракет уже далі, але «до 10 бандеролей на Одесу» — це про неї ж: ×N росте.
                    if (t.Kind == ThreatKind.Missile && ev.Count > t.Count) t.Count = ev.Count;
                    return new TrackUpdate(t, false, TrackSound.None, Note(t));
                }
                key = $"{placeKey}#{now:HHmmss}";
                _alias[placeKey] = key;
                isNew = true;
            }
            // Нове місто — це часто ТА САМА ціль, що пролетіла далі. Раніше кожне місто
            // ставало новою міткою, а стара висіла «примарою» 15 хв без оновлень (і курсу
            // не було — лише здогадка «вглиб країни»). Тепер шукаємо попередника.
            bool movedGroup = false;
            // Одна швидкісна ціль: «КАБ на Конотоп», «Швидкісна на Ічню», «Ракета курсом на Київ», «Циркон повз Ніжин» —
            // це та сама ракета, що вже летить (не нова мітка іншого типу).
            // «Ракета на Чернігівщину» (центр області) мітку не рухає — курс не перевіряємо.
            if (isNew && fastEv && LoneFast(pos, now, nearOk: true, anyDir: approx || gp.name.EndsWith("(обл.)", StringComparison.Ordinal), raw: ev.Raw) is { } lone)
            {
                _active.Remove(key);
                UpgradeFast(lone, ev);
                if (approx || gp.name.EndsWith("(обл.)", StringComparison.Ordinal))
                {
                    // «Ракета на Чернігівщину» — підтверджує, що летить, але мітку в центр області не переставляє.
                    _alias.Remove(placeKey);
                    lone.LastUpdate = now;
                    _lastRaw[lone.Id] = ev.Raw;
                    return new TrackUpdate(lone, false, TrackSound.None, Note(lone));
                }
                t = lone;
                _alias[placeKey] = lone.Id;
                isNew = false;
                fastMerged = true;
                AbsorbOnPath(lone, pos, now);
            }
            // «3 біля Києва», «Реактивні БпЛА над містом!» — про все місто, а ці дрони вже стоять точними мітками
            // в ньому й під ним (28.11 16:54: три реактивні — і ще одна мітка «Київ ×3» у центрі). Нова мітка
            // «місто» — лише коли бортів поруч менше, ніж названо. До пошуку попередника: інакше «Київ» підхоплює
            // групову мітку «×3 з Чернігівщини», і вона висить над Києвом поруч зі своїми ж дронами.
            if (isNew && !approx && ev.Kind is ThreatKind.Drone or ThreatKind.Target && WholeCity.IsMatch(gp.name)
                && !Slang.NewTarget(ev.Raw) && FreshExactNear(pos, 30, now) >= Math.Max(1, ev.Count))
            {
                _alias.Remove(placeKey);
                return null;
            }
            // Та сама точка під іншою назвою («Холодна Гора» / «Холодногірський», 0 км) або «Ціль» там,
            // де щойно був шахед («Ціль Городня» + «Реактивний шахед Городня») — це не друга мітка (26.11).
            if (isNew && !approx && SameSpot(ev, pos, now) is { } twin)
            {
                t = twin;
                _alias[placeKey] = twin.Id;
                isNew = false;
                if (twin.Kind == ThreatKind.Target && ev.Kind is not ThreatKind.Target) twin.Kind = ev.Kind;
            }
            // Перед пошуком попередника: інакше група «переїжджає» в центр області, а мітку малює від окупованого півдня
            // (1.12 11:00: «на Кіровоградщину» — ×30 біля Нікополя).
            // «10 КР на Полтавщину», «Крилаті ракети на Харківщині» — та сама група, що вже летить точною міткою поруч
            // (найближча ≤250 км, ≤6 хв; «друга група повз Сумщину» — до найближчої, а не до найбільшої): оновлюємо її число, окремої «Полтавщина (обл.) ×10» не ставимо.
            List<Threat>? oblGroups = isNew && ev.Kind == ThreatKind.Missile && (approx || gp.name.EndsWith("(обл.)", StringComparison.Ordinal)) && !Slang.NewTarget(ev.Raw)
                ? _active.Values.Where(c => c.Kind == ThreatKind.Missile && c.Zone == "UA" && !c.Launch && !c.Down && !c.Approx && c.Pos is not null
                                            && !c.LastPlace.EndsWith("(обл.)", StringComparison.Ordinal)
                                            && now - c.LastUpdate <= TimeSpan.FromMinutes(6) && Rszv(c) == (ev.Extra ?? "").StartsWith("РСЗВ", StringComparison.OrdinalIgnoreCase) && SameAmmo(ev.Extra, c.Ammo) && IsHyper(c.Ammo) == IsHyper(ev.Extra)
                                            && ThreatGeo.Km(c.DrawPos(now) ?? c.Pos!.Value, pos) <= 250)
                       .OrderBy(c => ThreatGeo.Km(c.DrawPos(now) ?? c.Pos!.Value, pos)).ToList()
                : null;
            if (oblGroups is { Count: > 0 } && oblGroups[0] is { } grp)
            {
                _active.Remove(key);
                _alias.Remove(placeKey);
                // «12 ракет на Кіровоградщину», «25 КР перелітають на Черкащину» — це ВСЯ хвиля над областю, а не
                // ще 12 біля найближчої мітки. 11.12 10:50 кожен такий пост ставив ×12/×18/×25 іншій мітці ×1 —
                // на карті разом ~160 ракет при 36 запущених. Додаємо лише те, чого бракує всім міткам поруч.
                // Уся хвиля поруч — і точні мітки, і обласні («15 КР у бік Київщини» від двох каналів — ті самі 15).
                int have = _active.Values.Where(c => c.Kind == ThreatKind.Missile && c.Zone == "UA" && !c.Launch && !c.Down && c.Pos is not null
                                                     && now - c.LastUpdate <= TimeSpan.FromMinutes(6) && IsHyper(c.Ammo) == IsHyper(ev.Extra)
                                                     && ThreatGeo.Km(c.DrawPos(now) ?? c.Pos!.Value, pos) <= 350)
                                         .Sum(c => Math.Max(1, c.Count));
                if (ev.Count > have) grp.Count += ev.Count - have;
                grp.LastUpdate = now;
                return new TrackUpdate(grp, false, TrackSound.None, Note(grp));
            }
            if (isNew && !approx && Predecessor(ev, pos, now) is { } pred)
            {
                _active.Remove(key);
                t = pred;
                _alias[placeKey] = pred.Id;
                isNew = false;
                movedGroup = ev.Kind == ThreatKind.Missile;
                if (pred.Kind == ThreatKind.Target && ev.Kind == ThreatKind.Drone) pred.Kind = ThreatKind.Drone;
            }
            // «8 реактивних на Київщину» — а всі вони вже стоять точними мітками в області: ще одна
            // мітка «Київщина (обл.)» лише двоїть їх (2.11: один шахед над Києвом — 2–3 мітки).
            if (isNew && approx && ev.Kind is ThreatKind.Drone or ThreatKind.Target && ExactDronesIn(pos, now) >= Math.Max(1, ev.Count))
            {
                _alias.Remove(placeKey);
                return null;
            }
            // «Корюківський район» — район, а не точка: якщо в цьому районі вже летить точно поставлений дрон
            // («Корюківка»), це він, а не ще одна мітка (28.11 13:05: «пара реактивних на Корюківку р-н» ×2 поруч
            // із «Корюківка» — та сама пара двічі). Оновлюємо його, мітку не рухаємо.
            if (isNew && !approx && ev.Kind is ThreatKind.Drone or ThreatKind.Target && Regex.IsMatch(gp.name, @"(?:район|р-н)$")
                && OblastGeo.RaionAt(pos.lat, pos.lon) is { } rn)
            {
                var inRaion = _active.Values.Where(c => c.Kind is ThreatKind.Drone or ThreatKind.Target && c.Zone == "UA" && !c.Approx && !c.Launch && !c.Down
                        && c.Pos is { } cp && now - c.LastUpdate < TimeSpan.FromMinutes(10) && !Regex.IsMatch(c.LastPlace, @"(?:район|р-н)$")
                        && (OblastGeo.RaionAt(cp.lat, cp.lon) == rn || c.DrawPos(now) is { } dp && OblastGeo.RaionAt(dp.lat, dp.lon) == rn))
                    .OrderByDescending(c => c.LastUpdate).ToList();
                if (inRaion.Count > 0)
                {
                    _alias.Remove(placeKey);
                    var c0 = inRaion[0];
                    if (ev.Count > c0.Count && inRaion.Sum(c => Math.Max(1, c.Count)) < ev.Count) c0.Count = ev.Count;
                    c0.LastUpdate = now;
                    return new TrackUpdate(c0, false, TrackSound.None, Note(c0));
                }
            }
            // Балістика щойно впала тут: перепост чи звіт «прийшов / було 8» — не нова ракета (крім «новий пуск», «ще»).
            if (isNew && !approx && ev.Kind is ThreatKind.Ballistic or ThreatKind.Missile && BallJustLanded(pos, now)
                && !NewWave(pos, ev.Raw, ev.Source, now))
            {
                _alias.Remove(placeKey);
                return null;
            }
            // Одна балістична ракета — різні назви за хвилину («повз Глухів», «повз Есмань», «на Сумщину»), а не три
            // мітки (1.12 10:33: Глухів, Есмань і «Сумщина (обл.)» в центрі області). Свіжа балістика ≤40 км (для
            // «на область» — ≤150 км) і ≤3 хв, без «ще/нова/N ракет» — це вона; «на область» без неї — мітку не рухаємо.
            bool ballObl = approx || gp.name.EndsWith("(обл.)", StringComparison.Ordinal);
            if (isNew && ev.Kind == ThreatKind.Ballistic && !Slang.NewTarget(ev.Raw) && ev.Count <= 1
                && _active.Values.Where(c => c.Kind == ThreatKind.Ballistic && c.Zone == "UA" && !c.Launch && !c.Down && c.Pos is not null
                                            && now - c.LastUpdate <= TimeSpan.FromMinutes(3) && ThreatGeo.Km(c.Pos!.Value, pos) <= (ballObl ? 150 : 40))
                       .OrderBy(c => ThreatGeo.Km(c.Pos!.Value, pos)).FirstOrDefault() is { } sameBall)
            {
                _active.Remove(key);
                if (ballObl)
                {
                    _alias.Remove(placeKey);
                    sameBall.LastUpdate = now;
                    return new TrackUpdate(sameBall, false, TrackSound.None, Note(sameBall));
                }
                t = sameBall;
                _alias[placeKey] = sameBall.Id;
                isNew = false;
            }
            if (isNew) { t = new Threat { Id = key, Zone = "UA", Kind = ev.Kind, FirstSeen = now }; _active[key] = t; }
            // Ракети/балістика, які місцевий монітор («4 цілі») уже намалював у своїй зоні, — та сама група.
            if (!approx && ev.Kind is ThreatKind.Missile or ThreatKind.Ballistic)
                foreach (var z in _active.Where(a => a.Value.Zone != "UA" && a.Value.Kind is ThreatKind.Missile or ThreatKind.Ballistic
                                                     && (a.Value.Pos ?? ZoneCenter(a.Value.Zone)) is var zp && ThreatGeo.Km(zp, pos) <= 30).ToList())
                {
                    t!.Count = Math.Max(Math.Max(1, t.Count), z.Value.Count);
                    t.MyArea |= z.Value.MyArea;
                    _active.Remove(z.Key);
                }
            // Місцевий монітор уже намалював цей дрон: лишається одна мітка.
            if (!approx && ev.Kind is ThreatKind.Drone or ThreatKind.Target)
                foreach (var z in _active.Where(a => a.Value.Zone != "UA" && a.Value.Kind is ThreatKind.Drone or ThreatKind.Target
                                                     && a.Value.Pos is { } zp && ThreatGeo.Km(zp, pos) <= NearSameKm).ToList())
                {
                    t!.MyArea |= z.Value.MyArea;
                    _active.Remove(z.Key);
                }
            // Балістика з названою ціллю — коло «куди могла долетіти» з місця пуску вже зайве.
            if (isNew && ev.Kind == ThreatKind.Ballistic && !approx)
                foreach (var k in _active.Where(a => a.Value.Launch && a.Value.Kind == ThreatKind.Ballistic).Select(a => a.Key).ToList())
                    _active.Remove(k);
            // Нова справжня ціль-дрон — це, ймовірно, частина групи пуску, що летіла сюди: забираємо з групи.
            if (isNew && !approx && ev.Kind is ThreatKind.Drone or ThreatKind.Target)
                LaunchGroups.Absorb(pos, Math.Max(1, ev.Count), now);
            var prevPos = t!.Pos;
            var drawnBefore = isNew ? null : t.DrawPos(now); // до оновлення LastUpdate: де мітка саме зараз
            var prevSeen = t.LastUpdate;
            // Пост про місце ПОЗАДУ цілі, проти потоку («Вишеньки» вже після «Мишоловки») — канал
            // запізнився, а не ціль розвернулась: мітка не відскакує назад і не стає другою ціллю.
            // Розворот, названий у тексті, чи названий новий курс — справжні.
            if (!isNew && !approx && t.Kind is ThreatKind.Drone or ThreatKind.Target && !t.Orbit
                && (drawnBefore ?? prevPos) is { } here && ThreatGeo.Km(here, pos) is >= 3 and <= 35
                && now - t.LastUpdate < TimeSpan.FromMinutes(6) && ev.Toward is null && !TurnBack.IsMatch(ev.Raw)
                && Flows.Against(here, pos, IsJet(t.Ammo) || IsJet(ev.Extra)))
            {
                if (t.Approach is null) t.LastUpdate = now;
                t.Hits.Add(ev.City ?? gp.name); t.Posts++;
                return new TrackUpdate(t, false, TrackSound.None, Note(t));
            }
            // Прямо сказано «реактивний» — швидкість уточнюємо навіть для вже відомої цілі.
            // Тип засобу — лише з посту про той самий вид: «Вишгород» від каналу, що пише про ракети,
            // злився з балістикою й дописав їй «крилата» (17.11 05:38 — «Балістика (крилата)»).
            // Балістика, що злилася з «ракетою»: перша «ціль» узяла тип із контексту каналу («крилата»), а всі далі
            // пишуть «балістика» (10.12 20:25–20:30, Запоріжжя → Дніпро: «Ракета (крилата) ×5» замість балістики).
            if (!isNew && t!.Kind == ThreatKind.Missile && GuessedAmmo(t.Ammo))
            {
                if (ev.Kind == ThreatKind.Ballistic) t.BallVotes++;
                else if (ev.Kind == ThreatKind.Missile && CruiseWord.IsMatch(ev.Raw)) t.CruiseVotes++;
                if (t.BallVotes >= 2 && t.BallVotes > t.CruiseVotes * 2 && (t.Count <= 2 || t.BallVotes >= 6))
                { t.Kind = ThreatKind.Ballistic; t.Ammo = null; }
            }
            if (ev.Kind == ThreatKind.Ballistic && Regex.IsMatch(ev.Raw, @"балісти|баллист|балист|іскандер|искандер|кн-?23|циркон", RegexOptions.IgnoreCase)) t!.NamedBall = true;
            t!.Ammo = IsJet(ev.Extra) ? ev.Extra : t.Ammo ?? (ev.Kind == t.Kind ? FitAmmo(t.Kind, ev.Extra) : null);
            if (t.Kind == ThreatKind.Missile && MissileWord.IsMatch(ev.Raw)) t.MissileNamed = true;
            t.Oblast = ev.Oblast ?? t.Oblast;
            t.Recon = ((ev.Extra ?? "") + " " + ev.Raw).ToLowerInvariant().Contains("розвід");
            // Новий пост про ціль, яку вважали збитою, — отже, вона ще летить.
            var altNow = ev.Alt ?? Altitude.Parse(ev.Raw);
            if (t.Down && altNow is not { Down: true })
            {
                t.Down = false; t.AltNote = null;
                if (t.Stage == TrackStage.Passed) t.Stage = TrackStage.Approaching;
            }
            UpdateOrbit(t, ev.Raw, !isNew && prevPos is { } sp && ThreatGeo.Km(sp, pos) <= 3, now, approx);
            t.LastUpdate = now;
            if (_lastRaw.Count > 2000) _lastRaw.Clear();
            _lastRaw[t.Id] = ev.Raw;
            t.Hits.Add(ev.City ?? gp.name); t.Posts++;
            // Група ракет, що переїхала: «на Чорноморськ» без числа не зменшує «7х» групи.
            t.Count = movedGroup ? Math.Max(t.Count, Math.Max(1, ev.Count)) : ev.Count > 0 ? ev.Count : 1;
            t.PrevDistKm = t.DistKm;
            t.Pos = pos; t.LastPlace = place;
            t.DistKm = ThreatGeo.Km(pos, _home);
            t.Dir = ThreatGeo.Compass(ThreatGeo.Bearing(_home, pos));
            t.EtaMin = ThreatGeo.EtaMin(pos, _home, t.Kind, t.Ammo);
            if (t.Trail.Count == 0 || t.Trail[^1].place != gp.name) t.Trail.Add((gp.name, t.DistKm, now));
            // «на Харків» — ще летить: продовжуємо з того місця, де мітка зараз (повторний пост не
            // відкидає її назад); нова ціль — за ~10 хв польоту від міста з боку пуску / фронту.
            t.Approach = null; t.Glide = false;
            // 🚀 Нова крилата ракета / бандероль з'являється не посеред країни, а там, звідки прилетіла:
            // найближча точка з ворожого боку (кордон рф, окупована територія, море) трохи далі за межу,
            // і летить звідти до названого місця. РСЗВ — як і раніше, від лінії фронту.
            // «Крилата ракета повз Корсунь-Шевченківський» (11.12 11:16 @kpszsu) — її бачать там: мітка не «прилітає»
            // від групи, що 9 хв тому була біля Золотоноші (чи від кордону за 300 км), а стоїть, де названо.
            if (isNew && !approx && t.Kind == ThreatKind.Missile && !Rszv(t, ev) && !ThreatParser.PassingAt(ev.Raw, ev.City ?? gp.name)
                && (LaunchSites.Resolve(ev.From) is { } mf ? (mf.lat, mf.lon) : GroupStart(t, pos, now) ?? EnemyEdge(pos)) is { } mStart
                && ThreatGeo.Km(mStart, pos) >= 3)
                t.Approach = mStart;
            else if (!approx && (ev.Kind is ThreatKind.Drone or ThreatKind.Missile or ThreatKind.Target || fastMerged)
                && (ThreatParser.HeadingTo(ev.Raw, ev.City ?? gp.name) || fastMerged && drawnBefore is not null))
            {
                // Ракета вже летить (мітка від кордону) — наступний пост не підсуває її за 60 км до цілі.
                // Одиночна швидкісна летить від того місця, де її видно, до щойно названого (не стрибає).
                double cap = drawnBefore is not null && (t.Kind == ThreatKind.Missile && !Rszv(t, ev) || fastMerged) ? 600 : MaxApproachKm(t.Kind);
                var start = NotFarther(drawnBefore ?? ApproachStart(ev, t, pos), pos, cap);
                if (ThreatGeo.Km(start, pos) >= 3) t.Approach = start;
            }
            // Дрон уже на карті, а канал назвав нове місце: мітка не телепортується (у Києві канали
            // називають райони вперемішку — мітка стрибала туди-сюди на 5–10 км), а летить туди з
            // реальною швидкістю від того місця, де її видно.
            else if (!approx && !isNew && ev.Kind is ThreatKind.Drone or ThreatKind.Target && !t.Orbit
                     && drawnBefore is { } db && ThreatGeo.Km(db, pos) is >= 3 and <= 40)
            { t.Approach = db; t.Glide = true; }
            AddTrack(t, t.Approach ?? pos);
            if (prevPos is { } pp && ThreatGeo.Km(pp, pos) > 2)
            {
                t.Heading = ThreatGeo.Bearing(pp, pos); // реальний рух між двома точками
                t.HeadingKnown = true;
                if (!approx) FlowSink?.Invoke(t, pp, pos, (now - prevSeen).TotalMinutes, false);
            }
            // Названо, звідки летить: напрямок підльоту до міста (для навчання потоків).
            if (FlowSink is not null && !approx && OriginOf(ev, ev.City ?? gp.name, pos) is { } origin && ThreatGeo.Km(origin, pos) is >= 15 and <= 500)
                FlowSink(t, origin, pos, -1, true);
            else if (!t.HeadingKnown)
                t.Heading = ThreatGeo.Bearing(pos, ThreatGeo.UACenter); // лише для стрілки, не для руху
            ApplyCourse(t, ev, pos, isNew, now);
            if (t.Orbit) { t.Approach = null; t.CourseTo = null; }
            if (t.Approach is { } ap)
            {
                t.Heading = ThreatGeo.Bearing(ap, pos);
                t.HeadingKnown = true;
            }
            // Курс, названий у пості («курсом на Полтаву»), — справжній напрямок.
            if (ev.Toward is { } tw && (ThreatGeo.Resolve(tw) ?? PlaceFinder.Find(tw, Array.Empty<string>())) is { } dest
                && ThreatGeo.Km(pos, (dest.lat, dest.lon)) > 5)
            {
                t.Heading = ThreatGeo.Bearing(pos, (dest.lat, dest.lon));
                t.HeadingKnown = true;
                t.CourseTo = (dest.name, dest.lat, dest.lon);
                t.Orbit = false;
                if (!approx) FlowSink?.Invoke(t, pos, (dest.lat, dest.lon), 0, true);
            }
            ApplyAltitude(t, ev.Alt ?? Altitude.Parse(ev.Raw), now);
            var prev = t.Stage; t.Stage = Classify(t);
            return new TrackUpdate(t, t.Stage != prev || isNew, TrackSound.None, Note(t));
        }
    }

    // Кружляє: так написано («кружляє», «над містом»), або ціль уже в цьому місці й про неї знову
    // пишуть за ≥2 хв — отже, нікуди не полетіла. Нове місце без цих слів — знову в русі.
    static void UpdateOrbit(Threat t, string raw, bool samePlace, DateTime now, bool approx)
    {
        if (t.Kind is not (ThreatKind.Drone or ThreatKind.Target or ThreatKind.Fpv) || approx) { t.Orbit = false; return; }
        bool heading = Regex.IsMatch(raw, @"курс|далі|на\s+\p{Lu}|→", RegexOptions.None);
        t.Orbit = Slang.Circling(raw)
                  || (Slang.OverPlace(raw) && !heading)
                  || (samePlace && !heading && (t.Orbit || now - t.LastUpdate >= TimeSpan.FromMinutes(2)));
    }

    /// «Мінус» від каналу: нижчаємо ×N найближчої цілі (того ж типу, якщо є), або знімаємо її.
    public Threat? MarkShot((double lat, double lon) at, ThreatKind kind, int count, DateTime now, string? channel = null, bool lost = false)
    {
        lock (_gate)
        {
            // Ціль «на Ізюм» може бути ще далеко від міста: міряємо і до мітки, і до міста.
            static double Off(Threat t, (double lat, double lon) at, DateTime now) =>
                Math.Min(ThreatGeo.Km(t.DrawPos(now)!.Value, at), ThreatGeo.Km(t.Pos!.Value, at));
            // Той самий «мінус» пишуть кілька каналів: не знімаємо через нього ще й сусідню ціль.
            // Другий «мінус» того самого каналу — це вже друга збита ціль.
            var just = _active.Values.FirstOrDefault(t => t.DownAt != default && now - t.DownAt < TimeSpan.FromSeconds(90)
                                                          && t.DownBy != channel && t.Pos is not null && t.DrawPos(now) is not null && Off(t, at, now) <= 15);
            if (just is not null) return just;
            // Одиночна швидкісна ціль («Зникла», «Ракета не фіксується», «припинила існування… був циркон»): вона одна
            // на сотні км, а місце каналу — де він писав востаннє (6.12: мінус пішов реактивному шахеду біля Десни).
            bool rocket = kind is ThreatKind.Missile or ThreatKind.Ballistic && Deep(at) && !Wave(now);
            if (rocket && _active.Values.FirstOrDefault(t => LoneKind(t) && t.Zone == "UA" && t.Down && now - t.DownAt < TimeSpan.FromSeconds(90)
                                                            && t.Pos is not null && Off(t, at, now) <= LoneFastKm) is { } justFast)
                return justFast;
            if (rocket && LoneFast(at, now, anyDir: true) is { } fast && !_active.Values.Any(t => t.Kind == kind && t != fast && t.Zone == "UA" && !t.Down && !t.Launch
                                                                                    && t.Pos is not null && t.DrawPos(now) is not null && Off(t, at, now) <= 60))
            {
                fast.DownAt = now; fast.DownBy = channel;
                fast.Down = true; fast.AltNote = lost ? "зникла з радарів" : "збито"; fast.AltAt = now;
                fast.Stage = TrackStage.Passed;
                fast.LastUpdate = now;
                _fastGone.Add((fast.DrawPos(now) ?? fast.Pos!.Value, now));
                return fast;
            }
            var near = _active.Values
                .Where(t => t.Kind is ThreatKind.Drone or ThreatKind.Target or ThreatKind.Missile or ThreatKind.Fpv
                            && !t.Launch && !t.Down && t.Pos is not null && t.DrawPos(now) is not null && Off(t, at, now) <= 60)
                .OrderBy(t => t.Kind == kind || kind == ThreatKind.Target ? 0 : 1)
                .ThenBy(t => Off(t, at, now))
                .FirstOrDefault();
            if (near is null) return null;
            near.DownAt = now; near.DownBy = channel;
            if (near.Amount > count) { near.Count = near.Amount - count; near.Trim = 0; return near; }
            near.Down = true; near.AltNote = lost ? "зникла з радарів" : "збито"; near.AltAt = now;
            if (LoneKind(near) && near.Zone == "UA" && !Wave(now)) _fastGone.Add((near.DrawPos(now) ?? near.Pos!.Value, now));
            near.Orbit = false;
            near.Stage = TrackStage.Passed;
            near.LastUpdate = now; // ще 90 с видно, що збита, і знімаємо
            return near;
        }
    }

    /// «Кружляє» без місця: про найближчу до останнього місця каналу ціль.
    public Threat? MarkCircling((double lat, double lon) at, ThreatKind kind, DateTime now)
    {
        lock (_gate)
        {
            var near = _active.Values
                .Where(t => t.Kind is ThreatKind.Drone or ThreatKind.Target or ThreatKind.Fpv
                            && !t.Launch && !t.Down && !t.Approx && t.Pos is { } p && ThreatGeo.Km(p, at) <= 40)
                .OrderBy(t => t.Kind == kind ? 0 : 1).ThenBy(t => ThreatGeo.Km(t.Pos!.Value, at)).FirstOrDefault();
            if (near is null) return null;
            near.Orbit = true; near.Approach = null; near.CourseTo = null; near.LastUpdate = now;
            return near;
        }
    }

    /// «Мінус» на міському каналі: ціль цієї зони, про яку писали останньою (місця в пості нема).
    public Threat? MarkShotZone(string zone, int count, DateTime now)
    {
        Threat? latest;
        lock (_gate)
            latest = _active.Values.Where(t => t.Zone == zone && !t.Down && !t.Launch && t.Pos is not null
                                               && t.Kind is ThreatKind.Drone or ThreatKind.Target or ThreatKind.Missile or ThreatKind.Fpv)
                .OrderByDescending(t => t.LastUpdate).FirstOrDefault();
        return latest is null ? null : MarkShot(latest.Pos!.Value, latest.Kind, count, now);
    }

    // Звідки летить нова ціль «на X»: з названого місця пуску, інакше з боку найближчого фронту /
    // кордону. Канали називають найближче місце на шляху, тому мітка не далі ~30 км від нього —
    // і для реактивного теж: з 60 км він «летів» би до міста після того, як уже пролетів далі.
    static (double lat, double lon) ApproachStart(ThreatEvent ev, Threat t, (double lat, double lon) dest)
    {
        // Дрон приходить туди, звідки йде потік (не завжди з боку фронту: на Київ — з Чернігівщини,
        // на Білу Церкву — з-за Києва), і «на X» пишуть, коли він уже близько.
        bool jet = IsJet(t.Ammo) || IsJet(ev.Extra);
        if (LaunchSites.Resolve(ev.From) is null && t.Kind is ThreatKind.Drone or ThreatKind.Target && Flows.Dir(dest, jet) is { } d)
        {
            double r = (d + 180) * Math.PI / 180, km = jet ? 15 : 20;
            return (dest.lat + km * Math.Cos(r) / 111, dest.lon + km * Math.Sin(r) / (111 * Math.Cos(dest.lat * Math.PI / 180)));
        }
        var from = LaunchSites.Resolve(ev.From) is { } f ? (f.lat, f.lon) : LaunchSites.NearestFront(dest);
        return NotFarther(from, dest, MaxApproachKm(t.Kind));
    }

    static readonly Regex MissileWord = new(@"ракет|крилат|крылат|(?<![\p{L}])кр(?![\p{L}])(?!\s*\.\s*р[іи]г)|бандерол|калібр|калибр|(?<![\p{L}])[хx][-\s]?\d{2,3}|іскандер|искандер|циркон|онікс|оникс|кинджал|кинжал", RegexOptions.IgnoreCase);

    /// Крилата ракета / бандероль, про яку канали мають написати одразу (не РСЗВ, свіжа, ще летить).
    public static bool MissileAlertable(Threat t, DateTime now) =>
        t.Kind == ThreatKind.Missile && t.MissileNamed && !t.Down && !t.Launch && t.Pos is not null
        && !(t.Ammo ?? "").StartsWith("РСЗВ", StringComparison.OrdinalIgnoreCase)
        && now - t.FirstSeen < TimeSpan.FromMinutes(15) && now - t.LastUpdate < TimeSpan.FromMinutes(5);

    // Крилаті летять групою: «4-5 ракет в бік Білої Церкви» (5.12 08:23), коли група Х-101 уже над Черкащиною, —
    // це та сама група, а не нові ракети з-за брянського кордону (мітка летіла 298 км з півночі; «Ціль на Київ» —
    // теж). Нова ракета без «звідки» стартує з найближчої ракети, що вже летить (≤ 250 км, ближче за кордон).
    static readonly Regex Hyper = new(@"циркон|кинджал|х-?22|х-?32|онікс|х-?47|балісти|іскандер|кн-?23", RegexOptions.IgnoreCase);
    public static bool IsHyper(string? ammo) => ammo is { Length: > 0 } && Hyper.IsMatch(ammo);
    (double lat, double lon)? GroupStart(Threat t, (double lat, double lon) pos, DateTime now)
    {
        if (Hyper.IsMatch(t.Ammo ?? "")) return null;
        (double lat, double lon)? best = null; double bestKm = 250;
        foreach (var o in _active.Values)
        {
            if (ReferenceEquals(o, t) || o.Kind != ThreatKind.Missile || o.Launch || now - o.LastUpdate > TimeSpan.FromMinutes(12)
                || (o.Ammo ?? "").StartsWith("РСЗВ", StringComparison.OrdinalIgnoreCase) || Hyper.IsMatch(o.Ammo ?? "")
                || o.DrawPos(now) is not { } op) continue;
            var km = ThreatGeo.Km(op, pos);
            if (km < bestKm) { bestKm = km; best = op; } // ≤ 3 км — та сама група вже там: мітка без «прильоту з кордону»
        }
        if (best is null) return null;
        // Кордон ближче, ніж група, — ракета, найпевніше, нова (з-за кордону).
        return EnemyEdge(pos) is { } edge && ThreatGeo.Km(edge, pos) < bestKm ? null : best;
    }

    static bool Rszv(Threat t, ThreatEvent ev) =>
        (t.Ammo ?? ev.Extra ?? "").StartsWith("РСЗВ", StringComparison.OrdinalIgnoreCase);

    /// Ворожий бік: окупована територія, рф за північним / східним кордоном, Чорне й Азовське море.
    /// Білорусь, Молдова й західні сусіди — ні (звідти ракети не летять).
    static bool EnemySide((double lat, double lon) p)
    {
        if (OblastGeo.Occupied(p.lat, p.lon)) return true;
        if (OblastGeo.InUkraine(p.lat, p.lon)) return false;
        return (p.lat >= 50.0 && p.lon >= 31.8) || p.lon >= 36.0 || (p.lat <= 46.6 && p.lon >= 30.3);
    }

    static readonly Dictionary<(int, int), (double lat, double lon)?> EdgeCache = new();

    /// Найближча до [pos] точка з ворожого боку + 15 км далі тим самим променем. null — не знайшли (≤ 600 км).
    public static (double lat, double lon)? EnemyEdge((double lat, double lon) pos) => EdgeOf(pos, EnemySide, 0);

    /// Море (Чорне / Азовське) — для «з моря».
    static bool Sea((double lat, double lon) p) => !OblastGeo.InUkraine(p.lat, p.lon) && p.lat <= 46.6 && p.lon >= 30.3;
    public static (double lat, double lon)? SeaEdge((double lat, double lon) pos) => EdgeOf(pos, Sea, 1);

    static (double lat, double lon)? EdgeOf((double lat, double lon) pos, Func<(double lat, double lon), bool> EnemySide, int kind)
    {
        var key = ((int)Math.Round(pos.lat * 20) * 2 + kind, (int)Math.Round(pos.lon * 20)); // ~5 км
        lock (EdgeCache) if (EdgeCache.TryGetValue(key, out var hit)) return hit;
        (double lat, double lon)? best = null; double bestKm = double.MaxValue, bestBrg = 0;
        for (int b = 0; b < 360; b += 4)
            for (double km = 4; km <= Math.Min(600, bestKm); km += 4)
            {
                var p = ThreatGeo.Move(pos, b, km);
                // Лиман / затока в спрощеному контурі — не «море»: і точка на 10 км далі має бути ворожою.
                if (!EnemySide(p) || !EnemySide(ThreatGeo.Move(pos, b, km + 10))) continue;
                if (km < bestKm) { bestKm = km; best = p; bestBrg = b; }
                break;
            }
        (double lat, double lon)? res = best is null ? null : ThreatGeo.Move(pos, bestBrg, bestKm + 15);
        lock (EdgeCache) { if (EdgeCache.Count > 5000) EdgeCache.Clear(); EdgeCache[key] = res; }
        return res;
    }

    static double MaxApproachKm(ThreatKind kind) => kind == ThreatKind.Missile ? 60 : 30;

    // Точка [from], але не далі [km] від [dest].
    static (double lat, double lon) NotFarther((double lat, double lon) from, (double lat, double lon) dest, double km)
    {
        double dist = ThreatGeo.Km(from, dest);
        if (dist <= km) return from;
        double k = km / dist;
        return (dest.lat + (from.lat - dest.lat) * k, dest.lon + (from.lon - dest.lon) * k);
    }

    // Два місця ближче цього — імовірно той самий дрон, про який різні канали пишуть по-різному.
    const double NearSameKm = 25;
    static readonly (double lat, double lon)[] BigCities = { (50.45, 30.52), (49.99, 36.23), (48.46, 35.04), (46.48, 30.73) };

    // Рядок згадує місце (за початком слова — назва відмінюється): «в бік Броварів» → Бровари.
    static bool Mentions(string raw, string place)
    {
        var stem = place.Split(' ')[0];
        stem = stem[..Math.Min(stem.Length, Math.Max(4, stem.Length - 2))];
        return stem.Length >= 3 && Regex.IsMatch(raw, @"(?<!\p{L})" + Regex.Escape(stem), RegexOptions.IgnoreCase);
    }

    // Область як напрямок: «на Київщину», «на північ Київщини», «в бік Миколаївщини», «в сторону Харьковщины».
    // «на Київщині» / «на півночі Київщини» — це ДЕ (місцевий відмінок), не підходить.
    static readonly Regex IntoOblast = new(
        @"(?:\bна|\bв\s+бік|\bу\s+бік|\bв\s+напрямку|\bу\s+напрямку|\bв\s+сторону|\bв\s+направлении|\bнаправлением\s+на|\bнапрямок\s+на)\s+"
        + @"(?:(?<side>північ|південь|схід|захід|север|юг|восток|запад)\s+)?"
        + @"(?<o>\p{Lu}[\p{L}'’ʼ-]*?(?:щин|ччин|тчин)[уиы]|Волинь|Волыни|Буковин[уиы])(?![\p{L}])", RegexOptions.IgnoreCase);
    // Звідки: «з Чернігівщини», «зі Сумщини», «с Харьковщины», «з т.о. Криму».
    static readonly Regex FromOblast = new(
        @"(?:\bз|\bзі|\bіз|\bс|\bсо|\bиз)\s+(?:т\.?\s?о\.?\s*)?(?<o>\p{Lu}[\p{L}'’ʼ-]*?(?:щин|ччин|тчин)[иы]|Криму|Крыма|Волині|Волыни|Буковини)(?![\p{L}])", RegexOptions.IgnoreCase);

    static readonly Regex FromSea = new(@"(?:\bз|\bіз|\bзі|\bс|\bсо|\bиз)\s+(?:(?:Чорного|Черного|Азовського|Азовского)\s+)?мор[яе]|\bз\s+акваторі|\bс\s+акватори", RegexOptions.IgnoreCase);

    /// Перша точка всередині області [en] на шляху з [from] до [to] (+[deeper] км углиб) — де ціль перетне межу.
    static (double lat, double lon) EntryInto((double lat, double lon) from, (double lat, double lon) to, string en, double deeper)
    {
        double total = ThreatGeo.Km(from, to);
        double brg = ThreatGeo.Bearing(from, to);
        for (double d = 0; d <= total; d += 2)
        {
            var p = ThreatGeo.Move(from, brg, d);
            if (OblastGeo.PolyName(p.lat, p.lon) == en) return ThreatGeo.Move(from, brg, Math.Min(total, d + deeper));
        }
        return to;
    }

    /// Ціль летить в іншу область: беремо ту, що вже летить у сусідній (або названій «з X») області в той бік,
    /// і ведемо її через межу. Нема такої, але названо «з X» — нова мітка біля межі X, курсом туди.
    /// null — не знаємо, звідки (тоді як раніше: приблизна мітка області).
    TrackUpdate? CrossInto(ThreatEvent ev, string destEn, string destWord, DateTime now, string side = "")
    {
        // «на південь Миколаївщини» — у ту частину області (рос. «на юг» → «півд»).
        var sd = side.ToLowerInvariant() switch { "север" => "півн", "юг" => "півд", "восток" => "сх", "запад" => "зах", var x => x };
        var dest = OblastGeo.PartPointEn(destEn, sd.Length > 0 ? sd : null);
        if (dest is not { } dpt) return null;
        string? fromEn = FromOblast.Match(ev.Raw) is { Success: true } fm ? OblastGeo.OblastWordEn(fm.Groups["o"].Value) : null;
        if (fromEn == destEn) fromEn = null;
        // «з моря» — ціль іде з моря, а не з сусідньої області: чужого шахеда не беремо (28.11 04:34
        // «на південь Миколаївщини з моря» потягнуло дрон, що висів на Черкащині).
        bool fromSea = FromSea.IsMatch(ev.Raw);
        bool jet = IsJet(ev.Extra), plain = Slang.PlainDrone(ev.Raw), fresh = Slang.NewTarget(ev.Raw);
        Threat? best = null; double bestScore = double.MaxValue;
        if (!fresh && !fromSea)
            foreach (var c in _active.Values)
            {
                bool sameKind = ev.Kind == ThreatKind.Missile ? c.Kind == ThreatKind.Missile : c.Kind is ThreatKind.Drone or ThreatKind.Target;
                if (!sameKind || c.Zone != "UA" || c.Launch || c.Approx || c.Down || c.Pos is not { } cp || Rszv(c)) continue;
                if (c.Stage is TrackStage.Impact or TrackStage.Passed) continue;
                var age = now - c.LastUpdate;
                if (age > TimeSpan.FromMinutes(15) || age < TimeSpan.Zero) continue;
                if (jet && c.Ammo is not null && !IsJet(c.Ammo)) continue;
                if (plain && IsJet(c.Ammo)) continue;
                if (ev.Kind == ThreatKind.Missile && IsHyper(c.Ammo) != IsHyper(ev.Extra)) continue; // крилаті «на Черкащину» — не «Циркон»
                var here = c.DrawPos(now) ?? cp;
                var poly = OblastGeo.PolyName(here.lat, here.lon);
                // Той самий пост уже поставив ціль точно («в бік Запоріжжя, потім можливо на Дніпропетровщину»,
                // «Повз Солоне на Дніпропетровщину») — область лише про подальший курс: нічого не рухаємо.
                if (age < TimeSpan.FromSeconds(2) && !InOblast(poly, destEn) && ThreatGeo.Km(here, dpt) <= 260)
                    return new TrackUpdate(c, false, TrackSound.None, Note(c));
                // Київ — окремий полігон, але «далі на Київщину» про дрон над Києвом — це вже там (28.11 16:51
                // @Northern_Sich_ukr «всі 3 … далі на Київщину»: дрон з Виноградаря відскочив на межу області ×3).
                if (InOblast(poly, destEn)) continue;               // вже там — це не «перелітає»
                if (fromEn is not null && poly != fromEn) continue; // названо, звідки
                double km = ThreatGeo.Km(here, dpt);
                if (km > 260) continue;
                // Відомий курс у протилежний бік — не та ціль.
                if (c.HeadingKnown && c.Heading is { } h
                    && Math.Abs(((ThreatGeo.Bearing(here, dpt) - h) % 360 + 540) % 360 - 180) > 100) continue;
                double score = km + age.TotalMinutes * 4;
                if (score < bestScore) { bestScore = score; best = c; }
            }
        var word = Regex.Replace(destWord, "[иы]$", "у");
        word = char.ToUpper(word[0]) + word[1..];
        Threat t;
        (double lat, double lon) start;
        bool isNew = best is null;
        if (best is { } b)
        {
            t = b;
            start = b.DrawPos(now) ?? b.Pos!.Value;
        }
        else
        {
            string key;
            if (fromSea && SeaEdge(dpt) is { } sea)
            {
                key = $"UA:Море→{OblastGeo.Short(destEn)}:{ev.Kind}";
                start = sea;
            }
            else
            {
                if (fromEn is null || OblastGeo.PartPointEn(fromEn, null) is not { } fpt) return null;
                key = $"UA:{OblastGeo.Short(fromEn)}→{OblastGeo.Short(destEn)}:{ev.Kind}";
                var inEdge = EntryInto(fpt, dpt, destEn, 0);
                start = ThreatGeo.Move(inEdge, ThreatGeo.Bearing(dpt, fpt), 20); // ~20 км до межі
            }
            if (_active.TryGetValue(key, out var same) && now - same.LastUpdate < TimeSpan.FromMinutes(10)) { t = same; isNew = false; start = same.DrawPos(now) ?? start; }
            else { t = new Threat { Id = key, Zone = "UA", Kind = ev.Kind, FirstSeen = now }; _active[key] = t; }
            t.Ammo = IsJet(ev.Extra) ? ev.Extra : t.Ammo ?? FitAmmo(t.Kind, ev.Extra);
        }
        var entry = EntryInto(start, dpt, destEn, 8);
        if (best is not null && IsJet(ev.Extra)) t.Ammo = ev.Extra;
        if (t.Kind == ThreatKind.Target && ev.Kind == ThreatKind.Drone) t.Kind = ThreatKind.Drone;
        t.Down = false;
        t.Orbit = false;
        t.Approach = ThreatGeo.Km(start, entry) >= 3 ? start : null;
        t.Glide = false;
        t.Pos = entry;
        t.LastPlace = word;
        t.LastUpdate = now;
        t.Hits.Add(word);
        if (ev.Count > 0) t.Count = Math.Max(isNew ? 0 : t.Count, ev.Count); else if (isNew) t.Count = 1;
        t.Heading = ThreatGeo.Bearing(start, entry);
        t.HeadingKnown = true;
        t.CourseTo = (OblastGeo.Short(destEn), dpt.lat, dpt.lon);
        t.PrevDistKm = t.DistKm;
        t.DistKm = ThreatGeo.Km(entry, _home);
        t.Dir = ThreatGeo.Compass(ThreatGeo.Bearing(_home, entry));
        t.EtaMin = ThreatGeo.EtaMin(entry, _home, t.Kind, t.Ammo);
        AddTrack(t, start);
        var prev = t.Stage; t.Stage = Classify(t);
        return new TrackUpdate(t, isNew || t.Stage != prev, TrackSound.None, Note(t));
    }

    static bool IsJet(string? ammo) => ammo?.Contains("реакт", StringComparison.OrdinalIgnoreCase) == true;

    // «Розвертається на Обухів», «повернув назад» — справжній розворот, а не запізнілий пост.
    // «5 на Кагарлик з Черкащини, 3 на Згурівку з Чернігівщини», «повз Козелець на Київщину»:
    // звідки летить саме ЦЕЙ дрон — лише з тієї частини рядка, де назване його місто.
    static readonly Regex OriginRe = new(@"(?:^|[\s(])(?:з|із|зі|від|повз|через)\s+((?-i:[А-ЯІЇЄҐ])[\w'ʼ’-]+(?:\s+(?-i:[А-ЯІЇЄҐ])[\w'ʼ’-]+)?)", RegexOptions.IgnoreCase);
    static (double lat, double lon)? OriginOf(ThreatEvent ev, string city, (double lat, double lon) pos)
    {
        var stem = city[..Math.Min(4, city.Length)];
        foreach (var clause in Regex.Split(ev.Raw, @"[,;\n]|\s[-–—]\s"))
        {
            if (clause.IndexOf(stem, StringComparison.OrdinalIgnoreCase) < 0) continue;
            foreach (Match m in OriginRe.Matches(clause))
            {
                var name = m.Groups[1].Value;
                if (name.StartsWith(stem, StringComparison.OrdinalIgnoreCase)) continue;
                if ((LaunchSites.Resolve(name) ?? ThreatGeo.Resolve(name)) is not { } o) continue;
                // «з Одещини» про Ізмаїл — та сама область: це центр області, а не напрямок.
                if (Regex.IsMatch(name, @"щини|ччини|чини$", RegexOptions.IgnoreCase) && OblastGeo.Region(o.lat, o.lon) == OblastGeo.Region(pos.lat, pos.lon)) return null;
                return (o.lat, o.lon);
            }
            return null;
        }
        return null;
    }

    static readonly Regex TurnBack = new(@"розверт|розворот|разворот|разверн|поверну|поверта|поворачива|назад|поверн\w*\s+на", RegexOptions.IgnoreCase);
    static readonly Regex PlusEcho = new(@"^\W*\+\s*\d", RegexOptions.IgnoreCase);

    // Траєкторія: «з X на Y» дає курс; балістика й КАБ летять від точки пуску/скиду до
    // цілі з реальною швидкістю засобу (застосунок рухає маркер уздовж From→To).
    static void ApplyCourse(Threat t, ThreatEvent ev, (double lat, double lon) pos, bool isNew, DateTime now)
    {
        if (LaunchSites.Resolve(ev.From) is { } f && ThreatGeo.Km((f.lat, f.lon), pos) > 3)
        {
            t.From = (f.lat, f.lon); t.FromName = f.name; t.FromGuess = false;
        }
        if (t.Kind is ThreatKind.Ballistic or ThreatKind.Kab)
        {
            t.To = pos;
            if (t.From is null)
            {
                if (t.Kind == ThreatKind.Ballistic)
                {
                    var o = LaunchSites.BallisticOrigin(pos);
                    t.From = (o.lat, o.lon); t.FromName = o.name;
                }
                else { t.From = LaunchSites.KabRelease(pos); t.FromName = "скид КАБ"; }
                t.FromGuess = true;
            }
            // Коли канал пише «балістика на Київ», ракета вже на спуску: моніторів чути за
            // ~1 хв до удару. Тож політ «стартував» раніше — на ~80 % шляху (КАБ — ~50 %).
            // Інакше мітка вилітала з Брянська в момент поста й «летіла» ще після вибухів.
            // Нові пости про ту саму балістику («Ще балістика на Київ», «×6 на Київ») — вона ще на спуску: мітка
            // знову за ~1 хв до цілі, а не «долетіла» й зникла посеред залпу (10.12 20:04: зникла за 75 с, а пости
            // йшли ще 3 хв — на карті застосунку балістики «не було»). Мітка, що стала балістикою з «ракети», — так само.
            if (isNew || t.LaunchAt == default || t.FlightMin is { } fl && now - t.LaunchAt > TimeSpan.FromMinutes(fl))
                t.LaunchAt = t.FlightMin is { } fm0
                    ? now - TimeSpan.FromMinutes(fm0 * (t.Kind == ThreatKind.Ballistic ? 0.8 : 0.5))
                    : now;
        }
        // Відомо, звідки летить, а траєкторії з місць ще нема — курс від From до цілі.
        if (t.From is { } fr && t.Trail.Count < 2)
        {
            t.Heading = ThreatGeo.Bearing(fr, pos);
            t.HeadingKnown |= !t.FromGuess; // «з X на Y» у тексті — справжній курс
        }
    }

    // Попередник для нового міста: та сама ціль, що пролетіла далі. Того ж типу, точна
    // (не «центр області»), востаннє бачена 40 с … 12 хв тому (не з цього ж поста —
    // інакше «Мерефа, Зміїв» в одному пості злиплись би), і реально могла долетіти:
    // відстань ≤ швидкість × час × 1.5 + 35 км (точки — центри міст, пости запізнюються). Якщо курс уже відомий — не розвертаємо
    // ціль назад (> 110°). Обираємо найближчу.
    Threat? OtherRocket(ThreatEvent ev, (double lat, double lon) pos, DateTime now)
    {
        var other = ev.Kind == ThreatKind.Missile ? ThreatKind.Ballistic : ThreatKind.Missile;
        bool rszv = (ev.Extra ?? "").StartsWith("РСЗВ", StringComparison.OrdinalIgnoreCase);
        return _active.Values
            .Where(c => c.Kind == other && c.Zone == "UA" && !c.Launch && !c.Down && c.Pos is not null
                        && rszv == (c.Ammo ?? "").StartsWith("РСЗВ", StringComparison.OrdinalIgnoreCase)
                        && now - c.LastUpdate <= TimeSpan.FromMinutes(4) && ThreatGeo.Km(c.Pos!.Value, pos) <= 12)
            .OrderBy(c => ThreatGeo.Km(c.Pos!.Value, pos)).FirstOrDefault();
    }

    // ── Одна швидкісна ціль ───────────────────────────────────────────────────
    // 6.12 14:53: один «Циркон» з Курщини (Шалигине → Конотоп → Ічня, «курсом на Київ», зник біля Ічні) канали
    // назвали «ракета», «КАБ», «швидкісна», «балістика», «Циркон», «крилата» — на карті стало ~8 міток чотирьох
    // типів, «зникла» знімало лише одну, а «Ракета → Київ», «Циркон → Ніжин» і «КАБ → Ічня» летіли далі ще хвилини.
    // Поки в небі немає групи крилатих, одиночна ракета / балістика / «КАБ» далеко від кордону за кількасот км —
    // це та сама ціль: одна мітка, тип — найточніший названий («Циркон» перемагає «ракету»).
    const double LoneFastKm = 250;
    static readonly Regex AnotherRocket = new(@"пуск|(?<!\p{L})ще(?!\p{L})(?!\s+(?:летить|в\s+повітрі|триває|актуальн))|повторн|друг[аеуі]|нов[аеуіо]\p{L}*\s+(?:ракет|ціл|балісти|швидкісн)|\+\s*\d", RegexOptions.IgnoreCase);
    static readonly Regex CruiseNamed = new(@"х-?101|х-?555|х-?55|х-?59|х-?69|калібр|калибр|бандерол", RegexOptions.IgnoreCase);
    static readonly Regex FastWord = new(@"швидкісн|скоростн|ракет|балісти|баллист|циркон|кинджал|кинжал|іскандер|искандер", RegexOptions.IgnoreCase);

    static bool LoneKind(Threat c) =>
        c.Kind == ThreatKind.Ballistic && c.Count <= 1
        || c.Kind == ThreatKind.Missile && c.Count <= 1 && !(c.Ammo ?? "").StartsWith("РСЗВ", StringComparison.OrdinalIgnoreCase) && !CruiseNamed.IsMatch(c.Ammo ?? "");

    // Біля фронту й кордону (Харків, Суми, Запоріжжя, Чугуїв — до 60 км) одиночні ракети С-300 / Іскандер / РСЗВ летять
    // одна за одною в різні села — там їх не зливаємо: «Циркон» через пів країни — це про глибину.
    static double EdgeKm((double lat, double lon) p) => EnemyEdge(p) is { } e ? ThreatGeo.Km(e, p) - 15 : 999;
    static bool Deep((double lat, double lon) p) => EdgeKm(p) >= 60;

    /// Подія, що може бути тією самою одиночною швидкісною ціллю: одна ракета / балістика / «швидкісна ціль»,
    /// або «КАБ» там, куди КАБ не долітають (≥ 90 км від ворожого боку) чи там, де щойно пролетіла ракета. Лише в глибині.
    bool FastEvent(ThreatEvent ev, (double lat, double lon) pos, DateTime now)
    {
        if (ev.Count > 1 || Slang.NewTarget(ev.Raw) || AnotherRocket.IsMatch(ev.Raw) || !Deep(pos)) return false;
        if ((ev.Extra ?? "").StartsWith("РСЗВ", StringComparison.OrdinalIgnoreCase) || CruiseNamed.IsMatch((ev.Extra ?? "") + " " + ev.Raw)) return false;
        return ev.Kind switch
        {
            ThreatKind.Ballistic or ThreatKind.Missile => true,
            ThreatKind.Target => FastWord.IsMatch(ev.Raw),
            ThreatKind.Kab when EdgeKm(pos) >= 90 => true,
            // «КОНОТОП КАБ» — там, де щойно (≤3 хв, ≤12 км) пролетіла ракета.
            ThreatKind.Kab => _active.Values.Any(c => c.Zone == "UA" && LoneKind(c) && !c.Launch && now - c.LastUpdate <= TimeSpan.FromMinutes(3)
                                                         && (c.Track.Append(c.Pos ?? pos).Any(p => ThreatGeo.Km(p, pos) <= 12))),
            _ => false,
        };
    }

    /// Свіжа одиночна швидкісна ціль, якою може бути ця подія. Нема, якщо поруч летить група крилатих
    /// (тоді «ракета на X» — одна з групи, і її веде MissileGroup).
    Threat? LoneFast((double lat, double lon) pos, DateTime now, bool nearOk = false, bool anyDir = false, string? raw = null)
    {
        if (Wave(now)) return null;
        static double Off(Threat c, (double lat, double lon) p, DateTime now) =>
            Math.Min(ThreatGeo.Km(c.DrawPos(now) ?? c.Pos!.Value, p), ThreatGeo.Km(c.Pos!.Value, p));
        return _active.Values
            .Where(c => c.Zone == "UA" && LoneKind(c) && !c.Launch && !c.Down && !c.Approx && c.Pos is not null
                        && now - c.LastUpdate <= TimeSpan.FromMinutes(4) && now - c.FirstSeen <= TimeSpan.FromMinutes(15)
                        // Перелік міст в одному пості («Підлітний час: Київ 7:10, Рівне 7:25, Львів 7:30») — не одна ракета.
                        && (anyDir || c.LastUpdate != now || c.FirstSeen != now && (raw is null || _lastRaw.GetValueOrDefault(c.Id) != raw))
                        && Off(c, pos, now) is var km && km <= LoneFastKm
                        // Поруч (≤25 км) — це вирішують звичні правила (залп балістики по Києву: «Троєщина», «Дарниця» — окремі).
                        && (anyDir || (km < 25 ? nearOk : Forward(c, pos, now))))
            .OrderBy(c => Off(c, pos, now)).FirstOrDefault();
    }

    /// Нове місце — далі по курсу ракети, а не назад чи вбік: «Балістика на Київ», а за хвилину «на Чернігів» — дві ракети.
    static bool Forward(Threat c, (double lat, double lon) pos, DateTime now)
    {
        var cur = c.DrawPos(now) ?? c.Pos!.Value;
        var origin = c.Track.Count > 0 ? c.Track[0] : c.Approach ?? cur;
        if (ThreatGeo.Km(origin, pos) < ThreatGeo.Km(origin, cur) - 30) return false;
        double? course = c.HeadingKnown ? c.Heading : ThreatGeo.Km(origin, cur) >= 10 ? ThreatGeo.Bearing(origin, cur) : null;
        if (course is not { } h) return true;
        double turn = Math.Abs(((ThreatGeo.Bearing(cur, pos) - h) % 360 + 540) % 360 - 180);
        return turn <= 75;
    }

    /// У небі група крилатих (×2+ чи названі Х-101 / Калібр): одиночних швидкісних не зливаємо й не глушимо.
    bool Wave(DateTime now) =>
        _active.Values.Any(o => o.Zone == "UA" && o.Kind == ThreatKind.Missile && !o.Launch && !o.Down
                                && now - o.LastUpdate <= TimeSpan.FromMinutes(10) && !Rszv(o)
                                && (o.Count >= 2 || CruiseNamed.IsMatch(o.Ammo ?? "")));

    /// «КОНОТОП УВАГА» (КАБ із контексту каналу), «Над Конотопом» (ціль без типу) за хвилину до чи після того, як ракета
    /// пролетіла Конотоп, — це вона, а не КАБ / дрон, що висять там окремо (6.12 14:53). Лише в глибині (≥ 60 км від фронту)
    /// і коли поруч немає дронів: у залпі по Києву «Троєщина», «Дарниця» — це реактивні шахеди, а не балістика.
    void AbsorbOnPath(Threat lone, (double lat, double lon) pos, DateTime now)
    {
        var path = lone.Track.Append(lone.Pos ?? pos).Append(pos).ToList();
        foreach (var o in _active.Values.Where(o => o != lone && o.Zone == "UA" && o.Kind is ThreatKind.Kab or ThreatKind.Target && !o.Launch && !o.Down
                                                    && o.Count <= 1 && now - o.FirstSeen <= TimeSpan.FromMinutes(4) && o.Pos is { } op && Deep(op)
                                                    && path.Any(p => ThreatGeo.Km(p, op) <= 12)).ToList())
        {
            var op = o.Pos!.Value;
            if (_active.Values.Any(d => d != o && d.Zone == "UA" && d.Kind is ThreatKind.Drone && !d.Down && !d.Launch && now - d.LastUpdate <= TimeSpan.FromMinutes(5)
                                        && d.Pos is { } dp && ThreatGeo.Km(dp, op) <= 40)) continue;
            _active.Remove(o.Id);
            foreach (var k in _alias.Where(a => a.Value == o.Id).Select(a => a.Key).ToList()) _alias[k] = lone.Id;
            _alias[o.Id] = lone.Id;
        }
    }

    static readonly Regex CruiseWord = new(@"крилат|крылат|(?<!\p{L})кр(?!\p{L})(?!\.?\s*р[іио]г)|х-?\s?\d{2,3}|калібр|калибр|бандерол|філін|филин|(?<!\p{L})x-?\d{2,3}", RegexOptions.IgnoreCase);

    /// Тип ракети не названо — лише «ракета» чи «крилата» з контексту каналу (не Циркон / Бандероль / Х-101).
    static bool GuessedAmmo(string? a) => a is null || a.Length == 0 || Regex.IsMatch(a, @"^(?:крилат\p{L}*|ракет\p{L}*|ціль|обережно|уважно|увага)$", RegexOptions.IgnoreCase);

    static bool Rszv(Threat o) => (o.Ammo ?? "").StartsWith("РСЗВ", StringComparison.OrdinalIgnoreCase);

    /// Названо точніше, ніж було: «Циркон» / «Кинджал» замість «ракети» чи «балістики».
    static void UpgradeFast(Threat t, ThreatEvent ev)
    {
        if (ev.Kind == ThreatKind.Missile && IsHyper(ev.Extra) && !IsHyper(t.Ammo))
        { t.Kind = ThreatKind.Missile; t.Ammo = ev.Extra; }
        if (t.Kind == ThreatKind.Missile && FastWord.IsMatch(ev.Raw) && Regex.IsMatch(ev.Raw, @"ракет|циркон|кинджал|кинжал", RegexOptions.IgnoreCase))
            t.MissileNamed = true;
    }

    // Де одиночна швидкісна ціль зникла / збита: запізнілі перепости («Ракета повз Ічню», «Ціль на Прилуки, Ніжин»
    // через хвилину після «зникла») не повертають її на карту й не ставлять нову (6.12 14:56–15:02).
    // Текст поста, що востаннє оновив ціль: перелік міст в ОДНОМУ пості — не одна ракета (інші канали в ту ж секунду — так).
    readonly Dictionary<string, string> _lastRaw = new();
    readonly List<((double lat, double lon) at, DateTime when)> _fastGone = new();
    static readonly TimeSpan FastQuiet = TimeSpan.FromMinutes(5);
    bool FastJustGone((double lat, double lon) p, DateTime now)
    {
        _fastGone.RemoveAll(x => now - x.when > FastQuiet);
        return !Wave(now) && _fastGone.Any(x => ThreatGeo.Km(x.at, p) <= LoneFastKm);
    }

    // Свіжа (≤10 хв) ціль у тій самій точці: того ж типу — до 0.6 км (дві назви одного місця), «ціль» і
    // дрон — до 1.5 км. Не з того самого поста (перелік місць) і не «новий/ще один» (канал каже — інша).
    static (double lat, double lon) ZoneCenter(string zone) => zone switch
    {
        "Київ" => (50.4501, 30.5234), "Харків" => (49.9935, 36.2304), "Дніпро" => (48.4647, 35.0462), _ => (50.45, 30.52),
    };
    // Свіжа (≤5 хв) всеукраїнська ракета/балістика ≤30 км.
    Threat? NearRocketUa((double lat, double lon) p, DateTime now) =>
        _active.Values.Where(a => a.Zone == "UA" && a.Kind is ThreatKind.Missile or ThreatKind.Ballistic && !a.Down && !a.Launch
                                  && a.Pos is { } ap && ThreatGeo.Km(ap, p) <= 30 && now - a.LastUpdate <= TimeSpan.FromMinutes(5))
                      .OrderBy(a => ThreatGeo.Km(a.Pos!.Value, p)).FirstOrDefault();
    // Де й коли балістика вже впала: запізнілі перепости «Балістика на Київ», «Близько 6 ракет на Київ!»
    // не повертають її на карту (25.11: після вибухів о 22:47 знову «×6», ще й «×8» біля ТЕЦ).
    readonly List<((double lat, double lon) at, DateTime when)> _ballLanded = new();
    static readonly TimeSpan BallQuiet = TimeSpan.FromMinutes(5);
    // Нова хвиля чи запізнілий перепост? Тишу після «вибухів» / «зникла» знімає: ПС ЗСУ (перепостів не пише), «ще / повторно /
    // пуск / друга», або кілька різних каналів за 45 с, що називають балістику чи ракету (23.12: за ніч і день тиша
    // з'їла 114 живих постів, цілі хвилі 22:57, 13:27, 13:44 і 13:50 по Києву). Один пізній пост тиші не знімає.
    readonly List<(DateTime at, (double lat, double lon) pos, string src, bool named)> _voices = new();
    static readonly Regex NextWave = new(@"пуск|спуск|(?<!\p{L})(?:ще|ещ[её])(?!\p{L})(?!\s+(?:летить|летит|в\s+повітрі|триває|актуальн|не\s))|повторн|(?<!\p{L})(?:друг|трет|четверт)\p{L}{1,2}(?!\p{L})|(?<!\p{L})п['’ʼ]ят[ау](?!\p{L})", RegexOptions.IgnoreCase);
    bool NewWave((double lat, double lon) pos, string raw, string? src, DateTime now)
    {
        bool named = FastWord.IsMatch(raw);
        _voices.RemoveAll(v => now - v.at > TimeSpan.FromSeconds(45));
        if (src is { } s0 && !_voices.Any(v => v.src == s0 && v.named == named && ThreatGeo.Km(v.pos, pos) <= 40)) _voices.Add((now, pos, s0, named));
        var near = _voices.Where(v => ThreatGeo.Km(v.pos, pos) <= 60).ToList();
        double score = near.GroupBy(v => v.src).Sum(g => g.Any(v => v.named) ? 1 : .5);
        // Перші пів хвилини після прильоту запізнілих постів найбільше — тоді треба більше голосів.
        bool early = _ballLanded.Any(x => now - x.when < TimeSpan.FromSeconds(30) && ThreatGeo.Km(x.at, pos) <= 40)
                     || _fastGone.Any(x => now - x.when < TimeSpan.FromSeconds(30) && ThreatGeo.Km(x.at, pos) <= LoneFastKm);
        bool official = named && string.Equals(src, "kpszsu", StringComparison.OrdinalIgnoreCase);
        if (!official && !Slang.NewTarget(raw) && !NextWave.IsMatch(raw) && score < (early ? 3 : 2)) return false;
        _ballLanded.RemoveAll(x => ThreatGeo.Km(x.at, pos) <= 40);
        _fastGone.RemoveAll(x => ThreatGeo.Km(x.at, pos) <= LoneFastKm);
        return true;
    }

    bool BallJustLanded((double lat, double lon) p, DateTime now)
    {
        _ballLanded.RemoveAll(x => now - x.when > BallQuiet);
        return _ballLanded.Any(x => ThreatGeo.Km(x.at, p) <= 40);
    }

    Threat? SameSpot(ThreatEvent ev, (double lat, double lon) pos, DateTime now)
    {
        if (Slang.NewTarget(ev.Raw) || ev.Kind is ThreatKind.Ballistic) return null;
        Threat? best = null; double bestKm = double.MaxValue;
        foreach (var c in _active.Values)
        {
            if (c.Zone != "UA" || c.Launch || c.Approx || c.Down || c.Pos is not { } cp) continue;
            var age = now - c.LastUpdate;
            if (age <= TimeSpan.Zero || age > TimeSpan.FromMinutes(10)) continue;
            bool airPair = c.Kind is ThreatKind.Drone or ThreatKind.Target && ev.Kind is ThreatKind.Drone or ThreatKind.Target;
            bool targetPair = airPair && (c.Kind == ThreatKind.Target || ev.Kind == ThreatKind.Target);
            double lim = c.Kind == ev.Kind ? .6 : targetPair ? 1.5 : 0;
            if (lim == 0) continue;
            if (ev.Count > Math.Max(1, c.Count) && c.Kind == ev.Kind) continue; // «4 на X», а там одна — це більше цілей
            double km = ThreatGeo.Km(cp, pos);
            if (km <= lim && km < bestKm) { bestKm = km; best = c; }
        }
        return best;
    }

    Threat? Predecessor(ThreatEvent ev, (double lat, double lon) pos, DateTime now)
    {
        var kind = ev.Kind;
        if (kind is not (ThreatKind.Drone or ThreatKind.Missile or ThreatKind.Target or ThreatKind.Ballistic)) return null;
        // «2 новые шаболды», «+2 шахеди» — канал прямо каже, що це інші цілі.
        if (Slang.NewTarget(ev.Raw)) return null;
        // Один канал пише «ракета на Запоріжжя», інший — «балістика на Запоріжжя»: це та сама ракета,
        // а не дві мітки різних типів над містом. Лишаємо тип, який назвали першим (і частіше).
        if (kind is ThreatKind.Missile or ThreatKind.Ballistic && OtherRocket(ev, pos, now) is { } other) return other;
        if (kind == ThreatKind.Ballistic) return null;
        // РСЗВ — окремі залпи по різних селах, а не одна ракета, що летить далі.
        if ((ev.Extra ?? "").StartsWith("РСЗВ", StringComparison.OrdinalIgnoreCase)) return null;
        if (kind == ThreatKind.Missile) return MissileGroup(ev, pos, now);
        bool jet = IsJet(ev.Extra), plain = Slang.PlainDrone(ev.Raw);
        bool toBigCity = BigCities.Any(b => ThreatGeo.Km(b, pos) <= 5) && ThreatParser.HeadingTo(ev.Raw, ev.City);
        Threat? best = null;
        double bestKm = double.MaxValue;
        foreach (var c in _active.Values)
        {
            // «Ціль» — той самий дрон, тип якого канал не назвав («Бортничі» за хвилину після «шахед на ДВРЗ»).
            bool sameKind = c.Kind == kind || (c.Kind is ThreatKind.Drone or ThreatKind.Target && kind is ThreatKind.Drone or ThreatKind.Target);
            if (!sameKind || c.Zone != "UA" || c.Launch || c.Approx || c.Down || c.Pos is not { } cp) continue;
            if (c.Stage is TrackStage.Impact or TrackStage.Passed) continue;
            var age = now - c.LastUpdate;
            if (age > TimeSpan.FromMinutes(12)) continue;
            // Реактивний не стає звичайним шахедом, а одна ціль — трьома. Мітка без названого типу
            // («Бортничі») — може бути й реактивним.
            if (jet && c.Ammo is not null && !IsJet(c.Ammo)) continue;
            if (plain && IsJet(c.Ammo)) continue;
            if (ev.Count > Math.Max(1, c.Count)) continue;
            double km = ThreatGeo.Km(cp, pos);
            double fromMark = ThreatGeo.Km(c.DrawPos(now) ?? cp, pos);
            // Той самий дрон, хоч канали назвали його по-різному й майже одночасно:
            // «Вишгород» і «Трою/Вишгород»; «Троя» і «Бровари» поруч; «на Київ» для цілі з Українки.
            bool samePost = age == TimeSpan.Zero;
            // Те саме місце під іншою назвою («Салтівка» / «Північна Салтівка», «Придніпровськ» /
            // «Придніпровськ (Дніпро)») — це не друга ціль. Лише перелік місць у ТОМУ Ж пості — різні.
            if (km < 3 && (samePost || age > TimeSpan.FromMinutes(6))) continue;
            bool sameDrone = (!samePost && km <= 40 && Mentions(ev.Raw, c.LastPlace))
                             || (!samePost && km <= 15 && ev.Count <= 1)
                             || (toBigCity && Math.Min(km, fromMark) <= 50);
            if (!sameDrone)
            {
                if (age < TimeSpan.FromSeconds(40)) continue;
                // Відстань рахуємо від мітки: ціль «на X» може бути ще далеко від самого X.
                double reach = ThreatGeo.SpeedKmh(c.Kind, c.Ammo) / 60 * age.TotalMinutes * 1.5 + 35;
                if (fromMark > reach) continue;
            }
            if (!sameDrone && c.HeadingKnown && c.Heading is { } h)
            {
                double turn = Math.Abs(((ThreatGeo.Bearing(cp, pos) - h) % 360 + 540) % 360 - 180);
                if (turn > 110) continue;
            }
            // Найближча до мітки й найсвіжіша: стара мітка попереднього дрона, що стоїть поруч, не
            // має забирати новий пост, поки свіжа мітка цього дрона лишається «примарою»
            // (2.11 17:30: Вишеньки → Мишоловка дало дві мітки).
            double score = Math.Min(km, fromMark) + 5 * age.TotalMinutes;
            // Шлях від мітки сюди проти потоку — швидше інша ціль (чи запізнілий пост), ніж її рух.
            if (Flows.Against(c.DrawPos(now) ?? cp, pos, jet || IsJet(c.Ammo))) score += 25;
            if (score < bestKm) { bestKm = score; best = c; }
        }
        return best;
    }

    // Ракети йдуть групою, і канали називають її по-різному майже одночасно: «5 на Одесу»,
    // «7 на Чорноморськ», «на Затоку/Чорноморськ» (2.11 — десять бандеролей стали ~10 мітками
    // й ~50 «бортами»). Той самий засіб у межах 70 км за 8 хв — та сама група: мітка
    // переїжджає, ×N — найбільше назване число, а не сума.
    Threat? MissileGroup(ThreatEvent ev, (double lat, double lon) pos, DateTime now)
    {
        // Лише груповий пост («20 КР на Кременчук»); одиночна «Бандероль Золотоноша» — не та група за 200 км.
        // «Кременчук — 20 крилатих на/повз місто» теж: група з ×3+ — це та, що вже летить, а не нова з півдня.
        bool heading = ev.Count >= 3;
        Threat? best = null;
        double bestKm = double.MaxValue;
        foreach (var c in _active.Values)
        {
            if (c.Kind != ThreatKind.Missile || c.Zone != "UA" || c.Launch || c.Approx || c.Down || c.Pos is not { } cp) continue;
            if (now - c.LastUpdate > TimeSpan.FromMinutes(8) || !SameAmmo(ev.Extra, c.Ammo)) continue;
            // «3 на Баштанку ⏎ 3 на Новий Буг ⏎ 5 на Новоукраїнку» в одному пості (11.12 10:47) — різні групи, а не одна,
            // що перестрибує з рядка в рядок (на карті лишалась тільки остання).
            if (c.LastUpdate == now) continue;
            // «РСЗО на Старый Салтов», а за 3 хв «4-8 ракет курсом на Краснокутск» (20.11 06:49 @cxidua): залп РСЗВ не летить далі,
            // а вся група Х-101 на Полтаву підписувалась «РСЗВ «Град» ×8 · 2500 км/г».
            if (Rszv(c)) continue;
            // «Циркон» не кружляє над областю: «Ракета курсом на Золотоношу» за 2 хв після нього — інша ракета (5.12 08:30).
            if (IsHyper(c.Ammo) != IsHyper(ev.Extra)) continue;
            double km = Math.Min(ThreatGeo.Km(cp, pos), ThreatGeo.Km(c.DrawPos(now) ?? cp, pos));
            // Крилата летить ~13 км/хв, а канали називають різні місця по ходу групи («Максимівка», «Коломак», «Полтава»,
            // «Кременчук» за 5 хв): допуск росте з часом від останнього оновлення, але не далі 250 км.
            double reach = Math.Min(250, 70 + 13 * 1.3 * Math.Max(0, (now - c.LastUpdate).TotalMinutes));
            // «20 КР на Кременчук» — куди летить, а не де зараз: група під Полтавою (за 130 км) — це вона, а не нова
            // «з окупованого півдня» (1.12 10:51: ×20 з'явилась за 204 км від Кременчука біля Нікополя).
            if (heading) reach = 250;
            if (km < 3 || km > reach) continue;
            if (km < bestKm) { bestKm = km; best = c; }
        }
        return best;
    }

    // Реактивний летить 8 км щохвилини, а київські канали пишуть лише назви районів («Совки»,
    // «Чоколівка»): мітка, про яку 2 хв мовчать, а поруч (≤25 км) є свіжіша мітка такого ж
    // дрона, — це слід, що лишився позаду, а не ще одна ціль (2.11: 3 реактивні — 7 міток).
    bool Superseded(Threat t, DateTime now)
    {
        if (t.Zone != "UA" || t.Launch || t.Down || t.Pos is not { } tp0) return false;
        // Група крилатих «×10», про яку 3 хв мовчать, а свіжіші мітки крилатих поруч (≤200 км) уже несуть стільки ж —
        // це її слід позаду, а не ще 10 ракет (1.12 11:00: одна хвиля ~20 КР — 136 ракет на карті).
        if (t.Kind == ThreatKind.Missile && !(t.Ammo ?? "").StartsWith("РСЗВ", StringComparison.OrdinalIgnoreCase))
        {
            // Дві великі групи поруч (≤80 км, ×10+ — ≤150 км) — та сама хвиля, яку різні канали назвали по-різному («Максимівка ×20» і
            // «Кременчук ×30» обидві біля Полтави, 1.12 11:00): лишається більша.
            if (t.Count >= 3 && (t.DrawPos(now) ?? tp0) is var tdp
                && _active.Values.Any(o => o != t && o.Zone == "UA" && o.Kind == ThreatKind.Missile && !o.Launch && !o.Down && o.Count >= 3
                                         && now - o.LastUpdate < TimeSpan.FromMinutes(4) && SameAmmo(o.Ammo, t.Ammo)
                                         && (o.Count > t.Count || o.Count == t.Count && string.CompareOrdinal(o.Id, t.Id) < 0)
                                         && (o.DrawPos(now) ?? o.Pos) is { } op2 && ThreatGeo.Km(op2, tdp) <= (t.Count >= 10 ? 150 : 80)))
                return true;
            // Велика група (×3+) — слід уже за 90 с: канали із запізненням ще пишуть про Вільшани, коли та сама група над Полтавою.
            return now - t.LastUpdate >= (t.Count >= 3 ? TimeSpan.FromSeconds(90) : TimeSpan.FromMinutes(3))
                && _active.Values.Where(o => o != t && o.Zone == "UA" && o.Kind == ThreatKind.Missile && !o.Launch && !o.Down
                                             && o.LastUpdate > t.LastUpdate && now - o.LastUpdate < TimeSpan.FromMinutes(3)
                                             && SameAmmo(o.Ammo, t.Ammo) && (o.DrawPos(now) ?? o.Pos) is { } op && ThreatGeo.Km(op, t.DrawPos(now) ?? tp0) <= 200)
                                 .Sum(o => Math.Max(1, o.Count)) >= Math.Max(1, t.Count);
        }
        if (t.Approx || t.Orbit || t.Pos is not { } tp) return false;
        if (t.Kind is not (ThreatKind.Drone or ThreatKind.Target) || !(IsJet(t.Ammo) || t.Kind == ThreatKind.Target)) return false;
        if (now - t.LastUpdate < TimeSpan.FromMinutes(2)) return false;
        // Група «×3» — слід, коли свіжіші мітки поруч уже несуть усі її борти (28.11 16:55: «3 реактивні на
        // Десну» висіла ×2 над Києвом, хоча всі три вже летіли точними мітками).
        return _active.Values.Where(o => o != t && o.Zone == "UA" && !o.Approx && !o.Launch && !o.Down
                                       && o.Kind is ThreatKind.Drone or ThreatKind.Target && (IsJet(o.Ammo) || o.Kind == ThreatKind.Target)
                                       && o.LastUpdate > t.LastUpdate && now - o.LastUpdate < TimeSpan.FromMinutes(2)
                                       && o.Pos is { } op && ThreatGeo.Km(op, tp) <= 25)
                             .Sum(o => Math.Max(1, o.Count)) >= Math.Max(1, t.Count);
    }

    static readonly Regex WholeCity = new(@"^(?:Київ|Харків|Дніпро|Одеса|Запоріжжя|Миколаїв|Херсон|Суми|Чернігів|Полтава)$");

    // Скільки бортів стоїть точними свіжими (≤5 хв) мітками в радіусі km від точки.
    int FreshExactNear((double lat, double lon) pos, double km, DateTime now) =>
        _active.Values.Where(t => t.Kind is ThreatKind.Drone or ThreatKind.Target && t.Zone == "UA" && !t.Approx && !t.Launch && !t.Down
                                  && now - t.LastUpdate < TimeSpan.FromMinutes(5) && (t.DrawPos(now) ?? t.Pos) is { } p && ThreatGeo.Km(p, pos) <= km)
                      .Sum(t => Math.Max(1, t.Count));

    static bool InOblast(string? poly, string en) => poly == en || en == "Kiev" && poly == "Kiev City";
    static bool KyivPair(string? a, string? b) => a is { } x && b is { } y && (x.StartsWith("Київ") && y.StartsWith("Київ"));

    // Скільки бортів уже стоїть точними мітками (не «центр області») в області точки.
    int ExactDronesIn((double lat, double lon) pos, DateTime now)
    {
        var obl = OblastGeo.Region(pos.lat, pos.lon);
        return _active.Values.Where(t => t.Kind is ThreatKind.Drone or ThreatKind.Target && t.Zone == "UA" && !t.Approx && !t.Launch && !t.Down
                                         && t.Pos is { } p && now - t.LastUpdate < TimeSpan.FromMinutes(10) && (OblastGeo.Region(p.lat, p.lon) is var r && (r == obl || KyivPair(r, obl))))
                             .Sum(t => Math.Max(1, t.Count));
    }

    static bool SameAmmo(string? a, string? b)
    {
        static string Norm(string? s) => Regex.Replace((s ?? "").ToLowerInvariant().Replace('x', 'х'), @"[^\p{L}\d]", "") is var n && n.StartsWith("бандерол") ? "бандерол" : n;
        // «Ракета (крилата)», «КР» — загальна назва: та сама група, що й «Х-101» в іншого каналу (1.12: одна хвиля
        // висіла трьома групами — «крилата» ×77, «Х-101» ×32, «бандероль» ×27 в 11:00).
        // «Бандероль» — сленг для будь-якої крилатої (1.12 харківські канали так звали Х-101 тієї ж хвилі).
        static bool Generic(string n) => n is "" or "крилата" or "крилаті" or "ракета" or "ракети" or "кр" or "ціль" or "бандерол" || n.StartsWith("крилат");
        // «Циркон» / «Кинджал» — не крилата: «Циркон на Яготин» злився з групою Х-101 і розвернув її на Яготин (5.12 08:28).
        if (a is not null && b is not null && IsHyper(a) != IsHyper(b)
            && Norm(IsHyper(a) ? b : a) is not ("" or "ракета" or "ракети" or "ціль")) return false;
        return a is null || b is null || Norm(a) == Norm(b) || Generic(Norm(a)) || Generic(Norm(b));
    }

    static void AddTrack(Threat t, (double lat, double lon) p)
    {
        if (t.Track.Count > 0 && ThreatGeo.Km(t.Track[^1], p) < 0.5) return;
        t.Track.Add(p);
        if (t.Track.Count > 24) t.Track.RemoveAt(0);
    }

    // Висота / «падає» / «збито» з тексту поста.
    static void ApplyAltitude(Threat t, Altitude.Info? info, DateTime now)
    {
        if (info is not { } a) return;
        if (a.Meters is { } m) t.AltM = m;
        if (a.Note is { } n) t.AltNote = n;
        t.AltAt = now;
        if (a.Down && !t.Down) { t.Down = true; t.DownAt = now; }
        if (a.Note == "збито") t.Stage = TrackStage.Passed; // збита — не загроза, знімемо за 90 с
    }

    // ── лише пуск (ціль ще невідома): «балістика з Курська» → коло досяжності ──────
    public TrackUpdate? IngestLaunch(ThreatEvent ev, DateTime now)
    {
        if (LaunchSites.Resolve(ev.From) is not { } f) return null;
        var pos = (f.lat, f.lon);
        lock (_gate)
        {
            // Ціль цієї балістики вже названо («на Харків») — повторні «загроза балістики з
            // Бєлгорода» не повертають велике коло досяжності поверх справжнього польоту.
            if (ev.Kind == ThreatKind.Ballistic && _active.Values.Any(a => a.Kind == ThreatKind.Ballistic && !a.Launch
                    && a.From is { } af && ThreatGeo.Km(af, pos) < 80 && now - a.LastUpdate < TimeSpan.FromMinutes(5)))
                return null;
            var key = $"LAUNCH:{f.name}:{ev.Kind}";
            bool isNew = !_active.TryGetValue(key, out var t);
            if (isNew) { t = new Threat { Id = key, Zone = "UA", Kind = ev.Kind, FirstSeen = now, LaunchAt = now }; _active[key] = t; }
            t!.Ammo ??= FitAmmo(t.Kind, ev.Extra);
            t.Launch = true;
            t.LastUpdate = now;
            t.Count = Math.Max(t.Count, Math.Max(1, ev.Count));
            t.Pos = pos; t.From = pos; t.FromName = f.name;
            t.LastPlace = $"пуск: {f.name}";
            t.DistKm = ThreatGeo.Km(pos, _home);
            t.Dir = ThreatGeo.Compass(ThreatGeo.Bearing(_home, pos));
            t.Heading = ThreatGeo.Bearing(pos, _home);
            t.EtaMin = null; // ціль невідома
            return new TrackUpdate(t, isNew, TrackSound.None, $"{Label(t)} — пуск з {f.name}");
        }
    }

    // Сума ×N по області не більша за те, що про неї кажуть зведення. Мітки лишаються всі, менше
    // стає лише ×N: «17 шахедів на Полтавщині» — це ті самі борти, що вже стоять над її містами,
    // а «8 на Лубни» в одного каналу й «5 на Пирятин, 5 на Оржицю» в іншого — та сама група.
    // ── Розмір хвилі крилатих ракет ───────────────────────────────────────────────
    // 11.12: 36 запущених Х-101, а на карті разом ~160 — «12 ракет на Кіровоградщину», «18 на Кіровоградщину»,
    // «25 на Черкащину» від різних каналів ставали ×12/×18/×25 різним міткам однієї хвилі. Сума ×N крилатих
    // на карті — не більша за названий розмір хвилі (пуски «очікуємо близько 36» або найбільше ×N поста).
    int _waveN; DateTime _waveAt;
    DateTime _now;
    void NoteWaveLocked(int n, DateTime now)
    {
        if (now - _waveAt > TimeSpan.FromHours(4)) _waveN = 0;
        if (n > _waveN) _waveN = n;
        _waveAt = now;
    }
    /// Пост про пуски крилатих з кількістю («очікуємо близько 36 крилатих ракет»).
    public void NoteMissileLaunch(int n, DateTime now) { lock (_gate) NoteWaveLocked(n, now); }
    static readonly Regex Kh22Ammo = new(@"(?<![\p{L}\d])[хx]-?(?:22|32)(?!\d)", RegexOptions.IgnoreCase);
    static readonly Regex NamedCruise = new(@"х-?101|х-?555|калібр|калибр|х-?59|х-?69|бандерол", RegexOptions.IgnoreCase);
    static bool Kh22Track(Threat t) => t.Kind == ThreatKind.Missile && t.Zone == "UA" && !t.Down && t.Pos is not null && Kh22Ammo.IsMatch(t.Ammo ?? "");
    /// Х-22/32 будь-якої зони (і з київського монітора): для «це та сама ракета» і підрахунку.
    static bool Kh22Any(Threat t) => t.Kind == ThreatKind.Missile && !t.Down && t.Pos is not null && Kh22Ammo.IsMatch(t.Ammo ?? "");
    static bool CruiseTrack(Threat t) => t.Kind == ThreatKind.Missile && !t.Launch && !t.Down && !t.Covered && t.Pos is not null && !IsHyper(t.Ammo)
                                         && !(t.Ammo ?? "").Contains("РСЗВ", StringComparison.Ordinal);

    void ReconcileCounts(IReadOnlyDictionary<string, int>? listCaps)
    {
        ReconcileCore(listCaps);
        // Лише коли розмір хвилі назвали в постах про пуски: інакше дві незалежні групи (Град під Ізюмом і Х-101
        // на Сумщині) стискались би в одну.
        if (_waveN <= 0 || _now - _waveAt > TimeSpan.FromHours(4))
        {
            // Х-22/32 без названого розміру хвилі (12.12 10:59): група «4х🚀→Київ/область» і точні «Бородянка ×2», «Чернігів» —
            // це ті самі 4 ракети, а не 7. Залп Х-22 — один коридор за лічені хвилини: більше, ніж найбільша названа група, не ставимо.
            var kh = _active.Values.Where(t => Kh22Any(t) && !t.Launch && !t.Covered && _now - t.LastUpdate <= TimeSpan.FromMinutes(4)).ToList();
            if (kh.Count < 2) return;
            int kcap = kh.Max(t => t.Count);
            for (int over = kh.Sum(t => t.Amount) - kcap; over > 0; over--)
            {
                var most = kh.Where(t => t.Amount > 1).MaxBy(t => t.Amount);
                if (most is null) break;
                most.Trim++;
            }
            return;
        }
        // Х-22/32 теж: «Пуск 8 ракет Х-22» — на карті не більше 8 (12.12: 23).
        var cruise = _active.Values.Where(t => CruiseTrack(t) || Kh22Track(t) && !t.Launch && !t.Covered).ToList();
        if (cruise.Count < 2) return;
        int cap = Math.Max(_waveN, cruise.Max(t => t.Count));
        for (int over = cruise.Sum(t => t.Amount) - cap; over > 0; over--)
        {
            var most = cruise.Where(t => t.Amount > 1).MaxBy(t => t.Amount);
            if (most is null) break;
            most.Trim++;
        }
    }

    void ReconcileCore(IReadOnlyDictionary<string, int>? listCaps)
    {
        foreach (var t in _active.Values) { t.Trim = 0; t.Covered = false; }
        // «Бандеролі на Одещину» — та сама група, що вже стоїть точною міткою в області.
        foreach (var o in _active.Values.Where(t => t.Kind == ThreatKind.Missile && t.Zone == "UA" && t.Approx && t.Pos is not null))
            o.Covered = _active.Values.Any(t => t.Kind == ThreatKind.Missile && t.Zone == "UA" && !t.Approx && !t.Launch && t.Pos is { } p
                                                && OblastGeo.Region(p.lat, p.lon) == OblastGeo.Region(o.Pos!.Value.lat, o.Pos!.Value.lon));
        var drones = _active.Values.Where(t => t.Kind is ThreatKind.Drone or ThreatKind.Target && !t.Launch && !t.Down && t.Pos is not null);
        foreach (var g in drones.GroupBy(t => Geo.Canonical(OblastGeo.Region(t.Pos!.Value.lat, t.Pos!.Value.lon)) ?? t.Oblast ?? ""))
        {
            int exact = g.Where(t => !t.LastPlace.EndsWith("(обл.)")).Sum(t => t.Amount);
            foreach (var o in g.Where(t => t.LastPlace.EndsWith("(обл.)")))
            {
                o.Trim = Math.Min(o.Amount - 1, exact);
                // Усі борти області вже на точних мітках — мітка «центр області» лише двоїть їх.
                o.Covered = exact >= Math.Max(1, o.Count);
            }
            if (listCaps is null || !listCaps.TryGetValue(g.Key, out var cap)) continue;
            for (int over = g.Sum(t => t.Amount) - cap; over > 0; over--)
            {
                var most = g.Where(t => t.Amount > 1).MaxBy(t => t.Amount);
                if (most is null) break;
                most.Trim++;
            }
        }
    }

    // ── тик по таймеру: пересчитать ETA и решить, пора ли пикнуть/сменить стадию ──
    public List<TrackUpdate> Tick(DateTime now, IReadOnlyDictionary<string, int>? listCaps = null, DateTime lastList = default,
                                  IReadOnlyDictionary<string, DateTime>? listTimes = null)
    {
        var outp = new List<TrackUpdate>();
        lock (_gate)
        {
        foreach (var k in _alias.Where(a => !_active.ContainsKey(a.Value)).Select(a => a.Key).ToList())
            _alias.Remove(k);
        _now = now;
        ReconcileCounts(listCaps);
        foreach (var t in _active.Values.ToList())
        {
            // Уменьшаем ETA на прошедшее время (цель летит и между постами).
            if (t.EtaMin is { } eta && t.Stage is TrackStage.Approaching or TrackStage.Imminent)
            {
                double mins = (now - t.LastUpdate).TotalMinutes;
                t.EtaMin = Math.Max(0, eta - 0); // базу не трогаем, показываем от LastUpdate
                _ = mins;
            }

            // Снятие с карты (точність!): ціль НЕ повинна «зависати», але й не має блимати.
            // Приліт/пройшла — 90 сек. Точна локальна ціль — 4 хв (свіжі оновлення від
            // локального монітора тримають її живою). Обласна ціль (всеукр. канал згадує
            // область рідше, ніж раз на 4 хв) — тримаємо 15 хв, інакше карта пустіє посеред
            // нальоту (баг «з'явилось і за хвилину зникло», 12.09).
            // Точне місто з всеукр. каналу — 10 хв (рухома ціль тепер оновлюється сама,
            // а не лишає «примару»); лише «центр області» — 15 хв.
            var goneAfter = t.Kind == ThreatKind.Fpv ? TimeSpan.FromMinutes(12) // ФПВ-загроза громаді — коротка, канали повторюють
                          : t.Orbit ? TimeSpan.FromMinutes(15)                  // кружляє годинами, а пишуть не щохвилини
                          : t.LastPlace.EndsWith("(обл.)") ? TimeSpan.FromMinutes(15)
                          // Балістика летить 1–5 хв: без нових постів 4 хв — уже долетіла (раніше висіла 10).
                          : t.Kind == ThreatKind.Ballistic && !t.Launch ? TimeSpan.FromMinutes(4)
                          // Х-22/32: 3500–4500 км/г, від кордону до Києва ~6 хв — 4 хв без згадок означає, що вже долетіла.
                          : Kh22Track(t) && !t.Launch ? TimeSpan.FromMinutes(4)
                          // «Циркони на Бориспіль» (26.12 00:07) — 6–7 тис. км/г, а мітка висіла 7 хв, до наступної хвилі.
                          : t.Kind == ThreatKind.Missile && !t.Launch && IsHyper(t.Ammo) ? TimeSpan.FromMinutes(4)
                          // Ракета вже долетіла до міста, куди летіла («Ракета на місто», Х-59 з Бєлгородщини на Харків ~4 хв):
                          // без нових згадок 4 хв — влучила / збита, а не висить над містом 10–20 хв (16.12 09:11–09:21 Харків).
                          : t.Kind == ThreatKind.Missile && !t.Launch && !t.Orbit && t.Approach is not null && !t.Glide && t.OrbitingAt(now) ? TimeSpan.FromMinutes(4)
                          // «Ракета на місто» без напрямку — мітка одразу над обласним центром: та сама ракета, що вже на місці.
                          : t.Kind == ThreatKind.Missile && !t.Launch && !t.Orbit && t.Approach is null && t.Amount <= 2 && (ThreatGeo.IsOblastCenter(t.LastPlace) || ThreatGeo.NearOblastCenter(t.Pos)) ? TimeSpan.FromMinutes(4)
                          : t.Zone == "UA" ? TimeSpan.FromMinutes(10)
                          : TimeSpan.FromMinutes(4);
            // Зведення виходять раз на 5–10 хв, але бувають паузи на 15+ (1.11: 17:13→17:29), і карта
            // пустіла посеред нальоту. Поки нового зведення немає, повільну ціль із нальоту тримаємо до
            // 20 хв; вийшло зведення, а її там нема — діє звичайний строк, тож сума не роздувається.
            // Зведення — по СВОЇЙ області: свіже зведення по Київщині не означає, що шахедів на Волині
            // вже нема (17.11: ~60 бортів на заході зникали пачками через 10 хв і за 15 хв з'являлись знову).
            if (t.Zone == "UA" && t.Kind is ThreatKind.Drone or ThreatKind.Target && ThreatGeo.SpeedKmh(t.Kind, t.Ammo) <= 250
                && now - lastList < TimeSpan.FromMinutes(listTimes is null ? 20 : 30))
            {
                var covered = lastList;
                var hold = TimeSpan.FromMinutes(20);
                if (listTimes is not null)
                {
                    // У масований наліт зведення по області — раз на ~25 хв (17.11: 07:27 → 07:53),
                    // тож чекаємо до 30 хв, поки по її області не вийде нове.
                    var obl = (t.Pos is { } tp ? Geo.Canonical(OblastGeo.Region(tp.lat, tp.lon)) : null) ?? t.Oblast ?? "";
                    covered = listTimes.TryGetValue(obl, out var la) ? la : default;
                    hold = TimeSpan.FromMinutes(30);
                }
                if (covered <= t.LastUpdate.AddMinutes(1)) goneAfter = hold;
            }
            // «Падає» — 3 хв без нових згадок, і ціль знімаємо.
            if (t.Down && now - t.DownAt > TimeSpan.FromMinutes(3) && t.LastUpdate <= t.DownAt)
                goneAfter = TimeSpan.Zero;
            var age = now - t.LastUpdate;
            // Балістика / КАБ: політ триває лічені хвилини — знімаємо через ~3 хв після
            // розрахункового прильоту; «лише пуск» без цілі — через 8 хв.
            var flown = now - t.LaunchAt;
            bool landed = t.Kind is ThreatKind.Ballistic or ThreatKind.Kab && !t.Launch && t.LaunchAt != default
                          && t.FlightMin is { } fm && flown > TimeSpan.FromMinutes(fm + 1) // долетіла — за хвилину знімаємо
                          && age > TimeSpan.FromSeconds(60);                                // але не поки про неї ще пишуть
            bool launchOver = t.Launch && flown > TimeSpan.FromMinutes(t.Kind == ThreatKind.Ballistic ? 4 : 8); // балістика — лічені хвилини
            if ((t.Stage is TrackStage.Impact or TrackStage.Passed && age > TimeSpan.FromSeconds(90))
                || age > goneAfter || landed || launchOver || t.Covered || Superseded(t, now))
            {
                t.Stage = TrackStage.Gone;
                _active.Remove(t.Id);
                if (landed && t.Kind == ThreatKind.Ballistic && (t.To ?? t.Pos) is { } la) _ballLanded.Add((la, now));
                outp.Add(new TrackUpdate(t, true, TrackSound.None, $"{Label(t)} — знято (тиша {age.TotalMinutes:0} хв)"));
                continue;
            }

            var prev = t.Stage;
            var st = Classify(t);
            if (st != prev && st is TrackStage.Imminent)
            {
                t.Stage = st;
                outp.Add(new TrackUpdate(t, true, TrackSound.Imminent, Note(t)));
                continue;
            }
            t.Stage = st;

            // Каденция «пикания» на подлёте: чем ближе — тем чаще.
            if (t.Stage == TrackStage.Approaching)
            {
                // Пикаем только по близким целям (≤55 км). Далёкие по стране — только на карте.
                // Разведку НЕ пикаем совсем — иначе «орёт постоянно» без реальной угрозы удара.
                double every = PingEverySec(EtaNow(t, now), t.DistKm);
                if (!t.Recon && !t.Approx && t.DistKm is { } dd && dd <= 55 && (now - t.LastPing).TotalSeconds >= every)
                {
                    t.LastPing = now;
                    outp.Add(new TrackUpdate(t, false, TrackSound.Ping, Note(t)));
                }
            }
            else if (t.Stage == TrackStage.Imminent)
            {
                if ((now - t.LastPing).TotalSeconds >= 6) // непрерывный вой каждые ~6 с
                {
                    t.LastPing = now;
                    outp.Add(new TrackUpdate(t, false, TrackSound.Imminent, Note(t)));
                }
            }
        }
        }
        return outp;
    }

    // Погасить все цели зоны (пришёл общий «відбій по місту»).
    public List<Threat> Sweep(string zone)
    {
        lock (_gate)
        {
            var gone = _active.Values.Where(t => t.Zone == zone).ToList();
            foreach (var t in gone) _active.Remove(t.Id);
            return gone;
        }
    }

    // Радар постит «кусками» (1–3 області за пост): новий пост — актуальна картина ЛИШЕ
    // для своїх областей. Тож гасимо старі дрони тільки цих областей, решту не чіпаємо
    // (раніше гасили все по країні → на карті лишався останній шматок, 2 цілі замість 150).
    public int SweepUaOblasts(IEnumerable<ThreatEvent> events)
    {
        var obl = events.Where(e => e.Oblast != null && e.Kind is ThreatKind.Drone or ThreatKind.Target)
                        .Select(e => e.Oblast!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (obl.Count == 0) return 0;
        return SweepWhere(t => t.Zone == "UA" && t.Kind is ThreatKind.Drone or ThreatKind.Target
                               && t.Oblast != null && obl.Contains(t.Oblast)).Count;
    }

    // Відбій із поста радара: з областю — гасимо лише цю область; без області — усю країну.
    public int SweepUaClear(IEnumerable<ThreatEvent> events)
    {
        var clears = events.Where(e => e.Kind == ThreatKind.AllClear).ToList();
        if (clears.Count == 0) return 0;
        if (clears.Any(e => e.Oblast == null)) return Sweep("UA").Count;
        var obl = clears.Select(e => e.Oblast!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return SweepWhere(t => t.Zone == "UA" && t.Oblast != null && obl.Contains(t.Oblast)).Count;
    }

    // «Чисто по балістиці», «По балістичних ракетах чисто», «по швидкісним чисто»,
    // «Наразі чисто по швидкісним цілям», «Отбой по баллистике».
    /// «Ждем минут 10, если не будет ракет, буде відбій по баллистике» — це ще не відбій.
    public static bool BallisticClearNow(string text) =>
        BallisticClear.IsMatch(text) && !Regex.IsMatch(text, @"(?<!\p{L})(?:буде|будет|якщо|если|ждем|ждём|чекаємо|чекаєм)(?!\p{L})", RegexOptions.IgnoreCase);

    public static readonly Regex BallisticClear = new(
        @"(?:чисто|відбій|отбой)\W{0,3}(?:\w+\s+){0,2}?(?:по\s+)?\p{L}{0,2}(?:балісти|баллист|швидкісн|скоростн)|(?:балісти|баллист|швидкісн|скоростн)\w*\W{0,3}(?:\w+\s+){0,2}?(?:чисто|відбій|отбой)"
        + @"|без\s+(?:фіксації\s+)?(?:пусків|швидкісн|балісти)|виходів\s+не\s+було|(?:балісти|швидкісн)\w*\W{0,3}(?:\w+\s+){0,1}?скасован|скасован\w*\W{0,3}(?:\w+\s+){0,2}?балісти",
        RegexOptions.IgnoreCase);

    // «Чисто по ракетах», «Ракети не фіксуються», «Мінус по ракетах», «Без нових ракет» — для Х-22/32 (летять 5–10 хв)
    // це кінець: 12.12 11:01 після «чисто» перша хвиля висіла на карті до 11:14 і злипалась із другою.
    // Крилаті (години в повітрі, «чисто» в одній області) так не знімаємо.
    public static readonly Regex MissileClear = new(
        @"(?:чисто|мінус|все)\W{0,3}(?:\p{L}+\s+){0,1}?по\s+ракет|по\s+ракет\p{L}*\W{0,3}(?:\p{L}+\s+){0,1}?(?:чисто|все(?!\p{L})|мінус)|ракет\p{L}*\s+(?:вже\s+|більше\s+)?не\s+(?:фіксу|фиксир|спостеріга)|без\s+нов\p{L}*\s+ракет|(?:ракета|ракети)\s+припинил|ракеты\s+не\s+фиксир",
        RegexOptions.IgnoreCase);
    public static bool MissileClearNow(string text) =>
        MissileClear.IsMatch(text) && !Regex.IsMatch(text, @"(?<!\p{L})(?:буде|будет|якщо|если|ще\s+(?:\d|одн|ракет|пуск)|нов\p{L}*\s+(?:ракет|пуск)(?!\p{L}*\s+(?:не|нема))|але|проте)(?!\p{L})", RegexOptions.IgnoreCase)
        && text.Length <= 200;
    DateTime _kh22At, _fastClearAt;
    string _kh22Ammo = "Х-22";
    static readonly Regex Again = new(@"(?<!\p{L})(?:ще|ещ[её]|знову|снова|нов\p{L}*|повторн\p{L}*|пуск\p{L}*|запуск\p{L}*)(?!\p{L})", RegexOptions.IgnoreCase);
    /// Канали пишуть про Х-22/32 чи Ту-22М3 (загроза, пуски) — «ракета» без типу в найближчі 15 хв — це вона.
    public void NoteKh22(DateTime now) { lock (_gate) if (now > _kh22At) _kh22At = now; }
    /// Тип для «ракети» без назви під час атаки Х-22/32 (якщо паралельно не летять названі крилаті).
    string? Kh22Context(DateTime now) =>
        now - _kh22At <= TimeSpan.FromMinutes(15)
        && !_active.Values.Any(c => CruiseTrack(c) && NamedCruise.IsMatch(c.Ammo ?? "") && now - c.LastUpdate <= TimeSpan.FromMinutes(10))
            ? _kh22Ammo : null;

    public int ClearFastMissiles(DateTime now)
    {
        lock (_gate) { if (now - _kh22At > TimeSpan.FromMinutes(15)) return 0; _fastClearAt = now; }
        return SweepWhere(t => Kh22Any(t) && now - t.LastUpdate > TimeSpan.FromSeconds(20)).Count; // і мітки київського монітора
    }

    // «Чисто по балістиці / по швидкісних» — уся балістика (і кола пусків) знімається одразу.
    // «По балістиці чисто» з каналу свого регіону (@veselyy_pivden — південь) — лише там: 20.11 він
    // щоразу знімав з карти балістику на Київ через хвилину після «Балістична ракета на Київ».
    public int ClearBallistic(IReadOnlyCollection<string>? oblasts = null) =>
        SweepWhere(t => t.Kind == ThreatKind.Ballistic && (oblasts is not { Count: > 0 }
            || (t.To ?? t.Pos) is { } p && oblasts.Any(o => PlaceFinder.InOblast(p, o)))).Count;

    // «Вибухи у Києві» — балістика, що летіла туди (ціль ≤ 40 км), уже долетіла.
    public int LandBallistic((double lat, double lon) at, DateTime now)
    {
        // «Вибухи у Києві» пишуть ще кілька хвилин після прильоту: вони не продовжують тишу (23.12 13:44, 13:50 — нова
        // хвиля «Балістика на Київ» від десяти каналів не з'являлась на карті, бо кожен такий пост глушив її ще на 5 хв).
        lock (_gate)
            if (!_ballLanded.Any(x => now - x.when <= BallQuiet && ThreatGeo.Km(x.at, at) <= 40)
                || _active.Values.Any(t => t.Kind == ThreatKind.Ballistic && !t.Launch && (t.To ?? t.Pos) is { } bt && ThreatGeo.Km(bt, at) <= 40
                                           && now - t.FirstSeen > TimeSpan.FromSeconds(60)))
                _ballLanded.Add((at, now));
        return SweepWhere(t => t.Kind is ThreatKind.Ballistic or ThreatKind.Missile && !t.Launch
                               && (t.To ?? t.Pos) is { } to && ThreatGeo.Km(to, at) <= 40
                               && (t.Kind == ThreatKind.Ballistic || now - t.LastUpdate < TimeSpan.FromMinutes(6))
                               && now - t.FirstSeen > TimeSpan.FromSeconds(t.Kind == ThreatKind.Ballistic ? 45 : 20)).Count;
    }

    // Погасить цели по произвольному условию (например, все цели в области, где офиц. отбой).
    public List<Threat> SweepWhere(Func<Threat, bool> pred)
    {
        lock (_gate)
        {
            var gone = _active.Values.Where(pred).ToList();
            foreach (var t in gone) _active.Remove(t.Id);
            return gone;
        }
    }

    // Погасить цели зоны по типам (например, сбросить старые дроны при выходе новой всеукраинской сводки).
    public List<Threat> SweepKind(string zone, params ThreatKind[] kinds)
    {
        lock (_gate)
        {
            var gone = _active.Values
                .Where(t => t.Zone == zone && (kinds.Length == 0 || kinds.Contains(t.Kind)))
                .ToList();
            foreach (var t in gone) _active.Remove(t.Id);
            return gone;
        }
    }

    // ── классификация стадии по расстоянию/ETA ────────────────────────────────
    static TrackStage Classify(Threat t)
    {
        if (t.Stage is TrackStage.Impact or TrackStage.Passed) return t.Stage; // терминальные держим
        if (t.Recon) return TrackStage.Approaching;                            // разведка НЕ воет и не «над районом»
        if (t.Approx) return TrackStage.Approaching;                           // центр області ≠ реальна позиція
        if (t.Kind == ThreatKind.Ballistic) return TrackStage.Imminent;        // всегда секунды
        double? eta = t.EtaMin;
        double dist = t.DistKm ?? 999;
        if (t.MyArea && dist <= 3) return TrackStage.Overhead;
        if (dist <= 4 || (eta is { } e && e <= 1.5)) return TrackStage.Imminent;
        return TrackStage.Approaching;
    }

    // Текущая ETA с поправкой на время, прошедшее после последнего поста.
    static double? EtaNow(Threat t, DateTime now)
    {
        if (t.EtaMin is not { } e) return null;
        return Math.Max(0, e - (now - t.LastUpdate).TotalMinutes);
    }

    // Интервал между «пиками» в секундах: далеко → редко, близко → часто.
    static double PingEverySec(double? etaMin, double? distKm)
    {
        double eta = etaMin ?? (distKm is { } d ? d / 3.0 : 10); // нет ETA → грубо по 3 км/мин
        if (eta > 8) return 45;
        if (eta > 4) return 20;
        if (eta > 2) return 10;
        return 6;
    }

    static TrackSound SoundFor(TrackStage stage, TrackStage prev, bool isNew) => stage switch
    {
        TrackStage.Impact   => TrackSound.Impact,
        TrackStage.Passed   => TrackSound.Passed,
        TrackStage.Overhead => TrackSound.Overhead,
        TrackStage.Imminent => TrackSound.Imminent,
        TrackStage.Approaching => isNew ? TrackSound.Ping : TrackSound.None,
        _ => TrackSound.None,
    };

    /// Засіб, що суперечить виду цілі («крилата» у балістики, «Іскандер-М» у крилатої), не беремо:
    /// інакше балістика з «Ціль на Тернову» (22.11) летіла на карті 800 км/год — «крилата балістика».
    public static string? FitAmmo(ThreatKind kind, string? ammo) =>
        ammo is { Length: > 0 } && kind is ThreatKind.Ballistic or ThreatKind.Missile
            && WeaponCatalog.Match(ammo) is { Kind: ThreatKind.Ballistic or ThreatKind.Missile } w && w.Kind != kind
            && !ammo.StartsWith("РСЗВ", StringComparison.OrdinalIgnoreCase) && !ammo.Contains("бандерол", StringComparison.OrdinalIgnoreCase)
            ? null : ammo;

    public static string Label(Threat t)
    {
        var name = t.Kind switch
        {
            ThreatKind.Ballistic => "Балістика",
            ThreatKind.Missile   => "Ракета",
            ThreatKind.Kab       => "КАБ",
            ThreatKind.Drone     => "Шахед",
            ThreatKind.Fpv       => "ФПВ",
            ThreatKind.Aviation  => "Авіація",
            _                    => "Ціль",
        };
        if (t.Ammo is { } b0 && b0.Contains("бандерол", StringComparison.OrdinalIgnoreCase)) return "Бандероль";
        // РСЗВ — реактивна артилерія біля фронту: «РСЗВ «Град»», а не «Ракета (…)» чи «Балістика».
        if (t.Ammo is { } r0 && r0.StartsWith("РСЗВ", StringComparison.OrdinalIgnoreCase)) return r0;
        // Реактивний шахед — окремий засіб (500 км/год), а не «Шахед (реакт. шахед)».
        if (t.Kind == ThreatKind.Drone && (t.Ammo ?? "").Contains("реакт", StringComparison.OrdinalIgnoreCase)) return "Реактивний шахед";
        // «Балістика (крилата)», «Балістика (Швидкісна ціль)» — не тип балістики, а шум у підписі.
        if (t.Kind == ThreatKind.Ballistic && t.Ammo is { } b1 && (b1.Contains("крилат", StringComparison.OrdinalIgnoreCase)
            || b1.Contains("швидкісн", StringComparison.OrdinalIgnoreCase) || b1.Contains("ціль", StringComparison.OrdinalIgnoreCase)
            || b1.Contains("балісти", StringComparison.OrdinalIgnoreCase)))  // «Балістика (балістика)» — київський монітор (10.12 20:50)
            return name;
        if (FitAmmo(t.Kind, t.Ammo) is null) return name; // «Ракета (Іскандер-М)» — засіб іншого виду
        return t.Ammo is { Length: > 0 } a ? $"{name} ({a})" : name;
    }

    /// Невідома «ціль» (Target / Unknown) на карті — це БпЛА: звичайні шахеди налітають роєм,
    /// реактивні — поодинці, до 3. Тож рахуємо БпЛА навколо (≤60 км, разом із самою ціллю):
    /// до 3 — реактивний, більше — звичайний шахед. Для конкретного типу — null.
    public static bool? JetGuess(Threat t, IEnumerable<Threat> all)
    {
        if (t.Kind is not (ThreatKind.Target or ThreatKind.Unknown) || t.Pos is not { } p) return null;
        if (t.Amount > 3) return false;
        int around = all.Where(o => o.Pos is { } q && !o.Launch && !o.Down
                && o.Kind is ThreatKind.Drone or ThreatKind.Target or ThreatKind.Unknown
                && ThreatGeo.Km(p, q) <= 60)
            .Sum(o => o.Amount);
        return Math.Max(around, t.Amount) <= 3;
    }

    /// Підпис невідомої цілі для карти: «Реактивний шахед (ймовірно)» / «Шахед (ймовірно)».
    public static string GuessLabel(bool jet) => jet ? "Реактивний шахед (ймовірно)" : "Шахед (ймовірно)";

    public static string StageLabel(TrackStage s) => s switch
    {
        TrackStage.Approaching => "наближається",
        TrackStage.Imminent    => "НА ПІДЛЬОТІ",
        TrackStage.Overhead    => "НАД РАЙОНОМ",
        TrackStage.Impact      => "ПРИЛІТ",
        TrackStage.Passed      => "пройшла далі",
        _                      => "знято",
    };

    /// Стадія для людей: ціль, що кружляє, не «наближається».
    public static string StageLabel(Threat t) =>
        t.Down ? "збито" : t.Orbit && t.Stage == TrackStage.Approaching ? "кружляє" : StageLabel(t.Stage);

    // Строка для консоли/пуша: «🛩 Шахед · наближається · 12 км · ~4 хв · ПнСх».
    static string Note(Threat t)
    {
        var eta = t.EtaMin is { } e ? (e < 1 ? "<1 хв" : $"~{e:0} хв") : "?";
        var dist = t.DistKm is { } d ? $"{d:0} км" : "?";
        var place = t.LastPlace is { Length: > 0 } ? $" [{t.LastPlace}]" : "";
        var amt = t.Amount > 1 ? $" ×{t.Amount}" : "";
        return $"{ThreatParser.Icon(t.Kind)} {Label(t)}{amt} · {StageLabel(t)} · {dist} · {eta} · {t.Dir}{place}";
    }

    public static string PublicNote(Threat t) => Note(t);
}
