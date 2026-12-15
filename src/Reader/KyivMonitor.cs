using System.Text.RegularExpressions;

// ── WarAlarm · Киевский монитор ──────────────────────────────────────────────
// Под локальные каналы Киева (@nebo_raketa «Київський купол», @chyste_neboo «Світлячок»).
// Пользователь в Киеве — ГОСТЬ (без фиксированного микрорайона), поэтому логика проще
// харьковской: любая угроза городу = сигнал 🟠 (весь Киев). Пригород = 🟢, транзит = ▫️.
// Возвращает тот же KhEvent/KhSignal/KhTier, что и KharkivMonitor — общий вывод и Verdict().

public static class KyivMonitor
{
    static readonly (string stem, GeoRole role, string name)[] Gaz =
    {
        // ── районы и массивы Киева (для гостя всё это = «весь город») ────────
        ("оболонь", GeoRole.CityGeneral, "Оболонь"),      ("виноградар", GeoRole.CityGeneral, "Виноградар"),
        ("троєщин", GeoRole.CityGeneral, "Троєщина"),     ("троя", GeoRole.CityGeneral, "Троєщина"),
        ("позняк", GeoRole.CityGeneral, "Позняки"),       ("осокорк", GeoRole.CityGeneral, "Осокорки"),
        ("березняк", GeoRole.CityGeneral, "Березняки"),   ("печерськ", GeoRole.CityGeneral, "Печерськ"),
        ("печерск", GeoRole.CityGeneral, "Печерськ"),     ("голосіїв", GeoRole.CityGeneral, "Голосіїв"),
        ("солом", GeoRole.CityGeneral, "Солом'янка"),     ("святошин", GeoRole.CityGeneral, "Святошин"),
        ("борщагівк", GeoRole.CityGeneral, "Борщагівка"), ("деміївк", GeoRole.CityGeneral, "Деміївка"),
        ("видубич", GeoRole.CityGeneral, "Видубичі"),     ("звіринец", GeoRole.CityGeneral, "Звіринець"),
        ("лукʼянівк", GeoRole.CityGeneral, "Лук'янівка"), ("лук'янівк", GeoRole.CityGeneral, "Лук'янівка"),
        ("лукянівк", GeoRole.CityGeneral, "Лук'янівка"),  ("шулявк", GeoRole.CityGeneral, "Шулявка"),
        ("жуляни", GeoRole.CityGeneral, "Жуляни"),        ("почайна", GeoRole.CityGeneral, "Почайна"),
        ("лісовий масив", GeoRole.CityGeneral, "Лісовий масив"), ("харківський масив", GeoRole.CityGeneral, "Харківський масив"),
        ("нижні сади", GeoRole.CityGeneral, "Нижні Сади"),("русанівк", GeoRole.CityGeneral, "Русанівка"),
        ("куренівк", GeoRole.CityGeneral, "Куренівка"),   ("поділ", GeoRole.CityGeneral, "Поділ"),
        ("нивки", GeoRole.CityGeneral, "Нивки"),          ("теремки", GeoRole.CityGeneral, "Теремки"),
        ("биківн", GeoRole.CityGeneral, "Биківня"),       ("лівобереж", GeoRole.CityGeneral, "Лівий берег"),
        ("лівому берез", GeoRole.CityGeneral, "Лівий берег"), ("лівий берег", GeoRole.CityGeneral, "Лівий берег"),
        ("правому берез", GeoRole.CityGeneral, "Правий берег"), ("правий берег", GeoRole.CityGeneral, "Правий берег"),
        ("нова дарниц", GeoRole.CityGeneral, "Нова Дарниця"), ("нової дарниц", GeoRole.CityGeneral, "Нова Дарниця"),
        ("дарниц", GeoRole.CityGeneral, "Дарниця"),       ("соцміст", GeoRole.CityGeneral, "Соцмісто"),
        ("воскресенк", GeoRole.CityGeneral, "Воскресенка"), ("вигурівщин", GeoRole.CityGeneral, "Вигурівщина"),
        ("райдужн", GeoRole.CityGeneral, "Райдужний"),    ("лівобережн", GeoRole.CityGeneral, "Лівобережний масив"),
        ("дврз", GeoRole.CityGeneral, "ДВРЗ"),            ("микільськ", GeoRole.CityGeneral, "Микільська Слобідка"),
        ("гідропарк", GeoRole.CityGeneral, "Гідропарк"),  ("труханов", GeoRole.CityGeneral, "Труханів острів"),
        ("червоний хутір", GeoRole.CityGeneral, "Червоний Хутір"), ("червоного хутор", GeoRole.CityGeneral, "Червоний Хутір"),
        ("мінський мас", GeoRole.CityGeneral, "Мінський масив"), ("мінському мас", GeoRole.CityGeneral, "Мінський масив"),
        ("мінського мас", GeoRole.CityGeneral, "Мінський масив"), ("пріорк", GeoRole.CityGeneral, "Пріорка"),
        ("вітряні гор", GeoRole.CityGeneral, "Вітряні Гори"), ("вітряних гор", GeoRole.CityGeneral, "Вітряні Гори"),
        ("мостицьк", GeoRole.CityGeneral, "Мостицький масив"), ("сирц", GeoRole.CityGeneral, "Сирець"),
        ("сирець", GeoRole.CityGeneral, "Сирець"),        ("білич", GeoRole.CityGeneral, "Біличі"),
        ("академміст", GeoRole.CityGeneral, "Академмістечко"), ("пуща-водиц", GeoRole.CityGeneral, "Пуща-Водиця"),
        ("відрадн", GeoRole.CityGeneral, "Відрадний"),    ("чоколівк", GeoRole.CityGeneral, "Чоколівка"),
        ("караваєв", GeoRole.CityGeneral, "Караваєві дачі"), ("батиєв", GeoRole.CityGeneral, "Батиєва гора"),
        ("татарк", GeoRole.CityGeneral, "Татарка"),       ("липк", GeoRole.CityGeneral, "Липки"),
        ("саперн", GeoRole.CityGeneral, "Саперна Слобідка"), ("багринов", GeoRole.CityGeneral, "Багринова гора"),
        ("корчуват", GeoRole.CityGeneral, "Корчувате"),   ("китаїв", GeoRole.CityGeneral, "Китаїв"),
        ("феофані", GeoRole.CityGeneral, "Феофанія"),     ("хрещатик", GeoRole.CityGeneral, "Хрещатик"),
        ("деснянськ", GeoRole.CityGeneral, "Деснянський район"), ("дніпровськ", GeoRole.CityGeneral, "Дніпровський район"),
        ("оболонськ", GeoRole.CityGeneral, "Оболонський район"), ("подільськ", GeoRole.CityGeneral, "Подільський район"),
        ("шевченківськ", GeoRole.CityGeneral, "Шевченківський район"),
        // ── ближний пригород/область Киева (наближається) ───────────────────
        ("бровар", GeoRole.Suburb, "Бровари"),      ("бориспіл", GeoRole.Suburb, "Бориспіль"),
        ("вишгород", GeoRole.Suburb, "Вишгород"),   ("ірпін", GeoRole.Suburb, "Ірпінь"),
        ("буча", GeoRole.Suburb, "Буча"),           ("гостомел", GeoRole.Suburb, "Гостомель"),
        ("вишневе", GeoRole.Suburb, "Вишневе"),     ("боярк", GeoRole.Suburb, "Боярка"),
        ("білогородк", GeoRole.Suburb, "Білогородка"), ("княжич", GeoRole.Suburb, "Княжичі"),
        ("бортнич", GeoRole.Suburb, "Бортничі"),    ("петрівц", GeoRole.Suburb, "Нові Петрівці"),
        ("фастів", GeoRole.Suburb, "Фастів"),       ("васильк", GeoRole.Suburb, "Васильків"),
        ("обухів", GeoRole.Suburb, "Обухів"),       ("переяслав", GeoRole.Suburb, "Переяслав"),
        ("конча-заспа", GeoRole.Suburb, "Конча-Заспа"), ("рембаза", GeoRole.Suburb, "Рембаза"),
        // ── дальние области (транзит целей к Киеву) ─────────────────────────
        ("чернігівщин", GeoRole.Far, "Чернігівщина"), ("черкащин", GeoRole.Far, "Черкащина"),
        ("житомирщин", GeoRole.Far, "Житомирщина"),   ("сумщин", GeoRole.Far, "Сумщина"),
        ("полтавщин", GeoRole.Far, "Полтавщина"),     ("ростов", GeoRole.Far, "Ростов"),
        // 5.12 08:30: «Крилаті і Циркони атакують Канів», «Канів під масованим ударом» — будили весь Київ.
        ("канів", GeoRole.Far, "Канів"),   ("канев", GeoRole.Far, "Канів"),   ("черкас", GeoRole.Far, "Черкаси"),
        ("золотонош", GeoRole.Far, "Золотоноша"), ("умань", GeoRole.Far, "Умань"), ("уман", GeoRole.Far, "Умань"),
        ("сміл", GeoRole.Far, "Сміла"),    ("звенигородк", GeoRole.Far, "Звенигородка"), ("корсун", GeoRole.Far, "Корсунь-Шевченківський"),
        ("чернігів", GeoRole.Far, "Чернігів"), ("житомир", GeoRole.Far, "Житомир"), ("полтав", GeoRole.Far, "Полтава"),
        ("ніжин", GeoRole.Far, "Ніжин"),   ("прилук", GeoRole.Far, "Прилуки"),
    };

