using System.Text.RegularExpressions;

// ── WarAlarm · сленг моніторів ───────────────────────────────────────────────
// Канали пишуть як завгодно: російською й українською, «Далее Центр», «→Харків/околиці
// (2х кружляє)», «мінус», «-1», «балалайка», «турба», 🛵. Тут усе це зводиться до слів,
// які знають парсери, і читаються короткі статуси без місця («мінус», «кружляє») — вони
// стосуються останньої цілі того ж каналу.
// Перевірка на прикладах: `dotnet run -- slang`, на справжніх постах: `dotnet run -- replay`.

public static class Slang
{
    const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    const string B = @"(?<!\p{L})", E = @"(?!\p{L})";

    static (Regex re, string to) W(string re, string to) => (new Regex(re, O), to);

    // Порядок важливий: довші звороти — вище. Лише службові слова: назви місць не чіпаємо.
    static readonly (Regex re, string to)[] Words =
    {
        W(B + @"(?:дальше|далее)" + E, "далі"),
        // «на/повз Ситківці» (ПС ЗСУ) — ціль біля Ситківців зараз, а не «летить на Вінниччину».
        W(B + @"(?:на\s*/\s*повз|повз\s*/\s*на)(?=\s+(?!\p{L}*(?:щин|ччин))(?-i:\p{Lu}))", "повз"),
        W(B + @"(?:на\s*/\s*повз|повз\s*/\s*на|на\s*/\s*через)" + E, "на"), // «курсом на/повз Кіровоградщину» — область
        W(B + @"(?:нарізає|наматує|нарезает|наматывает)\s+(?:кола|круги)" + E, "кружляє"),
        W(B + @"(?:на\s+круг|колами|кругами|кругом)" + E, "кружляє"),
        W(B + @"(?:кружит|кружат|кружатся|кружиться|крутится|крутиться|вертится|кружлять|кружлять)" + E, "кружляє"),
        W(@"кружл\w*\s+містом", "кружляє над містом"),
        W(@"кружл\w*\s+городом", "кружляє над містом"),
        W(B + @"над\s+різними\s+районами" + E, "над"),
        W(B + @"над\s+разными\s+районами" + E, "над"),
        W(B + @"в\s+районе" + E, "в районі"),
        W(B + @"в\s+направлении" + E, "в напрямку"),
        W(B + @"в\s+сторону" + E, "в бік"),
        W(B + @"(?:зі\s+сторони|со\s+стороны|з\s+боку)(?=\s+(?-i:\p{Lu}))", "з"),
        // Лише перед назвою: «неподалік від вас» — не місце.
        // «між Корюківка та Сновськ», «между Кушугумом и Балабино» — ОДНА ціль між ними: «біля X/Y»
        // (26.11: дві мітки за 3 км одна від одної — «та» читалось як дві цілі).
        W(B + @"(?:між|поміж|между)\s+((?-i:\p{Lu})[\p{L}'’ʼ\-]+)\s*(?:та|і|й|и|,)\s+(?=(?-i:\p{Lu}))", "біля $1/"),
        W(B + @"(?:возле|около|рядом\s+с|неподалік\s+від|неподалік|недалеко\s+від|недалеко\s+от|навпроти|напротив|між|между)(?=\s+(?:с\.\s*)?(?-i:\p{Lu}))", "біля"),
        W(B + @"мимо" + E, "повз"),
        W(@"\s+на\s+виліт" + E, ""),
        W(B + @"(?:с|м|н\.п|смт)\.\s*(?=\p{Lu})", ""),
        W(B + @"минус" + E, "мінус"),
        W(B + @"(?:сбили|сбит\w*)" + E, "збито"),
        W(B + @"(?:упал|упала|упало)" + E, "впав"),
        // Числа словами перед засобом: «дві бандеролі» → «2 бандеролі», «пара шахів» → «2 шахів».
        W(B + @"(?:одна|один)(?=\s+" + Weapon + ")", "1"),
        W(B + @"(?:дві|две|два|двоє|двое|пара)(?=\s+" + Weapon + ")", "2"),
        W(B + @"(?:три|троє|трое)(?=\s+" + Weapon + ")", "3"),
        W(B + @"(?:чотири|четыре)(?=\s+" + Weapon + ")", "4"),
        W(B + @"(?:п'ять|п’ять|пʼять|пять)(?=\s+" + Weapon + ")", "5"),
    };

    // Початок слова-засобу: щоб «три» у числах не чіпати назви й інші слова.
    public const string Weapon = @"(?:бандерол|ракет|крилат|шах|шаб|бпла|реактив|дрон|каб|ударн|звич)";

    static readonly Dictionary<char, char> Twins = new()
    {
        ['A'] = 'А', ['B'] = 'В', ['C'] = 'С', ['E'] = 'Е', ['H'] = 'Н', ['I'] = 'І', ['K'] = 'К', ['M'] = 'М', ['O'] = 'О', ['P'] = 'Р', ['T'] = 'Т', ['X'] = 'Х',
        ['a'] = 'а', ['c'] = 'с', ['e'] = 'е', ['i'] = 'і', ['o'] = 'о', ['p'] = 'р', ['x'] = 'х', ['y'] = 'у',
    };
    static readonly Regex LatinTwin = new(@"[ABCEHIKMOPTXaceiopxy](?=\p{IsCyrillic})|(?<=\p{IsCyrillic})[ABCEHIKMOPTXaceiopxy]");

