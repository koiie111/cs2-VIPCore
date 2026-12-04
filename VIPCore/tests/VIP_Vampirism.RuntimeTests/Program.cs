using System.Reflection;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using VipCoreApi;
using VIP_Vampirism;
using static VipCoreApi.IVipCoreApi;

var baseline = args.Contains("--baseline");
var api = DispatchProxy.Create<IVipCoreApi, VipProbe>();
var probe = (VipProbe)api;
var unavailable = new VipVampirism();
if (!baseline)
{
    unavailable.OnAllPluginsLoaded(false);
    var pending = unavailable.Timers.Single();
    pending.Fire();
    unavailable.Unload(false);
    Check(pending.Stopped && unavailable.Timers.Count == 0 && unavailable.Handlers.Count == 0, "unload while waiting");
}
PluginCapability<IVipCoreApi>.ProviderRegistered = true;
var delayed = new VipVampirism();
delayed.OnAllPluginsLoaded(false);
Check(delayed.Handlers.Count == 0, "missing capability");

PluginCapability<IVipCoreApi>.Provider = api;

for (var cycle = 0; cycle < 3; cycle++)
{
    var reload = cycle > 0;
    var plugin = cycle == 0 ? delayed : new VipVampirism();
    if (cycle == 0 && !baseline)
    {
        var timer = plugin.Timers.Single();
        timer.Fire();
        Check(timer.Stopped && plugin.Timers.Count == 0 && plugin.Handlers.Count == 1, "late provider");
    }
    plugin.OnAllPluginsLoaded(reload);
    if (!baseline) plugin.OnAllPluginsLoaded(reload);

    Check(probe.Registered?.Feature == "Vampirism" && probe.Registrations == cycle + 1, "one registration");
    Check(probe.LifecycleSubscribers == (baseline ? (cycle + 1) * 3 : 0), "lifecycle subscribers");
    var hurt = plugin.Handlers.Single();
    if (!baseline)
    {
        var owner = probe.Registered;
        var duplicate = new VipVampirism();
        duplicate.OnAllPluginsLoaded(true);
        duplicate.Unload(true);
        Check(duplicate.Handlers.Count == 0 && ReferenceEquals(probe.Registered, owner)
            && probe.Registrations == cycle + 1 && probe.LifecycleSubscribers == 0, "occupied feature");
    }

    Result Run(string label, EventPlayerHurt ev, CCSPlayerPawn? pawn, int health, int victimReads,
        int pawnReads, int writes, string[] apiReads, bool clamped = false)
    {
        probe.Reads.Clear();
        var attacker = probe.Attacker;
        var readsBefore = attacker?.PawnReads ?? 0;
        var writesBefore = pawn?.HealthWrites ?? 0;
        var stateBefore = pawn?.StateChanges ?? 0;
        var maxBefore = pawn?.MaxHealthReads ?? 0;
        Check(hurt(ev, new()) == HookResult.Continue, label);
        Check(ev.AttackerReads == 1 && ev.UseridReads == victimReads, label + ": event reads");
        Check((attacker?.PawnReads ?? 0) - readsBefore == pawnReads, label + ": pawn reads");
        Check((pawn?.CurrentHealth ?? health) == health, label + ": HP");
        Check((pawn?.HealthWrites ?? 0) - writesBefore == writes, label + ": writes");
        Check((pawn?.StateChanges ?? 0) - stateBefore == writes, label + ": network marks");
        Check(probe.Reads.SequenceEqual(apiReads), label + ": VIP calls");
        var maxReads = (pawn?.MaxHealthReads ?? 0) - maxBefore;
        Check(ev.DamageReads == (apiReads.Contains("GetFeatureValue") ? 1 : 0), label + ": damage reads");
        Check(maxReads == (ev.DamageReads == 0 ? 0 : baseline && clamped ? 2 : 1),
            label + ": max health reads");
        return new(ev.UseridReads, pawnReads, maxReads, writes, writes, health);
    }

    var victim = new CCSPlayerController(202) { Team = 3 };
    var testPawn = new CCSPlayerPawn(70, 100);
    var attacker = new CCSPlayerController(101, testPawn);
    probe.Attacker = null;
    Run("world", new(victim, null, 20), testPawn, 70, 0, 0, 0, []);
    probe.Attacker = new(101, testPawn) { IsValid = false };
    Run("invalid", new(victim, probe.Attacker, 20), testPawn, 70, 0, 0, 0, []);
    probe.Attacker = attacker;
    probe.IsVip = false;
    var ordinary = Run("ordinary", new(victim, attacker, 20), testPawn, 70, baseline ? 1 : 0, 0, 0, ["IsClientVip"]);
    probe.IsVip = true;
    probe.CoreEnabled = false;
    Run("core disabled", new(victim, attacker, 20), testPawn, 70, baseline ? 1 : 0, 0, 0, ["IsClientVip"]);
    probe.CoreEnabled = true;
    Run("self", new(new CCSPlayerController(101), attacker, 20), testPawn, 70, 1, 0, 0, baseline ? [] : ["IsClientVip"]);

    foreach (var (hasFeature, forcedOff, alive, state, hasPawn, stateRead) in new[]
    {
        (false, false, true, FeatureState.Enabled, true, false),
        (true, true, true, FeatureState.Enabled, true, false),
        (true, false, false, FeatureState.Enabled, true, false),
        (true, false, true, FeatureState.Disabled, true, true),
        (true, false, true, FeatureState.NoAccess, true, true),
        (true, false, true, FeatureState.Enabled, false, true),
    })
    {
        (probe.HasFeature, probe.ForcedOff, probe.State) = (hasFeature, forcedOff, state);
        probe.Attacker = new(101, hasPawn ? testPawn : null) { PawnIsAlive = alive };
        Run("feature gate", new(victim, probe.Attacker, 20), testPawn, 70, 1, hasPawn ? 0 : 1, 0,
            stateRead ? ["IsClientVip", "PlayerHasFeature", "GetPlayerFeatureState"] : ["IsClientVip", "PlayerHasFeature"]);
    }
    (probe.HasFeature, probe.ForcedOff, probe.State) = (true, false, FeatureState.Enabled);

    string[] healingReads = ["IsClientVip", "PlayerHasFeature", "GetPlayerFeatureState", "GetFeatureValue"];
    foreach (var (label, start, max, damage, percent, expected) in new (string, int, int, int, float, int)[]
    {
        ("healing", 70, 100, 20, 30, 76), ("cap", 98, 100, 20, 30, 100),
        ("full", 100, 100, 20, 30, 100), ("rounds to zero", 70, 100, 1, 50, 70),
        ("1.5 rounds to 2", 70, 100, 3, 50, 72), ("2.5 rounds to 2", 70, 100, 5, 50, 72),
        ("custom max", 149, 150, 21, 12.5f, 150), ("over max", 120, 100, 0, 0, 100),
        ("zero damage", 70, 100, 0, 30, 70), ("zero percent", 70, 100, 20, 0, 70),
        ("negative percent", 100, 100, 20, -30, 94), ("over 100 percent", 70, 100, 20, 125, 95),
        ("missing victim", 70, 100, 20, 30, 76),
        ("teammate", 70, 100, 20, 30, 76), ("bot victim", 70, 100, 20, 30, 76),
    })
    {
        probe.Percent = percent;
        var pawn = new CCSPlayerPawn(start, max);
        probe.Attacker = new(101, pawn);
        var target = label switch
        {
            "missing victim" => null,
            "teammate" => new CCSPlayerController(202) { Team = probe.Attacker.Team },
            "bot victim" => new CCSPlayerController(202) { Team = 3, IsBot = true },
            _ => victim,
        };
        var clamped = label is "cap" or "full" or "custom max" or "over max";
        var result = Run(label, new(target, probe.Attacker, damage),
            pawn, expected, 1, 1, baseline || expected != start ? 1 : 0, healingReads, clamped);
        if (cycle == 0 && label is "healing" or "full" or "rounds to zero") Console.WriteLine(label + ": " + result);
    }

    probe.Attacker = attacker;
    Run("initial config", new(victim, attacker, 20), testPawn, 76, 1, 1, 1, healingReads);
    probe.Percent = 10;
    Run("updated config", new(victim, attacker, 20), testPawn, 78, 1, 1, 1, healingReads);
    probe.Group = "different";
    Run("updated group", new(victim, attacker, 20), testPawn, 88, 1, 1, 1, healingReads);
    probe.State = FeatureState.Disabled;
    Run("updated state", new(victim, attacker, 20), testPawn, 88, 1, 0, 0, healingReads[..3]);
    probe.State = FeatureState.Enabled;
    probe.ForcedOff = true;
    Run("updated availability", new(victim, attacker, 20), testPawn, 88, 1, 0, 0, healingReads[..2]);
    probe.ForcedOff = false;
    probe.Group = "default";

    plugin.Unload(reload);
    if (!baseline) plugin.Unload(reload);
    plugin.DisposeHandlers();
    Check(probe.Registered is null && plugin.Handlers.Count == 0 && probe.Unregistrations == cycle + 1, "unload");
    if (cycle == 0) Console.WriteLine("ordinary: " + ordinary);
}

