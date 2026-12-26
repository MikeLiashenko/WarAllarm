using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

// ── WarAlarm · ☄ загроза балістики по областях ───────────────────────────────
// «Загроза балістики з Брянська» — ракети ще немає, але секунди вирішують: тривога в
// областях, яких це стосується (бот, застосунок, міські й новинний канали), доки:
//   • «Відбій загрози балістики» / «по балістиці чисто»;
//   • «працює вороже ППО» — це ППО РФ збиває наші дрони, а не пуск по нас: тривогу знімаємо
//     й кажемо про це (🛡 Працює вороже ППО);
//   • [Ttl] без нових постів.
// Області — англ. назви полігонів (як ключі OfficialAlerts.ByPolygon і OblastLookup у застосунку).
public static class BallisticAlert
{
    public static readonly TimeSpan Ttl = TimeSpan.FromMinutes(20);
    /// Скільки показувати «🛡 Працює вороже ППО — загрозу знято».
    public static readonly TimeSpan PpoShow = TimeSpan.FromMinutes(10);
    /// Після відбою / ворожого ППО запізнілі перепости «загрози» не піднімають тривогу знову.
    static readonly TimeSpan Quiet = TimeSpan.FromMinutes(3);
    /// Загальнонаціональний канал, район пуску не з таблиці — області в межах цієї досяжності.
    const double ReachKm = 420;
    /// Місцевий канал пише про загрозу «з X»: його область — лише якщо X не надто далеко.
    const double LocalReachKm = 560;
    // «Циркон» з Воронежа / Міллерового дістає до Києва: 14.10 04:37:51 київський канал дав «Загроза БАЛІСТИКИ» (пуск з
    // Воронежа), а бот лишив «області невідомі» — о 04:39 ракети вже летіли на Київ.
    const double ZirconReachKm = 800;

    // Flown — у цю загрозу по області вже летіла балістика («Балістика на Київ»): «працює вороже ППО» після неї —
    // це не «схоже, не пуски по нас» (10.12 20:19: так написали в Київ після 8 балістичних по столиці).
    sealed record Entry(DateTime Since, DateTime Last, string? From, string Source, bool Low = false, bool Flown = false, DateTime FromAt = default)
    {
        /// Коли загроза стала саме з цього району пуску (нова «з Таганрогу» поверх брянської).
        public DateTime FromSince => FromAt == default ? Since : FromAt;
    }
    static readonly object Gate = new();
    static readonly Dictionary<string, Entry> Active = new();
    static readonly Dictionary<string, (DateTime at, bool ppo, string? from)> CancelledAt = new();
    /// Коли знято загрозу з цього району пуску (будь-де): пізній перепост агрегатора «з Бєлгорода» після відбою — не нова.
    static readonly Dictionary<string, DateTime> SiteCancelled = new();
    /// Коли хтось прямо написав відбій загрози з цього району пуску.
    static readonly Dictionary<string, DateTime> SiteClearSaid = new();
    // Відбій, коли в області загроза вже не діяла: області → коли; «по всіх» (без областей) — окремо.
    static readonly Dictionary<string, DateTime> LateClear = new();
    static DateTime _allClear = DateTime.MinValue;
    // Райони пуску загроз, знятих останньою відміною: «Загроза з Таганрогу» після зняття брянської — не перепост.
    static string[] _clearedFrom = Array.Empty<string>();
    static bool OtherSite(string? from) => from is not null && _clearedFrom.Length > 0 && !_clearedFrom.Contains(from);
    // Після «працює вороже ППО» ті самі «Загроза балістики з Брянська» ще кілька хвилин доходять від повільніших
    // каналів (30.11 22:11: @nashe_ppo_monitoring повторив свій пост 22:07 рівно через 3 хв після ППО — друга
    // тривога в Київ). Нова тривога в цей час — лише коли прямо сказано, що знову/новий пуск.
    static readonly TimeSpan QuietPpo = TimeSpan.FromMinutes(15);
    // Канал повторює свою ж «Балістична загроза з Брянська» вже після відбою (29.11 02:43 @raketa_trevoga — той самий
    // пост, що о 02:17, коли всі писали «відбій») — не нова загроза.
    static readonly Dictionary<string, DateTime> SourceRaised = new(StringComparer.OrdinalIgnoreCase);
    static readonly TimeSpan SelfRepost = TimeSpan.FromMinutes(30);
    static readonly Regex Renewed = new(@"повторн|знову|знов(?!\p{L})|ще\s+раз|нов\p{L}*\s+(?:загроз|пуск)|ще\s+одн|пуск(?:и|ів)?\s+(?:зафіксован|був|відбувся)|повторно|снова|опять", RegexOptions.IgnoreCase);
    // Остання відміна через вороже ППО: які області й коли.
    static DateTime _ppoAt = DateTime.MinValue;
    static string[] _ppoOblasts = Array.Empty<string>();

    // Куди зазвичай б'ють із району пуску (де тоді вмикають тривогу); інші — за [ReachKm].
    static readonly string[] North = { "Chernihiv", "Sumy", "Kiev", "Kiev City" };
    static readonly string[] NorthEast = { "Sumy", "Chernihiv", "Kharkiv", "Poltava", "Kiev", "Kiev City" };
    static readonly string[] East = { "Kharkiv", "Sumy", "Poltava", "Dnipropetrovs'k" };
    static readonly string[] EastFar = { "Kharkiv", "Sumy", "Poltava", "Luhans'k", "Donets'k", "Dnipropetrovs'k" };
    static readonly string[] SouthEast = { "Donets'k", "Zaporizhzhya", "Dnipropetrovs'k", "Kharkiv" };
    static readonly string[] South = { "Kherson", "Mykolayiv", "Odessa", "Zaporizhzhya", "Dnipropetrovs'k" };
    static readonly Dictionary<string, string[]> SiteReach = new()
    {
        ["Брянськ"] = North, ["Смоленськ"] = North, ["Орел"] = North, ["Курськ"] = NorthEast, ["Липецьк"] = NorthEast,
        ["Бєлгород"] = East, ["Воронеж"] = EastFar,
        ["Ростов"] = SouthEast, ["Таганрог"] = SouthEast, ["Міллерово"] = SouthEast, ["Донецьк"] = SouthEast,
        ["Луганськ"] = SouthEast, ["Маріуполь"] = SouthEast, ["Бердянськ"] = SouthEast,
        ["Крим"] = South, ["Джанкой"] = South, ["Саки"] = South, ["Севастополь"] = South, ["Чорне море"] = South,
    };

