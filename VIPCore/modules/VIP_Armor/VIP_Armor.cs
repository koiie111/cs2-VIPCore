using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

namespace VIP_Armor;

public class VipArmor : BasePlugin
{
    public override string ModuleAuthor => "thesamefabius";
    public override string ModuleName => "[VIP] Armor";
    public override string ModuleVersion => "v1.0.2";

    private Armor? _armor;

    private PluginCapability<IVipCoreApi> PluginCapability { get; } = new("vipcore:core");

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        if (_armor != null) return;

        IVipCoreApi? api;
        try
        {
            api = PluginCapability.Get();
        }
        catch (KeyNotFoundException)
        {
            // CounterStrikeSharp throws when VIPCore did not register a provider.
            return;
        }

        if (api == null) return;

        // RegisterFeature ignores an occupied key, but the base constructor subscribes immediately.
        if (api.GetAllRegisteredFeatures().Any(entry => entry.feature == Armor.FeatureName)) return;

        var armor = new Armor(api);
        try
        {
            api.RegisterFeature(armor);
            _armor = armor;
        }
        catch
        {
            UnregisterArmor(armor);
            throw;
        }
    }

    public override void Unload(bool hotReload)
    {
        if (_armor is not { } armor) return;

        _armor = null;
        UnregisterArmor(armor);
    }

    private static void UnregisterArmor(Armor armor)
    {
        var api = armor.Api;
        // VIPCore's CLR event outlives this plugin and is outside CounterStrikeSharp's cleanup.
        api.OnPlayerSpawn -= armor.OnPlayerSpawn;
        api.UnRegisterFeature(armor);
    }
}

public class Armor : VipFeatureBase
{
    internal const string FeatureName = "Armor";
    public override string Feature => FeatureName;

    public Armor(IVipCoreApi api) : base(api)
    {
        api.PlayerLoaded -= OnPlayerLoaded;
        api.PlayerRemoved -= OnPlayerRemoved;
    }

    public override void OnPlayerSpawn(CCSPlayerController player)
    {
        if (!IsClientVip(player) || !PlayerHasFeature(player)) return;
        if (GetPlayerFeatureState(player) is not FeatureState.Enabled) return;

        var armorValue = GetFeatureValue<int>(player);
        if (armorValue <= 0) return;

        var playerPawn = player.PlayerPawn.Value;
        if (playerPawn == null) return;

        var itemServices = playerPawn.ItemServices;
        if (itemServices != null)
            new CCSPlayer_ItemServices(itemServices.Handle).HasHelmet = true;

        playerPawn.ArmorValue = armorValue;
    }
}
