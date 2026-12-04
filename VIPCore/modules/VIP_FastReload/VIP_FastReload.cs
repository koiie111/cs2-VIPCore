using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using VipCoreApi;

namespace VIP_FastReload;

public class VIPFastReload : BasePlugin
{
    public override string ModuleAuthor => "T3Marius";
    public override string ModuleName => "[VIP] FastReload";
    public override string ModuleVersion => "1.0.1";

    private IVipCoreApi? _api;
    private FastReload? _fastReloadFeature;
    private PluginCapability<IVipCoreApi> PluginCapability { get; } = new("vipcore:core");

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        if (_fastReloadFeature != null) return;

        _api = PluginCapability.Get();
        if (_api == null) return;

        _fastReloadFeature = new FastReload(this, _api);
        _api.RegisterFeature(_fastReloadFeature);
    }

    public override void Unload(bool hotReload)
    {
        if (_api != null && _fastReloadFeature != null)
        {
            _api?.UnRegisterFeature(_fastReloadFeature);
        }
    }

    public class FastReload : VipFeatureBase
    {
        public override string Feature => "FastReload";

        public FastReload(VIPFastReload vipFastReload, IVipCoreApi api) : base(api)
        {
            api.OnPlayerSpawn -= OnPlayerSpawn;
            api.PlayerLoaded -= OnPlayerLoaded;
            api.PlayerRemoved -= OnPlayerRemoved;

            vipFastReload.RegisterEventHandler<EventWeaponReload>(OnWeaponReload);
        }

        private HookResult OnWeaponReload(EventWeaponReload @event, GameEventInfo info)
        {
            CCSPlayerController? player = @event.Userid;
            if (player == null) return HookResult.Continue;

            ApplyFastReload(player);
            return HookResult.Continue;
        }

        private void ApplyFastReload(CCSPlayerController player)
        {
            if (!PlayerHasFeature(player)) return;
            if (GetPlayerFeatureState(player) is IVipCoreApi.FeatureState.Disabled or IVipCoreApi.FeatureState.NoAccess) return;

            CBasePlayerWeapon? activeWeapon = player.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value;
            if (activeWeapon == null) return;

            CBasePlayerWeaponVData? weaponData = activeWeapon.VData;
            if (weaponData == null) return;

            int maxClip = weaponData.MaxClip1;
            ref int clip = ref activeWeapon.Clip1;
            if (clip >= maxClip) return;

            clip = maxClip;
            Utilities.SetStateChanged(activeWeapon, "CBasePlayerWeapon", "m_iClip1");
        }
    }
}
