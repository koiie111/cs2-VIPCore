using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Commands;
using Microsoft.Extensions.Logging;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

namespace VIP_KillIcon;

public class VipKillIcon : BasePlugin
{
    public override string ModuleName => "[VIP] KillIcon";
    public override string ModuleAuthor => "4ill (inspired by ByDexterTR KillIcon)";
    public override string ModuleVersion => "1.0.1";

    private readonly PluginCapability<IVipCoreApi> _capability = new("vipcore:core");
    private IVipCoreApi? _api;
    private KillIcon? _feature;
    private bool _unloaded;

    public override void Load(bool hotReload) => Server.NextWorldUpdate(Initialize);
    public override void OnAllPluginsLoaded(bool hotReload) => Initialize();

    private void Initialize()
    {
        if (_unloaded || _feature != null) return;
        if (_api == null)
        {
            try
            {
                _api = _capability.Get();
            }
            catch (KeyNotFoundException)
            {
                // CSS 1.0.376 throws when the capability has no provider.
                return;
            }

            if (_api == null) return;
            _api.OnCoreReady += Register;
        }

        Register();
    }

    private void Register()
    {
        if (_unloaded || _api is not { } api || _feature != null ||
            api.GetAllRegisteredFeatures().Any(entry => entry.feature == KillIcon.FeatureName))
            return;

        var feature = new KillIcon(api);
        try
        {
            // VIPCore initializes missing feature states for users already online.
            api.RegisterFeature(feature, FeatureType.Selectable);
            feature.Start(this);
            _feature = feature;
        }
        catch
        {
            Unregister(feature);
            throw;
        }

        Logger.LogInformation("KillIcon registered with player selection");
    }

    public override void Unload(bool hotReload)
    {
        _unloaded = true;
        if (_api != null) _api.OnCoreReady -= Register;
        _api = null;
        var feature = _feature;
        _feature = null;
        if (feature != null) Unregister(feature);
    }

    private void Unregister(KillIcon feature)
    {
        try
        {
            feature.Stop(this);
        }
        finally
        {
            feature.Api.UnRegisterFeature(feature);
        }
    }
}

public class KillIcon : VipFeatureBase
{
    internal const string FeatureName = "KillIcon";
    public override string Feature => FeatureName;
    private const string Cookie = "4ill_kill_icon";
    private bool _stopped;
    private readonly Dictionary<string, string[]> _choicesByGroup = new(StringComparer.Ordinal);
    private IVipConfigReloadApi? _reloadApi;
    private bool _reloadPending;

    // Real weapon names accepted by CS2's player_death death notice renderer.
    public static readonly Dictionary<string, string> Icons = new()
    {
        ["knife"] = "Нож", ["taser"] = "Zeus", ["hegrenade"] = "Граната HE",
        ["inferno"] = "Огонь", ["awp"] = "AWP", ["ak47"] = "AK-47",
        ["m4a1"] = "M4A4", ["m4a1_silencer"] = "M4A1-S", ["deagle"] = "Desert Eagle",
        ["ssg08"] = "SSG 08", ["p90"] = "P90", ["negev"] = "Negev"
    };

    public KillIcon(IVipCoreApi api) : base(api)
    {
        api.OnPlayerSpawn -= OnPlayerSpawn;
        api.PlayerLoaded -= OnPlayerLoaded;
        api.PlayerRemoved -= OnPlayerRemoved;
    }

    internal void Start(BasePlugin plugin)
    {
        if (Api is IVipConfigReloadApi reloadApi)
        {
            _reloadApi = reloadApi;
            reloadApi.ConfigReloaded += _choicesByGroup.Clear;
            plugin.AddCommandListener("css_vip_reload", BeforeReload, HookMode.Pre);
        }

        plugin.RegisterEventHandler<EventPlayerDeath>(OnDeath, HookMode.Pre);
    }

