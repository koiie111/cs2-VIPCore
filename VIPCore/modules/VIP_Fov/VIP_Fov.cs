using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using System.Text.Json;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

namespace VIP_Fov;

public class VipFov : BasePlugin
{
    public override string ModuleAuthor => "thesamefabius";
    public override string ModuleName => "[VIP] Fov";
    public override string ModuleVersion => "v1.0.2";

    private Fov? _fov;
    private readonly PluginCapability<IVipCoreApi> _capability = new("vipcore:core");

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        if (_fov != null) return;

        IVipCoreApi? api;
        try
        {
            api = _capability.Get();
        }
        catch (KeyNotFoundException)
        {
            // CounterStrikeSharp 1.0.376 throws if no provider has registered the capability.
            return;
        }

        if (api == null || api.GetAllRegisteredFeatures().Any(entry => entry.feature == Fov.FeatureName)) return;

        var fov = new Fov(api);
        try
        {
            api.RegisterFeature(fov, FeatureType.Selectable);
            RegisterListener<Listeners.OnClientDisconnect>(fov.ClearSlot);
            AddCommandListener("css_vip_reload", fov.OnReloadConfig, HookMode.Post);
            _fov = fov;
        }
        catch
        {
            RemoveListener<Listeners.OnClientDisconnect>(fov.ClearSlot);
            fov.Unregister();
            throw;
        }
    }

    public override void Unload(bool hotReload)
    {
        if (_fov is not { } fov) return;

        _fov = null;
        RemoveCommandListener("css_vip_reload", fov.OnReloadConfig, HookMode.Post);
        RemoveListener<Listeners.OnClientDisconnect>(fov.ClearSlot);
        fov.Unregister();
    }
}

public class Fov : VipFeatureBase
{
    internal const string FeatureName = "Fov";
    private const string CookieKey = "player_fov";
    private const uint DefaultFov = 90;

    private struct SlotSettings
    {
        public bool Initialized;
        public uint Selected;
        public uint? Saved;
        public bool? AllowedOption;
    }

    private readonly SlotSettings[] _settings = new SlotSettings[67];
    private readonly IVipCoreApi _registrationApi;
    private bool _unloaded;

    public override string Feature => FeatureName;

    public Fov(IVipCoreApi api) : base(api)
    {
        _registrationApi = api;
    }

    internal void Unregister()
    {
        _unloaded = true;
        _registrationApi.OnPlayerSpawn -= OnPlayerSpawn;
        _registrationApi.PlayerLoaded -= OnPlayerLoaded;
        _registrationApi.PlayerRemoved -= OnPlayerRemoved;
        _registrationApi.UnRegisterFeature(this);
    }

    internal void ClearSlot(int slot) => _settings[slot] = default;

    internal HookResult OnReloadConfig(CCSPlayerController? player, CommandInfo command)
    {
        if (player != null && !AdminManager.PlayerHasPermissions(player, "@css/root"))
            return HookResult.Continue;
        foreach (ref var settings in _settings.AsSpan())
            settings.AllowedOption = null;
        return HookResult.Continue;
    }

    public override void OnPlayerLoaded(CCSPlayerController player, string group) =>
        _settings[player.Slot] = ReadSettings(player);

    public override void OnPlayerRemoved(CCSPlayerController player, string group)
    {
        ref var settings = ref _settings[player.Slot];
        if (settings.Initialized && settings.Selected != DefaultFov)
            Apply(player, DefaultFov);
        settings = default;
    }

    public override void OnSelectItem(CCSPlayerController player, FeatureState state)
    {
        if (_unloaded) return;

        var selected = GetSettings(player, player.Slot).Selected;
        var options = ReadOptions(player);
        var menu = CreateMenu(GetTranslatedText(Feature));
        menu.AddMenuOption(GetTranslatedText("fov.Disable"), (controller, _) => SelectFov(controller, DefaultFov),
            selected == DefaultFov);

        foreach (var option in options)
        {
            var value = unchecked((uint)option);
            menu.AddMenuOption(option.ToString(), (controller, _) => SelectFov(controller, value, option),
                selected == value);
        }

        menu.Open(player);
    }

    public override void OnPlayerSpawn(CCSPlayerController player)
    {
        ref var settings = ref GetSettings(player, player.Slot);
        if ((settings.Selected == DefaultFov && settings.Saved == DefaultFov) || !IsClientVip(player))
        {
            Apply(player, DefaultFov);
            return;
        }

        if (settings.Selected != DefaultFov && !PlayerHasFeature(player))
            settings.Selected = DefaultFov;
        if (settings.Selected != DefaultFov)
        {
            settings.AllowedOption ??= ReadOptions(player).Contains(unchecked((int)settings.Selected));
            if (settings.AllowedOption == false)
            {
                // Keep the preference for a group which offers this value.
                Apply(player, DefaultFov);
                return;
            }
        }

        SaveAndApply(player, ref settings);
    }

    private ref SlotSettings GetSettings(CCSPlayerController player, int slot)
    {
        ref var settings = ref _settings[slot];
        if (!settings.Initialized)
            settings = ReadSettings(player);

        return ref settings;
    }

    private SlotSettings ReadSettings(CCSPlayerController player)
    {
        var saved = unchecked((uint)GetPlayerCookie<int>(CookieOwner(player), CookieKey));
        return new SlotSettings
        {
            Initialized = true,
            Selected = saved == 0 ? DefaultFov : saved,
            // The API returns zero both for a missing cookie and a stored zero.
            Saved = saved == 0 ? null : saved
        };
    }

    private void SelectFov(CCSPlayerController player, uint value, int? menuOption = null)
    {
        if (_unloaded || !IsClientVip(player) || !PlayerHasFeature(player)) return;
        if (menuOption is int choice && !ReadOptions(player).Contains(choice)) return;

        ref var settings = ref GetSettings(player, player.Slot);
        settings.Selected = value;
        settings.AllowedOption = true;
        PrintToChat(player, menuOption is int option
            ? GetTranslatedText("fov.On", option)
            : GetTranslatedText("fov.Off"));
        SaveAndApply(player, ref settings);
    }

    private void SaveAndApply(CCSPlayerController player, ref SlotSettings settings)
    {
        var value = settings.Selected;
        if (value != settings.Saved)
        {
            SetPlayerCookie(CookieOwner(player), CookieKey, value);
            settings.Saved = value;
        }

        Apply(player, value);
    }

    private static void Apply(CCSPlayerController player, uint value)
    {
        player.DesiredFOV = value;
        Utilities.SetStateChanged(player, "CBasePlayerController", "m_iDesiredFOV");
    }

    private static ulong CookieOwner(CCSPlayerController player) => player.AuthorizedSteamID?.SteamId64 ?? player.SteamID;

    private List<int> ReadOptions(CCSPlayerController player)
    {
        try { return GetFeatureValue<List<int>>(player) ?? []; }
        catch (JsonException) { return []; } // VIPCore logs malformed feature values.
    }
}
