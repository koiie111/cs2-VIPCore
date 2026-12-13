using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Commands;
using System.Diagnostics;
using VipCoreApi;
using VIP_Test;

_ = Server.GameThread;
var benchmark = args.Contains("--benchmark");
if (benchmark)
{
    foreach (var count in new[] { 1, 24, 32, 64 })
    {
        for (var run = -1; run < 5; run++)
        {
            using var f = new Fixture();
            var players = Enumerable.Range(0, count).Select(i => f.Player(i)).ToArray();
            foreach (var player in players) f.Join(player);
            f.Advance(5);
            f.Wait(() => players.All(p => f.Claimed.ContainsKey(p.AuthorizedSteamID!.SteamId2)));
            f.Flush();
            var events = players.Select(p => new EventPlayerSpawn { Userid = p }).ToArray();
            var timerStart = f.Plugin.TimersCreated;
            var samples = new long[100_000];
            var bytes = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < samples.Length; i++)
            {
                var start = Stopwatch.GetTimestamp();
                f.Spawn(events[i % count]);
                samples[i] = Stopwatch.GetTimestamp() - start;
            }
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            if (run < 0) continue;
            Array.Sort(samples);
            double Ns(long ticks) => ticks * (1e9 / Stopwatch.Frequency);
            var total = samples.Sum();
            Console.WriteLine($"players={count} run={run + 1} events={samples.Length} timers={f.Plugin.TimersCreated - timerStart} " +
                $"tracked={f.Plugin.Timers.Count} bytes={bytes} total_ms={Ns(total) / 1e6:F3} " +
                $"p50_ns={Ns(samples[49999]):F0} p95_ns={Ns(samples[94999]):F0} p99_ns={Ns(samples[98999]):F0} max_ns={Ns(samples[^1]):F0}");
        }
    }
    return;
}

using (var f = new Fixture())
{
    var p = f.Player();
    f.Command(p);
    f.Wait(() => f.Api.Messages.Count == 1);
    Check(f.Api.Messages[0] == "viptest.YouCanNoLongerTakeTheVip", "manual used message");
}
Console.WriteLine("PASS manual refusal");
if (args.Contains("--baseline")) return;

Run("core config defaults, comments and explicit time mode", () =>
{
    foreach (var json in new[] { """{"ServerId":17}""", """{/* defaults */}""", """{"TimeMode":1}""" })
    {
        using var f = new Fixture(coreConfig: json);
        f.Claim = (_, _) => Task.FromResult<TrialSession?>(Trial());
        f.Command(f.Player());
        f.Wait(() => f.Api.Grants.Count == 1);
        var units = f.Api.Grants.Single().Seconds;
        Check(json.Contains("TimeMode") ? units == 2 : units is > 110 and <= 120, "unexpected duration");
    }
});

Run("disabled and manual-only configs", () =>
{
    using (var f = new Fixture("""{"VipTestEnabled":false,"AutoGrantOnJoin":true}"""))
    {
        var p = f.Player();
        f.Join(p);
        f.Spawn(p);
        f.Command(p);
        Check(f.Plugin.TimersCreated == 0 && f.Claimed.IsEmpty, "disabled module active");
    }
    using var manual = new Fixture("""{"VipTestGroup":"VIP"}""");
    var player = manual.Player();
    manual.Join(player);
    manual.Spawn(player);
    Check(manual.Plugin.TimersCreated == 0, "legacy config must be manual-only");
    manual.Command(player);
    manual.Wait(() => manual.Api.Messages.Count == 1);
});

