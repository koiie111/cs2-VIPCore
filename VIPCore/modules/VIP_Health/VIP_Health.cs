using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using VipCoreApi;

namespace VIP_Health;

public class VipHealth : BasePlugin
{
    public override string ModuleAuthor => "thesamefabius";
    public override string ModuleName => "[VIP] Health";
    public override string ModuleVersion => "v1.0.3";

    private readonly PluginCapability<IVipCoreApi> _capability = new("vipcore:core");
    private Health? _health;

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        if (_health != null) return;

        IVipCoreApi? api;
        try
        {
            api = _capability.Get();
        }
        catch (KeyNotFoundException)
        {
            // CounterStrikeSharp throws when VIPCore did not register a provider.
            return;
        }

        if (api == null) return;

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
        if (_health is not { } health) return;

        _health = null;
        UnregisterHealth(health);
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
        if (pawn is not { IsValid: true }) return;

        pawn.Health = healthValue;
        pawn.MaxHealth = healthValue;
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
    }
}