    // ── Що це за пост ────────────────────────────────────────────────────────────
    public enum Kind { None, Threat, Clear, EnemyPpo, Lower }
    const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    // «По балістиці без загроз», «загрозу балістики знято», «загроза минула».
    static readonly Regex ClearMore = new(@"(?:балісти|баллист|швидкісн)\w*\W{0,3}(?:\w+\s+){0,2}?без\s+загроз|без\s+загроз\w*\s+(?:по\s+)?балісти"
        + @"|загроз\w*\s+(?:\w+\s+){0,2}?(?:минул|знят|скасован|зникл)|(?:знят|скасован)\w*\s+загроз\w*\s+(?:\w+\s+)?балісти", O);
    // «По балістиці ймовірно ППО» — це те саме, що «вороже ППО».
    static readonly Regex PpoOfBallistic = new(@"(?:балісти|баллист)\w*\W{0,3}(?:\w+\s+){0,2}?(?:ппо|пво)(?!\p{L})", O);
    // Не живі сигнали: оцінки, підсумки, поради на вечір.
    // «уважно найближчу годину-дві до загрози балістики», «Починаючи з 01:30 підвищена загроза» — прогноз, не сигнал.
    // «вночі» — окремим словом: «Загроза балістики з пів|ночі» (офіційне «з півночі») — жива загроза, а не прогноз.
    static readonly Regex NotLive = new(@"оцінка|за добу|минулої ночі|цієї ночі|(?<!\p{L})вночі|ймовірність застосування|запас|закликаєм|рекоменду|не перебувати"
        + @"|найближч\w*\s+(?:годин|час)|годину-дві|починаючи\s+з", O);
    /// Прогноз / планування / запаси, а не пуск зараз (24.11: «Попередження про застосування ворогом
    /// балістичного озброєння протягом 48 годин… Увага таким районам», «Підвищена на балістику протягом
    /// ночі» вмикали «☄ Загроза балістики» по Київщині; «До 20 балістичних ракет в Брянську», «ворог вже
    /// підготувався до чергової атаки» — «☄ БАЛІСТИКА ЛЕТИТЬ» для каналів півдня).
    // 25.11: «Розвідка США попереджає про високу загрозу масованого удару балістикою по Києву та області
    // протягом найближчих 48 годин» — теж прогноз.
    // 29.11 21:41–22:21: «можливий балістичний обстріл Києва цієї/наступної ночі», «впродовж 2х діб», «у наступні
    // 48 годин» вмикали ☄ по Київщині без жодного пуску.
    // «Сьогодні загроза по балістиці актуальна» (1.12 00:26, @shahedradar) — нагадування на день, не пуск.
    // «Є інформація про можливий російський ракетний удар вранці по Києву» (1.12 08:40) — два слова між «можливий» і «удар».
    public static readonly Regex Forecast = new(@"на\s+наступн\p{L}*\s+\d|наступн\p{L}*\s+(?:\d+\s*-?х?\s+)?(?:діб|доб|годин|днів|дні)|наступн\p{L}*\s+пар\p{L}*\s+дн|завершу\p{L}*\s+підготовк|завершает\s+подготовк|найближчими|бойов\p{L}*\s+готовн|балісти\p{L}*\s+готов|можлив\p{L}*\s+застосуванн|не\s+виключаю|(?<!\p{L})pinned(?!\p{L})"
        // «Напамʼятаю про 7х бортів Ту-95мс на Оленьї, 12х Калібрів в морі, балістику і різні шахеди» (19.11 22:33) — на ніч.
        + @"|нап\p{L}*мʼ?.?ята\p{L}*\s+про|нагаду\p{L}*\s+про"
        + @"|загроз\p{L}*\s+(?:\p{L}+\s+){0,3}?актуальн|сьогодні\s+(?:\p{L}+\s+){0,2}?загроз|(?:впродовж|протягом|в\s+течение|у\s+наступн\w*|в\s+наступн\w*|в\s+ближайш\w*)\s+(?:\d+\s*х?\s+)?(?:ночі|ноч|годин|час|доби|діб|сут|дня|днів|дней|тижн)"
        + @"|(?:цієї|ціеї|цiєї)\s*(?:/|чи|або|і|та)\s*наступн\w*\s+ноч|наступн\w*\s+ноч|следующ\w*\s+ноч|можлив\w*\s+(?:\p{L}+\s+){0,2}?(?:балістичн\w*\s+)?(?:обстріл|удар|атак)|протягом\s+(?:найближч\w*\s+)?(?:\d+\s+)?(?:ночі|ноч|годин|доби|діб|дня|днів|тижн)"
        + @"|(?:по\s+)?балісти\w*\s+тиша|найближч\w*\s+(?:\d+\s+)?(?:годин|ноч|дн|доб|тижн)|найближч\w*\s+(?:\w+\s+)?(?:ноч|дн|доб|тижн)|розвідк\w*\s+(?:сша|британ)|загроз\w*\s+масованого|на\s+(?:цю|найближчу)\s+ніч|сьогодні\s+вночі|до\s+ранку"
        + @"|увага\s+таким|ворог\s+планує|планує\s+(?:завдати|удар)|готу[єю]т?ься|підготува\w*|готові\s+до|в\s+наявності"
        + @"|(?:^|\n)\s*до\s+\d+\s+(?:\p{L}+\s+)?(?:балістичн|ракет)"
        // 26.11 21:21: «Цього вечора/ночі також уважно до можливих балістичних загроз» — прогноз на ніч,
        // а пішло «☄ Загроза балістики» в канал Києва.
        + @"|цього\s+вечора|ціє[їй]\s+ночі|вечора\s*/\s*ночі|(?:цю|сьогоднішню|наступну)\s+ніч|уночі\s+(?:можлив|ймовірн)"
        + @"|уважн\w*\s+до\s+(?:\p{L}+\s+){0,2}(?:балісти|загроз)|можлив\w*\s+(?:\p{L}+\s+)?(?:балісти\w*\s+)?загроз|ймовірн\w*\s+загроз"
        // 15.12 20:44 «На рахунок ночі, сьогодні кота не буде, є попередження по балістиці» (@monitoring_kyiv) — про ніч, не пуск зараз.
        + @"|рахунок\s+ноч|щодо\s+ноч|кота\s+не\s+буде|(?:упродовж|протягом|впродовж)\s+ночі\s+зберігаєт"
        // 25.12, перемир'я до 23:00: «Сьогодні після 23:00 підвищена загроза балістичного удару», «Після 23:01 цього дня висока загроза»,
        // «Ймовірне застосування балістики після завершення перемирʼя», «вже запланувала атаку», «По даним розвідки… існує загроза» —
        // 8 хибних «☄ Загроза балістики» вдень (13:27–19:18).
        + @"|(?:після|после)\s+(?:\d{1,2}[:.]\d{2}|завершенн|окончани|перемир)|заплану\p{L}*|дан\p{L}*\s+розвідк"
        + @"|этой\s+ночью|сегодня\s+ночью|этим\s+вечером|на\s+эту\s+ночь|возможн\w*\s+(?:\p{L}+\s+)?угроз", O);