    static readonly Regex RocketGone = new(
        @"(?:по\s+)?(?:ракетн|ракет|балісти|швидкісн)\p{L}*\s+(?:\p{L}+\s+){0,2}?відбій|відбій\s+(?:\p{L}+\s+){0,2}?(?:ракетн|ракет|балісти|швидкісн)"
        + @"|(?:більше|вже)\s+не\s+летить|(?<!\p{L})(?:зникла|зник|пропала)(?!\p{L})|припинил\p{L}*\s+існуванн|ракет\p{L}*\s+(?:\p{L}+\s+)?не\s+фіксу",
        RegexOptions.IgnoreCase);

    // Пригород далі ~35 км: ракета/балістика туди — це не «весь Київ» (5.12 08:28 «Циркон на Переяслав/Канів»).
    static readonly HashSet<string> FarSuburb = new() { "Фастів", "Обухів", "Переяслав", "Узин", "Біла Церква", "Яготин", "Васильків" };

    // Явно «нам без загроз» / ракет уже немає / «буде відбій» (5.12 08:33–08:47: «У нас наразі все спокійно»,
    // «Крилаті атакують Канів… Нам наразі без загроз», «Ракет в повітрі більше немає, очікуємо на відбої»,
    // «По ракетам все, буде відбій» — ставили «загроза по місту 🚀»).
    static readonly Regex NoThreatHere = new(
        @"нам\s+(?:\p{L}+\s+){0,2}?без\s+загроз|у\s+нас\s+(?:\p{L}+\s+){0,2}?(?:спокійно|тихо|чисто)|по\s+нам\s+(?:\p{L}+\s+)?без"
        + @"|ракет\p{L}*\s+(?:в|у)\s+повітрі\s+(?:більше\s+)?(?:немає|нема)|по\s+ракет\p{L}*\s+(?:все|усе)(?!\p{L})"
        + @"|(?:буде|очікуємо\s+на|чекаємо\s+на|чекаємо|очікуємо)\s+відбо?\p{L}*",
        RegexOptions.IgnoreCase);