Run("spawn coalescing, cleanup and native thread boundary", () =>
{
    using var f = new Fixture();
    var p = f.Player();
    f.Plugin.OnAllPluginsLoaded(false);
    f.Join(p);
    for (var i = 0; i < 100; i++) f.Spawn(p);
    f.Advance(4);
    f.Spawn(p);
    Check(f.Plugin.Timers.Single().Due == 5 && f.Plugin.TimersCreated == 1, "first deadline shifted");
    f.Advance(5);
    f.Wait(() => f.Claimed.Count == 1 && LifetimeTrialStore.ClaimThread != 0);
    f.Flush();
    for (var i = 0; i < 10_000; i++) f.Spawn(p);
    Check(f.Plugin.TimersCreated == 1 && f.Plugin.Timers.Count == 0, "checked spawns create timers");
    Check(LifetimeTrialStore.InitThread != Server.GameThread && LifetimeTrialStore.ClaimThread != Server.GameThread,
        "database touched in game thread");
    f.Command(p);
    f.Wait(() => f.Api.Messages.Count == 1);
    Check(f.Claimed.Values.Single() == 2, "manual check suppressed after auto check");
});

Run("bots, HLTV and invalid controllers", () =>
{
    using var f = new Fixture();
    foreach (var p in new[] { f.Player(1, bot: true), f.Player(2, hltv: true), f.Player(3) })
    {
        if (p.Slot == 3) p.IsValid = false;
        f.Join(p);
        f.Spawn(p);
        f.Command(p);
    }
    Check(f.Plugin.TimersCreated == 0 && f.Claimed.IsEmpty, "ineligible controller reached scheduler");
});

Run("late authorization and temporary VIP", () =>
{
    using var f = new Fixture();
    var p = f.Player();
    var steam = p.AuthorizedSteamID;
    p.AuthorizedSteamID = null;
    f.Join(p);
    f.Advance(2);
    f.Spawn(p);
    f.Advance(5);
    Check(f.Claimed.IsEmpty && f.Plugin.Timers.Single().Due == 7, "lost later spawn opportunity");
    p.AuthorizedSteamID = steam;
    f.Api.Vip.Add(p.SteamID);
    f.Advance(7);
    f.Command(p);
    Check(f.Api.Messages.Single() == "vip.AlreadyVipPrivileges" && f.Claimed.IsEmpty, "active VIP protected");
    f.Api.Vip.Clear();
    f.Spawn(p);
    f.Advance(12);
    f.Wait(() => !f.Claimed.IsEmpty);
});

Run("authorization after the last automatic deadline", () =>
{
    using var f = new Fixture();
    var p = f.Player();
    var steam = p.AuthorizedSteamID!;
    p.AuthorizedSteamID = null;
    f.Join(p);
    f.Spawn(p);
    f.Advance(5);
    Check(f.Claimed.IsEmpty && f.Plugin.Timers.Count == 0, "unauthorized player polled");
    p.AuthorizedSteamID = steam;
    f.Plugin.Listen<Listeners.OnClientAuthorized>(d => d(p.Slot, steam));
    Check(f.Plugin.Timers.Count == 1, "late authorization lost the only automatic check");
    f.Advance(10);
    f.Wait(() => !f.Claimed.IsEmpty);
});

Run("manual-first grant, cookie and duplicate suppression", () =>
{
    using var f = new Fixture();
    var p = f.Player();
    var sql = new TaskCompletionSource<TrialSession?>();
    f.Claim = (_, _) => sql.Task;
    f.Join(p);
    f.Command(p);
    for (var i = 0; i < 100; i++) f.Command(p);
    Check(f.Api.GroupReads == 1, "duplicates reached group enumeration");
    f.Advance(5);
    sql.SetResult(Trial());
    f.Wait(() => f.Api.Messages.Count == 1);
    Check(f.Api.Grants.Count == 1 && f.Api.Grants[0].Seconds is > 0 and <= 120, "unexpected grant or duration");
    Check((int)f.Api.Cookies[p.SteamID] == 1 && f.Plugin.Timers.Count == 0, "cookie or timer cleanup");
    Check(f.Api.Messages[0].StartsWith("viptest.SuccessfullyPassed "), "success message");
    Check(f.Claimed.Values.Single() == 1, "duplicate storage call");
});