    // «→Харків/околиці (2х кружляє).», «→Сновськ/Городня.» — стрілка @povitryanatrivogaaa.
    // Лише коли одразу назва: «→далі курс Смоліне» і так читається звичайним розбором.
    static readonly Regex Arrow = new(@"^\W*→\s*(?-i:(?<body>\p{Lu}[^(\n]*?))\s*(?:\((?<note>[^)]*)\))?\W*$", O);
    // «Вільнянськ уважно по БпЛА.» — місце попереду, а засіб після.
    static readonly Regex Careful = new(@"^\W*(?<place>\p{Lu}[\p{L}'’ʼ\-]+(?:\s+\p{Lu}[\p{L}'’ʼ\-]+)?)\s+(?:уважно|обережно|увага)\s+по\s+(?<what>.+)$", O);
    // «Дніпро все ще червоний кружляє», «Харків кружляє» — місце перед дієсловом.
    static readonly Regex PlaceCircling = new(@"^\W*(?-i:(?<place>\p{Lu}[\p{L}'’ʼ\-]+))(?:\s+(?:все|ще|досі|також|червоний|жовтий))*\s+кружляє\W*$", O);

    static readonly Regex ListHead = new(@"^\W*по\s+(?<jet>р\.\s*)?шабо?л?\w*\W*$", O);
    static readonly Regex ListItem = new(@"^\W*(?<n>\d{1,2})\s*[хx×]?\s+(?:на\s+)?(?<place>\p{Lu}.*)$", O);

    // «Руднівка > Суми бандероль», «Ворожба > Бобрик > Гришки рух шах» — @rdsprostir: шлях і засіб у кінці.
    static readonly Regex Chain = new(@"^\W*[^>\n]+>\s*(?:[^>\n]+>\s*)*(?-i:(?<to>\p{Lu}[\p{L}'’ʼ\-]*(?:\s+\p{Lu}[\p{L}'’ʼ\-]*)?))(?:\s+район)?\s+(?:рух\s+)?(?<what>[\p{L}\d\s]*?" + Weapon + @"[\p{L}\s]*?)\W*$", O);
    // «БПЛА→Київ», «КАБ→Запоріжжя/р-н», «Новий БПЛА далі→Харків» — стрілка після засобу.
    static readonly Regex WeaponArrow = new(@"^(?<what>[^→\n]*" + Weapon + @"[^→\n]*?)\s*→\s*(?-i:(?<to>\p{Lu}.*))$", O);

    /// Текст поста словами, які знають парсери. Повторний виклик нічого не змінює.
    public static string Normalize(string text)
    {
        var lines = text.Replace("\r", "").Split('\n');
        string? listOf = null;
        string arrowWhat = "БпЛА";
        for (int i = 0; i < lines.Length; i++)
        {
            // Латинські двійники в кириличному слові: «Kиїв», «Xарків».
            var l = LatinTwin.Replace(lines[i], m => Twins[m.Value[0]].ToString());
            foreach (var (re, to) in Words) l = re.Replace(l, to);
            // Рос. «РАКЕТЫ на Макаров» (12.12 10:58 @Nablydatel_Dozor) — Макарів, а не Макарове на Одещині.
            l = Regex.Replace(l, @"(?<!\p{L})Макаров(?!\p{L})", "Макарів");
            // «По Р. Шаболдам ⏎ 1 Змиев ⏎ 2 на Первомайский» — тип у заголовку, далі лише місця.
            if (ListHead.Match(l) is { Success: true } lh)
            {
                listOf = lh.Groups["jet"].Success ? "реактивний" : "шахед";
                lines[i] = "";
                continue;
            }
            if (listOf is not null)
            {
                if (ListItem.Match(l) is { Success: true } li) l = $"{li.Groups["n"].Value} {listOf} на {li.Groups["place"].Value.Trim()}";
                else listOf = null;
            }
            // «🚀Харківщина (Бандеролі): ⏎ →Чугуїв/Харків (2х)» — стрілки під таким заголовком — ракети, а не БпЛА
            // (30.11 11:02: дві бандеролі на Чугуїв ставали шахедами). Наступний заголовок («✈️Сумщина:») — знову дрони.
            if (ArrowHead.Match(l) is { Success: true } ah)
                arrowWhat = ah.Groups["what"].Value is var hw && Regex.IsMatch(hw, "бандерол", O) ? "бандероль"
                    : Regex.IsMatch(hw, @"(?<!\p{L})каб", O) ? "КАБ"
                    // «🚀Кіровоградщина (КР): ⏎ →Устинівка/Бобринець» (14.12 12:19, @radar_top_ua) — крилаті ракети (Філіни), а не шахеди.
                    : Regex.IsMatch(hw, "ракет|крилат|калібр|філін|х-?\\d|(?-i:(?<!\\p{L})КР(?!\\p{L}))", O) || hw.Length == 0 && l.Contains("🚀") ? "ракета" : "БпЛА";
            if (Chain.Match(l) is { Success: true } ch)
                l = $"{Regex.Replace(ch.Groups["what"].Value.Trim(), B + @"шах\w*" + E, "шахед", O)} на {ch.Groups["to"].Value}";
            else if (WeaponArrow.Match(l) is { Success: true } wa) l = $"{wa.Groups["what"].Value.Trim()} на {wa.Groups["to"].Value.Trim()}";
            else if (Arrow.Match(l) is { Success: true } a) l = ArrowLine(a.Groups["body"].Value, a.Groups["note"].Value, arrowWhat);
            else if (Careful.Match(l) is { Success: true } c) l = $"{c.Groups["what"].Value.Trim(' ', '.', '!')} біля {c.Groups["place"].Value}";
            else if (PlaceCircling.Match(l) is { Success: true } p) l = $"кружляє над {p.Groups["place"].Value}";
            lines[i] = l;
        }
        return string.Join("\n", lines);
    }

