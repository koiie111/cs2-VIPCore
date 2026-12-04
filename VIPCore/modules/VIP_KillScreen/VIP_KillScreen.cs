using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

namespace VIP_KillScreen;

public class VipKillScreen : BasePlugin
{
    public override string ModuleAuthor => "thesamefabius";
    public override string ModuleName => "[VIP] Kill Screen";
    public override string ModuleVersion => "v1.0.2";

    private KillScreen? _killScreen;
    private PluginCapability<IVipCoreApi> PluginCapability { get; } = new("vipcore:core");

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        if (_killScreen != null) return;

        IVipCoreApi? api;
        try
        {
            api = PluginCapability.Get();
        }
        catch (KeyNotFoundException)
        {
            // CounterStrikeSharp throws if VIPCore did not register a provider.
            return;
        }

        if (api == null || api.GetAllRegisteredFeatures().Any(entry => entry.feature == KillScreen.FeatureName))
            return;

        var killScreen = new KillScreen(api);
        try
        {
            api.RegisterFeature(killScreen);
            RegisterEventHandler<EventPlayerDeath>(killScreen.OnPlayerDeath, HookMode.Post);
            _killScreen = killScreen;
        }
        catch
        {
            UnregisterKillScreen(killScreen);
            throw;
        }
    }

    public override void Unload(bool hotReload)
    {
        if (_killScreen is not { } killScreen) return;

        _killScreen = null;
        UnregisterKillScreen(killScreen);
    }

    private void UnregisterKillScreen(KillScreen killScreen)
    {
        try
        {
            DeregisterEventHandler<EventPlayerDeath>(killScreen.OnPlayerDeath, HookMode.Post);
        }
        finally
        {
            killScreen.Api.UnRegisterFeature(killScreen);
        }
    }
}

public class KillScreen : VipFeatureBase
{
    internal const string FeatureName = "Killscreen";
    public override string Feature => FeatureName;

    public KillScreen(IVipCoreApi api) : base(api)
    {
        // This feature only uses player_death. VIPCore's CLR events outlive the module.
        api.OnPlayerSpawn -= OnPlayerSpawn;
        api.PlayerLoaded -= OnPlayerLoaded;
        api.PlayerRemoved -= OnPlayerRemoved;
    }

    internal HookResult OnPlayerDeath(EventPlayerDeath @event, GameEventInfo info)
    {
        var attacker = @event.Attacker;
        if (attacker is not { IsValid: true } || !IsClientVip(attacker))
            return HookResult.Continue;

        if (!PlayerHasFeature(attacker) || GetPlayerFeatureState(attacker) is not FeatureState.Enabled)
            return HookResult.Continue;

        var victim = @event.Userid;
        if (victim == attacker || !GetFeatureValue<bool>(attacker))
            return HookResult.Continue;

        var pawn = attacker.PlayerPawn.Value;
        if (pawn is not { IsValid: true })
            return HookResult.Continue;

        pawn.HealthShotBoostExpirationTime = Server.CurrentTime + 1.0f;
        Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_flHealthShotBoostExpirationTime");

        return HookResult.Continue;
    }
}
