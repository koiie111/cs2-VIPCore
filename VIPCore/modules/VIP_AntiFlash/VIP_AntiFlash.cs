using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using VipCoreApi;
using Microsoft.Extensions.Logging;
using static VipCoreApi.IVipCoreApi;

namespace VIP_AntiFlash;

public class VipAntiFlash : BasePlugin
{
    public override string ModuleAuthor => "thesamefabius";
    public override string ModuleName => "[VIP] Anti Flash";
    public override string ModuleVersion => "v1.0.5";
   
    private IVipCoreApi? _api;
    private AntiFlash? _antiFlash;
    private bool _unloaded;
    private PluginCapability<IVipCoreApi> PluginCapability { get; } = new("vipcore:core");

    public override void Load(bool hotReload) => Server.NextWorldUpdate(Initialize);

    public override void OnAllPluginsLoaded(bool hotReload) => Initialize();

    private void Initialize()
    {
        if (_unloaded || _antiFlash != null) return;
        _api = PluginCapability.Get();
        if (_api == null) return;
        _api.OnCoreReady += RegisterFeature;
        // CoreReady has already fired when this module is loaded on a live server.
        RegisterFeature();
    }

    private void RegisterFeature()
    {
        if (_unloaded || _api == null || _antiFlash != null) return;
        _antiFlash = new AntiFlash(this, _api);
        _api.RegisterFeature(_antiFlash);
        Logger.LogInformation("Antiflash registered; configured values: {Values}",
            string.Join(" | ", _api.GetAllRegisteredFeatures()
                .Where(entry => entry.feature == "Antiflash")
                .Select(entry => entry.value?.ToString())));
    }

    public override void Unload(bool hotReload)
    {
        _unloaded = true;
        if (_api == null) return;
        _api.OnCoreReady -= RegisterFeature;
        if (_antiFlash == null) return;
        _api.UnRegisterFeature(_antiFlash);
        _antiFlash = null;
    }

}

public class AntiFlash : VipFeatureBase
{
    public override string Feature => "Antiflash";

    public AntiFlash(VipAntiFlash vipAntiFlash, IVipCoreApi api) : base(api)
    {
        // AntiFlash only reacts to player_blind. VipFeatureBase subscribes to these even without overrides.
        api.OnPlayerSpawn -= OnPlayerSpawn;
        api.PlayerLoaded -= OnPlayerLoaded;
        api.PlayerRemoved -= OnPlayerRemoved;

        vipAntiFlash.RegisterEventHandler<EventPlayerBlind>(OnPlayerBlind, HookMode.Post);
    }

    private HookResult OnPlayerBlind(EventPlayerBlind @event, GameEventInfo info)
    {
        var player = @event.Userid;
        if (player is null || !player.IsValid) return HookResult.Continue;

        if (!IsClientVip(player) || !PlayerHasFeature(player) ||
            GetPlayerFeatureState(player) is not FeatureState.Enabled)
            return HookResult.Continue;

        var mode = GetFeatureValue<int>(player);
        if (mode is >= 1 and <= 3)
        {
            var attacker = @event.Attacker;
            if (attacker is null || !attacker.IsValid) return HookResult.Continue;

            var self = player == attacker;
            var protects = mode switch
            {
                1 => !self && attacker.Team == player.Team,
                2 => self,
                _ => self || attacker.Team == player.Team
            };
            if (!protects) return HookResult.Continue;
        }

        var pawn = player.PlayerPawn.Value;
        if (pawn is { IsValid: true, LifeState: (byte)LifeState_t.LIFE_ALIVE })
            pawn.FlashDuration = 0.0f;

        return HookResult.Continue;
    }
}