    // «Харків/околиці», «2х кружляє» → «2х БпЛА кружляє над Харків/околиці».
    static readonly Regex ArrowHead = new(@"^\W*\p{Lu}[\p{L}'’ʼ\-]+(?:\s+\p{L}+)?\s*:?\s*(?:\((?<what>[^)]*)\))?\s*:\s*$", O);

    static string ArrowLine(string body, string note, string what = "БпЛА")
    {
        body = body.Trim(' ', '.');
        var n = Regex.Match(note, @"(\d+)\s*[хx×]", O);
        var count = n.Success ? n.Groups[1].Value + "х " : "";
        bool around = Regex.IsMatch(body, @"/\s*(?:р-н|район|околиц\w*)\s*$", O);
        var head = Circling(note) ? "кружляє над" : around ? "в районі" : "на";
        return $"{count}{what} {head} {body}";
    }

    static readonly Regex CircleWord = new(B + @"(?:кружля\w*|кружл\w*)" + E, O);
    /// «кружляє» в рядку (після Normalize всі варіанти — це слово).
    public static bool Circling(string? text) => text is { Length: > 0 } && CircleWord.IsMatch(Normalize(text));

    static readonly Regex Over = new(B + "над" + E, O);
    /// «над Харковом» — ціль уже над місцем, а не летить кудись далі.
    public static bool OverPlace(string? text) => text is { Length: > 0 } && Over.IsMatch(text);

    // ── «мінус» ───────────────────────────────────────────────────────────────
    const string Filler = @"(?:(?:цей|ця|цього|той|та|також|теж|тоже|наче|вже|ще|попередньо|і|и|по\s+цьому|там|є|ось|один|одна|майже|схоже|кажуть)\s+)*";
    const string Target = @"(?:шахед\w*|шахід\w*|бпла|дрон\w*|ціл[ьі]\w*|реактив\w*|мопед\w*|італмас\w*|балалайк\w*|турб\w*|він|вона|його|її)";
    static readonly Regex[] Shots =
    {
        new(@"^" + Filler + @"(?:мінус|мінусик|мінусяра)(?:\s+(?<n>\d+))?(?:\s+" + Target + @")?(?:\s+\S+){0,2}$", O),
        new(@"^[-−–]\s?(?<n>\d{1,2})\s*[хx×]?$", O),
        new(@"^[-−–]$", O), // @Karkivw, @kyiv_airdef: мінус пишуть просто рискою
        new(@"^(?:" + Filler + @")(?<n>\d{1,2})\s*[хx×]?\s+мінус\w*$", O), // «2 мінуса»
        new(@"^" + Filler + @"(?:(?<n>\d{1,2})\s+)?(?:" + Target + @"\s+)?(?:збито|збили|впав|знищено|знищили|приземлили)$", O),
        new(@"^" + Target + @"\s+нема(?:є)?\s+більше$", O),
        new(@"^" + Filler + @"(?:припинив|припинила)\s+існування$", O),
        new(@"^" + Filler + @"(?:втопили|по\s+(?:ній|ньому|нім)\s+мінус)(?:\s+\S+){0,1}$", O),
    };
    // «мінус світло», «Ще відео мінусяри», «У меня минус такой…» — не про збиття.
    static readonly Regex NotShot = new(@"світл|свет|відео|видео|фото|такой|твой|градус|мороз|температур", O);

    /// Рядок цілком каже «цю збили»: скільки (за замовч. 1), інакше null.
    /// «Упал😔» — упав і вибухнув (влучання), а не збили: сумний смайлик (27.11 02:13 → «🎯 Минус»).
    // Не [😔😢…]: у .NET емодзі — пари сурогатів, і клас символів ловив би будь-яке (💥 теж).
    public static bool Sad(string text) => Regex.IsMatch(text, "😔|😢|😞|😥|💔|😭|😿");

    public static int? ShotCount(string line)
    {
        var l = Regex.Replace(Normalize(line).Trim().Replace('—', '–'), @"[^\p{L}\d\s\-−–]+", " ");
        l = Regex.Replace(l, @"\s+", " ").Trim().ToLowerInvariant();
        if (l.Length is 0 or > 48 || NotShot.IsMatch(l)) return null;
        if (Sad(line)) return null;
        if (Both.IsMatch(l)) return 2;
        foreach (var re in Shots)
            if (re.Match(l) is { Success: true } m)
                return int.TryParse(m.Groups["n"].Value, out var n) && n > 0 ? n : 1;
        return null;
    }