    /// «Ціль 🚀», «На Київ», «4 цілі» під час загрози балістики — це балістика, а не «крилата»
    /// (5.12 03:43: так позначились ракети з Брянська по Києву).
    public static KhEvent InContext(KhEvent e, bool ballisticThreat)
    {
        if (!ballisticThreat || e.Signal != KhSignal.Threat) return e;
        var low = e.Raw.ToLowerInvariant();
        if (Regex.IsMatch(low, @"крилат|(?<!\p{L})кр(?!\p{L})(?!\.?\s*р[іио]г)|х-?\d{2,3}|калібр|бпла|шахед|реактивн|каб|дрон")) return e;
        if (e.Kind is ThreatKind.Missile or ThreatKind.Target)
            return e with { Kind = ThreatKind.Ballistic, Extra = "балістика", Tier = e.Places.Count == 0 ? KhTier.CityWide : e.Tier };
        return e;
    }

    public static KhEvent Analyze(string post)
    {
        // выкидываем подпись канала «✅@chyste_neboo» и пустые строки
        var text = string.Join("\n", post.Replace("\r", "").Split('\n')
            .Select(l => l.Trim())
            .Where(t => t.Length > 0 && !t.Contains("@chyste_neboo") && !t.StartsWith("✅@"))).Trim();
        var low = text.ToLowerInvariant();

        var (kind, extra) = DetectKind(low);
        bool ballistic = kind is ThreatKind.Ballistic or ThreatKind.Missile;
        bool hide = Regex.IsMatch(low, @"заховайт|не висовуй|над вами|на київ|у столиц");

        // Явный отбой («чисто», «відбій», «не фіксуються»…) — перебивает слово угрозы:
        // «чисто на реактивні» = чисто ОТ реактивных, это хорошая новость, а не тревога.
        // ИСКЛЮЧЕНИЕ — баллистика: её нельзя глушить (напр. «...але балістика актуальна»).
        bool strongClear = Regex.IsMatch(low,
            @"відбій|чисто|чиста|чисте|не фіксу|без фіксац|немає загроз|неактивн|нічого не лет|повертаємось до");
        if (strongClear && !ballistic)
            return new(KhSignal.Clear, ThreatKind.AllClear, Array.Empty<string>(), KhTier.Unknown, null, text);
        // «загрози балістики наразі немає» (12.12 10:24, посеред загрози Х-22) — не балістика й не відбій усього.
        if (Slang.NoThreat.IsMatch(low) && !hide)
            return new(KhSignal.News, ThreatKind.Unknown, Array.Empty<string>(), KhTier.Unknown, null, text);
        // Відбій саме по ракетах / балістиці, ракета зникла: «По ракетній загрозі відбій», «Більше не летить»,
        // «Ракета зникла», «припинила існування» (6.12 14:56–15:07 — ставили нову ракету над Києвом).
        if (RocketGone.IsMatch(low) && !hide && !Regex.IsMatch(low, @"але|проте|однак|ще\s+(?:одн|\d)|нов\p{L}*\s+(?:ракет|пуск)"))
            return new(KhSignal.Clear, ThreatKind.AllClear, Array.Empty<string>(), KhTier.Unknown, null, text);
        // «Залишилося 5 ракет з 25», «Курськ.» (район пуску) — підрахунок / звідки, а не ціль на місто.
        // «Загалом у повітрі вже близько 30 ракет» (1.12 11:20) — скільки по країні, а не «Ракета ×30 на Київ».
        if (Regex.IsMatch(low, @"залишил\p{L}*\s+\d+\s+(?:ракет|ціл)|^\W*(?:курськ|брянськ|бєлгород|орел|таганрог)\W*$"
                + @"|(?:загалом|всього|усього|разом)\s+(?:\p{L}+\s+){0,3}?\d+|(?:у|в)\s+повітрі\s+(?:\p{L}+\s+){0,2}?\d+\s*(?:ракет|ціл|кр(?!\p{L}))|залишаю\p{L}*\s+(?:в|у)\s+повітр"))
            return new(KhSignal.News, ThreatKind.Unknown, Array.Empty<string>(), KhTier.Unknown, null, text);
        if (NoThreatHere.IsMatch(low) && !hide)
            return new(KhSignal.Clear, ThreatKind.AllClear, Array.Empty<string>(), KhTier.Unknown, null, text);

        // Прогноз, а не ціль: «Є інформація про можливий російський ракетний удар вранці по Києву — Зеленський»
        // (1.12 08:40) — ракети на Київ ще немає; пуски й курс — окремими постами.
        if (BallisticAlert.Forecast.IsMatch(low) && !Regex.IsMatch(low, @"курс|летить|→|пуск(?!ов)|пуски|над\s+(?:києвом|містом)|заховайт|вибух"))
            return new(KhSignal.News, ThreatKind.Unknown, Array.Empty<string>(), KhTier.Unknown, null, text);

        // Ту-160 злетіли / вийшли на рубежі / пустили Х-101 з району Вологди — до Києва ще 1–2 години: новина, не тривога.
        if (Slang.FarStrategic(low) && !hide)
            return new(KhSignal.News, ThreatKind.Unknown, Array.Empty<string>(), KhTier.Unknown, null, text);

        // «Крилаті і Циркони атакують» (5.12 08:30 @chyste_neboo — дзеркало «…атакують Канів» від @kyiv_nebo, місце
        // загубилось): «атакують» без «на Київ / над містом» — це розповідь, куди б'ють, а не загроза місту.
        if (!hide && Regex.IsMatch(low, @"(?<!\p{L})(?:про)?атаку(?:ють|є|вали|вала|вав)(?!\p{L})") && !Regex.IsMatch(low, @"києв|київ|столиц|місто|нас(?!\p{L})"))
            return new(KhSignal.News, ThreatKind.Unknown, Array.Empty<string>(), KhTier.Unknown, null, text);

        // «Пару хвилин будьте уважні до тривоги!», «Не покидайте укриття до відбою» — порада, не нова ціль.
        if (kind == ThreatKind.Unknown && Regex.IsMatch(low, @"уважн\p{L}*\s+до\s+(?:тривог|відбо)|укритт\p{L}*\s+до\s+відбо|до\s+відбою\s+тривоги"))
            return new(KhSignal.News, ThreatKind.Unknown, Array.Empty<string>(), KhTier.Unknown, null, text);

        bool activeThreat = hide || ballistic || Regex.IsMatch(low,
            @"курс(?!ьк|к)|летить|проривається|підліт|тривог|уважно|шахед|шахід|бпла|дрон|каб|реактивн");

        // Слабый отбой («мінус», «збили», «дорозвідка») — только если нет активной угрозы.
        if (!activeThreat && Regex.IsMatch(low, @"\bм[іи]нус\b|збили|сбили|побили|дорозвід"))
            return new(KhSignal.Clear, ThreatKind.AllClear, Array.Empty<string>(), KhTier.Unknown, null, text);

        var places = new List<(string name, KhTier tier)>();
        foreach (var (stem, role, name) in Gaz)
            if (low.Contains(stem))
            {
                var tier = role switch { GeoRole.CityGeneral => KhTier.CityWide, GeoRole.Suburb => KhTier.Suburb, _ => KhTier.FarOblast };
                if (!places.Any(p => p.name == name)) places.Add((name, tier));
            }

        // ничего похожего на угрозу — новость/шум
        if (!activeThreat && places.Count == 0)
            return new(KhSignal.News, ThreatKind.Unknown, Array.Empty<string>(), KhTier.Unknown, null, text);

        // длинный абзац-предупреждение без «ховайтеся» — это совет на потом, не сирена
        bool terse = text.Length <= 180 && text.Count(c => c == '\n') <= 2;
        if (!terse && !hide)
            return new(KhSignal.News, ThreatKind.Unknown, Array.Empty<string>(), KhTier.Unknown, null, text);

        bool cityKey = hide || Regex.IsMatch(low, @"\bкиїв|столиц|над містом");

        // «Повз нашу область на Черкащину» — транзит, не по місту.
        if (Regex.IsMatch(low, @"повз\s+(?:нашу\s+область|київщин|область)")) cityKey = false;
        // Ракета/балістика: на весь Київ — якщо місце не назване, назване в місті чи в близькому пригороді.
        // Лише далекі місця (Канів, Черкащина, Переяслав) — не будимо місто.
        bool onlyFar = places.Count > 0 && places.All(p => p.tier == KhTier.FarOblast || FarSuburb.Contains(p.name));
        if (Regex.IsMatch(low, @"повз\s+(?:нашу\s+область|київщин|область)") && places.Count == 0) { places.Add(("Київщина (транзит)", KhTier.FarOblast)); onlyFar = true; }
        KhTier tierAll =
            cityKey || (ballistic && !onlyFar) || places.Any(p => p.tier == KhTier.CityWide) ? KhTier.CityWide :
            places.Any(p => p.tier == KhTier.Suburb) ? KhTier.Suburb :
            places.Any(p => p.tier == KhTier.FarOblast) ? KhTier.FarOblast :
            KhTier.CityWide; // угроза без места на киевском канале — на всякий по городу

        var names = places.Select(p => p.name).Distinct().ToArray();
        return new(KhSignal.Threat, kind == ThreatKind.Unknown ? ThreatKind.Target : kind,
                   names, tierAll, extra ?? (ballistic ? "балістика" : null), text);
    }