    /// Новина постфактум, а не пуск зараз (26.11 08:59: «🗞 У Києві внаслідок російської атаки балістичними
    /// ракетами постраждали 7 людей» вмикало «☄ Загроза балістики» по Києву).
    // «Восемь баллистических ракет несколько дней назад ударили по Дарницкой ТЭЦ» (30.11 18:26) — новина.
    static readonly Regex AfterNews = new(@"(?:впала|упала|впали|упали)\s+на\s+(?:територ|білорус|полі)|^\W*🗞"
        // Ніч 14.10: «Щодо балістичного удару по Києву не було попередження… — Зеленський», «Балістика може бити без
        // попередження ще мінімум кілька тижнів»; 7.10 «Кременчук зазнав комбінованого удару… балістичними» — новини.
        + @"|зеленськ|зеленск|не\s+було\s+попереджен|попереджен[^.\n]*\s+не\s+було|без\s+попереджен\p{L}*\s+(?:від|ще|от|еще|ещё)|(?<!\p{L})зазна(?:в|ла|ло|ли)(?!\p{L})|(?:був|була)\s+відбій"
        + @"|(?:кілька|декілька|несколько|пару)\s+(?:днів|дней|тижнів|недель)\s+(?:тому|назад)|(?<!\p{L})(?:вдарил|ударил|влучил|поцілил)\p{L}*|(?<!\p{L})(?:увійшл|прилетіл|влетіл|зайшл)\p{L}*\s+(?:в|у|по)\s+(?!укритт)|(?<!\p{L})(?:був|була|було|були|был|была|были)\s+під\s+(?:обстріл|удар|атак)|(?<!\p{L})(?:уражен|поражен)\p{L}*|(?:було|сталос\p{L}*)\s+влучан|під\s+завал|внаслідок|в\s+результаті|постраждал|загинул|поранен|травмован|наслідк|зруйнован|пошкоджен"
        + @"|пострадал|погиб|ранен|последстви"
        // «Влучання балістичної ракети по мосту в Києві в білий робочий день… 23.12.2026» (24.12 00:17) — допис про вчора.
        + @"|влучанн[^\n]*(?<!\d)\d{1,2}\.\d{1,2}\.\d{4}|(?<!\p{L})білий\s+(?:\p{L}+\s+)?день"
        // «Дрони атакували підприємство в російському Великому Новгороді… виробництвом ракет «Іскандер-М»» (12.12 10:10) —
        // новина про завод, а бот писав «☄ Загроза балістики Волинь».
        + @"|(?<!\p{L})(?:атакувал|атаковал)\p{L}*|виробництв|производств|підприємств|предприяти"
        // 13.12 14:54 «рф перекинула ядерну зброю до Калінінграда… боєголовки для комплексів «Іскандер»» (@kievinform_ua1),
        // 15.12 14:12 «Офіс доньки путіна оточили установками С-300… з урахуванням розробок балістичних ракет» (@vin_info_ppo),
        // 15.12 22:23 «Дніпро. Також удари балістикою 🚀 Є загиблі» (@kharkov_media) — новини, а «☄ Загроза балістики» вмикалась.
        + @"|загибл|жертв|ядерн|боєголов|боеголов|розмістил|розміщ|размести|установками|будівництв|розробк|кільц\p{L}*\s+ппо|(?<!\p{L})мзс(?!\p{L})|(?<!\p{L})удари\s+балісти|завдал\p{L}*\s+(?:\p{L}+\s+){0,2}удар", O);

    static readonly Regex Chatty = new(@"добр\w*\s+(?:вечір|вечора|ранку|ранок|день|дня|ніч)|добраніч|на\s+добраніч|шановн|друзі|панство|нагада\w*\s+(?:за|про)\s+збір"
        + @"|(?:^|\s)збір|донат|дякую|дякуємо|підтримк|без\s+кота|бажаю|спокійної|тихої|добрый\s+вечер|друзья|спасибо", O);

