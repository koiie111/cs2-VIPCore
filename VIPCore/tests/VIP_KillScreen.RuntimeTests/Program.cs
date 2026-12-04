using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using VipCoreApi;
using VIP_KillScreen;
using static VipCoreApi.IVipCoreApi;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

var api = new TestApi();
var plugin = new VipKillScreen();
plugin.OnAllPluginsLoaded(false);
Check(plugin.Hook == null, "Missing capability must leave the plugin idle");
var retry = plugin.Timers.Single();
PluginCapability<IVipCoreApi>.Provider = () => null;
retry.Tick();
plugin.OnAllPluginsLoaded(false);
Check(plugin.Hook == null && plugin.Timers.Single() == retry, "Missing provider must reuse the retry");
var abandoned = new VipKillScreen();
abandoned.OnAllPluginsLoaded(true);
var abandonedRetry = abandoned.Timers.Single();
abandoned.Unload(true);
PluginCapability<IVipCoreApi>.Provider = () => api;
abandonedRetry.Tick();
Check(abandonedRetry.Killed && abandoned.Timers.Count == 0 && api.Active == null, "Unload while waiting");
retry.Tick();
Check(plugin.Hook != null && api.Active != null && retry.Killed && plugin.Timers.Count == 0, "Late core registration");
plugin.Unload(true);

for (var i = 0; i <= 3; i++)
{
    plugin = new VipKillScreen();
    plugin.OnAllPluginsLoaded(i > 0);
    var hook = plugin.Hook;
    plugin.OnAllPluginsLoaded(i > 0);
    Check(hook != null && hook == plugin.Hook && api.Registrations == i + 2 && plugin.Timers.Count == 0, "Duplicate registration");
    Check(api.Subscribers == 0, "Unused VIPCore subscriptions");
    var duplicate = new VipKillScreen();
    duplicate.OnAllPluginsLoaded(true);
    duplicate.Unload(true);
    Check(duplicate.Hook == null && api.Active != null, "Duplicate must leave its owner active");
    plugin.Unload(true);
    plugin.Unload(true);
    Check(plugin.Hook == null && api.Active == null && api.Subscribers == 0, "Unload left a registration");
}

plugin = new VipKillScreen { FailHook = true };
try
{
    plugin.OnAllPluginsLoaded(true);
    throw new Exception("Expected registration failure");
}
catch (InvalidOperationException failure) when (failure.Message == "Hook registration failed") { }
Check(plugin.Hook == null && api.Active == null && api.Subscribers == 0, "Partial registration leaked");
plugin.FailHook = false;
plugin.OnAllPluginsLoaded(true);
var dispatch = (Func<EventPlayerDeath, GameEventInfo, HookResult>)plugin.Hook!;

void Run(CCSPlayerController? attacker, CCSPlayerController? victim, string calls, int victimReads)
{
    api.Calls.Clear();
    var death = new EventPlayerDeath(attacker, victim);
    Check(dispatch(death, new GameEventInfo()) == HookResult.Continue, "Death must continue");
    Check(string.Join(",", api.Calls) == calls, "Incorrect gate order");
    Check(death.AttackerReads == 1 && death.VictimReads == victimReads, "Extra native event getter");
    Check((attacker?.NameReads ?? 0) + (victim?.NameReads ?? 0) == 0, "PlayerName was read");
}

var player = new CCSPlayerController(1);
var other = new CCSPlayerController(2);
Run(null, other, "", 0);
Run(new CCSPlayerController(3) { IsValid = false }, other, "", 0);
api.Vip = false;
Run(player, other, "VIP", 0);
api.Vip = true;
api.CoreEnabled = false;
Run(player, other, "VIP", 0);
api.CoreEnabled = true;
api.Available = false;
Run(player, other, "VIP,available", 0);
api.Available = true;
api.State = FeatureState.Disabled;
Run(player, other, "VIP,available,state", 0);
api.State = FeatureState.Enabled;
Run(player, new CCSPlayerController(1), "VIP,available,state", 1);
api.Value = false;
Run(player, other, "VIP,available,state,value", 1);
Check(player.PawnReads == 0 && player.Pawn!.Writes == 0, "Rejected kill used the pawn");
api.Value = true;
Run(new CCSPlayerController(3) { Pawn = null }, other, "VIP,available,state,value", 1);
var invalidPawn = new Pawn { IsValid = false };
Run(new CCSPlayerController(3) { Pawn = invalidPawn }, other, "VIP,available,state,value", 1);
Check(invalidPawn.Writes == 0 && invalidPawn.Notifications == 0, "Invalid pawn was modified");

var pawn = player.Pawn!;
Server.CurrentTime = 20;
Run(player, other, "VIP,available,state,value", 1);
Check(pawn.HealthShotBoostExpirationTime == 21 && pawn.Writes == 1 && pawn.Notifications == 1, "First kill");
Server.CurrentTime += 0.25f;
Run(player, other, "VIP,available,state,value", 1);
Check(pawn.HealthShotBoostExpirationTime == 21.25f && pawn.Writes == 2 && pawn.Notifications == 2, "Second kill");
Run(player, null, "VIP,available,state,value", 1);
Check(pawn.Writes == 3 && pawn.Notifications == 3 && player.PawnReads == 3 && other.Pawn!.Writes == 0, "Null victim");
api.Value = false;
Run(player, other, "VIP,available,state,value", 1);
Check(pawn.Writes == 3 && player.PawnReads == 3, "Changed config was not used");

api.Value = true;
api.State = FeatureState.Disabled;
Run(player, other, "VIP,available,state", 0);
api.State = FeatureState.Enabled;
api.Vip = false;
Run(player, other, "VIP", 0);
Check(pawn.Writes == 3 && player.PawnReads == 3, "Changed preference or VIP status was not used");

Console.WriteLine("VIP Kill Screen runtime checks passed");

sealed class TestApi : IVipCoreApi
{
    public event Action<CCSPlayerController>? OnPlayerSpawn;
    public event Action<CCSPlayerController, string>? PlayerLoaded;
    public event Action<CCSPlayerController, string>? PlayerRemoved;

    public int Subscribers => (OnPlayerSpawn?.GetInvocationList().Length ?? 0) +
        (PlayerLoaded?.GetInvocationList().Length ?? 0) + (PlayerRemoved?.GetInvocationList().Length ?? 0);
    public VipFeatureBase? Active { get; private set; }
    public int Registrations { get; private set; }
    public List<string> Calls { get; } = [];
    public bool Vip { get; set; } = true;
    public bool CoreEnabled { get; set; } = true;
    public bool Available { get; set; } = true;
    public FeatureState State { get; set; } = FeatureState.Enabled;
    public bool Value { get; set; } = true;

    public IEnumerable<(string feature, object value)> GetAllRegisteredFeatures()
    {
        if (Active != null) yield return (Active.Feature, Value);
    }

    public void RegisterFeature(VipFeatureBase feature)
    {
        if (Active != null) return;
        Active = feature;
        Registrations++;
    }

    public void UnRegisterFeature(VipFeatureBase feature)
    {
        if (ReferenceEquals(Active, feature)) Active = null;
    }

    public bool IsClientVip(CCSPlayerController player) { Calls.Add("VIP"); return Vip && CoreEnabled; }
    public bool PlayerHasFeature(CCSPlayerController player, string feature) { Calls.Add("available"); return Available; }
    public FeatureState GetPlayerFeatureState(CCSPlayerController player, string feature) { Calls.Add("state"); return State; }
    public T GetFeatureValue<T>(CCSPlayerController player, string feature) { Calls.Add("value"); return (T)(object)Value; }
}