    // Ціль зникла, але не сказано, що збита: «Більше не фіксується», «без подальшої фіксації», «пропал».
    // 6.12 14:55: «Ракета зникла в межах Ічні», «Наразі ракета не фіксується» — та сама ракета зникла.
    static readonly Regex LostOne = new(@"^(?:також\s+|наразі\s+|вже\s+)?(?:цей\s+|ця\s+|він\s+|вона\s+|ціль\s+|ракета\s+|ракети\s+|швидкісна\s+|більше\s+)*не\s+(?:фіксу\w*|спостеріга\w*)$|^без\s+подальшої\s+фіксації$|^локаційно\s+не\s+спостеріга\w*$"
        + @"|^(?:ракета\s+|ціль\s+|вона\s+)?(?:пропал|пропав|зник|зникла|пропала)(?:\s+(?:в|у)\s+(?:межах|районі)\s+\S+(?:\s+\S+)?)?$", O);
    /// Скільки цілей зникло: 2 для «Не фіксуються», 1 — про одну, null — не такий пост.
    public static int? LostCount(string line)
    {
        var l = Regex.Replace(Normalize(line).Trim(), @"[^\p{L}\d\s]+", " ");
        l = Regex.Replace(l, @"\s+", " ").Trim().ToLowerInvariant();
        return l.Length is 0 or > 48 || !LostOne.IsMatch(l) ? null : l.EndsWith("ються") ? 2 : 1;
    }