    // Три стани загрози (так задумано):
    //   • «очікуємо на відбій», «буде відбій», «відбій загрози» — знімаємо;
    //   • «чисто по балістиці», «поки без цілей / без фіксації», «поки тиша» — ЗНИЖУЄМО до 2 ⭐ (ракет зараз немає,
    //     але загроза пуску ще діє: 5.12 03:47 «Чисто по балістиці» посеред другого залпу по Києву);
    //   • нова «Загроза» / «Ще балістика на Київ» — знову повна (4 ⭐).
    static readonly Regex WaitClear = new(@"(?:очіку\p{L}*|чека\p{L}*|жд\p{L}*)\s+(?:на\s+)?(?:відбо|відбій|отбо)|(?<!\p{L})(?:буде|будет)\s+(?:відбій|отбой)", O);
    static readonly Regex LowerRx = new(@"без\s+фіксац|поки\s+(?:\p{L}+\s+)?(?:без\s+(?:ціл|загроз|пуск)|тиша|чисто)|(?:балісти|баллист|швидкісн)\p{L}*\W{0,3}(?:\p{L}+\s+){0,3}?(?:тиша|все(?!\p{L}))", O);
    static readonly Regex StrikeNow = new(@"(?:удар|приліт|прильот|вибух)\p{L}*\s+(?:від\s+)?(?:балісти|баллист)\p{L}*\s+по\s+[^.!?\n]*без\s+фіксац", O);
    static readonly Regex NoneRx = new(@"не\s+вбача\p{L}*[^.!?\n]*загроз|(?:ніяких|жодних)\s+загроз|(?:ймовірн|вірогідн)\p{L}*\s+рсзв", O);
    /// Для областей: речення лише про крилаті / шахеди — не про балістику («групи Калібрів у напрямку Тернопільщини.
    /// Триває загроза балістики», 20.11 06:37 — ☄ загорялась на Тернопільщині).
    static string BallisticPart(string text)
    {
        var parts = Regex.Split(text, @"(?<=[.!?\n])\s+|\n").Where(x => x.Trim().Length > 0).ToList();
        if (parts.Count < 2 || !parts.Any(Slang.BallisticMention)) return text;
        return string.Join("\n", parts.Where(x => Slang.BallisticMention(x) || !OtherWeapon.IsMatch(x)));
    }
    static readonly Regex OtherWeapon = new(@"калібр|калибр|х-?\s*(?:101|59|69|22|555)|крилат|крылат|шахед|шахєд|бпла|реактив|дрон|мопед|🛵|геран", O);
    static readonly Regex IfWord = new(@"(?<!\p{L})(?:якщо|если)(?!\p{L})", O);
    // «Загроза застосування високошвидкісних цілей» (@UkraineAlarmSignal) — сповіщення однієї громади, і 1.12 та 5.12
    // воно йшло за крилатими (Вільшани → Скороходове → Магдалинівка → Олександрія → Новий Буг → Умань → Біла Церква):
    // ☄ «Загроза балістики» на всю Полтавщину/Черкащину/Київщину — хибна. Балістику й так пишуть монітори.
    static readonly Regex OfficialFast = new(@"загроз\p{L}*\s+застосування\s+високошвидкісн", O);
    // «Скоро буде балістична загроза» (02:04 @PoltavaRanger), «на тревогу по баллистике реагируем» (02:06),
    // «по балістиці вікно максимум година» (06:36 @Northern_Sich_ukr) — розмова/прогноз, а не загроза зараз.
    static readonly Regex Chatter = new(@"скоро\s+(?:\p{L}+\s+)?(?:буде|будет)|реагу\p{L}*|реагир\p{L}*|без\s+прям\p{L}*|нікуди\s+(?:\p{L}+\s+)?не\s+дінеться|не\s+розслабля|через\s+(?:декілька|кілька|пару)\s+годин|(?<!\p{L})вікно(?!\p{L})|окно\s+(?:по|на)|якщо\s+(?:\p{L}+\s+){0,2}?(?:буде|запуст)|если\s+(?:\p{L}+\s+){0,2}?(?:будет|запуст)", O);
    /// Ракета вже летить («Ще балістика на Київ», «спуск балістики», «курсом на») — це не перепост загрози після
    /// відбою, а новий пуск: тиша після відбою його не глушить (5.12 03:47: «відбій» серед другого залпу по Києву).
    static readonly Regex Flying = new(@"(?:балісти|баллист)\p{L}*\s+(?:\p{L}+\s+)?(?:на|в\s+напрямку|курсом)\s+\p{Lu}|спуск|курсом\s+на|ще\s+(?:\d+\s*х?\s+)?(?:балісти|баллист)|(?:ещё|еще)\s+(?:\d+\s*х?\s+)?баллист", O);

    public static Kind Classify(string text)
    {
        if (Slang.EnemyPpo(text)) return Kind.EnemyPpo;
        if (!Slang.BallisticMention(text)) return Kind.None;
        if (OfficialFast.IsMatch(text) && !Regex.IsMatch(text, @"балісти|баллист|іскандер|искандер|кн-?23", O)) return Kind.None;
        if (PpoOfBallistic.IsMatch(text) && text.Length <= 220 && !text.Contains('?')) return Kind.EnemyPpo;
        // «Загроза зберігається. Локаційно всюди чисто по балістиці» (26.11) — не відбій і не нова загроза:
        // що діє — хай діє, нового не вмикаємо.
        if (Regex.IsMatch(text, @"загроз\w*\s+(?:\w+\s+){0,2}?зберіга|угроз\w*\s+(?:\w+\s+){0,2}?сохраня|зберіга\w*\s+(?:\w+\s+){0,1}?загроз|сохраня\w*\s+(?:\w+\s+){0,1}?угроз", O)) return Kind.None;
        // Вечірній допис монітора (26.11 22:49 @monitoring_kyiv: «Добрий вечір… На ніч зберігається загроза
        // балістики, тому поки без кота… нагадаю за збір») — розмова, а не сигнал. Живий сигнал — коротко й по суті.
        if (Chatty.IsMatch(text) && (text.Length > 160 || text.Count(c => c == '\n') >= 3)) return Kind.None;
        // «Швидкісні цілі в Суджанському районі, Курщини. Ймовірно РСЗВ» (14.10 07:04), «Не вбачаю ніяких загроз балістики».
        if (NoneRx.IsMatch(text)) return Kind.None;
        // «❗Знову удар балістикою по Києву без фіксації» (14.10 22:45) — б'ють просто зараз, а «без фіксації» знижувало тривогу.
        if (text.Length <= 160 && StrikeNow.IsMatch(text) && !AfterNews.IsMatch(text)) return Kind.Threat;
        if (WaitClear.IsMatch(text) && !IfWord.IsMatch(text)) return Kind.Clear;
        if (ThreatTracker.BallisticClear.IsMatch(text) || ClearMore.IsMatch(text) || LowerRx.IsMatch(text))
            return HardClear.IsMatch(text) && !IfWord.IsMatch(text) ? Kind.Clear : Kind.Lower;
        // «На ніч зберігається загроза балістики» — прогноз; але «загроза балістики лишається… а от на ніч
        // ховаємся» (25.11 22:51, одразу після удару) — живе: дивимось лише перший абзац.
        var head = text.Replace("\r", "").Split("\n\n")[0];
        if (Regex.IsMatch(head, @"на\s+(?:всю\s+)?ніч(?!\p{L})", O)) return Kind.None;
        return text.Length <= 400 && Slang.BallisticThreat(text) && !NotLive.IsMatch(text) && !Forecast.IsMatch(text) && !AfterNews.IsMatch(text)
               && !Chatter.IsMatch(text) ? Kind.Threat : Kind.None;
    }