Run("slot reuse and reconnect during SQL", () =>
{
    using var f = new Fixture();
    var before = f.Player();
    var old = new TaskCompletionSource<TrialSession?>();
    var calls = 0;
    f.Claim = (_, _) => Interlocked.Increment(ref calls) == 1 ? old.Task : Task.FromResult<TrialSession?>(Trial());
    f.Command(before);
    f.Wait(() => Volatile.Read(ref calls) == 1);
    f.Disconnect(before);
    var other = f.Player(0, 999, 100);
    f.Join(other);
    f.Disconnect(other);
    Check(f.Plugin.Timers.Count == 0, "disconnect retained timer");
    var after = f.Player(0, before.SteamID, 100);
    f.Join(after);
    f.Advance(5);
    old.SetResult(Trial());
    f.Wait(() => f.Plugin.Timers.Count == 1);
    Check(f.Api.Grants.Count == 0 && f.Api.Cookies.Count == 0 && f.Api.Messages.Count == 0, "old request reached reused slot");
    f.Advance(6);
    f.Wait(() => f.Api.Grants.Count == 1);
    Check(calls == 2, "reconnect must run its own check");
});

Run("map change and hot reload reject old results", () =>
{
    using var f = new Fixture();
    var p = f.Player();
    var old = new TaskCompletionSource<TrialSession?>();
    f.Claim = (_, _) => old.Task;
    f.Command(p);
    f.Wait(() => !f.Claimed.IsEmpty);
    f.Join(p);
    f.Map();
    Check(f.Plugin.Timers.Count == 0, "map retained timer");
    f.Reload();
    Check(f.Plugin.Timers.Count == 1, "hot reload did not schedule connected client");
    old.SetResult(Trial());
    f.Flush();
    Check(f.Api.Grants.Count == 0 && f.Api.Messages.Count == 0, "stale plugin result applied");
    f.Claim = (_, _) => Task.FromResult<TrialSession?>(Trial());
    f.Advance(5);
    f.Wait(() => f.Api.Grants.Count == 1);
});

Run("map change alone ignores old results and resumes the current map", () =>
{
    using var f = new Fixture();
    var p = f.Player();
    var old = new TaskCompletionSource<TrialSession?>();
    f.Claim = (_, _) => old.Task;
    f.Command(p);
    f.Wait(() => !f.Claimed.IsEmpty);
    f.Map();
    f.Join(p);
    f.Advance(5);
    old.SetResult(Trial());
    f.Wait(() => f.Plugin.Timers.Count == 1);
    Check(f.Api.Grants.Count == 0, "old map granted VIP");
    f.Claim = (_, _) => Task.FromResult<TrialSession?>(Trial());
    f.Advance(6);
    f.Wait(() => f.Api.Grants.Count == 1);
});

Run("slot reuse before result for a different SteamID", () =>
{
    using var f = new Fixture();
    var p = f.Player();
    var old = new TaskCompletionSource<TrialSession?>();
    f.Claim = (id, _) => id == p.SteamID.ToString() ? old.Task : Task.FromResult<TrialSession?>(Trial());
    f.Command(p);
    f.Wait(() => !f.Claimed.IsEmpty);
    f.Disconnect(p);
    var next = f.Player(0, p.SteamID + 10, p.UserId);
    f.Command(next);
    f.Wait(() => f.Api.Grants.Count == 1);
    old.SetResult(Trial());
    f.Flush();
    Check(f.Api.Grants.Count == 1 && f.Api.Grants[0].Steam == next.SteamID && f.Api.Cookies.Count == 1,
        "old result reached the new player");
});

