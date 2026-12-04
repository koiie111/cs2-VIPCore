using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using VipCoreApi;

namespace VIP_Healthshot;

public class VipHealthshot : BasePlugin
{
    public override string ModuleAuthor => "thesamefabius";
    public override string ModuleName => "[VIP] Healthshot";
    public override string ModuleVersion => "v1.0.2";

    private readonly PluginCapability<IVipCoreApi> _capability = new("vipcore:core");
    private Healthshot? _healthshot;

    public override void OnAllPluginsLoaded(bool hotReload)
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
            return;
        }

        // RegisterFeature ignores occupied keys, but the constructor subscribes immediately.
        if (api is null || api.GetAllRegisteredFeatures().Any(entry => entry.feature == Healthshot.FeatureName))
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
        if (_healthshot is not { } healthshot) return;
        _healthshot = null;
        Unregister(healthshot);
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
        if (!IsClientVip(player) || !PlayerHasFeature(player) ||
            GetPlayerFeatureState(player) != IVipCoreApi.FeatureState.Enabled) return;

        var target = GetFeatureValue<int>(player);
        if (target <= 0) return;

        var pawn = player.PlayerPawn.Value;
        if (pawn is not { IsValid: true } || pawn.WeaponServices is not { } weapons) return;

        var current = weapons.Ammo[AmmoIndex];
        if (current >= target || pawn.ItemServices is not { } items) return;

        new CCSPlayer_ItemServices(items.Handle).GiveNamedItem<CEntityInstance>(ItemName);

        // A native give can run other plugins' callbacks. Resolve the current pawn again for each subsequent give.
        var remaining = target - current - 1;
        for (var i = 0; i < remaining && player.IsValid; i++)
            player.GiveNamedItem(ItemName);
    }
}
