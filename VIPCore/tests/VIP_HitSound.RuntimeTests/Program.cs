using System.Globalization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Utils;
using VipCoreApi;
using VIP_HitSound;
using static VipCoreApi.IVipCoreApi;

internal static class Program
{
    internal static int Main(string[] args)
    {
        if (args.Contains("--benchmark")) return ManagedBenchmark.Run(args);
        var tests = SharedTests().Concat(args.Contains("--candidate") ? CandidateTests.All() : []);
        int passed = 0, failed = 0;
        foreach (var (name, test) in tests)
        {
            try { test(); passed++; Console.WriteLine($"PASS {name}"); }
            catch (Exception e) { failed++; Console.WriteLine($"FAIL {name}: {e}"); }
        }
        Console.WriteLine($"RESULT passed={passed} failed={failed} framework={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
        return failed == 0 ? 0 : 1;
    }
    internal static void Equal<T>(T expected, T actual, string context = "")
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"{context}: expected={expected}, actual={actual}");
    }
    internal static void True(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static IEnumerable<(string, Action)> SharedTests()
    {
        yield return ("defaults normal and headshot fallback", () =>
        {
            using var f = new Fixture(); f.Hurt(); f.Hurt(head: true);
            Equal(2, f.Attacker.Commands.Count); Equal("playvol sounds/normal.vsnd 1", f.Attacker.Commands[1]);
        });
        yield return ("explicit headshot and normal off", () =>
        {
            using var f = new Fixture(); f.Cookie("hitsound_hs", "Head"); f.Cookie("hitsound_normal", "off");
            f.Hurt(); Equal(0, f.Attacker.Commands.Count); f.Hurt(head: true); Equal("playvol sounds/head.vsnd 1", f.Attacker.Commands.Single());
        });
        yield return ("headshot off and missing selected name fall back to normal", () =>
        {
            foreach (var setting in new[] { "off", "removed" })
            {
                using var f = new Fixture(); f.Cookie("hitsound_hs", setting); f.Hurt(head: true);
                Equal("playvol sounds/normal.vsnd 1", f.Attacker.Commands.Single());
            }
        });
        yield return ("missing normal selection remains silent", () =>
        {
            using var f = new Fixture(); f.Cookie("hitsound_normal", "removed"); f.Hurt(); Equal(0, f.Attacker.Commands.Count);
        });
        yield return ("invalid hurt actors and self hits", () =>
        {
            using var f = new Fixture();
            f.Hurt(attacker: f.Victim, victim: f.Victim); f.Attacker.IsBot = true; f.Hurt(); f.Attacker.IsBot = false;
            f.Attacker.IsValid = false; f.Hurt(); f.Attacker.IsValid = true; f.Victim.IsValid = false; f.Hurt();
            f.Plugin.Fire(new EventPlayerHurt()); Equal(0, f.Attacker.Commands.Count); Equal(0, f.Api.Deserializations);
        });
        yield return ("team hurt suppressed unless FFA", () =>
        {
            using var f = new Fixture(); f.Victim.Team = f.Attacker.Team; f.Hurt(); Equal(0, f.Attacker.Commands.Count);
            ConVar.Ffa.Enabled = true; f.Hurt(); Equal(1, f.Attacker.Commands.Count);
        });
        yield return ("VIP access and state remain live", () =>
        {
            using var f = new Fixture(); f.Hurt(); f.Attacker.Commands.Clear();
            f.Api.Available = false; f.Hurt(); f.Api.Available = true;
            f.Api.States[f.Attacker.SteamID] = FeatureState.Disabled; f.Hurt();
            f.Api.States[f.Attacker.SteamID] = FeatureState.NoAccess; f.Hurt();
            f.Api.Groups.Remove(f.Attacker.SteamID); f.Hurt(); Equal(0, f.Attacker.Commands.Count);
        });
        yield return ("invalid entries filtered; bad JSON and null quiet", () =>
        {
            foreach (var json in new[] { "{broken", "null", "[]", "[{\"name\":\"\",\"path\":\"bad\"},{\"name\":\"empty\"}]" })
            {
                using var f = new Fixture(json: json); f.Hurt(); Equal(0, f.Attacker.Commands.Count);
            }
        });
        yield return ("spectators eligible only for dead humans observing attacker", () =>
        {
            using var f = new Fixture(); var good = f.Spectator(3); var alive = f.Spectator(4); alive.PawnIsAlive = true;
            var bot = f.Spectator(5); bot.IsBot = true; var invalid = f.Spectator(6); invalid.IsValid = false;
            var wrong = f.Spectator(7); wrong.Pawn.Value!.ObserverServices!.ObserverTarget = new(f.Victim.PlayerPawn.Value);
            f.Hurt(); Equal(1, good.Commands.Count); Equal(0, alive.Commands.Count); Equal(0, bot.Commands.Count); Equal(0, invalid.Commands.Count); Equal(0, wrong.Commands.Count);
        });
        yield return ("spectators cookie disables scanning and preview is private", () =>
        {
            using var f = new Fixture(); var spectator = f.Spectator(3); f.Cookie("hitsound_spectators", 2); f.Hurt();
            Equal(0, spectator.Commands.Count); Equal(0, Utilities.PlayerScans); Equal(0, Utilities.SlotLookups);
            f.Root(); f.Api.Menu!.Click(f.Attacker, "hitsound.Normal"); f.Api.Menu!.Click(f.Attacker, "Second");
            Equal(0, spectator.Commands.Count); Equal("Second", f.Api.Cookies[(f.Attacker.SteamID, "hitsound_normal")]);
        });
        yield return ("disconnected spectator excluded", () =>
        {
            using var f = new Fixture(); var observer = f.Spectator(3); observer.Connected = PlayerConnectedState.Disconnected; f.Hurt(); Equal(0, observer.Commands.Count);
        });
        yield return ("same-tick observer target switch is live", () =>
        {
            using var f = new Fixture(); var observer = f.Spectator(3); f.Hurt(); Equal(1, observer.Commands.Count);
            observer.Pawn.Value!.ObserverServices!.ObserverTarget = new(f.Victim.PlayerPawn.Value); f.Hurt(); Equal(1, observer.Commands.Count);
            observer.Pawn.Value.ObserverServices.ObserverTarget = new(f.Attacker.PlayerPawn.Value); f.Hurt(); Equal(2, observer.Commands.Count);
        });
        yield return ("duplicate name previews clicked entry but hurt chooses first", () =>
        {
            using var f = new Fixture(json: "[{\"name\":\"Dup\",\"path\":\"first\"},{\"name\":\"Dup\",\"path\":\"second\"}]");
            f.Cookie("hitsound_normal", "off"); f.Root(); f.Api.Menu!.Click(f.Attacker, "hitsound.Normal");
            var option = f.Api.Menu!.Options[2]; option.Callback(f.Attacker, option); Equal("playvol second 1", f.Attacker.Commands.Last());
            f.Hurt(); Equal("playvol first 1", f.Attacker.Commands.Last());
        });
        yield return ("emit volume is not clamped above one", () =>
        {
            using var f = new Fixture(json: "[{\"name\":\"N\",\"emit\":\"event\",\"volume\":2}]"); f.Hurt(); Equal(2f, f.Attacker.Sounds.Single().Volume);
        });
        yield return ("volume valid steps and invalid cookie default", () =>
        {
            foreach (var percent in new[] { 0, 1, 10, 25, 50, 75, 100, 101 })
            {
                using var f = new Fixture(); f.Cookie("hitsound_volume", percent); f.Hurt();
                var expected = new[] { 10, 25, 50, 75, 100 }.Contains(percent) ? percent / 100f : 1f;
                Equal("playvol sounds/normal.vsnd " + expected.ToString("0.##", CultureInfo.InvariantCulture), f.Attacker.Commands.Single());
            }
        });
        yield return ("path volume multiplied clamped and invariant", () =>
        {
            var culture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
                using var f = new Fixture(json: "[{\"name\":\"N\",\"path\":\"sample\",\"volume\":0.5}]"); f.Cookie("hitsound_volume", 25); f.Hurt(); Equal("playvol sample 0.13", f.Attacker.Commands.Single());
                using var loud = new Fixture(json: "[{\"name\":\"N\",\"path\":\"sample\",\"volume\":2}]"); loud.Hurt(); Equal("playvol sample 1", loud.Attacker.Commands.Single());
            }
            finally { CultureInfo.CurrentCulture = culture; }
        });
        yield return ("zero and negative entry volume quiet", () =>
        {
            foreach (var volume in new[] { "0", "-1" })
            {
                using var f = new Fixture(json: "[{\"name\":\"N\",\"emit\":\"event\",\"volume\":" + volume + "}]"); f.Hurt(); Equal(0, f.Attacker.Sounds.Count);
            }
        });
        yield return ("emit wins path and recipient filter carries listeners", () =>
        {
            using var f = new Fixture(json: "[{\"name\":\"N\",\"path\":\"unused\",\"emit\":\"UI.Ping\",\"volume\":0.5}]"); var spectator = f.Spectator(3); f.Cookie("hitsound_volume", 50); f.Hurt();
            var sound = f.Attacker.Sounds.Single(); Equal("UI.Ping", sound.Name); Equal(0.25f, sound.Volume); Equal("1,3", string.Join(',', sound.Slots)); Equal(0, f.Attacker.Commands.Count); Equal(0, spectator.Sounds.Count);
        });
        yield return ("menu categories defaults save and off", () =>
        {
            using var f = new Fixture(); f.Root(); Equal(4, f.Api.Menu!.Options.Count); f.Api.Menu.Click(f.Attacker, "hitsound.Normal");
            True(f.Api.Menu!.Options.Single(o => o.Text == "Normal").Disabled, "default normal selected");
            f.Api.Menu.Click(f.Attacker, "Second"); Equal("playvol sounds/second.vsnd 1", f.Attacker.Commands.Single());
            f.Root(); f.Api.Menu!.Click(f.Attacker, "hitsound.Normal"); f.Api.Menu!.Click(f.Attacker, "hitsound.Disable");
            f.Attacker.Commands.Clear(); f.Hurt(); Equal(0, f.Attacker.Commands.Count);
            f.Root(); f.Api.Menu!.Click(f.Attacker, "hitsound.Headshot"); True(f.Api.Menu!.Options[0].Disabled, "headshot defaults off");
        });
        yield return ("volume menu cycles and spectators toggles persist", () =>
        {
            using var f = new Fixture(); f.Root();
            foreach (var volume in new[] { 10, 25, 50, 75, 100, 10 }) { f.Api.Menu!.Click(f.Attacker, "hitsound.Volume"); Equal(volume, (int)f.Api.Cookies[(f.Attacker.SteamID, "hitsound_volume")]); }
            f.Api.Menu!.Click(f.Attacker, "hitsound.Spectators"); Equal(2, f.Api.Cookies[(f.Attacker.SteamID, "hitsound_spectators")]);
            f.Api.Menu!.Click(f.Attacker, "hitsound.Spectators"); Equal(1, f.Api.Cookies[(f.Attacker.SteamID, "hitsound_spectators")]);
        });
        yield return ("player load and removal invalidate preferences", () =>
        {
            using var f = new Fixture(); f.Hurt(); f.Cookie("hitsound_normal", "off"); f.Api.LoadPlayer(f.Attacker, "gold");
            f.Attacker.Commands.Clear(); f.Hurt(); Equal(0, f.Attacker.Commands.Count);
            f.Cookie("hitsound_normal", "Normal"); f.Api.RemovePlayer(f.Attacker); f.Api.LoadPlayer(f.Attacker, "gold"); f.Hurt(); Equal(1, f.Attacker.Commands.Count);
        });
        yield return ("initialization idempotent and stopped callback quiet", () =>
        {
            using var f = new Fixture(); f.Plugin.OnAllPluginsLoaded(true); f.Api.Ready(); Server.Advance(); Equal(1, f.Api.Registrations);
            f.Plugin.Unload(false); f.Hurt(); f.Feature.OnSelectItem(f.Attacker, FeatureState.Enabled); Equal(0, f.Attacker.Commands.Count); Equal(null, f.Api.Menu);
        });
    }
}
internal sealed class Fixture : IDisposable
{
    internal const string DefaultJson = "[{\"name\":\"Normal\",\"path\":\"sounds/normal.vsnd\"},{\"name\":\"Second\",\"path\":\"sounds/second.vsnd\"},{\"name\":\"Head\",\"path\":\"sounds/head.vsnd\",\"hs\":true}]";
    internal readonly FakeApi Api;
    internal readonly VipHitSound Plugin = new();
    internal readonly VipFeatureBase Feature;
    internal readonly CCSPlayerController Attacker, Victim;
    internal Fixture(bool notifying = false, string? json = null, bool initialize = true)
    {
        Utilities.Players.Clear(); Utilities.PlayerScans = Utilities.SlotLookups = 0; Server.Pending.Clear(); ConVar.Ffa.Enabled = false;
        CCSPlayerController.RecordOutput = true; CCSPlayerController.CommandCount = CCSPlayerController.SoundCount = CCSPlayerController.RecipientCount = 0;
        Api = notifying ? new NotifyingApi() : new FakeApi(); Api.Entries["gold"] = json ?? DefaultJson;
        PluginCapability<IVipCoreApi>.Value = Api;
        Attacker = Player(1); Victim = Player(2); Victim.Team = 3;
        Api.Groups[Attacker.SteamID] = "gold";
        if (initialize) { Plugin.Load(false); Plugin.OnAllPluginsLoaded(false); Server.Advance(); }
        Feature = Api.Feature!;
    }
    internal static CCSPlayerController Player(int slot, ulong? id = null)
    {
        var pawn = new CCSPlayerPawn { Index = (uint)(100 + slot) };
        var player = new CCSPlayerController { Slot = slot, SteamID = id ?? (ulong)(1000 + slot), UserId = (uint)slot, Index = (uint)slot, PlayerPawn = new(pawn), Pawn = new(pawn) };
        Utilities.Players[slot] = player; return player;
    }
    internal CCSPlayerController Spectator(int slot)
    {
        var player = Player(slot); player.PawnIsAlive = false;
        player.Pawn.Value!.ObserverServices = new() { ObserverTarget = new(Attacker.PlayerPawn.Value) }; return player;
    }
    internal void Cookie(string key, object value) => Api.Cookies[(Attacker.SteamID, key)] = value;
    internal void Hurt(bool head = false, CCSPlayerController? attacker = null, CCSPlayerController? victim = null) => Plugin.Fire(new EventPlayerHurt { Attacker = attacker ?? Attacker, Userid = victim ?? Victim, Hitgroup = head ? 1 : 0 });
    internal void Root() => Feature.OnSelectItem(Attacker, FeatureState.Enabled);
    public void Dispose() { Plugin.Unload(false); Server.Pending.Clear(); }
}
