using System.Numerics;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Utils;
using VIP_HitMarker;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

internal static partial class Program
{
    private const string CookieKey = "hitmarker_prefs";
    private const string Body = "particles/body.vpcf";
    private const string Head = "particles/head.vpcf";
    private const string Alternate = "particles/alternate.vpcf";
    private const int UnrelatedIndex = 555;
    private static bool _baseline;

    private static int Main(string[] args)
    {
        var options = args.ToHashSet(StringComparer.Ordinal);
        if (options.Count != args.Length || options.Any(option => option is not ("--baseline" or "--bench")))
        {
            Console.Error.WriteLine("Usage: dotnet run --project VIPCore/tests/VIP_HitMarker.RuntimeTests -- [--baseline] [--bench]");
            return 2;
        }
        _baseline = options.Contains("--baseline");
        if (options.Contains("--bench")) return RunManagedBenchmark();

        var tests = new List<Action>
        {
            HitGatesAndLiveFfa,
            DefaultOffAndCookieFallbacks,
            MenuPreviewOverridesAndReset,
            RefreshReplacesAndExtendsDeadline,
            ExplicitDurationsAndTickOrder,
            LifecycleRemovesMarkersOnce,
            FollowPreservesPose,
            OwnerAndInitialObserversOnly,
            PrecacheBeforeCore
        };
        if (!_baseline) AddCandidateTests(tests);

        var failures = 0;
        foreach (var test in tests)
        {
            try
            {
                test();
                Console.WriteLine($"PASS {test.Method.Name}");
            }
            catch (Exception e)
            {
                failures++;
                Console.Error.WriteLine($"FAIL {test.Method.Name}: {e}");
            }
        }
        Console.WriteLine($"{(_baseline ? "Baseline" : "Candidate")}: {tests.Count - failures}/{tests.Count} scenarios passed (managed stubs; no CS2 server).");
        return failures == 0 ? 0 : 1;
    }

    static partial void AddCandidateTests(List<Action> tests);

    private static void HitGatesAndLiveFfa()
    {
        var f = new Fixture();
        var stranger = f.Player(10);
        var bot = f.Player(11, CsTeam.CounterTerrorist, bot: true);
        var invalid = f.Player(12, CsTeam.CounterTerrorist);
        invalid.Invalidate();
        f.SeedVip(bot);
        foreach (var hit in new[]
                 {
                     new EventPlayerHurt(null, f.Victim), new EventPlayerHurt(f.Shooter, null),
                     new EventPlayerHurt(f.Shooter, invalid), new EventPlayerHurt(invalid, f.Victim),
                     new EventPlayerHurt(f.Shooter, f.Shooter), new EventPlayerHurt(bot, f.Victim),
                     new EventPlayerHurt(stranger, f.Victim), new EventPlayerHurt(f.Shooter, f.Victim, "inferno")
                 })
            Equal<HookResult?>(HookResult.Continue, f.Plugin.Fire(hit));
        f.Core.Available = false;
        f.Hit();
        f.Core.Available = true;
        f.Core.States[f.Shooter.SteamID] = FeatureState.Disabled;
        f.Hit();
        f.Core.States[f.Shooter.SteamID] = FeatureState.NoAccess;
        f.Hit();
        f.Core.States[f.Shooter.SteamID] = FeatureState.Enabled;
        f.Victim.Team = f.Shooter.Team;
        f.Hit();
        Equal(0, Utilities.CreateAttempts);

        ConVar.Ffa.Value = true;
        f.Hit();
        Equal(Body, f.Last.EffectName);
        ConVar.Ffa.Value = false;
        f.Hit();
        Equal(1, Utilities.CreateAttempts);
        f.Shooter.PawnIsAlive = false;
        f.Hit(victim: bot, headshot: true);
        Equal(2, Utilities.CreateAttempts, "Bot victim and delayed damage by a dead controller are permitted");
        Equal(Head, f.Last.EffectName);
    }

