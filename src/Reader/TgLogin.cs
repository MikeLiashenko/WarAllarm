using System.Text;
using QRCoder;
using TL;
using WTelegram;

/// 🔑 Вхід у Telegram на сервері (без консолі).
/// 25–27.12 сервер лежав, бо сесія злетіла: бібліотека на БУДЬ-ЯКУ помилку старту сама виходить з акаунта й просить код,
/// контейнер перезапускався й просив наступний — а Telegram після кількох поспіль кодів уже не шле. Тепер:
///  • сесію вважаємо мертвою лише на 401 / AUTH_KEY_DUPLICATED; тимчасова помилка — перезапуск із тією самою сесією;
///  • без сесії нічого не просимо, а чекаємо, поки людина запустить server-update.sh: QR (без коду) або код.
/// Стан для скрипта — telegram_login_state.txt (wait / qr / code / flood N / ok), запит від нього — telegram_login.txt (qr / code).
static class TgLogin
{
    const string Session = "WTelegram.session", State = "telegram_login_state.txt", Request = "telegram_login.txt", Qr = "telegram_qr.txt";

    public static async Task<Client> Connect(Func<string, string?> config)
    {
        // Консоль (ПК) — як завжди: код питаємо тут.
        if (OperatingSystem.IsWindows() || !Console.IsInputRedirected)
        {
            var c = new Client(config) { FloodRetryThreshold = 900 };
            await c.LoginUserIfNeeded();
            return c;
        }
        Drop(Request); Drop(Qr);
        var client = new Client(config);
        if (client.UserId != 0)
        {
            try
            {
                // user_id = -1: будь-який акаунт із сесії свій (увійти по QR можна й іншим номером).
                await client.LoginUserIfNeeded(reloginOnFailedResume: false);
                return Done(client);
            }
            catch (Exception ex) when (IsDead(ex)) { Console.Error.WriteLine($"⛔ Сесія Telegram більше не дійсна ({ex.Message}) — потрібен новий вхід."); }
        }
        while (true)
        {
            Set("wait");
            Console.WriteLine("🔑 Немає входу в Telegram. Запусти на сервері server-update.sh — він покаже QR-код. Чекаю …");
            var how = await WaitRequest();
            // Чистий старт: ключ відкликаної сесії вже ні на що не годиться. Старий файл не стираємо.
            client.Dispose();
            try { if (File.Exists(Session)) File.Move(Session, Session + ".old", true); } catch (IOException) { }
            client = new Client(config) { FloodRetryThreshold = 5 };
            try
            {
                Drop("telegram_code.txt"); Drop("telegram_password.txt"); // відповіді на минулі питання
                Set(how);
                if (how == "code") await client.LoginUserIfNeeded();
                else await ByQr(client);
                return Done(client);
            }
            catch (RpcException ex) when (ex.Code == 420)
            {
                Console.Error.WriteLine($"⏳ Telegram просить зачекати {ex.X / 60 + 1} хв ({how}).");
                Set($"flood {ex.X / 60 + 1}");
                // Код заблоковано — скрипт перейде на QR; QR заблоковано — чесно чекаємо, а не стукаємо щохвилини.
                await Task.Delay(TimeSpan.FromSeconds(how == "code" ? 8 : Math.Clamp(ex.X, 8, 900)));
            }
            catch (OperationCanceledException) { Console.WriteLine("⌛ QR ніхто не відсканував."); }
            catch (Exception ex) { Console.Error.WriteLine("⚠ Вхід не вдався: " + ex.Message); Set("error " + ex.Message.ReplaceLineEndings(" ")); await Task.Delay(8000); }
            finally { Drop(Qr); }
        }
    }

    static bool IsDead(Exception ex) => ex is RpcException { Code: 401 } or RpcException { Message: "AUTH_KEY_DUPLICATED" };

    static Client Done(Client c)
    {
        c.FloodRetryThreshold = 900;
        Set("ok"); Drop(Qr); Drop(Request);
        return c;
    }

    static async Task ByQr(Client client)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var last = DateTime.MinValue;
        await client.LoginWithQRCode(url =>
        {
            // Годинник сервера поспішає → токен «уже прострочений», і бібліотека просила б нові без паузи.
            if (DateTime.UtcNow - last < TimeSpan.FromSeconds(5)) Thread.Sleep(5000);
            last = DateTime.UtcNow;
            Write(Qr, Render(url));
        }, logoutFirst: false, ct: cts.Token).WaitAsync(TimeSpan.FromMinutes(12)); // з'єднання зависло — почати спочатку
    }

    static async Task<string> WaitRequest()
    {
        while (true)
        {
            try
            {
                if (File.Exists(Request))
                {
                    var v = File.ReadAllText(Request).Trim();
                    if (v is "qr" or "code") { File.Delete(Request); return v; }
                }
            }
            catch (IOException) { }
            await Task.Delay(1000);
        }
    }

    /// QR півблоками: чорне на білому незалежно від теми термінала, 21 рядок × 41 знак.
    public static string Render(string url)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(url, QRCodeGenerator.ECCLevel.L);
        var m = data.ModuleMatrix; // разом із білою рамкою
        var sb = new StringBuilder();
        for (int y = 0; y < m.Count; y += 2)
        {
            sb.Append("\u001b[30;107m");
            for (int x = 0; x < m.Count; x++)
            {
                bool up = m[y][x], dn = y + 1 < m.Count && m[y + 1][x];
                sb.Append(up ? dn ? '█' : '▀' : dn ? '▄' : ' ');
            }
            sb.Append("\u001b[0m\n");
        }
        return sb.ToString();
    }

    static void Set(string s) => Write(State, s);
    static void Write(string f, string s) { try { File.WriteAllText(f + ".tmp", s); File.Move(f + ".tmp", f, true); } catch (IOException) { } }
    static void Drop(string f) { try { File.Delete(f); } catch (IOException) { } }
}
