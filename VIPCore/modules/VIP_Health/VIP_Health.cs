using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Timers;
using VipCoreApi;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace VIP_Health;

public class VipHealth : BasePlugin
{
    public override string ModuleAuthor => "thesamefabius";
    public override string ModuleName => "[VIP] Health";
    public override string ModuleVersion => "v1.0.3";

    private readonly PluginCapability<IVipCoreApi> _capability = new("vipcore:core");
    private Health? _health;
    private Timer? _providerRetry;
    private bool _unloaded;

    public override void OnAllPluginsLoaded(bool hotReload) => TryRegister();

    private void TryRegister()
    {
        if (_unloaded || _health != null) return;

        IVipCoreApi? api;
        try
        {
            api = _capability.Get();
        }
        catch (KeyNotFoundException)
        {
            // CounterStrikeSharp throws when VIPCore did not register a provider.
            api = null;
        }

        if (api == null)
        {
            _providerRetry ??= AddTimer(5f, TryRegister, TimerFlags.REPEAT);
            return;
        }

        StopProviderRetry();

        // The base constructor subscribes before the core can reject a duplicate key.
        if (api.GetAllRegisteredFeatures().Any(entry => entry.feature == Health.FeatureName)) return;

        var health = new Health(api);
        try
        {
            api.RegisterFeature(health);
            _health = health;
        }
        catch
        {
            UnregisterHealth(health);
            throw;
        }
    }

    public override void Unload(bool hotReload)
    {
        _unloaded = true;
        StopProviderRetry();
        if (_health is not { } health) return;

        _health = null;
        UnregisterHealth(health);
    }

    private void StopProviderRetry()
    {
        if (_providerRetry == null) return;
        _providerRetry.Kill();
        Timers.Remove(_providerRetry);
        _providerRetry = null;
    }

    private static void UnregisterHealth(Health health)
    {
        // VIPCore's CLR event outlives this plugin and is outside CounterStrikeSharp's cleanup.
        var api = health.Api;
        api.OnPlayerSpawn -= health.OnPlayerSpawn;
        api.UnRegisterFeature(health);
    }
}

public class Health : VipFeatureBase
{
    internal const string FeatureName = "Health";
    public override string Feature => FeatureName;

    public Health(IVipCoreApi api) : base(api)
    {
        api.PlayerLoaded -= OnPlayerLoaded;
        api.PlayerRemoved -= OnPlayerRemoved;
    }

    public override void OnPlayerSpawn(CCSPlayerController player)
    {
        if (!IsClientVip(player) || !PlayerHasFeature(player)) return;
        if (GetPlayerFeatureState(player) is not IVipCoreApi.FeatureState.Enabled) return;

        var healthValue = GetFeatureValue<int>(player);
        if (healthValue <= 0) return;

        var pawn = player.PlayerPawn.Value;
        if (pawn is not { IsValid: true, LifeState: (byte)LifeState_t.LIFE_ALIVE }) return;

        ref var maxHealth = ref pawn.MaxHealth;
        if (maxHealth != healthValue)
        {
            maxHealth = healthValue;
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iMaxHealth");
        }

        ref var health = ref pawn.Health;
        if (health != healthValue)
        {
            health = healthValue;
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
        }
    }
}