    private static void DefaultOffAndCookieFallbacks()
    {
        foreach (var raw in new[] { null, "", "{broken", "null", "{}", "{\"m\":\"\"}", "{\"m\":\"off\"}" })
        {
            var f = new Fixture(cookie: raw);
            f.Hit(headshot: true);
            f.Hit();
            Equal(0, Utilities.CreateAttempts, $"Expected default-off for {raw ?? "absent cookie"}");
            Equal(1, f.Core.CookieReads);
            Equal(0, f.Core.CookieWrites);
        }

        var selected = new Fixture(cookie: """{"m":"second"}""");
        selected.Core.Entries["vip"] = Entries(
            Entry("", "particles/invalid.vpcf"), Entry("first", Body, Head),
            Entry("second", ""), Entry("second", Alternate), Entry("second", Body));
        selected.Hit(headshot: true);
        Equal(Alternate, selected.Last.EffectName, "First valid matching name; missing headshot uses normal file");
        selected.Core.Entries["vip"] = Entries(Entry("first", Body, Head), Entry("SECOND", Alternate));
        selected.Hit(headshot: true);
        Equal(Head, selected.Last.EffectName, "Case-sensitive selection with explicit missing-name fallback");
        Equal(0, selected.Core.CookieWrites);
        Equal("""{"m":"second"}""", selected.Cookie());

        selected.Core.Entries["new"] = Entries(Entry("different", Alternate));
        selected.Core.LoadPlayer(selected.Shooter, "new");
        selected.Hit();
        Equal(Alternate, selected.Last.EffectName, "Fallback reads the player's current group");
    }

    private static void MenuPreviewOverridesAndReset()
    {
        var f = new Fixture(cookie: null);
        f.OpenMenu();
        Equal(1, f.Menu.Names.Count(), "Unselected marker has no settings or preview yet");
        f.Click("hitmarker.Marker");
        f.Click("first");
        Equal(Body, f.Last.EffectName);
        using (var saved = JsonDocument.Parse(f.Cookie()))
        {
            Equal("first", saved.RootElement.GetProperty("m").GetString());
            Equal(true, saved.RootElement.GetProperty("hs").GetBoolean());
            Equal(true, saved.RootElement.GetProperty("sp").GetBoolean());
        }

        f.OpenMenu();
        f.Click("hitmarker.Headshot");
        f.Hit(headshot: true);
        Equal(Body, f.Last.EffectName);
        f.Click("hitmarker.Duration");
        f.Click("hitmarker.Position");
        f.Click("hitmarker.Distance");
        f.Click("hitmarker.OffsetX");
        f.Click("hitmarker.OffsetY");
        using (var saved = JsonDocument.Parse(f.Cookie()))
        {
            Equal(.4f, saved.RootElement.GetProperty("t").GetSingle());
            Equal(80f, saved.RootElement.GetProperty("d").GetSingle());
            Equal(10f, saved.RootElement.GetProperty("x").GetSingle());
            Equal(10f, saved.RootElement.GetProperty("y").GetSingle());
        }
        Equal(Body, f.Last.EffectName, "Position preview always uses normal effect");
        Near(new Vector3(80, -10, 10), f.Last.Poses[^1].Position);
        f.Click("hitmarker.Reset");
        using (var saved = JsonDocument.Parse(f.Cookie()))
        {
            Equal(.4f, saved.RootElement.GetProperty("t").GetSingle());
            Check(new[] { "d", "x", "y" }.All(key => !saved.RootElement.TryGetProperty(key, out _)), "Reset only clears position overrides");
        }
        Near(new Vector3(60, 0, 0), f.Last.Poses[^1].Position);
        f.OpenMenu();
        f.Click("hitmarker.Spectators");
        using (var saved = JsonDocument.Parse(f.Cookie())) Equal(false, saved.RootElement.GetProperty("sp").GetBoolean());
        f.Click("hitmarker.Marker");
        f.Click("hitmarker.Disable");
        Check(!f.Last.IsValid, "Disable retires the marker immediately in the synchronous-delete model");
        var before = Utilities.CreateAttempts;
        f.Hit();
        Equal(before, Utilities.CreateAttempts);
        using var disabled = JsonDocument.Parse(f.Cookie());
        Equal("off", disabled.RootElement.GetProperty("m").GetString());
    }