Run("bounded storage work across disconnected clients", () =>
{
    using var f = new Fixture();
    var hold = new TaskCompletionSource<TrialSession?>();
    f.Claim = (_, _) => hold.Task;
    for (var slot = 0; slot < 70; slot++)
    {
        var p = f.Player(slot);
        f.Command(p);
        f.Disconnect(p);
    }
    f.Wait(() => f.Claimed.Count == 70);
    var next = f.Player(0, 900);
    f.Join(next);
    f.Advance(5);
    Check(!f.Claimed.ContainsKey("900") && f.Plugin.Timers.Count == 0, "capacity exceeded or polling timer");
    f.Claim = (_, _) => Task.FromResult<TrialSession?>(Trial());
    hold.SetResult(null);
    f.Wait(() => f.Plugin.Timers.Count == 1);
    f.Advance(6);
    f.Wait(() => f.Api.Grants.Count == 1);
    Check(f.Api.Grants[0].Steam == 900, "capacity waiter lost");
});

Run("stored group changes during request", () =>
{
    using var f = new Fixture();
    var p = f.Player();
    f.Claim = (_, _) => Task.FromResult<TrialSession?>(Trial("OLD"));
    f.Join(p);
    f.Advance(5);
    f.Wait(() => f.Api.GroupReads == 2);
    Check(f.Api.Grants.Count == 0, "stale group granted");
    f.Api.Groups = ["VIP", "OLD"];
    f.Spawn(p);
    f.Advance(10);
    f.Wait(() => f.Api.Grants.Count == 1);
    Check(f.Api.Grants[0].Group == "OLD", "stored group replaced by config group");
});

Run("paid VIP arriving before the completion", () =>
{
    using var f = new Fixture();
    var p = f.Player();
    var result = new TaskCompletionSource<TrialSession?>();
    f.Claim = (_, _) => result.Task;
    f.Command(p);
    f.Wait(() => !f.Claimed.IsEmpty);
    f.Api.Vip.Add(p.SteamID);
    result.SetResult(Trial());
    f.Flush();
    Check(f.Api.Grants.Count == 0 && f.Api.Cookies.Count == 0, "existing VIP overwritten");
});

Run("database failure default and server 33 retry", () =>
{
    using (var f = new Fixture())
    {
        var p = f.Player();
        f.Claim = (_, _) => Task.FromException<TrialSession?>(new IOException("database"));
        f.Join(p);
        f.Advance(5);
        f.Wait(() => !f.Claimed.IsEmpty);
        f.Flush();
        Check(f.Plugin.Timers.Count == 0 && f.Api.Messages.Count == 0, "default mode retried");
    }
    using var legacy = new Fixture("""{"VipTestGroup":"VIP","AutoGrantOnJoin":true,"RetryOnDatabaseFailure":true}""");
    var player = legacy.Player();
    legacy.Claim = (_, _) => Task.FromException<TrialSession?>(new IOException("database"));
    legacy.Command(player);
    legacy.Wait(() => legacy.Api.Messages.Count == 1);
    Check(legacy.Api.Messages[0] == "Пробный VIP временно недоступен. Попробуйте позже." &&
        legacy.Plugin.Timers.Count == 0, "manual failure behavior");
    legacy.Join(player);
    for (var time = 5; time < 5 + 15 * 10; time += 15)
    {
        legacy.Advance(time);
        legacy.Wait(() => legacy.Plugin.Timers.Count == 1);
        Check(legacy.Plugin.Timers.Single().Due == time + 15, "retry cadence");
    }
    legacy.Disconnect(player);
    Check(legacy.Plugin.Timers.Count == 0 && legacy.Api.Grants.Count == 0, "retry survived disconnect");
});