    // Балістику ще не запустили: «Загроза балістики з Брянська», «можливий балістичний обстріл»,
    // «Загроза пуску Іскандер-М». «Балістика на Київ», «Пуск балістики» — уже летить.
    static readonly Regex BallThreatWord = new(B + @"(?:загроз\w*|угроз\w*|попередж\w*|можлив\w*|ймовірн\w*|ризик\w*|небезпек\w*|підвищен\w*|додал\w*|сигнал\w*|тривог\w*|тревог\w*)" + E, O);
    static readonly Regex BallThreatOfLaunch = new(B + @"(?:загроз\w*|угроз\w*)\s+(?:\w+\s+)?(?:пуск\w*|запуск\w*|застосув\w*|удар\w*)" + E, O);
    static readonly Regex BallLaunched = new(B + @"(?:пуск\w*|запуск\w*|вихід\w*|виходи|вилетіл\w*|летить|летят|курс\w*|підліт\w*)" + E, O);
    // Пост ПОЧИНАЄТЬСЯ із загрози: «🟣 Загроза балістики з Брянська. ⏎ Імовірний пуск … або робота
    // ворожої ППО» — це попередження, хоч далі й є слово «пуск».
    static readonly Regex BallThreatHead = new(@"^\W*(?:загроз\w*|угроз\w*)\s+(?:\w+\s+)?(?:балісти|баллист|швидкісн|скоростн|іскандер|искандер|застосув\w*\s+(?:балісти|швидкісн|високошвидкісн))", O);
    // «загрози балістики наразі немає» (12.12 10:24 @kyiv_airdef посеред загрози Х-22) — заперечення, а не загроза:
    // бот писав «☄ Загроза балістики Київщина».
    public static readonly Regex NoThreat = new(
        @"(?:загроз|угроз)\p{L}*\s+(?:\p{L}+\s+){0,3}?(?:нема|немає|відсутн|нет(?!\p{L})|отсутств)|(?<!\p{L})(?:нема|немає|нет)\s+(?:\p{L}+\s+){0,1}?(?:загроз|угроз)|без\s+загроз\p{L}*\s+(?:\p{L}+\s+)?(?:балісти|баллист)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool BallisticThreat(string? text) =>
        text is { Length: > 0 } && !NoThreat.IsMatch(text) && (BallThreatOfLaunch.IsMatch(text) || BallThreatHead.IsMatch(text.TrimStart())
                                    || (BallThreatWord.IsMatch(text) && !BallLaunched.IsMatch(text)));

    /// Пост про балістику («балістика», «Іскандер», «швидкісна ціль», «КН-23»).
    /// Стратегічна авіація далеко за кордоном: «Зліт 5 бортів Ту-160 з Українки», «Пуски Х-101 з бортів Ту-160»,
    /// «борти на пускових рубежах у районі Вологди» — попередження за 1–2 год, а не ціль над Україною.
    // 5.12: київський монітор будив місто («загроза по місту 🚀 балістика») на кожен такий пост,
    // а «5 бортів Ту-160… крилаті ракети» ставало «Ракета ×5».
    public static readonly Regex StrategicAviation = new(
        @"(?<!\p{L})ту[-\s]?(?:160|95|22)|(?<!\p{L})тушк|стратегічн\p{L}*\s+(?:авіац|бомбард)|стратегическ\p{L}*\s+(?:авиац|бомбард)|пусков\p{L}*\s+рубеж|рубеж\p{L}*\s+пуск|вологд|енгельс|оленя|(?<!\p{L})(?:українк|украинк)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    /// …але «Х-101 курсом на Київ», «над Черкащиною», «→ Умань» — уже ракета над Україною.
    public static readonly Regex OverUkraine = new(
        @"(?<!\p{L})(?:курс\p{L}*|напрям\p{L}*|повз|над|летить|залітають|залітає|підлітають\s+до\s+(?!пусков|рубеж))(?!\p{L})|→|(?:на|у|в)\s+(?:київ|києв|столиц)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // «курс на пускові рубежі», «взяли курс в бік аеродрому» — курс літака, а не ракети.
    static readonly Regex PlaneCourse = new(@"(?:курс|напрям)\p{L}*\s+(?:\p{L}+\s+){0,4}?(?:пусков\p{L}*|рубеж\p{L}*|аеродром\p{L}*|посадк\p{L}*|українк\p{L}*)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // «3 циркони підлітає до Трипілля/Українки/Києва!» (7.10 03:17) — місто Українка під Києвом, а не аеродром Ту-95.
    static readonly Regex FastOnly = new(@"циркон|балісти|баллист|онікс", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex PlaneWord = new(@"(?<!\p{L})ту[-\s]?\d|(?<!\p{L})тушк|борт|стратег|аеродром|аэродром|зліт|виліт|вологд|енгельс|оленя|рубеж|рубіж", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    public static bool FarStrategic(string text) => // «Новоукраїнка» (11.12 10:43: групи КР і офіційна «Загроза високошвидкісних» зникали як «стратегічна авіація»),
        // «Трипілля та Українка теж увага» (14.10 05:58 @kyiv_airdef) — теж місто.
        !((FastOnly.IsMatch(text) || !StrategicAviation.IsMatch(Regex.Replace(text, @"(?<!\p{L})(?:українк|украинк)\p{L}*", " ", O))) && !PlaneWord.IsMatch(text)) && StrategicAviation.IsMatch(text) && !OverUkraine.IsMatch(PlaneCourse.Replace(text, " "));

    public static bool BallisticMention(string? text) =>
        text is { Length: > 0 } && Regex.IsMatch(text, @"балісти|баллист|(?:іскандер|искандер)(?!\p{L}*\W{0,3}[кk](?![\p{L}]|\W?\d))|циркон|кн-?23|(?:високо)?швидкісн\w*\s+ціл|скоростн\w*\s+цел", O);

    // ── 🛡 Вороже ППО ───────────────────────────────────────────────────────────
    // «Попередньо, працює вороже ППО», «Робота ворожого ППО», «Відомо про роботу засобів ППО ворога»,
    // «Робота ППО в Курську», «вражеское ПВО» — це ППО РФ (по наших дронах), а не пуск по нас.
    static readonly Regex EnemyPpoRx = new(
        B + @"(?:ворож\w*|вражеск\w*|російськ\w*|русск\w*|рашист\w*|орківськ\w*)\s+(?:засоб\w*\s+)?(?:ппо|пво)" + E
        + "|" + B + @"(?:ппо|пво)\s+(?:ворога|врага|рф|росії|россии|рашистів|орків)" + E
        + "|" + B + @"(?:ппо|пво)\s+(?:в|у|во|над)\s+(?:курськ|курск|бєлгород|белгород|брянськ|брянск|воронеж|криму|крыму|ростов|таганрог|орл|липецьк|липецк)"
        // «Активні комплекси "С-400" на території курської області. Виходи у режимі ППО, без загроз» (25.11):
        // це їхнє ППО, а не пуск по нас — загроза балістики «з Курська» висіла до тайм-ауту.
        // Але не «С-400 у Брянській області» саме по собі: 25.11 22:51 «Відпрацювали 8 ракет РМ-48У з комплексу
        // "С-400" у Брянській області» — це удар по Києву, а не їхнє ППО.
        + "|" + B + @"(?:в|у)\s+режимі\s+(?:ппо|пво)" + E, O);
    /// Згадка ворожого ППО (будь-де в пості) — не плутати з «🛡 Працює ППО» (наше).
    public static bool EnemyPpoMention(string? text) => text is { Length: > 0 } && EnemyPpoRx.IsMatch(text);
    /// Пост «працює вороже ППО» як висновок: знімаємо загрозу балістики. Не рахується, коли
    /// це сам пост-загроза («Загроза балістики… або робота ворожої ППО»), пояснення («Чому
    /// оголошують тривогу під час роботи ворожої ППО?») чи «загроза триває».
    public static bool EnemyPpo(string? text) =>
        EnemyPpoMention(text) && text!.Length <= 220 && !text.Contains('?')
        && !BallThreatHead.IsMatch(text.TrimStart())
        && !Regex.IsMatch(text, @"загроз\w*\s+(?:трива|зберіга|актуальн)|тривога\s+трива|пуск\w*\s+(?:балісти|ракет)\s+(?:з|із)|летить|летять|курсом", O);

    static readonly Regex Both = new(@"^(?:обидва|обидві|оба|обе|двоє|двое|два|дві|две)\s+мінус\w*$", O);
    // Лише слово «мінус»: «Сумщина — 8х», «Харків - 2» — це скільки там цілей, а «ТЕЦ-6» — назва.
    const string ShotTail = @"(?:\s*[—–-]\s*|\s+)мінус\w*(?:\s+(?<n>\d{1,2}))?";
    static readonly Regex ShotAt = new(@"(?:^|\s)(?:на|над|біля|по)\s+(?<place>.+?)(?:" + ShotTail + @")\W*$", O);
    static readonly Regex ShotBare = new(@"^(?<place>(?-i:\p{Lu})[\p{L}'’ʼ\-]{2,}(?:\s(?-i:\p{Lu})[\p{L}'’ʼ\-]+)?)(?:" + ShotTail + @")\W*$", O);
    static Match PlaceShot(string line)
    {
        var l = Normalize(line).Trim();
        return ShotAt.Match(l) is { Success: true } m ? m : ShotBare.Match(l);
    }
    /// «Той що на Долинське – мінус» → «Долинське», «Ізюм мінус 2» → «Ізюм».
    public static string? ShotPlace(string line) =>
        PlaceShot(line) is { Success: true } m ? m.Groups["place"].Value.Trim() : null;
    /// Скільки збито в такому пості: «Ізюм мінус 2» → 2.
    public static int ShotPlaceCount(string line) =>
        int.TryParse(PlaceShot(line).Groups["n"].Value, out var n) && n > 0 ? n : 1;

    // «2 новые Р. Шаболды», «Новая шаболда», «+2 Р. Шахед», «Ещё 1 шахед» — це інші цілі, а не та, що летіла.
    static readonly Regex NewWord = new(@"^\W*\+\s*\d|(?<!\p{L})(?:ще|ещё|еще)\s+\d|(?<!\p{L})нов(?:ая|ые|ых|ый|а|і|ий|их)\s+(?:р\.|шаб|шах|бпла|реакт|дрон|ціл|цел|ударн)", O);
    public static bool NewTarget(string? text) => text is { Length: > 0 } && NewWord.IsMatch(text);

    // Сказано, що це НЕ реактивний: «ударних БпЛА», «шаболды» (реактивну пишуть «Р. Шаболда»), «звичайний».
    static readonly Regex Plain = new(@"(?<!\p{L})(?:ударн\w*|звичайн\w*|обычн\w*)|(?<!р\.\s?|р\.\s\s|реактивн\w{1,3}\s)шаболд", O);
    public static bool PlainDrone(string? text) => text is { Length: > 0 } && Plain.IsMatch(text);

    /// «По ракетам мінус», «По ракетам на сейчас минус» — ракети закінчились.
    public static bool MissilesDone(string line) =>
        Regex.IsMatch(Normalize(line).Trim(), @"^по\s+ракет\w*\s+(?:(?:наразі|зараз|на\s+сейчас|сейчас)\s+)?мінус\W*$", O);

    // Слова з великої, що не є назвою місця: початок речення.
    static readonly Regex StatusWord = new(@"^(?:кружл\w*|кружляє|почав|почала|досі|знову|так|все|він|вона|також|теж|ще|и|і|а|вже|зараз)$", O);

    /// Короткий статус без місця: «Почав кружляти», «досі кружляє» — про останню ціль каналу.
    /// Є назва («Куликівка - кружляє», «2х Славутич/Чернігів») — це вже звичайний пост про місце.
    public static bool CirclingStatus(string line)
    {
        var l = Normalize(line).Trim();
        if (l.Length > 40 || !Circling(l) || l.Contains('?')) return false;
        if (Regex.IsMatch(l, B + @"(?:над|біля|район\w*|околиц\w*)" + E + @"|сушк|авіац|\b(?:су|ту)-?\d", O)) return false;
        return Regex.Matches(l, @"(?-i:\p{Lu})[\p{L}'’ʼ\-]*").All(m => StatusWord.IsMatch(m.Value));
    }

    // ── Авіація ───────────────────────────────────────────────────────────────
    static readonly Regex Mig = new(@"(?:м[іи]г|mig)[-\s]?31", O);
    static readonly Regex Strategic = new(B + @"(?:ту|tu)[-\s]?(95|160|22)", O);
    static readonly Regex Tactical = new(B + @"(?:су|su)[-\s]?(24|25|30|34|35)", O);

    /// Нормальна назва літака з посту: «миг31к» → «МіГ-31К», «ту 95» → «Ту-95», інакше null.
    public static string? PlaneName(string text)
    {
        if (Mig.IsMatch(text)) return "МіГ-31К";
        // «Ту-22М3», а не «Ту-22» (12.12: «ЗЛІТ Ту-22»).
        if (Strategic.Match(text) is { Success: true } s) return "Ту-" + s.Groups[1].Value + (s.Groups[1].Value == "22" ? "М3" : "");
        return Tactical.Match(text) is { Success: true } t ? "Су-" + t.Groups[1].Value : null;
    }

    /// Підпис для цілі-авіації: МіГ і Ту — своя назва (це не «пуски КАБ»), Су й «петухи» — КАБ.
    public static string AviationLabel(string text) =>
        Mig.IsMatch(text) || Strategic.IsMatch(text) ? PlaneName(text)! : "пуски КАБ";

    static readonly Regex Landed = new(
        @"(?:м[іи]г|mig)[-\s]?31[^.\n]{0,30}(?:сів|сіли|сел|сели|посадк|приземл|на\s+аеродром)|(?:посадк|приземл|відбій|отбой)[^.\n]{0,25}(?:м[іи]г|mig)[-\s]?31", O);
    /// «МіГ-31К сів», «Відбій по МіГу» — загроза «Кинжалів» минула.
    public static bool CarrierLanded(string text) => Landed.IsMatch(text);

    static readonly Regex KabWord = new(B + @"(?:каб|каби|кабы|кабів|кабов|кабами|кабом|фаб|умпк|умпб)" + E, O);
    static readonly Regex RocketWord = new(@"ракет|крилат|крылат|калібр|калибр|х-?\d{2,3}", O);
    static readonly Regex KinzhalWord = new(@"кинжал|кинджал", O);
    static readonly Regex MlrsWord = new(B + @"(?:рсзо|рсзв|смерч|ураган|торнадо)" + E, O);
    static readonly Regex Threatened = new(@"заход\w*\s+на\s+пуск|на\s+пускові|на\s+пусковые|загроз\w*\s+(?:повторн\w*\s+)?пуск|угроз\w*\s+(?:повторн\w*\s+)?пуск", O);
    /// Скільки крилатих ракет у хвилі за постом про пуски: найбільше число перед «ракет» («+ пуски ще 8… Вже
    /// очікуємо 20» → 20, «очікуємо близько 36 крилатих ракет» → 36). Назви техніки («Ту-160», «Х-101») — не число.
    public static int? MissileWave(string text)
    {
        var low = text.ToLowerInvariant();
        // «До 20 крилатих ракет залишаються в повітряному просторі», «Загалом у повітрі вже близько 30 ракет» — теж розмір хвилі.
        if (!Regex.IsMatch(low, @"пуск|запуск|очіку|ожида|(?:у|в)\s+повітр|загалом|всього|в\s+воздух") || DroneLaunch.IsMatch(low) || KabWord.IsMatch(low)
            || Regex.IsMatch(low, @"баліст|баллист|іскандер|искандер|кинджал|кинжал|циркон")) return null;
        low = StripCraft(low);
        int best = 0;
        // «вже близько 10 ранку ракети можуть зайти» (1.12 06:31) — година, а не кількість.
        foreach (Match m in Regex.Matches(low, @"(?<![\d:.])(\d{1,3})\s*(?:х\s*)?(?:(?!ранку|вечора|ночі|хвилин|годин|км)[\p{L}'ʼ\-]+\s+){0,2}(?:ракет|кр(?!\p{L})(?!\.?\s*р[іи]г))"))
            if (int.TryParse(m.Groups[1].Value, out var n) && n is > 1 and <= 200 && n > best) best = n;
        return best > 0 ? best : null;
    }
    /// Прибрати назви техніки: «Ту-160», «зТу-160» (1.12 08:54 — без пробілу стало «хвиля 160»), «Х-101», «Су-34», «МіГ-31К».
    public static string StripCraft(string low) =>
        Regex.Replace(low, @"(?:ту|tu)[-\s]?(?:95|160|22|142)\p{L}*|(?<![\p{L}\d])(?:су|su|м[іи]г|mig|х|x|kh|кх|с|s|ан|іл|ил|іскандер|искандер)[-\s]?\d{1,3}\p{L}*", " ");
    static readonly Regex Expect = new(@"(?:у\s+разі|в\s+случае|на\s+випадок)\s+(?:\p{L}+\s+)?пуск\w*|очіку\w*\s+(?:на\s+)?(?:\p{L}+\s+)?пуск\w*|ожида\w*\s+(?:\p{L}+\s+)?пуск\w*|до\s+пуску|можлив\w*\s+пуск\w*"
        // 12.12: «Загроза пусків ракет Х-22 найближчим часом», «Висока вірогідність пусків», «Ту-22М3 на пускових рубежах»,
        // «очікуємо до 8х ракет Х-32» — ракети ще не летять, а бот писав «УВАГА — ПУСК ~8 РАКЕТ».
        + @"|(?:загроз|угроз)\w*\s+(?:\p{L}+\s+)?пуск\w*|(?:вірогідн|ймовірн|імовірн|вероятн)\w*\s+(?:\p{L}+\s+)?пуск\w*|пусков\w*\s+рубеж\w*|рубеж\w*\s+пуск\w*"
        + @"|(?:очіку|ожида)\w*\s+(?:до\s+|близько\s+|около\s+)?\d+\s*х?\s+(?:\p{L}+\s+){0,2}?ракет", O);
    /// Пост про Х-22/32 / Ту-22М3 («Загроза застосування ракет Х-22/32», «4 Ту-22М3 на пускових»).
    public static bool Kh22Mention(string text) { var low = text.ToLowerInvariant(); return Kh22.IsMatch(low) && !DroneLaunch.IsMatch(low); }
    /// Х-22/32 з Ту-22М3: від пуску до цілі 5–10 хв (12.12: «до пуску ще є час», «до підльоту ракет буде час»).
    static readonly Regex Kh22 = new(@"(?<![\p{L}\d])(?:х|x|kh)[-\s]?(?:22|32)(?!\d)|(?<!\p{L})(?:ту|tu)[-\s]?22", O);
    static readonly Regex DroneLaunch = new(@"шахед|шахід|бпла|дрон|геран|мопед|балалайк", O);

    /// Заголовок і пояснення для поста про пуск / зліт: щоб не було «ПУСКИ РАКЕТ/КАБ»,
    /// а прямо те, що сталось, і що робити саме з цим засобом.
    public static (string head, ThreatKind kind, string advice) LaunchInfo(string text, int? count)
    {
        var low = text.ToLowerInvariant();
        // «У разі пусків крилатих ракет…», «Очікуємо на пуски Х-101 з 10:00» — пусків ще НЕМА (11.12 06:11 і 08:22:
        // зліт Ту-160 і очікування пішли як «ПУСК ~5 РАКЕТ» / «ПУСКИ РАКЕТ»).
        bool expected = Expect.IsMatch(low);
        bool launchWord = Regex.IsMatch(Expect.Replace(low, " "), @"пуск(?!ов(?:их|ых|і|ые|ий|ый|ого|ому|им|ым)(?!\p{L}))|запуск");
        if (KinzhalWord.IsMatch(low) && launchWord)
            return ("ПУСК «КИНЖАЛА»", ThreatKind.Ballistic, "☄ До цілі лічені хвилини — негайно в укриття.");
        if (Mig.IsMatch(low) || KinzhalWord.IsMatch(low))
            return ("ЗЛІТ МіГ-31К", ThreatKind.Ballistic, "🛫 Носій «Кинжалів». Ракетна небезпека по всій Україні, поки він у повітрі — будьте в укритті.");
        bool kh22 = Kh22.IsMatch(low) && !DroneLaunch.IsMatch(low);
        // Ту-22М3 на рубежах / «загроза пусків Х-22»: ракети ще не летять, але від пуску до цілі — 5–10 хв.
        if (kh22 && !launchWord && (expected || Strategic.IsMatch(low) || RocketWord.IsMatch(low)))
            return Regex.IsMatch(low, @"зл[іе]т|взл[её]т|вил[ье]т|вылет") && !Regex.IsMatch(low, @"рубеж|найближч|ближайш|вірогідн|ймовірн|вероятн")
                ? ($"ЗЛІТ {PlaneName(low) ?? "Ту-22М3"}", ThreatKind.Missile, "🛫 Ту-22М3 — носії Х-22/32. До пускових рубежів ще час, але від пуску до цілі лише 5–10 хв — стежте за картою.")
                : ("ОЧІКУЮТЬСЯ ПУСКИ Х-22/32", ThreatKind.Missile, "⚠️ Пусків ще нема, але Х-22/32 долітають за 5–10 хв — будьте ближче до укриття.");
        if (kh22 && launchWord && !KabWord.IsMatch(low))
            return (count is { } k ? $"ПУСК ~{k} Х-22/32" : "ПУСКИ Х-22/32", ThreatKind.Missile, "☄ Надзвукові ракети: до цілі 5–10 хв — негайно в укриття.");
        if (expected && !launchWord && RocketWord.IsMatch(low) && !DroneLaunch.IsMatch(low) && !Regex.IsMatch(low, @"зл[іе]т|взл[её]т|вил[ье]т|вылет|в\s+повітр|в\s+воздух"))
            return ("ОЧІКУЮТЬСЯ ПУСКИ РАКЕТ", ThreatKind.Missile, "🛫 Пусків ще нема. Стежте за картою — до підльоту ракет буде час.");
        if (Strategic.IsMatch(low) && !launchWord)
            return ($"ЗЛІТ {PlaneName(low)}", ThreatKind.Missile, "🛫 Стратегічна авіація — носії крилатих ракет. Стежте за картою, до пуску ще є час.");
        if (DroneLaunch.IsMatch(low))
            return (count is { } c ? $"ПУСК ~{c} ШАХЕДІВ" : "ПУСК ШАХЕДІВ", ThreatKind.Drone, "⚠️ Летять на Україну — очікуйте появу на карті.");
        bool kab = KabWord.IsMatch(low), rocket = RocketWord.IsMatch(low);
        if (kab && Threatened.IsMatch(low))
            return ("ЗАГРОЗА ПУСКІВ КАБ", ThreatKind.Kab, "💣 Авіація заходить на пуски. КАБ летить 40–70 км — будьте ближче до укриття.");
        if (kab && rocket)
            return ("ПУСКИ КАБ І РАКЕТ", ThreatKind.Missile, "⚠️ Подалі від вікон, в укриття.");
        if (kab)
            return ("ПУСКИ КАБ", ThreatKind.Kab, "💣 КАБ долітає за 1–2 хв — негайно в укриття, подалі від вікон.");
        if (rocket)
            return (count is { } r ? $"ПУСК ~{r} РАКЕТ" : "ПУСКИ РАКЕТ", ThreatKind.Missile, "🚀 Прямують на Україну — очікуйте появу на карті.");
        if (MlrsWord.IsMatch(low))
            return ("ПУСКИ РСЗВ", ThreatKind.Ballistic, "⚠️ Прифронтові громади — негайно в укриття.");
        if (Strategic.IsMatch(low))
            return ($"ПУСК З {PlaneName(low)}", ThreatKind.Missile, "🚀 Прямують на Україну — очікуйте появу на карті.");
        if (Tactical.IsMatch(low))
            return ("АКТИВНІСТЬ ТАКТИЧНОЇ АВІАЦІЇ", ThreatKind.Kab, "✈ Можливі пуски КАБ — будьте ближче до укриття.");
        // «Заходят на пуски по Козачке/Золочеву» — тактична авіація біля кордону (КАБ), а не «ракетна небезпека»
        // на всю країну (27.11 09:03 і 15:45).
        if (Regex.IsMatch(low, @"заход\w*\s+на\s+пуск|летит\w*\s+на\s+пуск|на\s+пускови\w*\s+рубеж"))
            return ("АВІАЦІЯ ЗАХОДИТЬ НА ПУСКИ", ThreatKind.Kab, "💣 Ймовірні пуски КАБ — прифронтовим громадам бути ближче до укриття.");
        return ("РАКЕТНА НЕБЕЗПЕКА", ThreatKind.Missile, "⚠️ Будьте в укритті, стежте за картою.");
    }
}
