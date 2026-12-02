using System.Reflection;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using VipCoreApi;
using VIP_AntiFlash;
using static VipCoreApi.IVipCoreApi;

var api = DispatchProxy.Create<IVipCoreApi, VipApiProbe>();
var probe = (VipApiProbe)api;
PluginCapability<IVipCoreApi>.Provider = api;

var cancelled = new VipAntiFlash();
cancelled.Load(true);
cancelled.Unload(true);
Server.RunWorldUpdate();
Check(probe.Registrations == 0 && cancelled.Handlers.Count == 0, "queued initialization after unload");

for (var reload = 0; reload < 4; reload++)
{
    var plugin = new VipAntiFlash();
    plugin.Load(reload > 0);
    if (reload % 2 == 0)
        plugin.OnAllPluginsLoaded(reload > 0);
    Server.RunWorldUpdate();
    plugin.OnAllPluginsLoaded(reload > 0);
    var readyCallback = probe.CoreReady;
    readyCallback?.Invoke();

    Check(probe.Registrations == reload + 1 && probe.Registered is not null, "one VIP registration");
    Check(probe.CoreReady?.GetInvocationList().Length == 1, "one core-ready subscription");
    Check(probe.LifecycleSubscribers == 0, "no unused lifecycle subscriptions");
    var blind = plugin.Handlers.Single();

    foreach (var mode in new[] { -1, 0, 1, 2, 3, 4, int.MaxValue })
    {
        probe.Mode = mode;
        foreach (var (source, protect, teamReads) in new (string, bool, int)[]
        {
            ("self", mode != 1, 0),
            ("ally", mode != 2, mode is 1 or 3 ? 2 : 0),
            ("enemy", mode is not (>= 1 and <= 3), mode is 1 or 3 ? 2 : 0),
            ("missing", mode is not (>= 1 and <= 3), 0),
            ("invalid", mode is not (>= 1 and <= 3), 0)
        })
        {
            var pawn = new CCSPlayerPawn();
            var victim = new CCSPlayerController(101, 2, pawn);
            var attacker = source switch
            {
                "self" => new CCSPlayerController(101, 2),
                "ally" => new CCSPlayerController(102, 2),
                "enemy" => new CCSPlayerController(103, 3),
                "invalid" => new CCSPlayerController(104, 2) { IsValid = false },
                _ => null
            };
            var evt = new EventPlayerBlind(victim, attacker);
            var label = $"mode={mode}, source={source}";
            probe.ResetReads();
            Check(blind(evt, new()) == HookResult.Continue, label);
            Check(pawn.FlashDuration == (protect ? 0 : 4), $"flash duration: {label}");
            Check(victim.PawnReads == (protect ? 1 : 0), $"pawn reads: {label}");
            Check(evt.AttackerReads == (mode is >= 1 and <= 3 ? 1 : 0), $"attacker reads: {label}");
            Check(victim.TeamReads + (attacker?.TeamReads ?? 0) == teamReads, $"team reads: {label}");
            Check(probe.Reads.SequenceEqual(["IsClientVip", "PlayerHasFeature", "GetPlayerFeatureState",
                "GetFeatureValue"]), $"VIP lookups: {label}");
        }
    }

    probe.Mode = 0;
    foreach (var (member, coreEnabled, hasFeature, forcedOff, state, lookupCount) in new[]
    {
        (false, true, true, false, FeatureState.Enabled, 1),
        (true, false, true, false, FeatureState.Enabled, 1),
        (true, true, false, false, FeatureState.Enabled, 2),
        (true, true, true, true, FeatureState.Enabled, 2),
        (true, true, true, false, FeatureState.Disabled, 3),
        (true, true, true, false, FeatureState.NoAccess, 3)
    })
    {
        (probe.Member, probe.CoreEnabled, probe.HasFeature, probe.ForcedOff, probe.State) =
            (member, coreEnabled, hasFeature, forcedOff, state);
        var pawn = new CCSPlayerPawn();
        var victim = new CCSPlayerController(101, 2, pawn);
        var evt = new EventPlayerBlind(victim, victim);
        probe.ResetReads();
        Check(blind(evt, new()) == HookResult.Continue && pawn.FlashDuration == 4, "VIP denied");
        Check(probe.Reads.Count == lookupCount && victim.PawnReads == 0 && evt.AttackerReads == 0,
            "VIP denial exits before entity access");
    }

    (probe.Member, probe.CoreEnabled, probe.HasFeature, probe.ForcedOff, probe.State) =
        (true, true, true, false, FeatureState.Enabled);
    foreach (var victim in new CCSPlayerController?[] { null, new(101, 2) { IsValid = false } })
    {
        probe.ResetReads();
        Check(blind(new(victim, null), new()) == HookResult.Continue && probe.Reads.Count == 0,
            "missing or invalid victim");
    }

    foreach (var pawn in new CCSPlayerPawn?[]
    {
        null, new() { IsValid = false }, new() { LifeState = (byte)LifeState_t.LIFE_DEAD }
    })
    {
        var victim = new CCSPlayerController(101, 2, pawn);
        Check(blind(new(victim, null), new()) == HookResult.Continue && pawn?.FlashDuration is null or 4,
            "missing, invalid or dead pawn");
    }

    plugin.Unload(reload > 0);
    plugin.DisposeHandlers(); // CounterStrikeSharp removes managed event registrations after Unload.
    readyCallback?.Invoke(); // Also exercise a callback already captured before Unload.
    Check(probe.Registered is null && probe.CoreReady is null && probe.LifecycleSubscribers == 0 &&
          probe.Registrations == reload + 1 && plugin.Handlers.Count == 0, "reload cleanup");
}