if (!baseline)
{
    var retry = new VipVampirism();
    probe.FailRegistration = true;
    try
    {
        retry.OnAllPluginsLoaded(true);
        throw new Exception("registration failure was swallowed");
    }
    catch (InvalidOperationException ex) when (ex.Message == "registration interrupted") { }
    Check(retry.Handlers.Count == 0 && probe.Registered is null && probe.LifecycleSubscribers == 0,
        "interrupted registration left no callbacks");
    probe.FailRegistration = false;
    retry.OnAllPluginsLoaded(true);
    Check(retry.Handlers.Count == 1 && probe.Registered != null, "retry after interrupted registration");
    retry.Unload(true);
    retry.DisposeHandlers();
}

Console.WriteLine("Vampirism runtime scenarios passed.");

static void Check(bool success, string label)
{
    if (!success) throw new InvalidOperationException(label);
}

record Result(int VictimReads, int PawnReads, int MaxHealthReads, int HealthWrites, int NetworkMarks, int Health);

public class VipProbe : DispatchProxy
{
    internal CCSPlayerController? Attacker { get; set; }
    internal bool IsVip = true, CoreEnabled = true, HasFeature = true, ForcedOff;
    internal FeatureState State = FeatureState.Enabled;
    internal float Percent = 30;
    internal string Group = "default";
    internal List<string> Reads { get; } = [];
    internal VipFeatureBase? Registered;
    internal bool FailRegistration;
    internal int Registrations, Unregistrations;
    private readonly Dictionary<string, Delegate?> _events = [];
    internal int LifecycleSubscribers => _events.Values.Sum(handler => handler?.GetInvocationList().Length ?? 0);

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        var name = method!.Name;
        if (name.StartsWith("add_") || name.StartsWith("remove_"))
        {
            var key = name[(name.IndexOf('_') + 1)..];
            var current = _events.GetValueOrDefault(key);
            var handler = (Delegate)args![0]!;
            _events[key] = name.StartsWith("add_") ? Delegate.Combine(current, handler) : Delegate.Remove(current, handler);
            return null;
        }

        switch (name)
        {
            case "GetAllRegisteredFeatures":
                return Registered is null ? Array.Empty<(string, object)>() : new[] { (Registered.Feature, (object)30) };
            case "RegisterFeature":
                if (Registered is not null) return null;
                Registered = (VipFeatureBase)args![0]!;
                Registrations++;
                if (FailRegistration) throw new InvalidOperationException("registration interrupted");
                return null;
            case "UnRegisterFeature" when ReferenceEquals(Registered, args![0]):
                Registered = null;
                Unregistrations++;
                return null;
        }

        if (!ReferenceEquals(args![0], Attacker) || (args.Length > 1 && (string?)args[1] != "Vampirism"))
            throw new InvalidOperationException("Expected the attacker and the Vampirism feature");
        Reads.Add(name);
        return name switch
        {
            "IsClientVip" => IsVip && CoreEnabled,
            "PlayerHasFeature" => HasFeature && !ForcedOff,
            "GetPlayerFeatureState" => State,
            "GetFeatureValue" => Group == "different" ? 50f : Percent,
            _ => throw new InvalidOperationException(name),
        };
    }
}