    private static void RefreshReplacesAndExtendsDeadline()
    {
        var f = new Fixture();
        f.Hit(headshot: true);
        var first = f.Last;
        Sequence(first.Calls, "Teleport", "Spawn", "Start");
        Check(first.StartActive, "Particle retains StartActive");
        f.Step(.125);
        f.OpenMenu();
        f.Click("hitmarker.Preview");
        var second = f.Last;
        Equal(Body, second.EffectName);
        Sequence(first.Calls, "Teleport", "Spawn", "Start", "Teleport", "DestroyImmediately", "Remove");
        Sequence(second.Calls, "Teleport", "Spawn", "Start");
        f.Step(.25);
        Check(second.IsValid, "Original expiry must not remove the replacement");
        f.Step(.375);
        Check(!second.IsValid, "Replacement gets its own full duration");
        Sequence(second.Calls, "Teleport", "Spawn", "Start", "Teleport", "DestroyImmediately", "Remove");
        Equal(_baseline ? 2 : 0, f.Plugin.Timers.Count, "CSS managed timer registrations retained after one-shots");
    }

    private static void ExplicitDurationsAndTickOrder()
    {
        foreach (var duration in new[] { .01f, .05f, .25f, 1f })
        {
            var f = new Fixture(cookie: JsonSerializer.Serialize(new { m = "first", t = duration }));
            var deadline = (double)MathF.Max(.05f, duration);
            f.Hit();
            var particle = f.Last;
            f.Step(deadline - .001);
            Equal(2, particle.Poses.Count);
            f.Step(deadline + .001);
            Check(!particle.IsValid, $"Expiration for requested {duration}s");
            Equal(2, particle.Poses.Count, "Expired marker must be removed before follow");
        }
    }

    private static void LifecycleRemovesMarkersOnce()
    {
        foreach (var stop in new Action<Fixture>[]
                 {
                     f => f.Plugin.Fire(new EventPlayerDeath(f.Shooter)),
                     f => f.Disconnect(f.Shooter),
                     f => f.Core.RemovePlayer(f.Shooter),
                     f => f.Plugin.Fire(new EventRoundEnd()),
                     f => f.Plugin.Unload(hotReload: true)
                 })
        {
            var f = new Fixture();
            f.Hit();
            var particle = f.Last;
            stop(f);
            f.Plugin.Fire(new EventRoundEnd());
            f.Step(1);
            Sequence(particle.Calls, "Teleport", "Spawn", "Start", "DestroyImmediately", "Remove");
            Equal(0, f.Core.CookieWrites, "Cleanup doesn't rewrite preferences");
        }
    }

    private static void FollowPreservesPose()
    {
        var f = new Fixture(cookie: """{"m":"first","d":12,"x":3,"y":4}""");
        var pawn = f.Shooter.PlayerPawn.Value!;
        pawn.AbsOrigin = new(10, 20, 30);
        pawn.ViewOffset = new(1, 2, 3);
        pawn.EyeAngles = new(0, 90, 13);
        f.Hit();
        Near(new Vector3(14, 34, 37), f.Last.Poses[^1].Position);
        Near(new Vector3(0, 90, 13), f.Last.Poses[^1].Angles);
        pawn.AbsOrigin = new(-3, 7, 10);
        pawn.ViewOffset = new(2, 4, 9);
        pawn.EyeAngles = new(90, 0, -17);
        f.Step(.125);
        Near(new Vector3(-1, 8, 11), f.Last.Poses[^1].Position);
        Near(new Vector3(90, 0, -17), f.Last.Poses[^1].Angles);
        Near(Vector3.Zero, f.Last.Poses[^1].Velocity);

        f = new Fixture(cookie: """{"m":"first","d":0,"x":3,"y":-4}""");
        pawn = f.Shooter.PlayerPawn.Value!;
        pawn.EyeAngles = new(-90, 180, 0);
        f.Hit();
        Near(new Vector3(0, 3, -4), f.Last.Poses[^1].Position);
    }

