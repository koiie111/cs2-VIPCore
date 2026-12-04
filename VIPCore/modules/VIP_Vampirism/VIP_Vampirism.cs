using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

namespace VIP_Vampirism;

public class VipVampirism : BasePlugin
{
    public override string ModuleAuthor => "thesamefabius";
    public override string ModuleName => "[VIP] Vampirism";
    public override string ModuleVersion => "v1.0.1";

    private Vampirism? _vampirism;
    private IVipCoreApi? _api;
    private PluginCapability<IVipCoreApi> PluginCapability { get; } = new("vipcore:core");

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        if (_vampirism is not null) return;

        _api = PluginCapability.Get();
        if (_api == null) return;

        _vampirism = new Vampirism(this, _api);
        _api.RegisterFeature(_vampirism);
    }

    public override void Unload(bool hotReload)
    {
        if (_vampirism is null) return;

        _api?.UnRegisterFeature(_vampirism);
        _vampirism = null;
    }
}

public class Vampirism : VipFeatureBase
{
    public override string Feature => "Vampirism";

    public Vampirism(VipVampirism vipVampirism, IVipCoreApi api) : base(api)
    {
        // Vampirism only reacts to player_hurt. VipFeatureBase subscribes even without overrides.
        api.OnPlayerSpawn -= OnPlayerSpawn;
        api.PlayerLoaded -= OnPlayerLoaded;
        api.PlayerRemoved -= OnPlayerRemoved;

        vipVampirism.RegisterEventHandler<EventPlayerHurt>(OnPlayerHurt, HookMode.Post);
    }

    private HookResult OnPlayerHurt(EventPlayerHurt @event, GameEventInfo _)
    {
        var attacker = @event.Attacker;
        if (attacker is null || !attacker.IsValid || !IsClientVip(attacker))
            return HookResult.Continue;

        if (attacker == @event.Userid || !PlayerHasFeature(attacker) || !attacker.PawnIsAlive ||
            GetPlayerFeatureState(attacker) is not FeatureState.Enabled)
            return HookResult.Continue;

        var pawn = attacker.PlayerPawn.Value;
        if (pawn is null) return HookResult.Continue;

        var currentHealth = pawn.Health;
        var gain = (int)float.Round(@event.DmgHealth * GetFeatureValue<float>(attacker) / 100.0f);
        var nextHealth = Math.Min(currentHealth + gain, pawn.MaxHealth);
        if (nextHealth == currentHealth) return HookResult.Continue;

        pawn.Health = nextHealth;
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
        return HookResult.Continue;
    }
}