Console.WriteLine("AntiFlash mode matrix, native-read counts, VIP gating and reload lifecycle passed.");

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

public class VipApiProbe : DispatchProxy
{
    public int Mode { get; set; }
    public bool Member { get; set; } = true;
    public bool CoreEnabled { get; set; } = true;
    public bool HasFeature { get; set; } = true;
    public bool ForcedOff { get; set; }
    public FeatureState State { get; set; } = FeatureState.Enabled;
    public VipFeatureBase? Registered { get; private set; }
    public int Registrations { get; private set; }
    public Action? CoreReady { get; private set; }
    public List<string> Reads { get; } = [];
    private Action<CCSPlayerController>? _spawn;
    private Action<CCSPlayerController, string>? _loaded;
    private Action<CCSPlayerController, string>? _removed;

    public int LifecycleSubscribers => (_spawn?.GetInvocationList().Length ?? 0) +
        (_loaded?.GetInvocationList().Length ?? 0) + (_removed?.GetInvocationList().Length ?? 0);

    public void ResetReads() => Reads.Clear();

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method?.Name)
        {
            case "add_OnCoreReady": CoreReady += (Action)args![0]!; break;
            case "remove_OnCoreReady": CoreReady -= (Action)args![0]!; break;
            case "add_OnPlayerSpawn": _spawn += (Action<CCSPlayerController>)args![0]!; break;
            case "remove_OnPlayerSpawn": _spawn -= (Action<CCSPlayerController>)args![0]!; break;
            case "add_PlayerLoaded": _loaded += (Action<CCSPlayerController, string>)args![0]!; break;
            case "remove_PlayerLoaded": _loaded -= (Action<CCSPlayerController, string>)args![0]!; break;
            case "add_PlayerRemoved": _removed += (Action<CCSPlayerController, string>)args![0]!; break;
            case "remove_PlayerRemoved": _removed -= (Action<CCSPlayerController, string>)args![0]!; break;
            case nameof(IVipCoreApi.RegisterFeature):
                if (Registered is not null || args![0] is not VipFeatureBase { Feature: "Antiflash" } feature ||
                    args[1] is not FeatureType.Toggle)
                    throw new InvalidOperationException("Expected one Antiflash toggle registration");
                Registered = feature;
                Registrations++;
                break;
            case nameof(IVipCoreApi.UnRegisterFeature):
                if (!ReferenceEquals(Registered, args![0]))
                    throw new InvalidOperationException("Unregistered a different feature");
                Registered = null;
                break;
            case nameof(IVipCoreApi.GetAllRegisteredFeatures):
                return new (string, object)[] { ("Antiflash", Mode) };
            case nameof(IVipCoreApi.IsClientVip):
                Reads.Add(method.Name);
                return Member && CoreEnabled;
            case nameof(IVipCoreApi.PlayerHasFeature):
                Reads.Add(method.Name);
                return HasFeature && !ForcedOff;
            case nameof(IVipCoreApi.GetPlayerFeatureState):
                Reads.Add(method.Name);
                return State;
            case nameof(IVipCoreApi.GetFeatureValue):
                Reads.Add(method.Name);
                return Mode;
            default:
                throw new NotSupportedException(method?.Name);
        }

        return null;
    }
}