    private static void OwnerAndInitialObserversOnly()
    {
        var f = new Fixture();
        var observer = f.Player(4, alive: false);
        var late = f.Player(5, alive: false);
        var bot = f.Player(6, alive: false, bot: true);
        var alive = f.Player(7);
        Observe(observer, f.Shooter);
        Observe(bot, f.Shooter);
        Observe(alive, f.Shooter);
        f.Hit();
        Observe(late, f.Shooter);
        var index = (int)f.Last.Index;
        var rows = f.Transmit((f.Victim, true), (observer, true), (f.Shooter, false), (alive, true), (bot, true), (late, true));
        Equal(false, rows[0].Contains(index));
        Equal(true, rows[1].Contains(index));
        Equal(false, rows[2].Contains(index), "Owner visibility must not force the bit outside PVS");
        Check(rows.Skip(3).All(row => !row.Contains(index)), "Neither bots, live players nor late observers inherit the effect");
        Equal(true, f.Transmit((f.Shooter, true))[0].Contains(index));

        f = new Fixture(cookie: """{"m":"first","sp":false}""");
        observer = f.Player(4, alive: false);
        Observe(observer, f.Shooter);
        f.Hit();
        Equal(0, Utilities.PlayerWalks);
        Equal(false, f.Transmit((observer, true))[0].Contains((int)f.Last.Index));
    }

    private static void PrecacheBeforeCore() => CheckManifest("""
        { "Groups": {
          "vip": { "Values": { "HitMarker": [
            { "particle": "particles/body.vpcf", "headshot": "particles/head.vpcf" },
            { "particle": "PARTICLES/BODY.vpcf", "headshot": "" },
          ] } },
          "gold": { "Values": { "HitMarker": [{ "particle": "particles/alternate.vpcf" }] } },
        } }
        """);

