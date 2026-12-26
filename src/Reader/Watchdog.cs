using System.Runtime.InteropServices;

/// 🐕 Сторож «живий, але стоїть». 25.12 о 20:28 сервер замовк (карта, застосунок, канали) і мовчав усю ніч атаки 26.12:
/// Docker (restart: unless-stopped) піднімає лише процес, що впав, а завислий — ні. Окремий потік (не пул — пул і зависає):
/// карту не писали 5 хв → виходимо, Docker / start.bat піднімуть свіжий процес.
static class Watchdog
{
    static long _beat = Environment.TickCount64;
    static bool _started;

    public static void Beat() => Interlocked.Exchange(ref _beat, Environment.TickCount64);

    public static TimeSpan Idle => TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref _beat));

    public static void Start(TimeSpan limit, TimeSpan? every = null)
    {
        if (_started) return;
        _started = true;
        Beat();
        new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(every ?? TimeSpan.FromSeconds(20));
                var idle = Environment.TickCount64 - Interlocked.Read(ref _beat);
                if (idle < limit.TotalMilliseconds) continue;
                // Консоль теж могла зависнути — запис у лог не має затримати вихід.
                var log = new Thread(() => { try { Console.Error.WriteLine($"⛔ {DateTime.Now:dd.MM HH:mm:ss} карту не оновлювали {idle / 60000.0:0.0} хв — завис, перезапускаю процес."); } catch { } }) { IsBackground = true };
                log.Start(); log.Join(2000);
                Die(3);
            }
        }) { IsBackground = true, Name = "watchdog", Priority = ThreadPriority.AboveNormal }.Start();
    }

    // Environment.Exit чекає на обробники виходу й може зависнути сам; SIGKILL для PID 1 у контейнері ядро ігнорує — тому _exit.
    static void Die(int code)
    {
        try { if (!OperatingSystem.IsWindows()) _exit(code); } catch { }
        System.Diagnostics.Process.GetCurrentProcess().Kill();
    }
    [DllImport("libc")] static extern void _exit(int code);
}
