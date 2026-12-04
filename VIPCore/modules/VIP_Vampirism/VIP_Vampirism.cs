using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Timers;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace VIP_Vampirism;

public class VipVampirism : BasePlugin
{
    public override string ModuleAuthor => "thesamefabius";
    public override string ModuleName => "[VIP] Vampirism";
    public override string ModuleVersion => "v1.0.1";

    private Vampirism? _vampirism;
    private Timer? _providerRetry;
    private PluginCapability<IVipCoreApi> PluginCapability { get; } = new("vipcore:core");

    public override void OnAllPluginsLoaded(bool hotReload) => TryRegister();

    private void TryRegister()
    {
        if (_vampirism is not null) return;

        IVipCoreApi? api = null;
        try
        {
            api = PluginCapability.Get();
        }
        catch (KeyNotFoundException)
        {
            // CounterStrikeSharp 1.0.376 indexes the provider registry by capability name.
        }

        if (api is null)
        {
            _providerRetry ??= AddTimer(5f, TryRegister, TimerFlags.REPEAT);
            return;
        }

        StopProviderRetry();
        if (api.GetAllRegisteredFeatures().Any(entry => entry.feature == Vampirism.FeatureName)) return;

        var feature = new Vampirism(api);
        try
        {
            api.RegisterFeature(feature);
            RegisterEventHandler<EventPlayerHurt>(feature.OnPlayerHurt, HookMode.Post);
            _vampirism = feature;
        }
        catch
        {
            api.UnRegisterFeature(feature);
            throw;
        }
    }

    public override void Unload(bool hotReload)
    {
        StopProviderRetry();
        if (_vampirism is not { } feature) return;

        feature.Api.UnRegisterFeature(feature);
        _vampirism = null;
    }

    private void StopProviderRetry()
    {
        if (_providerRetry is null) return;
        _providerRetry.Kill();
        Timers.Remove(_providerRetry);
        _providerRetry = null;
    }
}

public class Vampirism : VipFeatureBase
{
    internal const string FeatureName = "Vampirism";
    public override string Feature => FeatureName;

    public Vampirism(IVipCoreApi api) : base(api)
    {
        // Vampirism only reacts to player_hurt. VipFeatureBase subscribes even without overrides.
        api.OnPlayerSpawn -= OnPlayerSpawn;
        api.PlayerLoaded -= OnPlayerLoaded;
        api.PlayerRemoved -= OnPlayerRemoved;
    }

    internal HookResult OnPlayerHurt(EventPlayerHurt @event, GameEventInfo _)
    {
        var attacker = @event.Attacker;
        if (attacker is null || !attacker.IsValid || !IsClientVip(attacker))
            return HookResult.Continue;

        if (attacker == @event.Userid || !PlayerHasFeature(attacker) || !attacker.PawnIsAlive ||
            GetPlayerFeatureState(attacker) is not FeatureState.Enabled)
            return HookResult.Continue;

        var pawn = attacker.PlayerPawn.Value;
        if (pawn is null) return HookResult.Continue;

        var currentHealth = pawn.Health;
        var gain = (int)float.Round(@event.DmgHealth * GetFeatureValue<float>(attacker) / 100.0f);
        var nextHealth = Math.Min(currentHealth + gain, pawn.MaxHealth);
        if (nextHealth == currentHealth) return HookResult.Continue;

        pawn.Health = nextHealth;
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
        return HookResult.Continue;
    }
}