    private static void CheckManifest(string contents)
    {
        // Isolate config under this test's build directory; never read real server configuration.
        var root = Path.Combine(AppContext.BaseDirectory, "fixture-" + Guid.NewGuid().ToString("N"));
        var config = Path.Combine(root, "configs", "plugins", "VIPCore");
        try
        {
            var f = new Fixture(start: false, config: config);
            Application.RootDirectory = root;
            Directory.CreateDirectory(config);
            File.WriteAllText(Path.Combine(config, "vip.json"), contents);
            f.Plugin.Load(hotReload: false);
            var manifest = new ResourceManifest();
            f.Plugin.Invoke<Listeners.OnServerPrecacheResources>(callback => callback(manifest));
            Check(manifest.Resources.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(new[] { Body, Head, Alternate }) && manifest.Resources.Count == 3,
                "Precache should collect and deduplicate group resources before Core is resolved");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static object Entry(string name, string particle, string? headshot = "", float duration = .25f) =>
        new { name, particle, headshot, duration };
    private static string Entries(params object[] entries) => JsonSerializer.Serialize(entries);

    private static void Observe(CCSPlayerController viewer, CCSPlayerController target) =>
        viewer.Pawn.Value!.ObserverServices = new() { ObserverTarget = new(target.PlayerPawn.Raw) };

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
    private static void Equal<T>(T expected, T actual, string? message = null) =>
        Check(EqualityComparer<T>.Default.Equals(expected, actual), $"{message ?? "Unexpected value"}. Expected {expected}, got {actual}.");
    private static void Sequence(IEnumerable<string> actual, params string[] expected) =>
        Check(expected.SequenceEqual(actual), $"Expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}]");
    private static void Near(Vector3 expected, Vector3? actual) =>
        Check(actual.HasValue && Vector3.Distance(expected, actual.Value) < .0001f, $"Expected pose {expected}, got {actual}");

    private sealed class Fixture
    {
        public FakeCore Core { get; }
        public VipHitMarker Plugin { get; } = new();
        public CCSPlayerController Shooter { get; }
        public CCSPlayerController Victim { get; }
        public CParticleSystem Last => Utilities.Particles[^1];
        public TestMenu Menu => Core.Menu ?? throw new InvalidOperationException("No menu opened");

        public Fixture(string? cookie = """{"m":"first"}""", bool start = true, string config = "")
        {
            Server.Reset();
            Utilities.Reset();
            ConVar.Ffa.Value = false;
            PluginCapability<IVipCoreApi>.Provider = null;
            Application.RootDirectory = config;
            Core = new(config);
            Shooter = Player(1);
            Victim = Player(2, CsTeam.CounterTerrorist);
            Core.Entries["vip"] = Entries(Entry("first", Body, Head));
            SeedVip(Shooter, cookie);
            if (!start) return;
            PluginCapability<IVipCoreApi>.Provider = () => Core;
            Plugin.Load(hotReload: false);
            Plugin.OnAllPluginsLoaded(hotReload: false);
            Server.RunWorldUpdate();
            Equal<FeatureType>(FeatureType.Selectable, Core.RegisteredType);
            Equal(1, Core.Registrations);
        }

        public CCSPlayerController Player(int slot, CsTeam team = CsTeam.Terrorist, bool alive = true, bool bot = false,
            ulong? steamId = null)
        {
            var pawn = NewPawn(slot);
            var controller = new CCSPlayerController
            {
                EntityHandle = new(Utilities.Raw((uint)(slot + 200))),
                Slot = slot, SteamID = steamId ?? (ulong)(100000 + slot), Team = team, PawnIsAlive = alive, IsBot = bot,
                Pawn = new(pawn.EntityHandle.Raw), PlayerPawn = new(pawn.EntityHandle.Raw)
            };
            Utilities.Players.Add(controller);
            return controller;
        }

        public static CCSPlayerPawn NewPawn(int slot) => new()
        {
            EntityHandle = new(Utilities.Raw((uint)(slot + 400))),
        };

        public void SeedVip(CCSPlayerController player, string? raw = """{"m":"first"}""")
        {
            Core.LoadPlayer(player, "vip");
            if (raw != null) Core.Cookies[(player.SteamID, CookieKey)] = raw;
        }
        public string Cookie() => (string)Core.Cookies[(Shooter.SteamID, CookieKey)];
        public void OpenMenu() => Core.Feature!.OnSelectItem(Shooter, FeatureState.Enabled);
        public void Click(string key) => Menu.Click(Shooter, key);
        public void Hit(CCSPlayerController? shooter = null, CCSPlayerController? victim = null, bool headshot = false) =>
            Equal<HookResult?>(HookResult.Continue, Plugin.Fire(new EventPlayerHurt(shooter ?? Shooter, victim ?? Victim,
                hitgroup: headshot ? (int)HitGroup_t.HITGROUP_HEAD : 0)));
        public void Step(double time)
        {
            Server.RunWorldUpdate();
            Server.TickedTime = time;
            Plugin.RunTimers(); // CSS timers run before OnTick.
            Plugin.Invoke<Listeners.OnTick>(callback => callback());
        }
        public void Disconnect(CCSPlayerController player)
        {
            Utilities.Players.Remove(player);
            player.Invalidate();
            Plugin.Invoke<Listeners.OnClientDisconnectPost>(callback => callback(player.Slot));
        }
        public HashSet<int>[] Transmit(params (CCSPlayerController? Viewer, bool InPvs)[] viewers)
        {
            var entries = viewers.Select(viewer =>
            {
                var info = new CCheckTransmitInfo();
                info.TransmitEntities.Add(UnrelatedIndex);
                if (viewer.InPvs)
                    foreach (var entity in CEntityInstance.Entities.Values.Where(entity => entity.Index >= 1000))
                        info.TransmitEntities.Add((int)entity.Index);
                return (info, viewer.Viewer);
            }).ToArray();
            Plugin.Invoke<Listeners.CheckTransmit>(callback => callback(new(entries)));
            var rows = entries.Select(entry => entry.info.TransmitEntities).ToArray();
            Check(rows.All(row => row.Contains(UnrelatedIndex)), "Filter modified an unrelated entity bit");
            return rows;
        }
    }
}
