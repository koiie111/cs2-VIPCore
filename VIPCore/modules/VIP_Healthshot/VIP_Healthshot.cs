using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Timers;
using VipCoreApi;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace VIP_Healthshot;

public class VipHealthshot : BasePlugin
{
    public override string ModuleAuthor => "thesamefabius";
    public override string ModuleName => "[VIP] Healthshot";
    public override string ModuleVersion => "v1.0.2";

    private readonly PluginCapability<IVipCoreApi> _capability = new("vipcore:core");
    private Healthshot? _healthshot;
    private Timer? _providerRetry;

    public override void OnAllPluginsLoaded(bool hotReload) => TryRegister();

    private void TryRegister()
    {
        if (_healthshot is not null) return;

        IVipCoreApi? api;
        try
        {
            api = _capability.Get();
        }
        catch (KeyNotFoundException)
        {
            // CounterStrikeSharp throws if the capability has no provider.
            api = null;
        }

        if (api is null)
        {
            _providerRetry ??= AddTimer(5f, TryRegister, TimerFlags.REPEAT);
            return;
        }

        StopProviderRetry();
        // RegisterFeature ignores occupied keys, but the constructor subscribes immediately.
        if (api.GetAllRegisteredFeatures().Any(entry => entry.feature == Healthshot.FeatureName))
            return;

        var healthshot = new Healthshot(api);
        try
        {
            api.RegisterFeature(healthshot);
            _healthshot = healthshot;
        }
        catch
        {
            Unregister(healthshot);
            throw;
        }
    }

    public override void Unload(bool hotReload)
    {
        StopProviderRetry();
        if (_healthshot is not { } healthshot) return;
        _healthshot = null;
        Unregister(healthshot);
    }

    private void StopProviderRetry()
    {
        if (_providerRetry is null) return;
        _providerRetry.Kill();
        Timers.Remove(_providerRetry);
        _providerRetry = null;
    }

    private static void Unregister(Healthshot healthshot)
    {
        var api = healthshot.Api;
        api.OnPlayerSpawn -= healthshot.OnPlayerSpawn;
        api.UnRegisterFeature(healthshot);
    }
}

public class Healthshot : VipFeatureBase
{
    internal const string FeatureName = "Healthshot";
    private const string ItemName = "weapon_healthshot";
    private const int AmmoIndex = 20;

    public override string Feature => FeatureName;

    public Healthshot(IVipCoreApi api) : base(api)
    {
        api.PlayerLoaded -= OnPlayerLoaded;
        api.PlayerRemoved -= OnPlayerRemoved;
    }

    public override void OnPlayerSpawn(CCSPlayerController player)
    {
        if (!player.IsValid || !IsClientVip(player) || !PlayerHasFeature(player) ||
            GetPlayerFeatureState(player) != IVipCoreApi.FeatureState.Enabled) return;

        // The VIPCore spawn timer may run after the player has died.
        if (!player.PawnIsAlive) return;
        var target = GetFeatureValue<int>(player);
        if (target <= 0) return;

        var pawn = player.PlayerPawn.Value;
        if (pawn is not { IsValid: true } || pawn.WeaponServices is not { } weapons) return;

        var current = weapons.Ammo[AmmoIndex];
        if (current >= target || pawn.ItemServices is not { } items) return;

        new CCSPlayer_ItemServices(items.Handle).GiveNamedItem<CEntityInstance>(ItemName);

        // A native give can run other plugins' callbacks. Resolve the current pawn again for each subsequent give.
        var remaining = target - current - 1;
        for (var i = 0; i < remaining && player.IsValid && player.PawnIsAlive; i++)
            player.GiveNamedItem(ItemName);
    }
}
