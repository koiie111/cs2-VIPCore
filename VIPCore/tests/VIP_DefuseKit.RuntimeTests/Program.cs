using System.Reflection;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Utils;
using VIPCore;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

var api = DispatchProxy.Create<IVipCoreApi, TestCore>();
var core = (TestCore)(object)api;

var stopped = new VIP_DefuseKit();
stopped.Load(true);
stopped.OnAllPluginsLoaded(true);
var stoppedRetry = stopped.Timers.Single();
stopped.Unload(true);
PluginCapability<IVipCoreApi>.Provider = api;
Server.Pending!();
Check(!stoppedRetry.Active && stopped.Timers.Count == 0, "no retry after unload");
Check(core.Spawn is null && core.Ready is null, "unloaded before initialization");

PluginCapability<IVipCoreApi>.Provider = null;
var plugin = new VIP_DefuseKit();
plugin.Load(false);
plugin.OnAllPluginsLoaded(false);
Server.Pending!();
var retry = plugin.Timers.Single();
retry.Fire();
Check(plugin.Timers.Count == 1, "one retry while provider is missing");
PluginCapability<IVipCoreApi>.Provider = api;
core.FailRegistration = true;
retry.Fire();
Check(!retry.Active && plugin.Timers.Count == 0, "stop retry once provider is found");
Check(core.Spawn is null && core.Registered is null, "partial registration rolled back");
core.FailRegistration = false;
core.Ready!();
plugin.OnAllPluginsLoaded(false);
core.Ready!();
Check(core.Count == 1 && core.Loaded is null && core.Removed is null, "one spawn handler only");

var duplicate = new VIP_DefuseKit();
duplicate.Load(true);
Server.Pending!();
duplicate.Unload(true);
Check(core.Count == 1 && core.Registered is not null, "duplicate leaves owner active");

var player = new CCSPlayerController();
var pawn = player.PlayerPawn.Value!;
void Spawn(bool grant)
{
    CCSPlayer_ItemServices.Granted = false;
    core.Spawn!(player);
    Check(CCSPlayer_ItemServices.Granted == grant, $"expected grant={grant}");
}

player.Team = CsTeam.Terrorist;
Spawn(false);
player.Team = CsTeam.Spectator;
Spawn(false);
player.Team = CsTeam.CounterTerrorist;
player.IsValid = false;
Spawn(false);
player.IsValid = true;
player.PawnIsAlive = false;
Spawn(false);
player.PawnIsAlive = true;
Check(core.EligibilityCalls == 0 && Utilities.Searches == 0, "early rejection");

core.Vip = false;
Spawn(false);
core.Vip = true;
core.HasFeature = false;
Spawn(false);
core.HasFeature = true;
foreach (var state in new[] { FeatureState.Disabled, FeatureState.NoAccess })
{
    core.State = state;
    Spawn(false);
}
core.State = FeatureState.Enabled;
Check(Utilities.Searches == 0, "ineligible VIP never scans");

Spawn(false);
var proxy = new CCSGameRulesProxy { GameRules = null };
Utilities.Proxy = proxy;
Spawn(false);
proxy.GameRules = new CCSGameRules { WarmupPeriod = true };
Spawn(false);
Spawn(false);
Check(Utilities.Searches == 2, "one miss and one successful lookup during warmup");
proxy.GameRules.WarmupPeriod = false;
Spawn(true);
Spawn(true);
Check(Utilities.Searches == 2 && pawn.ItemReads == 2, "stable proxy and one item read per grant");
core.Spawn!(player);
Check(CCSPlayer_ItemServices.Granted, "existing kit is preserved");
pawn.IsValid = false;
Spawn(false);
pawn.IsValid = true;
pawn.Items = null;
Spawn(false);
pawn.Items = new(0);

proxy.IsValid = false;
Utilities.Proxy = new CCSGameRulesProxy();
Spawn(true);
Check(Utilities.Searches == 3, "replace invalid proxy");
((Listeners.OnMapEnd)plugin.MapEnd!)();
Utilities.Proxy = new CCSGameRulesProxy { GameRules = new() { WarmupPeriod = true } };
Spawn(false);
Check(Utilities.Searches == 4, "fresh lookup after map end");

for (var cycle = 0; cycle < 3; cycle++)
{
    plugin.Unload(true);
    plugin.Unload(true);
    Check(core.Count == 0 && core.Ready is null && core.Registered is null, "clean unload");
    plugin = new VIP_DefuseKit();
    plugin.Load(true);
    Server.Pending!();
    Check(core.Count == 1 && core.Registered is not null, "one spawn handler after reload");
}
plugin.Unload(true);
Console.WriteLine("PASS DefuseKit lifecycle, eligibility, item reads and map cache.");

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

public class TestCore : DispatchProxy
{
    public Action<CCSPlayerController>? Spawn;
    public Action<CCSPlayerController, string>? Loaded;
    public Action<CCSPlayerController, string>? Removed;
    public Action? Ready;
    public VipFeatureBase? Registered;
    public bool FailRegistration;
    public bool Vip = true;
    public bool HasFeature = true;
    public FeatureState State = FeatureState.Enabled;
    public int EligibilityCalls;
    public int Count => Spawn?.GetInvocationList().Length ?? 0;

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method?.Name)
        {
            case "add_OnPlayerSpawn": Spawn += (Action<CCSPlayerController>)args![0]!; break;
            case "remove_OnPlayerSpawn": Spawn -= (Action<CCSPlayerController>)args![0]!; break;
            case "add_PlayerLoaded": Loaded += (Action<CCSPlayerController, string>)args![0]!; break;
            case "remove_PlayerLoaded": Loaded -= (Action<CCSPlayerController, string>)args![0]!; break;
            case "add_PlayerRemoved": Removed += (Action<CCSPlayerController, string>)args![0]!; break;
            case "remove_PlayerRemoved": Removed -= (Action<CCSPlayerController, string>)args![0]!; break;
            case "add_OnCoreReady": Ready += (Action)args![0]!; break;
            case "remove_OnCoreReady": Ready -= (Action)args![0]!; break;
            case nameof(IVipCoreApi.RegisterFeature):
                Registered ??= (VipFeatureBase)args![0]!;
                if (FailRegistration) throw new InvalidOperationException("test registration failure");
                break;
            case nameof(IVipCoreApi.UnRegisterFeature):
                if (ReferenceEquals(Registered, args![0])) Registered = null;
                break;
            case nameof(IVipCoreApi.GetAllRegisteredFeatures):
                return Registered is null
                    ? Array.Empty<(string, object)>()
                    : new (string, object)[] { (Registered.Feature, false) };
            case nameof(IVipCoreApi.IsClientVip): EligibilityCalls++; return Vip;
            case nameof(IVipCoreApi.PlayerHasFeature): return HasFeature;
            case nameof(IVipCoreApi.GetPlayerFeatureState): return State;
            default: throw new NotSupportedException(method?.Name);
        }
        return null;
    }
}