    static (ThreatKind, string?) DetectKind(string l)
    {
        // Розвідники — своя мітка; решта — словник засобів (Х-101, Іскандер, «бандероль»
        // = крилата ракета, «ціль» = крилата, «швидкісна ціль» = балістика).
        if (Regex.IsMatch(l, @"мавік|mavic|орлан|\bзала\b|supercam|суперкам")) return (ThreatKind.Drone, "розвідник");
        if (Regex.IsMatch(l, @"розвід|дорозвід") && !Regex.IsMatch(l, @"ракет|балісти|каб")) return (ThreatKind.Drone, "розвідка");
        if (WeaponCatalog.Match(l) is { } w) return (w.Kind, WeaponCatalog.DisplayName(w));
        if (l.Contains("балісти") || l.Contains("баллист") || Regex.IsMatch(l, @"кн-?23|точка[-\s]?у")) return (ThreatKind.Ballistic, null);
        if (l.Contains("каб") || l.Contains("умпк") || l.Contains("умпб")) return (ThreatKind.Kab, null);
        if (l.Contains("реактивн") || l.Contains("молні")) return (ThreatKind.Drone, "реакт. шахед");
        if (l.Contains("гербер")) return (ThreatKind.Drone, "гербера-пастка");
        if (l.Contains("шахед") || l.Contains("шахід") || l.Contains("геран") || l.Contains("geran")) return (ThreatKind.Drone, "шахед");
        if (Regex.IsMatch(l, @"мавік|mavic|орлан|\bзала\b|supercam|суперкам")) return (ThreatKind.Drone, "розвідник");
        if (Regex.IsMatch(l, ThreatParser.DroneRe)) return (ThreatKind.Drone, null);
        if (l.Contains("ракет") || l.Contains("крилат") || l.Contains("кинджал") || l.Contains("іскандер") || l.Contains("онікс") || Regex.IsMatch(l, @"х[-\s]?\d{2,3}|с[-\s]?300")) return (ThreatKind.Missile, null);
        if (Regex.IsMatch(l, @"розвід|дорозвід")) return (ThreatKind.Drone, "розвідка");
        // Монітор поставив лише значок типу: «🛵 1 в області на Іванків йде» (27.11 03:12 — вийшло «🎯 Ціль»).
        if (l.Contains("🛵")) return (ThreatKind.Drone, null);
        if (l.Contains('☄')) return (ThreatKind.Ballistic, null);
        if (l.Contains("💣")) return (ThreatKind.Kab, null);
        if (l.Contains("🚀")) return (ThreatKind.Missile, null);
        return (ThreatKind.Unknown, null);
    }
}
