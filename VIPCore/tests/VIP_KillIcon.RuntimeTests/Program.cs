using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Commands;
using VIP_KillIcon;
using static VipCoreApi.IVipCoreApi;
using VipCoreApi;

if (args.Contains("--benchmark"))
{
    ManagedBenchmark.Run();
    return;
}

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

var api = new ReloadApi();
api.SetGroup("VIP", """["ak47","p90","ak47",null,"AK47","unknown"]""");
api.SetGroup("Premium", """["knife"]""");
var player = new CCSPlayerController(1);
var victim = new CCSPlayerController(2, 2);
var replacement = new CCSPlayerController(1, 3);
Utilities.Players = [player, victim];
var plugin = new VipKillIcon();
PluginCapability<IVipCoreApi>.Provider = null;
plugin.Load(false);
plugin.OnAllPluginsLoaded(false);
Check(plugin.Hook == null, "Missing provider must leave the plugin idle");
PluginCapability<IVipCoreApi>.Provider = () => api;
Server.Update();
plugin.OnAllPluginsLoaded(true);
api.Ready();
Check(api.Registrations == 1 && api.Type == FeatureType.Selectable && api.PlayerSubscribers == 0,
    "Registration must be unique and leave no empty player subscriptions");
Check(Utilities.Enumerations == 0 && Server.Commands == 0, "Registration must not reauthorize online VIPs");
var duplicate = new VipKillIcon();
duplicate.OnAllPluginsLoaded(true);
duplicate.Unload(true);
Check(duplicate.Hook == null && api.Active != null && api.Registrations == 1, "Duplicate hook or ownership lost");

var dispatch = (Func<EventPlayerDeath, GameEventInfo, HookResult>)plugin.Hook!;
void Death(string scenario, CCSPlayerController? attacker, CCSPlayerController? target,
    string? icon = null, int victimReads = 0, int cookieReads = 0, int? catalogReads = 0)
{
    int cookies = api.CookieReads, catalogs = api.CatalogReads, groups = api.GroupReads;
    var info = new GameEventInfo();
    var death = new EventPlayerDeath(attacker, target) { Assister = replacement };
    Check(dispatch(death, info) == HookResult.Continue, scenario);
    Check(death.WeaponWrites == (icon == null ? 0 : 1) && death.WeaponValue == (icon ?? "glock"), scenario);
    Check(death.VictimReads == victimReads && death.AttackerReads == (scenario == "stopped" ? 0 : 1), scenario);
    Check(api.CookieReads - cookies == cookieReads, scenario + " cookie reads");
    if (catalogReads.HasValue) Check(api.CatalogReads - catalogs == catalogReads, scenario + " catalog reads");
    if (catalogReads == 0 && victimReads == 0) Check(api.GroupReads == groups, scenario + " group lookup");
    Check(death.WeaponReads == 0 && death.Headshot && !info.DontBroadcast && death.WeaponItemid == "item" &&
        death.DmgHealth == 100 && death.Assister == replacement, scenario + " altered another field");
}

Death("world", null, victim);
player.IsValid = false;
Death("invalid attacker", player, victim);
Check(player.SlotReads == 0 && player.SteamReads == 0, "Invalid native entity read");
player.IsValid = true;
player.IsBot = true;
Death("bot attacker", player, victim);
player.IsBot = false;
player.Vip = false;
Death("regular player", player, victim);
player.Vip = true;
player.HasFeature = false;
Death("missing feature", player, victim);
player.HasFeature = true;
api.Enabled = false;
Death("disabled core", player, victim);
api.Enabled = true;
api.DisableAllFeatures();
Death("forced off", player, victim);
api.EnableAllFeatures();
foreach (var state in new[] { FeatureState.Disabled, FeatureState.NoAccess })
{
    player.State = state;
    Death(state.ToString(), player, victim);
}
player.State = FeatureState.Enabled;
Death("missing cookie", player, victim, cookieReads: 1);
api.Cookies[1] = "";
Death("standard", player, victim, cookieReads: 1);
api.Cookies[1] = "AK47";
Death("wrong case", player, victim, cookieReads: 1);
api.Cookies[1] = JsonSerializer.SerializeToElement("ak47");
Death("world victim", player, null, victimReads: 1, cookieReads: 1);
victim.IsValid = false;
Death("invalid victim", player, victim, victimReads: 1, cookieReads: 1);
victim.IsValid = true;
Death("same slot", player, replacement, victimReads: 1, cookieReads: 1);
Death("teammate", player, victim, "ak47", 1, 1, 1);
victim.IsBot = true;
player.Alive = false;
Death("posthumous bot kill", player, victim, "ak47", 1, 1, null);
Death("slot reused", replacement, victim, cookieReads: 1);
player.Group = "Premium";
Death("new group", player, victim, null, 1, 1, 1);
player.Group = "VIP";
player.Vip = false;
Death("revoked VIP", player, victim);
player.Vip = true;
Death("restored VIP", player, victim, "ak47", 1, 1, null);

var feature = api.Active!;
feature.OnSelectItem(player, FeatureState.Enabled);
var staleMenu = api.Menu!;
Check(staleMenu.Opened && staleMenu.Title == "Иконка убийства" &&
    staleMenu.Options.Select(o => o.Text).SequenceEqual(["Стандартная (по оружию)", "✓ AK-47", "P90"]),
    "Menu order, saved selection, filtering");
