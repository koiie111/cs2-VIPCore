using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

namespace VIP_FastDefuse;

public class VipFastDefuse : BasePlugin
{
    public override string ModuleAuthor => "thesamefabius";
    public override string ModuleName => "[VIP] Fast Defuse";
    public override string ModuleVersion => "v1.0.1";

    private FastDefuse? _fastDefuse;

    private PluginCapability<IVipCoreApi> PluginCapability { get; } = new("vipcore:core");

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        if (_fastDefuse != null || PluginCapability.Get() is not { } api) return;

        _fastDefuse = new FastDefuse(this, api);
        api.RegisterFeature(_fastDefuse);
    }

    public override void Unload(bool hotReload)
    {
        _fastDefuse?.Unregister();
        _fastDefuse = null;
    }
}

public class FastDefuse : VipFeatureBase
{
    public override string Feature => "fastdefuse";
    private bool _unloaded;

    public FastDefuse(BasePlugin basePlugin, IVipCoreApi api) : base(api)
    {
        // VipFeatureBase subscribes even when the module only handles bomb events.
        api.OnPlayerSpawn -= OnPlayerSpawn;
        api.PlayerLoaded -= OnPlayerLoaded;
        api.PlayerRemoved -= OnPlayerRemoved;

        basePlugin.RegisterEventHandler<EventBombBegindefuse>((@event, info) =>
        {
            var player = @event.Userid;
            if (player is not { IsValid: true, PawnIsAlive: true } || !IsClientVip(player) ||
                !PlayerHasFeature(player) || GetPlayerFeatureState(player) is not FeatureState.Enabled)
                return HookResult.Continue;

            var pawnHandle = player.PlayerPawn.Raw;
            
            var featureValue = GetFeatureValue<float>(player);
            
            Server.NextFrame(() =>
            {
                if (_unloaded || !player.IsValid || !player.PawnIsAlive ||
                    player.PlayerPawn.Value is not { IsValid: true } playerPawn ||
                    playerPawn.EntityHandle.Raw != pawnHandle) return;

                // CS2 assigns BombDefuser after bomb_begindefuse returns.
                var bomb = Utilities.FindAllEntitiesByDesignerName<CPlantedC4>("planted_c4")
                    .FirstOrDefault(c4 => c4.IsValid && c4.BeingDefused && c4.BombDefuser.Raw == pawnHandle);
                if (bomb == null) return;

                var now = Server.CurrentTime;
                var countDown = bomb.DefuseCountDown - now;
                if (countDown <= 0) return;

                countDown -= countDown / 100 * featureValue;
                bomb.DefuseCountDown = countDown + now;
                playerPawn.ProgressBarDuration = (int)float.Ceiling(countDown);
            });

            return HookResult.Continue;
        });
    }

    internal void Unregister()
    {
        _unloaded = true;
        Api.UnRegisterFeature(this);
    }
}