    /// Район пуску з поста («з Таганрогу», «з району Брянської області»).
    // «Словʼянськ (Донецька обл.)» — місце загрози, а не «район пуску Донецьк»: назви областей не беремо.
    public static (string name, double lat, double lon)? SiteOf(string text) =>
        LaunchSites.FromText(ThreatParser.FromOf(text) ?? Regex.Replace(text, @"\(?[\p{L}'’ʼ-]+[сц]ьк\w*\s+обл\w*\.?\)?", " ", O));

    // Названі в пості області: «(Харківська обл.)», «Харківщина», «у Києві».
    static string[] Mentioned(string text)
    {
        var low = text.ToLowerInvariant();
        var set = new HashSet<string>();
        foreach (var (stem, canon) in Geo.Oblasts)
            if (low.Contains(stem[..Math.Max(4, stem.Length - 3)]) && OblastGeo.EnName(canon) is { } en) set.Add(en);
        // «Харківська обл.» і «Донецька обл.» (-цька): 27.11 «Словʼянськ (Донецька обл.)» не впізнавалось —
        // «Донецьк» ставав районом пуску, і загроза йшла ще на Запоріжжя, Дніпро й Харківщину.
        foreach (Match m in Regex.Matches(text, @"([А-ЯІЇЄҐ][\p{L}'’ʼ-]+[сц]ьк)(?:а|ої|ій|у)\s+обл", O))
            foreach (var canon in Geo.Oblasts.Values.Distinct())
                if (canon.StartsWith(m.Groups[1].Value, StringComparison.OrdinalIgnoreCase) && OblastGeo.EnName(canon) is { } en) set.Add(en);
        if (Regex.IsMatch(low, @"(?<!\p{L})(?:києв|київ(?!щ|ськ)|киев(?!щ|ск))")) { set.Add("Kiev City"); set.Add("Kiev"); }
        set.Remove("Crimea");
        return set.ToArray();
    }

    // «з півдня», «з півночі», «зі сходу» (офіційні: «Загроза застосування балістичного озброєння з півдня»).
    static string[]? Direction(string text)
    {
        var l = text.ToLowerInvariant();
        if (Regex.IsMatch(l, @"(?:з|із|зі|с)\s+(?:північного\s+сходу|северо-востока)")) return NorthEast.Union(East).ToArray();
        if (Regex.IsMatch(l, @"(?:з|із|зі|с)\s+(?:півночі|севера)")) return North.Union(NorthEast).ToArray();
        if (Regex.IsMatch(l, @"(?:з|із|зі|с)\s+(?:півдня|юга)")) return South;
        if (Regex.IsMatch(l, @"(?:з|із|зі|с)\s+(?:сходу|востока)")) return EastFar.Union(SouthEast).ToArray();
        return null;
    }

    static List<string> Local(IEnumerable<string> localCanon)
    {
        var local = localCanon.Select(c => c == "Київ" ? "Kiev City" : OblastGeo.EnName(c)).OfType<string>().Distinct().ToList();
        if (local.Count > 4) local.Clear(); // «уся країна» — не місцевий
        if (local.Contains("Kiev") && !local.Contains("Kiev City")) local.Add("Kiev City");
        return local;
    }

    static (double lat, double lon)? Center(string en) =>
        OblastGeo.Centers.FirstOrDefault(c => c.en == en) is { en: not null } c ? (c.lat, c.lon) : null;

    /// Області загрози: названі в пості; інакше місцевий канал — його області (якщо район пуску
    /// досяжний); інакше — куди б'ють із названого району пуску / напрямку. Порожньо — невідомо.
    // Район пуску з останніх постів-загроз: місцеві канали за хвилину перепощують «Загроза балістики!»
    // уже без нього (25.11 22:44: пуск з Брянська по Києву, а тривога загорілась і в Запоріжжі,
    // Дніпрі, Житомирі, на Донеччині — «Загроза балістики!», «Ⓜ️ Північна загроза балістики»).
    static (string name, double lat, double lon, DateTime at)? _lastSite;
    // Хвиля перепостів — 1–3 хв (25.11: 1.5–2.8 хв); довше — уже може бути інший пуск.
    static readonly TimeSpan SiteMemory = TimeSpan.FromMinutes(3);
    /// Забути район пуску (офлайн-тести: кожен рядок — окрема ситуація).
    public static void ForgetSite() { lock (Gate) _lastSite = null; }

    /// Усе з нуля (полігон: кожен кейс — окрема ніч).
    public static void Reset()
    {
        lock (Gate)
        {
            Active.Clear(); CancelledAt.Clear(); SiteCancelled.Clear(); SiteClearSaid.Clear(); LateClear.Clear(); SourceRaised.Clear();
            _allClear = DateTime.MinValue; _clearedFrom = Array.Empty<string>();
            _ppoAt = DateTime.MinValue; _ppoOblasts = Array.Empty<string>(); _lastSite = null;
        }
    }