player.HasFeature = false;
staleMenu.Click(2, player);
Check(api.CookieWrites == 0, "Old menu bypassed feature access");
player.HasFeature = true;
api.SetGroup("VIP", "[]");
api.NotifyReload();
staleMenu.Click(2, player);
Check(api.CookieWrites == 0, "Removed option accepted from old menu");
staleMenu.Click(0, player);
Check(api.CookieWrites == 1 && Equals(api.Cookies[1], "") && api.Chat == "Иконка убийства: стандартная",
    "Standard option must remain selectable");
feature.OnSelectItem(player, FeatureState.Enabled);
Check(api.Menu!.Options.Single().Text == "✓ Стандартная (по оружию)", "Empty catalog menu");

api.SetGroup("VIP", JsonSerializer.Serialize(KillIcon.Icons.Keys));
api.NotifyReload();
feature.OnSelectItem(player, FeatureState.Enabled);
for (int i = 0; i < KillIcon.Icons.Count; i++)
{
    api.Menu!.Click(i + 1, player);
    Death("each icon", player, victim, KillIcon.Icons.Keys.ElementAt(i), 1, 1, null);
}

Check(plugin.Reload != null && api.ReloadSubscribers == 1, "The current core must enable the reload-aware catalog cache");
if (plugin.Reload is { } reload)
{
    api.NotifyReload();
    api.Cookies[1] = "ak47";
    api.Cookies[3] = "ak47";
    api.FailCatalogOnce = true;
    Death("transient read failure", player, victim, null, 1, 1, 1);
    Death("retry from same group", replacement, victim, "ak47", 1, 1, 1);
    for (int i = 0; i < 100; i++)
        Death("shared catalog", i % 2 == 0 ? player : replacement, victim, "ak47", 1, 1, 0);
    api.Cookies[1] = "p90";
    Death("live cookie", player, victim, "p90", 1, 1, 0);

    // Reentrant reads before Config is replaced must not repopulate the cache.
    Check(reload(null, new CommandInfo()) == HookResult.Continue, "Reload intercepted");
    Death("old config during reload", player, victim, "p90", 1, 1, 1);
    api.SetGroup("VIP", """["knife"]""");
    Death("partially applied reload", player, victim, null, 1, 1, 1);
    reload(null, new CommandInfo());
    Check(Server.Pending.Count == 1, "Reload callbacks must be coalesced");
    Server.Update();
    Death("partially applied reload after update", player, victim, null, 1, 1, 1);
    api.SetGroup("VIP", """["p90"]""");
    api.NotifyReload();
    Death("successful reload", player, victim, "p90", 1, 1, 1);
    reload(null, new CommandInfo());
}

int beforeUnload = api.CookieWrites;
plugin.Unload(true);
plugin.Unload(true);
Server.Update();
staleMenu.Click(0, player);
Death("stopped", player, victim);
Check(api.CookieWrites == beforeUnload && api.Active == null && api.ReloadSubscribers == 0 &&
    api.ReadySubscribers == 0 && plugin.Hook == null && plugin.Reload == null, "Unload leaked work");

var abandoned = new VipKillIcon();
abandoned.Load(true);
abandoned.Unload(true);
Server.Update();
Check(api.Active == null, "Deferred initialization ran after unload");

plugin = new VipKillIcon { FailHook = true };
try
{
    plugin.OnAllPluginsLoaded(true);
    throw new Exception("Hook failure was swallowed");
}
catch (InvalidOperationException failure) when (failure.Message == "Hook registration failed") { }
Check(api.Active == null && plugin.Hook == null && api.ReloadSubscribers == 0 && plugin.Reload == null,
    "Failed registration leaked subscriptions");
plugin.FailHook = false;
api.Ready();
Check(api.Active != null && plugin.Hook != null, "Failed registration could not recover");
plugin.Unload(true);

for (int i = 0; i < 20; i++)
{
    plugin = new VipKillIcon();
    plugin.Load(true);
    plugin.OnAllPluginsLoaded(true);
    Server.Update();
    api.Ready();
    Check(api.Active != null && plugin.Hook != null && api.ReadySubscribers == 1, "Hot reload");
    api.Active!.OnSelectItem(player, FeatureState.Enabled);
    Check(Equals(api.Cookies[1], plugin.Reload != null ? "p90" : "negev"), "Persistent cookie");
    plugin.Unload(true);
    Check(api.Active == null && plugin.Hook == null && api.ReloadSubscribers == 0 &&
        api.ReadySubscribers == 0 && api.PlayerSubscribers == 0, "Leak across reload cycles");
}

var fallback = new TestApi();
fallback.SetGroup("VIP", """["ak47"]""");
fallback.Cookies[1] = "ak47";
PluginCapability<IVipCoreApi>.Provider = () => fallback;
plugin = new VipKillIcon();
plugin.OnAllPluginsLoaded(true);
dispatch = (Func<EventPlayerDeath, GameEventInfo, HookResult>)plugin.Hook!;
var afterReload = new EventPlayerDeath(player, victim);
dispatch(afterReload, new GameEventInfo());
fallback.SetGroup("VIP", """["p90"]""");
dispatch(afterReload, new GameEventInfo());
Check(afterReload.WeaponWrites == 1 && fallback.CatalogReads == 2, "Fallback kept stale config");
plugin.Unload(true);
Console.WriteLine("KillIcon runtime tests passed.");
