using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Menu;
using VipCoreApi;
using VIP_HitSound;
using static Program;
using static VipCoreApi.IVipCoreApi;

internal static class CandidateTests
{
    internal static IEnumerable<(string, Action)> All()
    {
        yield return ("candidate group cache shared across players", () =>
        {
            using var f = new Fixture(notifying: true); f.Hurt(); f.Hurt(head: true); f.Root();
            var second = Fixture.Player(3); f.Api.LoadPlayer(second, "gold"); f.Hurt(attacker: second);
            Equal(1, f.Api.Deserializations); Equal(8, f.Api.CookieReads);
            f.Api.Entries["silver"] = Fixture.DefaultJson.Replace("normal.vsnd", "silver.vsnd");
            f.Api.LoadPlayer(second, "silver"); f.Hurt(attacker: second); Equal(2, f.Api.Deserializations);
            Equal("playvol sounds/silver.vsnd 1", second.Commands.Last());
        });
        yield return ("candidate optional reload event invalidates all groups", () =>
        {
            using var f = new Fixture(notifying: true); f.Hurt();
            var silver = Fixture.Player(3); f.Api.Entries["silver"] = Fixture.DefaultJson; f.Api.LoadPlayer(silver, "silver"); f.Hurt(attacker: silver);
            Equal(2, f.Api.Deserializations); f.Api.Entries["gold"] = ChangedJson; f.Api.Entries["silver"] = ChangedJson;
            ((NotifyingApi)f.Api).Reload(); f.Hurt(); f.Hurt(attacker: silver); f.Hurt(); Equal(4, f.Api.Deserializations);
            Equal("playvol sounds/changed.vsnd 1", f.Attacker.Commands.Last()); Equal("playvol sounds/changed.vsnd 1", silver.Commands.Last());
        });
        yield return ("candidate no optional API means live JSON reads", () =>
        {
            using var f = new Fixture(); f.Hurt(); f.Api.Entries["gold"] = ChangedJson; f.Hurt(); f.Hurt();
            Equal(3, f.Api.Deserializations); Equal("playvol sounds/changed.vsnd 1", f.Attacker.Commands.Last());
        });
        yield return ("candidate pre reload pending live reads then next update cache", () =>
        {
            using var f = new Fixture(notifying: true); f.Hurt();
            True(f.Plugin.Commands.ContainsKey(("css_vip_reload", HookMode.Pre)), "reload must hook pre-command");
            f.Plugin.Command("css_vip_reload"); f.Hurt(); f.Api.Entries["gold"] = ChangedJson; f.Hurt();
            Equal(3, f.Api.Deserializations); Equal("playvol sounds/changed.vsnd 1", f.Attacker.Commands.Last());
            ((NotifyingApi)f.Api).Reload(); f.Hurt(); Equal(4, f.Api.Deserializations);
            Server.Advance(); f.Hurt(); f.Hurt(); Equal(5, f.Api.Deserializations);
        });
        yield return ("candidate partial reload without event never keeps stale cached catalog", () =>
        {
            using var f = new Fixture(notifying: true); f.Hurt(); f.Plugin.Command("css_vip_reload");
            f.Api.Entries["gold"] = ChangedJson; f.Hurt(); Server.Advance(); f.Hurt(); f.Hurt();
            Equal(3, f.Api.Deserializations); Equal("playvol sounds/changed.vsnd 1", f.Attacker.Commands.Last());
        });
        yield return ("candidate unauthorized reload attempt recovers cache next update", () =>
        {
            using var f = new Fixture(notifying: true); f.Hurt(); f.Plugin.Command("css_vip_reload"); f.Plugin.Command("css_vip_reload");
            Equal(1, Server.Pending.Count); f.Hurt(); Server.Advance(); f.Hurt(); f.Hurt(); Equal(3, f.Api.Deserializations);
        });
        yield return ("candidate JSON failure is not cached", () =>
        {
            using var f = new Fixture(notifying: true, json: "broken"); f.Hurt(); f.Api.Entries["gold"] = Fixture.DefaultJson; f.Hurt(); f.Hurt();
            Equal(2, f.Api.Deserializations); Equal(2, f.Attacker.Commands.Count);
        });
        yield return ("candidate noneligible paths avoid JSON and spectator work", () =>
        {
            using var f = new Fixture(notifying: true); f.Victim.Team = f.Attacker.Team; f.Hurt(); Equal(0, f.Api.Deserializations);
            f.Victim.Team = 3; f.Cookie("hitsound_normal", "off"); f.Hurt(); f.Hurt(head: true);
            Equal(0, f.Api.Deserializations); Equal(0, Utilities.PlayerScans); Equal(0, Utilities.SlotLookups); Equal(0L, CCSPlayerController.RecipientCount);
        });
        yield return ("candidate cached catalog does not cache authorization", () =>
        {
            using var f = new Fixture(notifying: true); f.Hurt(); f.Api.States[f.Attacker.SteamID] = FeatureState.Disabled;
            f.Hurt(); f.Root(); Equal(1, f.Attacker.Commands.Count); Equal(null, f.Api.Menu); Equal(1, f.Api.Deserializations);
            f.Api.States[f.Attacker.SteamID] = FeatureState.Enabled; f.Hurt(); Equal(2, f.Attacker.Commands.Count); Equal(1, f.Api.Deserializations);
        });
        yield return ("candidate maps clear prefs and catalog", () =>
        {
            using var f = new Fixture(notifying: true); f.Hurt(); f.Cookie("hitsound_volume", 25); f.Api.Entries["gold"] = ChangedJson;
            f.Plugin.Invoke<Listeners.OnMapEnd>(d => d()); f.Plugin.Invoke<Listeners.OnMapStart>(d => d("de_dust2")); f.Hurt();
            Equal(2, f.Api.Deserializations); Equal(8, f.Api.CookieReads); Equal("playvol sounds/changed.vsnd 0.25", f.Attacker.Commands.Last());
        });
        yield return ("candidate disconnect clears same SteamID session prefs", () =>
        {
            using var f = new Fixture(notifying: true); f.Hurt(); f.Cookie("hitsound_normal", "off");
            f.Plugin.Invoke<Listeners.OnClientDisconnectPost>(d => d(f.Attacker.Slot)); f.Hurt(); Equal(1, f.Attacker.Commands.Count); Equal(8, f.Api.CookieReads);
        });
        yield return ("candidate slot reuse isolates SteamID without callbacks", () =>
        {
            using var f = new Fixture(notifying: true); f.Cookie("hitsound_normal", "off"); f.Hurt();
            var replacement = Fixture.Player(f.Attacker.Slot, 9999); f.Api.Groups[replacement.SteamID] = "gold"; f.Hurt(attacker: replacement);
            Equal(1, replacement.Commands.Count); Equal(8, f.Api.CookieReads);
        });
        yield return ("candidate old menu cannot affect new same SteamID session", () =>
        {
            using var f = new Fixture(notifying: true); f.Root(); var old = f.Api.Menu!;
            f.Api.RemovePlayer(f.Attacker); f.Api.LoadPlayer(f.Attacker, "gold"); f.Root(); old.Click(f.Attacker, "hitsound.Volume");
            Equal(false, f.Api.Cookies.ContainsKey((f.Attacker.SteamID, "hitsound_volume"))); Equal(0, f.Attacker.Commands.Count);
        });
        yield return ("candidate old menu cannot affect slot replacement", () =>
        {
            using var f = new Fixture(notifying: true); f.Root(); var old = f.Api.Menu!;
            var replacement = Fixture.Player(1, 9999); f.Api.Groups[replacement.SteamID] = "gold"; old.Click(replacement, "hitsound.Volume");
            Equal(0, f.Api.Cookies.Count); Equal(0, replacement.Commands.Count);
        });
        yield return ("candidate stale menu after reload or group change refreshes without action", () =>
        {
            foreach (var reload in new[] { true, false })
            {
                using var f = new Fixture(notifying: true); f.Root(); f.Api.Menu!.Click(f.Attacker, "hitsound.Normal"); var old = f.Api.Menu!;
                if (reload) { f.Api.Entries["gold"] = ChangedJson; ((NotifyingApi)f.Api).Reload(); }
                else { f.Api.Entries["silver"] = ChangedJson; f.Api.Groups[f.Attacker.SteamID] = "silver"; }
                old.Click(f.Attacker, "Second"); Equal(0, f.Api.Cookies.Count); Equal(0, f.Attacker.Commands.Count); True(!ReferenceEquals(old, f.Api.Menu), "refresh stale menu");
            }
        });
        yield return ("candidate live fallback menu structural equality and changed catalog", () =>
        {
            using var f = new Fixture(); f.Root(); f.Api.Menu!.Click(f.Attacker, "hitsound.Normal"); f.Api.Menu!.Click(f.Attacker, "Second");
            Equal("Second", f.Api.Cookies[(f.Attacker.SteamID, "hitsound_normal")]);
            f.Api.Cookies.Clear(); f.Attacker.Commands.Clear(); f.Root(); f.Api.Menu!.Click(f.Attacker, "hitsound.Normal"); var old = f.Api.Menu!;
            f.Api.Entries["gold"] = ChangedJson; old.Click(f.Attacker, "Normal"); Equal(0, f.Api.Cookies.Count); Equal(0, f.Attacker.Commands.Count);
        });
        yield return ("candidate menu loses access and stopped old callbacks remain inert", () =>
        {
            using var f = new Fixture(notifying: true); f.Root(); var old = f.Api.Menu!;
            f.Api.Available = false; old.Click(f.Attacker, "hitsound.Volume"); Equal(0, f.Api.Cookies.Count);
            f.Api.Available = true; f.Plugin.Unload(false); old.Click(f.Attacker, "hitsound.Spectators"); Equal(0, f.Api.Cookies.Count);
        });
        yield return ("candidate stop unsubscribes and queued callbacks cannot resurrect", () =>
        {
            using var f = new Fixture(notifying: true); var hurt = (Func<EventPlayerHurt, GameEventInfo, HookResult>)f.Plugin.Events[typeof(EventPlayerHurt)];
            f.Plugin.Command("css_vip_reload"); f.Plugin.Unload(true); f.Plugin.Unload(true); Server.Advance(); f.Api.Ready(); ((NotifyingApi)f.Api).Reload();
            hurt(new EventPlayerHurt { Attacker = f.Attacker, Userid = f.Victim }, new());
            Equal(0, f.Api.SubscriberCount); Equal(0, f.Plugin.ListenersMap.Count); Equal(0, f.Plugin.Commands.Count); Equal(0, f.Plugin.Events.Count);
            Equal(1, f.Api.Unregistrations); Equal(0, f.Attacker.Commands.Count); Equal(1, f.Api.Registrations);
        });
        yield return ("candidate unload before deferred initialize stays unloaded", () =>
        {
            using var f = new Fixture(initialize: false); f.Plugin.Load(false); f.Plugin.Unload(false); Server.Advance(); f.Plugin.OnAllPluginsLoaded(true);
            Equal(0, f.Api.Registrations); Equal(0, f.Api.SubscriberCount);
        });
        yield return ("candidate duplicate registration does not subscribe feature", () =>
        {
            using var f = new Fixture(notifying: true); var second = new VipHitSound(); second.Load(true); second.OnAllPluginsLoaded(true); Server.Advance();
            Equal(1, f.Api.Registrations); Equal(0, second.Events.Count); Equal(0, second.ListenersMap.Count); second.Unload(true);
        });
        yield return ("candidate disconnect player excluded from recipients", () =>
        {
            using var f = new Fixture(notifying: true); var observer = f.Spectator(3); observer.Connected = PlayerConnectedState.Disconnected; f.Hurt(); Equal(0, observer.Commands.Count);
        });
    }
    private const string ChangedJson = "[{\"name\":\"Normal\",\"path\":\"sounds/changed.vsnd\"},{\"name\":\"Second\",\"path\":\"sounds/second.vsnd\"}]";
}
