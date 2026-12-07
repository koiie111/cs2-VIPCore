using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Cvars;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

namespace VIP_Money;

public class VipMoney : BasePlugin
{
    public override string ModuleAuthor => "WodiX";
    public override string ModuleName => "[VIP] Money";
    public override string ModuleVersion => "v1.0.3";

    private Money? _money;
    private readonly PluginCapability<IVipCoreApi> _capability = new("vipcore:core");

    public override void Load(bool hotReload)
    {
        RegisterListener<Listeners.OnMapEnd>(OnMapEnd);
    }

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        if (_money is not null) return;

        IVipCoreApi? api;
        try
        {
            api = _capability.Get();
        }
        catch (KeyNotFoundException)
        {
            return;
        }

        if (api is null || api.GetAllRegisteredFeatures().Any(entry => entry.feature == Money.FeatureName))
            return;

        var money = new Money(api);
        try
        {
            api.RegisterFeature(money);
            _money = money;
        }
        catch
        {
            Unregister(money);
            throw;
        }
    }

    public override void Unload(bool hotReload)
    {
        if (_money is not { } money) return;

        _money = null;
        Unregister(money);
    }

    private void OnMapEnd() => _money?.ClearMap();

    private static void Unregister(Money money)
    {
        money.Api.OnPlayerSpawn -= money.OnPlayerSpawn;
        money.ClearMap();
        money.Api.UnRegisterFeature(money);
    }
}

public class Money : VipFeatureBase
{
    internal const string FeatureName = "Money";
    public override string Feature => FeatureName;

    private CCSGameRulesProxy? _rulesProxy;
    private ConVar? _halftime;
    private ConVar? _maxRounds;
    private ConVar? _maxMoney;

    public Money(IVipCoreApi api) : base(api)
    {
        api.PlayerLoaded -= OnPlayerLoaded;
        api.PlayerRemoved -= OnPlayerRemoved;
    }

    internal void ClearMap()
    {
        _rulesProxy = null;
        _halftime = null;
        _maxRounds = null;
        _maxMoney = null;
    }

    private bool CanAwardInCurrentRound()
    {
        if (_rulesProxy is not { IsValid: true })
        {
            _rulesProxy = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                .FirstOrDefault(proxy => proxy.IsValid);
        }

        if (_rulesProxy is null) return false;

        // Match VIPCore.IsPistolRound for a live proxy, including rules that are still initializing.
        var rules = _rulesProxy.GameRules;
        if (rules is null) return true;

        var roundsPlayed = rules.TotalRoundsPlayed;
        if (roundsPlayed == 0 || rules.GameRestart) return false;

        var halftime = _halftime ??= ConVar.Find("mp_halftime");
        if (halftime is null) return false;
        if (!halftime.GetPrimitiveValue<bool>()) return true;

        var maxRounds = _maxRounds ??= ConVar.Find("mp_maxrounds");
        return maxRounds is not null && roundsPlayed != maxRounds.GetPrimitiveValue<int>() / 2;
    }

    public override void OnPlayerSpawn(CCSPlayerController player)
    {
        if (!PlayerHasFeature(player) || GetPlayerFeatureState(player) is not FeatureState.Enabled) return;
        if (!CanAwardInCurrentRound()) return;

        var moneyServices = player.InGameMoneyServices;
        if (moneyServices is null) return;

        string? configuredValue;
        try
        {
            configuredValue = GetFeatureValue<string>(player);
        }
        catch (JsonException)
        {
            // VIPCore logs the invalid configuration before throwing.
            return;
        }

        var amountText = configuredValue.AsSpan();
        var separator = amountText.IndexOf("++", StringComparison.Ordinal);
        var additive = separator >= 0;
        if (additive)
        {
            // The previous Split("++")[1] read only the segment after the first separator.
            amountText = amountText[(separator + 2)..];
            var nextSeparator = amountText.IndexOf("++", StringComparison.Ordinal);
            if (nextSeparator >= 0) amountText = amountText[..nextSeparator];
        }

        if (!int.TryParse(amountText, out var amount)) return;

        var maxMoney = _maxMoney ??= ConVar.Find("mp_maxmoney");
        if (maxMoney is null) return;

        ref var account = ref moneyServices.Account;
        var current = account;
        var requested = additive ? (long)current + amount : amount;
        var balance = (int)Math.Clamp(requested, int.MinValue, maxMoney.GetPrimitiveValue<int>());
        if (balance == current) return;

        account = balance;
        Utilities.SetStateChanged(player, "CCSPlayerController", "m_pInGameMoneyServices");
    }
}