    private HookResult BeforeReload(CCSPlayerController? player, CommandInfo info)
    {
        if (_stopped || _reloadPending) return HookResult.Continue;

        // Core can replace vip.json before a later step fails and skips ConfigReloaded.
        _choicesByGroup.Clear();
        _reloadPending = true;
        Server.NextWorldUpdate(() =>
        {
            if (_stopped) return;
            _choicesByGroup.Clear();
            _reloadPending = false;
        });
        return HookResult.Continue;
    }

    internal void Stop(BasePlugin plugin)
    {
        _stopped = true;
        if (_reloadApi != null)
        {
            _reloadApi.ConfigReloaded -= _choicesByGroup.Clear;
            _reloadApi = null;
            plugin.RemoveCommandListener("css_vip_reload", BeforeReload, HookMode.Pre);
        }
        _choicesByGroup.Clear();
        plugin.DeregisterEventHandler<EventPlayerDeath>(OnDeath, HookMode.Pre);
    }

    private bool Allowed(CCSPlayerController player) => player.IsValid && !player.IsBot
        && IsClientVip(player) && PlayerHasFeature(player)
        && GetPlayerFeatureState(player) == FeatureState.Enabled;

    private List<string>? ReadChoices(CCSPlayerController player)
    {
        try
        {
            return GetFeatureValue<List<string>>(player);
        }
        catch (JsonException)
        {
            // VIPCore reports the invalid value. Keep the standard weapon icon.
            return null;
        }
    }

    private string[] Choices(CCSPlayerController player)
    {
        var group = _reloadApi != null && !_reloadPending ? GetClientVipGroup(player) : null;
        if (group != null && _choicesByGroup.TryGetValue(group, out var cached))
            return cached;

        var choices = ReadChoices(player);
        if (choices == null) return [];

        var allowed = new List<string>(Math.Min(choices.Count, 12));
        foreach (var icon in choices)
            if (icon != null && Icons.ContainsKey(icon) && !allowed.Contains(icon))
                allowed.Add(icon);

        var result = allowed.ToArray();
        if (group != null) _choicesByGroup.Add(group, result);
        return result;
    }

    public override void OnSelectItem(CCSPlayerController player, FeatureState state)
    {
        if (_stopped || !Allowed(player)) return;
        var menu = CreateMenu("Иконка убийства");
        var current = GetPlayerCookie<string>(player.SteamID, Cookie) ?? "";
        menu.AddMenuOption((current.Length == 0 ? "✓ " : "") + "Стандартная (по оружию)",
            (controller, _) => Select(controller, ""));
        foreach (var icon in Choices(player))
            menu.AddMenuOption((current == icon ? "✓ " : "") + Icons[icon],
                (controller, _) => Select(controller, icon));
        menu.Open(player);
    }

    private void Select(CCSPlayerController player, string icon)
    {
        if (_stopped || !Allowed(player) ||
            (icon.Length > 0 && (!Icons.ContainsKey(icon) || Array.IndexOf(Choices(player), icon) < 0))) return;
        SetPlayerCookie(player.SteamID, Cookie, icon);
        PrintToChat(player, "Иконка убийства: " + (icon.Length == 0 ? "стандартная" : Icons[icon]));
    }

    private HookResult OnDeath(EventPlayerDeath ev, GameEventInfo info)
    {
        if (_stopped) return HookResult.Continue;
        var attacker = ev.Attacker;
        if (attacker == null || !Allowed(attacker)) return HookResult.Continue;

        var icon = GetPlayerCookie<string>(attacker.SteamID, Cookie);
        if (string.IsNullOrEmpty(icon) || !Icons.ContainsKey(icon)) return HookResult.Continue;

        var victim = ev.Userid;
        if (victim is not { IsValid: true } || attacker.Slot == victim.Slot) return HookResult.Continue;

        if (Array.IndexOf(Choices(attacker), icon) >= 0)
            ev.Weapon = icon;
        return HookResult.Continue;
    }
}