Run("spawns cannot bypass database retry delay", () =>
{
    using var f = new Fixture("""{"VipTestGroup":"VIP","AutoGrantOnJoin":true,"RetryOnDatabaseFailure":true}""");
    var p = f.Player();
    f.Claim = (_, _) => Task.FromException<TrialSession?>(new IOException("database"));
    f.Join(p);
    f.Advance(2);
    f.Spawn(p);
    f.Advance(5);
    f.Wait(() => f.Plugin.Timers.Count == 1);
    Check(f.Plugin.Timers.Single().Due == 20, "deferred spawn bypassed retry delay");
    for (var t = 6; t < 20; t++)
    {
        f.Advance(t);
        f.Spawn(p);
        Check(f.Plugin.Timers.Single().Due == 20, "new spawn moved retry deadline");
    }
    f.Advance(20);
    f.Wait(() => f.Plugin.Timers.Count == 1);
    Check(f.Claimed.Values.Single() == 2 && f.Plugin.Timers.Single().Due == 35, "retry cadence drifted");
});

Run("initialization failure recovers", () =>
{
    var initCalls = 0;
    using var f = new Fixture(initialization: () => Interlocked.Increment(ref initCalls) == 1
        ? Task.FromException(new IOException("initialization")) : Task.CompletedTask);
    var p = f.Player();
    f.Wait(() => Volatile.Read(ref initCalls) == 1);
    f.Flush();
    f.Command(p);
    f.Wait(() => f.Api.Messages.Count == 1);
    Check(initCalls == 2 && f.Claimed.Count == 1, "initialization was not retried");
});

Run("VIPCore exceptions allow later manual checks", () =>
{
    using var f = new Fixture();
    var p = f.Player();
    f.Api.ThrowCookie = true;
    f.Command(p);
    Check(f.Claimed.IsEmpty, "cookie failure reached storage");
    f.Api.ThrowCookie = false;
    f.Api.ThrowGrant = true;
    f.Claim = (_, _) => Task.FromResult<TrialSession?>(Trial());
    f.Command(p);
    f.Wait(() => f.Api.GroupReads == 3);
    f.Api.ThrowGrant = false;
    f.Command(p);
    f.Wait(() => f.Api.Grants.Count == 1);
});

Run("time conversion across all modes", () =>
{
    var divisors = new[] { 1, 60, 3600, 86400 };
    foreach (var seconds in new[] { 1, 59, 60, 61, 3599, 3600, 3601, 86399, 86400 })
        for (var mode = 0; mode < divisors.Length; mode++)
            Check(TrialTime.ToCoreUnits(seconds, mode) == (int)Math.Ceiling((double)seconds / divisors[mode]),
                "incorrect rounding for remaining duration");
});

static TrialSession Trial(string group = "VIP") => new(DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 120, group);
static void Run(string name, Action test)
{
    test();
    Console.WriteLine($"PASS {name}");
}

static void Check(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
}

