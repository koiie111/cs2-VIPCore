using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Commands;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

namespace VIP_ResetDeaths;

public class VipResetDeaths : BasePlugin
{
    public override string ModuleAuthor => "WodiX";
    public override string ModuleName => "[VIP] ResetDeaths";
    public override string ModuleVersion => "v1.0.3";

    private ResetDeaths? _resetDeaths;
    private IVipCoreApi? _api;
    
    private PluginCapability<IVipCoreApi> PluginCapability { get; } = new("vipcore:core");

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        _api = PluginCapability.Get();
        if (_api == null) return;

        _api.OnCoreReady += RegisterResetDeaths;
        // VIPCore may already be ready when this module is loaded on a live server.
        RegisterResetDeaths();
    }

    private void RegisterResetDeaths()
    {
        if (_api == null || _resetDeaths != null) return;
        _resetDeaths = new ResetDeaths(this, _api);
        _api.RegisterFeature(_resetDeaths);
    }

    public override void Unload(bool hotReload)
    {
        if (_api != null)
        {
            _api.OnCoreReady -= RegisterResetDeaths;
            if (_resetDeaths != null) _api.UnRegisterFeature(_resetDeaths);
        }
        _resetDeaths = null;
    }
}

public class ResetDeaths : VipFeatureBase
{
    public override string Feature => "ResetDeaths";

    public ResetDeaths(VipResetDeaths vipResetDeaths, IVipCoreApi api) : base(api)
    {
        // VipFeatureBase subscribes to these events even when the handlers are empty.
        api.OnPlayerSpawn -= OnPlayerSpawn;
        api.PlayerLoaded -= OnPlayerLoaded;
        api.PlayerRemoved -= OnPlayerRemoved;

        vipResetDeaths.AddCommand("css_rd", "ResetDeaths", OnResetDeathsCommand);
        vipResetDeaths.AddCommand("css_resetdeaths", "ResetDeaths", OnResetDeathsCommand);
        vipResetDeaths.AddCommand("rd", "ResetDeaths", OnResetDeathsCommand);
    }

    private void OnResetDeathsCommand(CCSPlayerController? player, CommandInfo commandinfo)
    {
        if (player == null) return;
        
        if (!IsClientVip(player) || !PlayerHasFeature(player))
        {
            PrintToChat(player, GetTranslatedText("vip.NoAccess"));
            return;
        }

        if (GetPlayerFeatureState(player) is FeatureState.NoAccess) return;

        var tracking = player.ActionTrackingServices;
        if (tracking == null) return;

        if (!GetFeatureValue<bool>(player)) return;
        if (player.PlayerPawn.Value == null) return;
        
        ref var deaths = ref tracking.MatchStats.Deaths;
        if (deaths != 0)
        {
            deaths = 0;
            Utilities.SetStateChanged(player, "CCSPlayerController", "m_pActionTrackingServices");
        }
        PrintToChat(player, GetTranslatedText("vip.ResetDeaths"));
    }
}