    /// Місцевий канал сам каже, що це не його: «Балістика з Брянська. Нам без загроз» (7.10 @shovnebi, 13.10 @kropPPY),
    /// «Загроза балістики з Криму, станом на зараз для нас без загрози» (19.11 @kharkivlife), «Область фіолетовий 🟪»
    /// (@dnipro_alerts: пуск далеко, стежимо) — своєї області не вмикаємо; решта каналів і ПС вмикають, як і раніше.
    static readonly Regex NotUs = new(@"(?<!\p{L})(?:нам|(?:для|у)\s+нас|по\s+нам|(?:для\s+)?нашій?\p{L}*\s+област\p{L}*)\s*[-—–:,]?\s*(?:поки\s+|наразі\s+|зараз\s+)?(?:без\s+(?:\p{L}+\s+)?загроз|не\s+загрож|без\s+небезпек)", O);
    static readonly Regex PurpleUs = new(@"(?<!\p{L})(?:область|для\s+нас|по\s+нам|ми)\W{0,4}(?:\p{L}+\s+)?(?:🟪\W*)?фіолетов", O);
    static readonly Regex OtherThreat = new(@"дрон|бпла|шахед|турб|реактивн|каб|крилат|крылат", O);
    static string[] NotOurs(string[] scope, IEnumerable<string> localCanon, string text)
    {
        if (scope.Length == 0) return scope;
        bool said = Regex.Split(text, @"(?<=[.!?\n])\s+|\n").Any(x => NotUs.IsMatch(x) && !OtherThreat.IsMatch(x));
        bool purple = text.Contains("🟪") || PurpleUs.IsMatch(text);
        if (!said && !purple) return scope;
        var local = Local(localCanon);
        if (local.Count == 0) return scope;
        var far = SiteOf(text) is { } s && SiteReach.TryGetValue(s.name, out var reach) ? reach : null;
        return scope.Where(o => !local.Contains(o) || !said && (far is null ? !PurpleUs.IsMatch(text) || SiteOf(text) is not null : far.Contains(o))).ToArray();
    }

    public static string[] ScopeOf(IEnumerable<string> localCanon, string text, DateTime? at = null) =>
        NotOurs(ScopeRaw(localCanon, text, at), localCanon, text);

    static string[] ScopeRaw(IEnumerable<string> localCanon, string text, DateTime? at)
    {
        var said = Mentioned(BallisticPart(text));
        if (said.Length > 0) return said;
        var now = at ?? DateTime.Now;
        var site = SiteOf(text);
        lock (Gate)
        {
            if (site is { } st) _lastSite = (st.name, st.lat, st.lon, now);
            // «Ⓜ️ Північна загроза балістики» (нікопольський канал) — не їхня: пуск на північ (Київ, Чернігів, Суми).
            else if (Regex.IsMatch(text, @"північн\w*\s+(?:\w+\s+)?загроз|северн\w*\s+(?:\w+\s+)?угроз", O))
            {
                var loc0 = Local(localCanon);
                return North.Where(o => loc0.Count == 0 || loc0.Contains(o)).ToArray();
            }
            else if (_lastSite is { } ls && now - ls.at <= SiteMemory) site = (ls.name, ls.lat, ls.lon);
        }
        var local = Local(localCanon);
        // Канал двох областей (Харківщина + Донеччина) про «з Курська» — лише ті, куди з Курська б'ють (1.12 10:34:
        // @cxidua підняв Донеччину). Але «для нас превентивно» — канал сам оголошує тривогу своїй області.
        bool forUs = ForUs.IsMatch(text);
        // Канал однієї області сам вирішує, що загроза — його (харківський «з Брянська» — тривога Харківщині).
        if (local.Count > 0)
        {
            if (site is not { } s0) return local.ToArray();
            var near = local.Where(o => Center(o) is not { } c || ThreatGeo.Km(c, (s0.lat, s0.lon)) <= (o is "Kiev" or "Kiev City" && s0.lon > 38 && s0.lat > 46.5 ? ZirconReachKm : LocalReachKm)).ToList();
            if (!forUs && near.Count > 1 && SiteReach.TryGetValue(s0.name, out var reach) && near.Any(reach.Contains))
                near = near.Where(reach.Contains).ToList();
            return near.ToArray();
        }
        if (site is { } s)
            return SiteReach.TryGetValue(s.name, out var known) ? known : OblastGeo.Centers
                .Where(c => c.en is not ("Crimea" or "Sevastopol'") && ThreatGeo.Km((c.lat, c.lon), (s.lat, s.lon)) <= ReachKm)
                .Select(c => c.en).ToArray();
        return Direction(text) ?? Array.Empty<string>();
    }

    static readonly Regex ForUs = new(@"(?<!\p{L})(?:для\s+нас|у\s+нас|по\s+нам?|для\s+нашо\p{L}*|по\s+нашо\p{L}*|нас\s+не\s+стосу\p{L}*)(?!\p{L})", O);

    /// Що знімає відбій / вороже ППО: названі чи свої області; «вороже ППО в Курську» — загрози з
    /// Курська; загальне «працює вороже ППО» / офіційний відбій — усі. Порожньо = усі.
    public static string[] CancelScope(IEnumerable<string> localCanon, string text)
    {
        var local = Local(localCanon);
        // «По нам поки тиша і мінус… Крилаті ракети наразі на Черкащині» (5.12 08:27 @dnipro_alerts) — про свою
        // область, а Черкащину лише згадано: знижувало загрозу саме там, де за хвилину полетіла балістика на Канів.
        if (local.Count > 0 && ForUs.IsMatch(text)) return local.ToArray();
        // «На Херсонщині наразі без швидкісних цілей. Під обстрілом Київ та Дніпро» (7.10 03:18 @kherson_monitoring) —
        // чисто лише на Херсонщині, а знижувало тривогу Києву посеред удару: області — з речення про «чисто».
        var clean = string.Join("\n", Regex.Split(text, @"(?<=[.!?\n])\s+|\n").Where(x => ThreatTracker.BallisticClear.IsMatch(x)
            || ClearMore.IsMatch(x) || LowerRx.IsMatch(x) || Slang.BallisticMention(x)));
        var said = Mentioned(clean.Length > 0 ? clean : text);
        if (said.Length > 0) return said;
        if (local.Count > 0) return local.ToArray();
        if (SiteOf(text) is { } s)
        {
            lock (Gate)
                return Active.Where(kv => kv.Value.From == s.name).Select(kv => kv.Key)
                    .Concat(SiteReach.TryGetValue(s.name, out var r) ? r : Array.Empty<string>()).Distinct().ToArray() is { Length: > 0 } hit
                    ? hit : new[] { "-" }; // нічого з того району — нічого й не знімаємо
        }
        return Array.Empty<string>();
    }