sealed class Fixture : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("vip-test-runtime-").FullName;
    public VipTest Plugin { get; private set; }
    public TestApi Api { get; }
    public readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Claimed = new();
    public Func<string, bool, Task<TrialSession?>> Claim = (_, _) => Task.FromResult<TrialSession?>(null);

    public Fixture(string config = """{"VipTestGroup":"VIP","AutoGrantOnJoin":true}""", bool hotReload = false,
        Func<Task>? initialization = null, string? coreConfig = null)
    {
        Server.Drain();
        Server.TickedTime = 0;
        Utilities.Players.Clear();
        File.WriteAllText(Path.Combine(_root, "vip_test.json"), config);
        File.WriteAllText(Path.Combine(_root, "vip_core.json"), coreConfig ?? """{"ServerId":0,"TimeMode":0}""");
        Api = new TestApi(_root);
        PluginCapability<IVipCoreApi>.Provider = Api;
        LifetimeTrialStore.Initialize = initialization ?? (() => Task.CompletedTask);
        LifetimeTrialStore.Claim = (id, used) =>
        {
            Claimed.AddOrUpdate(id, 1, (_, old) => old + 1);
            return Claim(id, used);
        };
        Plugin = new();
        Plugin.OnAllPluginsLoaded(hotReload);
    }

    public CCSPlayerController Player(int slot = 0, ulong? steam = null, int? userId = null, bool bot = false, bool hltv = false)
    {
        var p = new CCSPlayerController(slot, userId ?? slot + 100, steam ?? (ulong)slot + 100)
            { IsBot = bot, IsHLTV = hltv };
        Utilities.Players[slot] = p;
        return p;
    }

    public void Spawn(CCSPlayerController p) => Spawn(new EventPlayerSpawn { Userid = p });
    public void Spawn(EventPlayerSpawn ev) => Plugin.Raise(ev);
    public void Join(CCSPlayerController p) => Plugin.Raise(new EventPlayerConnectFull { Userid = p });
    public void Command(CCSPlayerController p) => Plugin.OnCommandVipTest(p, new CommandInfo());
    public void Disconnect(CCSPlayerController p)
    {
        p.IsValid = false;
        Utilities.Players.Remove(p.Slot);
        Plugin.Listen<Listeners.OnClientDisconnect>(d => d(p.Slot));
        Plugin.Raise(new EventPlayerDisconnect { Userid = p });
    }
    public void Map() { Plugin.Listen<Listeners.OnMapEnd>(d => d()); Plugin.Listen<Listeners.OnMapStart>(d => d("test")); }
    public void Reload()
    {
        Plugin.Unload(true);
        Plugin = new();
        Plugin.OnAllPluginsLoaded(true);
    }

    public void Advance(double time)
    {
        Server.TickedTime = time;
        foreach (var timer in Plugin.Timers.Where(t => t.Active && t.Due <= time).Reverse().ToArray())
            if (timer.Active) timer.Fire();
        Server.Drain();
    }

    public void Wait(Func<bool> done)
    {
        var timeout = Stopwatch.StartNew();
        while (true)
        {
            Server.Drain();
            if (done()) return;
            if (timeout.Elapsed.TotalSeconds > 5) throw new TimeoutException("Timed out waiting for fixture");
            Thread.Sleep(1);
        }
    }

    public void Flush()
    {
        Thread.Sleep(30);
        Server.Drain();
    }

    public void Dispose()
    {
        Plugin.Unload(false);
        Flush();
        Directory.Delete(_root, recursive: true);
    }
}

sealed class TestApi(string path) : IVipCoreApi
{
    public readonly HashSet<ulong> Vip = [];
    public readonly List<(ulong Steam, string Group, int Seconds)> Grants = [];
    public readonly List<string> Messages = [];
    public readonly Dictionary<ulong, object> Cookies = [];
    public string[] Groups = ["VIP"];
    public bool ThrowCookie;
    public bool ThrowGrant;
    public int GroupReads;
    public string CoreConfigDirectory => path;
    public string ModulesConfigDirectory => path;
    public string GetDatabaseConnectionString => "unused";
    private static void OnGameThread()
    {
        if (Environment.CurrentManagedThreadId != Server.GameThread) throw new InvalidOperationException("Off game thread");
    }
    public bool IsClientVip(CCSPlayerController p) { OnGameThread(); return Vip.Contains(p.SteamID); }
    public string[] GetVipGroups() { OnGameThread(); GroupReads++; return [.. Groups]; }
    public T GetPlayerCookie<T>(ulong steamId, string feature)
    {
        OnGameThread();
        if (ThrowCookie) throw new InvalidOperationException("cookie");
        return Cookies.TryGetValue(steamId, out var value) ? (T)value : default!;
    }
    public void SetPlayerCookie<T>(ulong steamId, string feature, T value) { OnGameThread(); Cookies[steamId] = value!; }
    public void GiveClientTemporaryVip(CCSPlayerController p, string group, int time)
    {
        OnGameThread();
        if (ThrowGrant) throw new InvalidOperationException("grant");
        Grants.Add((p.SteamID, group, time));
        Vip.Add(p.SteamID);
    }
    public string GetTranslatedText(string key, params object[] args) =>
        args.Length == 0 ? key : key + " " + string.Join(" ", args);
    public void PrintToChat(CCSPlayerController p, string text) { OnGameThread(); Messages.Add(text); }
}
