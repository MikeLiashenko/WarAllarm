using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SkiaSharp;

// ── 🌙 Карта «Підсумок ночі» на замовлення застосунку ─────────────────────────────
// Застосунок («Підсумки») хоче ту саму карту, що бот публікує вранці, але за свій період.
// Малює її лише сервер (історія каналів Telegram: треки, пуски, вибухи, звіт ПС ЗСУ), тож:
//   • застосунок кладе запит nightMaps/req/<id> = {f, t, ts} (f/t — хвилини епохи Unix, id = "f_t");
//   • сервер по одному збирає карту й кладе nightMaps/img/<id> = {f, t, ts, jpg (base64), cap};
//   • стан — nightMaps/st/<id> = {s: queued|busy|done|error, m}.
// Ранкова ніч (08:30) публікується сюди сама — «Ніч» у застосунку відкривається одразу.
// Період ≤ 3 діб — з історії Telegram (вона лімітована), до 31 дня — з журналу постів сервера; одна збірка за раз,
// пауза між збірками й ліміт на годину. Правила доступу до вузла сервер дописує сам.
public sealed class NightMaps
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };
    readonly string _base, _secret;
    readonly Func<DateTime, DateTime, Task<(byte[] png, string plain)>> _build;
    readonly Queue<DateTime> _recent = new();
    const int Keep = 40, PerHour = 12;
    /// До стількох — з історії Telegram (як ранкова ніч); довше — з журналу сервера.
    public static readonly TimeSpan TelegramSpan = TimeSpan.FromDays(3);
    static readonly TimeSpan MaxSpan = TimeSpan.FromDays(31), Gap = TimeSpan.FromSeconds(20);

    public NightMaps(string baseUrl, string secret, Func<DateTime, DateTime, Task<(byte[] png, string plain)>> build)
    {
        _base = baseUrl.TrimEnd('/'); _secret = secret; _build = build;
    }

    string U(string path, string q = "") => $"{_base}/{path}.json?auth={Uri.EscapeDataString(_secret)}{q}";

    public static long Min(DateTime local) => new DateTimeOffset(local).ToUnixTimeSeconds() / 60;
    static DateTime Local(long min) => DateTimeOffset.FromUnixTimeSeconds(min * 60).LocalDateTime;
    public static string Id(DateTime from, DateTime to) => $"{Min(from)}_{Min(to)}";

    static readonly string Rules = """
    {
      ".read": false, ".write": false,
      "img": { "$id": { ".read": true } },
      "st": { "$id": { ".read": true } },
      "req": {
        "$id": {
          ".write": "!data.exists() && newData.exists()",
          ".validate": "$id.length <= 24 && newData.hasChildren(['f', 't', 'ts']) && newData.child('f').isNumber() && newData.child('t').isNumber() && newData.child('t').val() > newData.child('f').val() && newData.child('t').val() - newData.child('f').val() <= 44640 && newData.child('ts').isNumber() && newData.child('ts').val() <= now"
        }
      }
    }
    """;

    public void Start() => _ = Task.Run(async () =>
    {
        // ChatRelay теж правит правила при старті — не перетираємо його зміну своєю старою копією.
        await Task.Delay(TimeSpan.FromSeconds(25));
        try { await EnsureRules(); } catch (Exception ex) { Console.Error.WriteLine("⚠ nightMaps · правила: " + ex.Message); }
        while (true)
        {
            try { await Poll(); } catch (Exception ex) { Console.Error.WriteLine("⚠ nightMaps: " + ex.Message); }
            await Task.Delay(TimeSpan.FromSeconds(8));
        }
    });

    async Task EnsureRules()
    {
        var raw = await Http.GetStringAsync(U(".settings/rules"));
        var root = JsonNode.Parse(raw, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })?.AsObject()
                   ?? throw new Exception("порожні правила");
        if (root["rules"] is not JsonObject rules) throw new Exception("нема rules");
        var want = JsonNode.Parse(Rules)!;
        var wantTl = JsonNode.Parse("{\".read\": true, \".write\": false}")!; // журнал цілей (TargetLog) — публічно для мапи
        if (rules["nightMaps"] is JsonNode have && JsonNode.DeepEquals(have, want)
            && rules["targetLog"] is JsonNode haveTl && JsonNode.DeepEquals(haveTl, wantTl)) return;
        rules["nightMaps"] = want;
        rules["targetLog"] = wantTl;
        using var res = await Http.PutAsync(U(".settings/rules"), new StringContent(root.ToJsonString(), Encoding.UTF8, "application/json"));
        Console.WriteLine(res.IsSuccessStatusCode ? "🌙 Карти ночі: правила доступу оновлено" : $"⚠ nightMaps · правила: {(int)res.StatusCode}");
    }

    async Task Put(string path, JsonNode? v)
    {
        using var res = await Http.PutAsync(U(path), new StringContent(v?.ToJsonString() ?? "null", Encoding.UTF8, "application/json"));
    }
    Task Status(string id, string s, string m = "") => Put($"nightMaps/st/{id}", new JsonObject { ["s"] = s, ["m"] = m, ["ts"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });

    async Task Poll()
    {
        if (JsonNode.Parse(await Http.GetStringAsync(U("nightMaps/req"))) is not JsonObject reqs || reqs.Count == 0) return;
        // Найстаріший запит — першим.
        var list = reqs.Select(kv => (id: kv.Key, f: kv.Value?["f"]?.GetValue<long>() ?? 0, t: kv.Value?["t"]?.GetValue<long>() ?? 0,
                                       ts: kv.Value?["ts"]?.GetValue<long>() ?? 0)).OrderBy(x => x.ts).ToList();
        foreach (var r in list.Skip(1)) await Status(r.id, "queued", $"у черзі: {list.IndexOf(r)}");
        var (id, f, t, _) = list[0];
        await Put($"nightMaps/req/{id}", null);
        var from = Local(f); var to = Local(t);
        var now = DateTime.Now;
        if (to > now) to = now;
        if (id != $"{f}_{t}" || to <= from || to - from > MaxSpan || from < now.AddDays(-62))
        {
            await Status(id, "error", "Період — до 31 дня і не старший 2 місяців.");
            return;
        }
        // Уже є готова (і період давно скінчився) — не збираємо вдруге.
        if (JsonNode.Parse(await Http.GetStringAsync(U($"nightMaps/img/{id}/ts"))) is JsonValue tsv && tsv.TryGetValue<long>(out var built)
            && DateTimeOffset.FromUnixTimeMilliseconds(built).LocalDateTime > to.AddMinutes(10))
        {
            await Status(id, "done");
            return;
        }
        // Ліміт — лише на збірки з історії Telegram; довгий період іде з журналу сервера (лише процесор).
        bool tg = to - from <= TelegramSpan;
        while (_recent.Count > 0 && now - _recent.Peek() > TimeSpan.FromHours(1)) _recent.Dequeue();
        if (tg && _recent.Count >= PerHour) { await Status(id, "error", "Сервер зайнятий — спробуйте за кілька хвилин."); return; }
        if (tg && _recent.Count > 0 && now - _recent.Last() < Gap) await Task.Delay(Gap - (now - _recent.Last()));
        if (tg) _recent.Enqueue(DateTime.Now);
        await Status(id, "busy", tg ? "Збираю карту з каналів…" : "Збираю карту з журналу сервера…");
        Ui.Line(ConsoleColor.Magenta, $"🌙 Карта ночі для застосунку: {from:dd.MM HH:mm} → {to:dd.MM HH:mm}…");
        try
        {
            var (png, plain) = await _build(from, to);
            await Publish(id, f, t, png, plain);
            await Status(id, "done");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("⚠ nightMaps · збірка: " + ex.Message);
            await Status(id, "error", "Не вдалося зібрати карту.");
        }
    }

    /// Покласти готову карту (і ранкову ніч) у nightMaps/img/<id>; старі — прибрати.
    public async Task Publish(string id, long f, long t, byte[] png, string caption)
    {
        using var bmp = SKBitmap.Decode(png);
        using var img = SKImage.FromBitmap(bmp);
        using var jpg = img.Encode(SKEncodedImageFormat.Jpeg, 84);
        var node = new JsonObject
        {
            ["f"] = f, ["t"] = t, ["ts"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ["jpg"] = Convert.ToBase64String(jpg.ToArray()), ["cap"] = caption,
        };
        await Put($"nightMaps/img/{id}", node);
        try
        {
            if (JsonNode.Parse(await Http.GetStringAsync(U("nightMaps/img", "&shallow=true"))) is JsonObject all && all.Count > Keep)
                foreach (var old in all.Select(kv => kv.Key).OrderBy(k => long.TryParse(k.Split('_')[0], out var v) ? v : 0).Take(all.Count - Keep))
                {
                    await Put($"nightMaps/img/{old}", null);
                    await Put($"nightMaps/st/{old}", null);
                }
        }
        catch { }
    }
}