    /// Нова/повторна загроза → області, де вона щойно ПОЧАЛАСЬ (для постів і сповіщень).
    public static string[] Raise(IReadOnlyCollection<string> oblasts, string? from, string source, DateTime now, string? text = null)
    {
        bool flying = text is not null && Flying.IsMatch(text);
        bool renewed = flying || text is not null && Renewed.IsMatch(text);
        // Загальнонаціональний агрегатор після відбою часто просто доганяє стрічку: 14.12 12:30 @totallzrada «🔴 Загроза
        // балістики з Бєлгорода!» за 8 хв після офіційного відбою 12:22 знову ввімкнула тривогу на 4 області. Нову справжню
        // загрозу за хвилину пишуть ПС / розвідка / регіональні канали — їх не глушимо.
        bool late = SourceCatalog.Get(source) is { Tier: SourceTier.Aggregator };
        DateTime? mine = null;
        lock (Gate) { if (SourceRaised.TryGetValue(source, out var sr) && now - sr < SelfRepost) mine = sr; SourceRaised[source] = now; }
        var fresh = new List<string>();
        lock (Gate)
        {
            Expire(now);
            foreach (var o in oblasts)
            {
                if (Active.TryGetValue(o, out var e)) Active[o] = e with { Last = now, From = from ?? e.From, Low = false, FromAt = from is not null && from != e.From ? now : e.FromSince }; // знову повна
                else if (!flying && !renewed && now - LateClearAt(o) < (late ? QuietPpo : Quiet) && !OtherSite(from)) continue; // перепост загрози, що вже згасла (агрегатор доганяє стрічку довше)
                // Інший район пуску — нова загроза, а не перепост знятої (10.12 20:23: «вороже ППО» зняло брянську, і
                // «Загроза балістики з Таганрогу» 15 хв глушилась для Дніпропетровщини — тривога піднялась уже під вибухи).
                else if (late && !renewed && from is not null && SiteCancelled.TryGetValue(from, out var scx) && now - scx < QuietPpo) continue;
                else if (!flying && !renewed && from is not null && SiteClearSaid.TryGetValue(from, out var scs) && now - scs < Quiet) continue;
                else if (!flying && CancelledAt.TryGetValue(o, out var c) && !(from is not null && c.from is not null && from != c.from) && (now - c.at < Quiet || !renewed && ((c.ppo || late) && now - c.at < QuietPpo || mine is { } m && m < c.at))) continue; // перепост після відбою / ППО
                else { Active[o] = new Entry(now, now, from, source); fresh.Add(o); }
            }
            if (fresh.Count > 0) _ppoOblasts = _ppoOblasts.Except(fresh).ToArray();
        }
        return fresh.ToArray();
    }

    /// «Відбій загрози» / «відбій по балістиці» / «загрозу знято» — відбій. А «по балістиці чисто», «поки все» —
    /// лише «зараз нічого не летить»: між ракетами залпу так пишуть щохвилини.
    static readonly Regex HardClear = new(@"відбій|отбой|знят|скасован|минул", O);
    /// «Поки чисто / без цілей» → області, де загрозу щойно ЗНИЗИЛИ до 2 ⭐ (діє далі, але ракет зараз немає).
    public static string[] Lower(IReadOnlyCollection<string> oblasts, DateTime now)
    {
        lock (Gate)
        {
            Expire(now);
            var low = Active.Where(kv => !kv.Value.Low && (oblasts.Count == 0 || oblasts.Contains(kv.Key))).Select(kv => kv.Key).ToArray();
            foreach (var k in low) Active[k] = Active[k] with { Low = true };
            return low;
        }
    }

    /// Балістика / «Циркон» уже летить на місто в області, де загрозу знизили до 2 ⭐ («поки тиша») → знову повна.
    // 5.12 08:28–08:45: Черкащину знизили о 08:27, а потім «Балістика на Канів», «Ще 2 балістики на Канів!»,
    // «Циркон на Канів» — і вона так і лишалась на 2 ⭐, поки по Каневу били.
    public static string[] Restore(string text, DateTime now)
    {
        if (AfterNews.IsMatch(text) || Forecast.IsMatch(text)) return Array.Empty<string>();
        var hit = new HashSet<string>();
        foreach (var e in ThreatParser.Parse(text))
        {
            bool fast = e.Kind == ThreatKind.Ballistic
                        || e.Kind == ThreatKind.Missile && Regex.IsMatch(e.Raw, @"циркон|zircon|іскандер|искандер", O);
            if (!fast) continue;
            var p = (e.City is { } c ? ThreatGeo.Resolve(c) : null) ?? ThreatGeo.ResolveOblast(e.Oblast ?? e.City);
            if (p is { } q && OblastGeo.PolyName(q.lat, q.lon) is { } en) hit.Add(en);
        }
        if (hit.Count == 0) return Array.Empty<string>();
        // Летіла на Київ — по Київщині теж «летіла» (для «вороже ППО» після неї), але повну загрозу вертаємо лише названим.
        var flown = new HashSet<string>(hit);
        if (hit.Contains("Kiev") || hit.Contains("Kiev City")) { flown.Add("Kiev"); flown.Add("Kiev City"); }
        lock (Gate)
        {
            Expire(now);
            foreach (var o in flown) if (Active.TryGetValue(o, out var f) && !f.Flown) Active[o] = f with { Flown = true };
            var up = hit.Where(o => Active.TryGetValue(o, out var a) && a.Low).ToArray();
            foreach (var o in up) Active[o] = Active[o] with { Low = false, Last = now };
            if (up.Contains("Kiev") && Active.TryGetValue("Kiev City", out var kc) && kc.Low) Active["Kiev City"] = kc with { Low = false, Last = now };
            return up;
        }
    }

    /// Де в цю загрозу балістика вже летіла (з тих, що зняла б відміна з [oblasts]; порожній — усі).
    public static string[] FlownIn(IReadOnlyCollection<string> oblasts, DateTime now)
    {
        lock (Gate)
        {
            Expire(now);
            return Active.Where(kv => kv.Value.Flown && (oblasts.Count == 0 || oblasts.Contains(kv.Key))).Select(kv => kv.Key).ToArray();
        }
    }

    /// Відбій / вороже ППО → області, де загрозу ЗНЯЛИ. [oblasts] порожній — усі.
    public static string[] Cancel(IReadOnlyCollection<string> oblasts, bool enemyPpo, DateTime now, string? text = null)
    {
        lock (Gate)
        {
            Expire(now);
            // «Поки ракет немає, можливо працює вороже ППО» (10.12 20:23:11, @ukraine_pyxx — про брянську) за 10 с після
            // «Загроза балістики з Таганрогу»: про загрозу, якій менше 2 хв, «вороже ППО» не каже — її не знімаємо.
            var gone = Active.Where(kv => (oblasts.Count == 0 || oblasts.Contains(kv.Key))
                                          && !(enemyPpo && now - kv.Value.FromSince < TimeSpan.FromMinutes(2) && (text is null || SiteOf(text) is null)))
                             .Select(kv => kv.Key).ToArray();
            var flown = gone.Where(k => Active[k].Flown).ToHashSet();
            if (gone.Length > 0) _clearedFrom = gone.Select(k => Active[k].From).OfType<string>().Distinct().ToArray();
            foreach (var k in gone)
            {
                CancelledAt[k] = (now, enemyPpo && !flown.Contains(k), Active[k].From);
                if (Active[k].From is { } sf) SiteCancelled[sf] = now;
                Active.Remove(k);
            }
            // Відбій, коли загроза вже згасла за тайм-аутом (5.12 04:40 — офіційний відбій, а о 04:41 @monitor_ukr
            // перепостив «Загрозу балістики з Брянська» → нова ☄ тривога): тиша після відбою — і для неактивних.
            // Лише проти перепостів старої загрози: «Знову/Повторно загроза» одразу після відбою — справжня (4.12 21:54).
            {
                if (oblasts.Count == 0) _allClear = now;
                else foreach (var o in oblasts) if (!gone.Contains(o)) LateClear[o] = now;
            }
            // «По балістиці з Таганрогу відбій» — про район пуску, хай навіть у межах каналу вже нічого не діяло
            // (15.12 21:01:47 @veselyy_pivden, а за 4 с @povitryanatrivogaaa «Загроза балістики з Таганрога» — перепост).
            if (text is not null && SiteOf(text) is { } cs) SiteClearSaid[cs.name] = now;
            if (enemyPpo && gone.Except(flown).ToArray() is { Length: > 0 } ppoGone) { _ppoAt = now; _ppoOblasts = _ppoOblasts.Union(ppoGone).ToArray(); }
            return gone;
        }
    }

    static DateTime LateClearAt(string o) => LateClear.TryGetValue(o, out var t) && t > _allClear ? t : _allClear;

    static void Expire(DateTime now)
    {
        foreach (var k in Active.Where(kv => now - kv.Value.Last > Ttl).Select(kv => kv.Key).ToList()) Active.Remove(k);
        if (now - _ppoAt > PpoShow) _ppoOblasts = Array.Empty<string>();
    }

    /// Чи діє загроза в точці: (так, звідки) або null.
    public static (bool on, string? from) At(double lat, double lon, DateTime now)
    {
        var en = OblastGeo.PolyName(lat, lon);
        if (en is null) return (false, null);
        lock (Gate)
        {
            Expire(now);
            return Active.TryGetValue(en, out var e) ? (true, e.From) : (false, null);
        }
    }

    /// Загроза в точці діє, але знижена («поки чисто») — 2 ⭐ замість 4.
    public static bool IsLow(double lat, double lon, DateTime now)
    {
        var en = OblastGeo.PolyName(lat, lon);
        if (en is null) return false;
        lock (Gate) { Expire(now); return Active.TryGetValue(en, out var e) && e.Low; }
    }

    /// Щойно (≤ [PpoShow]) загрозу в цій точці зняли через вороже ППО.
    public static bool PpoCleared(double lat, double lon, DateTime now)
    {
        var en = OblastGeo.PolyName(lat, lon);
        lock (Gate) { Expire(now); return en != null && _ppoOblasts.Contains(en); }
    }

    public static bool AnyIn(IEnumerable<string> oblasts, DateTime now)
    {
        lock (Gate) { Expire(now); return oblasts.Any(Active.ContainsKey); }
    }

    /// «Київщина, Чернігівщина, Сумщина» (Київ окремо не називаємо, коли є Київщина).
    public static string Names(IEnumerable<string> oblasts)
    {
        var l = oblasts.ToList();
        if (l.Contains("Kiev")) l.Remove("Kiev City");
        return string.Join(", ", l.Select(OblastGeo.Short));
    }

    /// Для застосунку (state.ballThreat): {"active":[{"o":"Kharkiv","from":"Бєлгород","at":ms,"low":true?}],"ppo":{"at":ms,"o":[...]}}.
    /// low — знижена («поки чисто»): 2 ⭐ замість 4.
    public static string Json(DateTime now)
    {
        static long Ms(DateTime t) => ((DateTimeOffset)t.ToUniversalTime()).ToUnixTimeMilliseconds();
        static string Q(string s) => System.Text.Json.JsonSerializer.Serialize(s);
        lock (Gate)
        {
            Expire(now);
            var sb = new StringBuilder("{\"active\":[");
            sb.AppendJoin(',', Active.OrderBy(kv => kv.Key).Select(kv =>
                $"{{\"o\":{Q(kv.Key)},\"from\":{(kv.Value.From is { } f ? Q(f) : "null")},\"at\":{Ms(kv.Value.Since).ToString(CultureInfo.InvariantCulture)}{(kv.Value.Low ? ",\"low\":true" : "")}}}"));
            sb.Append(']');
            if (_ppoOblasts.Length > 0)
                sb.Append($",\"ppo\":{{\"at\":{Ms(_ppoAt).ToString(CultureInfo.InvariantCulture)},\"o\":[{string.Join(',', _ppoOblasts.Order().Select(Q))}]}}");
            sb.Append('}');
            return sb.ToString();
        }
    }
}
