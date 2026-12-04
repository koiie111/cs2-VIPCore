using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using CS2_SimpleAdminApi;
using Microsoft.Extensions.Logging;
using VipCoreApi;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;
using static VipCoreApi.IVipCoreApi;

namespace VIP_Tag;

public class VIPTag : BasePlugin
{
    public override string ModuleAuthor => "Toil";
    public override string ModuleName => "[VIP] Tag";
    public override string ModuleVersion => "1.3.1-4ill";

    private IVipCoreApi? _api;
    private Tag? _tag;
    private TagColor? _color;
    private TagColor? _messageColor;
    private Timer? _providerRetry;
    private bool _stopped;

    private PluginCapability<IVipCoreApi> PluginCapability { get; } = new("vipcore:core");

    public override void Load(bool hotReload) => Server.NextWorldUpdate(Initialize);

    public override void OnAllPluginsLoaded(bool hotReload) => Initialize();

    private void Initialize()
    {
        if (_stopped || _api != null) return;
        try
        {
            _api = PluginCapability.Get();
        }
        catch (KeyNotFoundException)
        {
            // CounterStrikeSharp 1.0.376 throws until a provider is registered.
        }

        if (_api == null)
        {
            _providerRetry ??= AddTimer(5f, Initialize, CounterStrikeSharp.API.Modules.Timers.TimerFlags.REPEAT);
            return;
        }

        StopProviderRetry();
        _api.OnCoreReady += RegisterFeatures;
        RegisterFeatures();
    }

    private void RegisterFeatures()
    {
        if (_stopped || _api == null || _tag != null) return;
        _tag = new Tag(this, _api);
        _color = new TagColor(_api) { Configuration = _tag.Configuration };
        _messageColor = new TagColor(_api, "TagMessageColor", "4ill_tag_message_color", "Цвет сообщений в чате")
        {
            Configuration = _tag.Configuration
        };
        _api.RegisterFeature(_tag, FeatureType.Toggle);
        _api.RegisterFeature(_color, FeatureType.Selectable);
        _api.RegisterFeature(_messageColor, FeatureType.Selectable);
        Server.NextWorldUpdate(RefreshOnlineFeatureStates);
    }

    private void RefreshOnlineFeatureStates()
    {
        if (_stopped || _api is not { } api) return;

        foreach (var player in Utilities.GetPlayers())
        {
            if (player is not { IsValid: true, IsBot: false, IsHLTV: false } || !api.IsClientVip(player))
                continue;

            if (NeedsState("Tag") || NeedsState("TagColor") || NeedsState("TagMessageColor"))
                Server.ExecuteCommand($"css_reload_vip_player {player.SteamID}");

            bool NeedsState(string feature) => api.PlayerHasFeature(player, feature) &&
                api.GetPlayerFeatureState(player, feature) == FeatureState.NoAccess;
        }
    }

    private void StopProviderRetry()
    {
        if (_providerRetry is not { } timer) return;
        timer.Kill();
        Timers.Remove(timer);
        _providerRetry = null;
    }

    public override void Unload(bool hotReload)
    {
        _stopped = true;
        StopProviderRetry();
        if (_api == null) return;
        _api.OnCoreReady -= RegisterFeatures;
        if (_tag != null)
        {
            _tag.Configuration.Dispose();
            RemoveFeature(_tag);
        }
        if (_messageColor != null) RemoveFeature(_messageColor);
        if (_color != null) RemoveFeature(_color);
    }

    private void RemoveFeature(VipFeatureBase feature)
    {
        if (feature is Tag)
            _api!.OnPlayerSpawn -= feature.OnPlayerSpawn;
        _api!.UnRegisterFeature(feature);
    }
}

/// <summary>
/// The "Tag" feature value from vip.json, per VIP group. Everything (scoreboard text, chat tag,
/// and all colours) lives here. The feature is a toggle in the !vip menu.
///
/// vip.json:
///   "Tag": {
///     "ScoreboardTag": "ADMIN",     // plain text shown on the scoreboard (clan tag)
///     "ChatTag":       "[ADMIN]",   // prefix shown before the name in chat
///     "ColorTag":      "red",       // colour of the chat tag prefix
///     "NameColor":     "red",       // colour of the player name in chat
///     "MessageColor":  "grey"       // colour of the message body in chat
///   }
/// </summary>
public class TagValue
{
    [JsonPropertyName("ScoreboardTag")] public string ScoreboardTag { get; set; } = "";
    [JsonPropertyName("ChatTag")] public string ChatTag { get; set; } = "";
    [JsonPropertyName("ColorTag")] public string ColorTag { get; set; } = "";
    [JsonPropertyName("NameColor")] public string NameColor { get; set; } = "";
    [JsonPropertyName("MessageColor")] public string MessageColor { get; set; } = "";
}

public class Tag : VipFeatureBase
{
    public override string Feature => "Tag";

    private readonly VIPTag _plugin;
    private readonly IVipCoreApi _core;
    internal TagConfiguration Configuration { get; }

    // Gag/silence sources, auto-detected at load. Any, all, or none may be present.
    private Func<CCSPlayerController, bool>? _simpleAdmin;
    private AdminPlusGagReader? _adminPlus;
    private IksAdminGagReader? _iksAdmin;

    public Tag(VIPTag vipTag, IVipCoreApi api) : base(api)
    {
        _plugin = vipTag;
        _core = api;
        api.PlayerLoaded -= OnPlayerLoaded;
        api.PlayerRemoved -= OnPlayerRemoved;
        Configuration = new TagConfiguration(api);

        // Standalone chat tag (no ChatManager): own the chat hook and render the coloured line.
        vipTag.AddCommandListener("say", OnSay, HookMode.Pre);
        vipTag.AddCommandListener("say_team", OnSayTeam, HookMode.Pre);

        DetectGagBackends();
    }

    /// <summary>
    /// Auto-detects which admin plugin(s) provide gag/silence and wires to them:
    ///   - CS2-SimpleAdmin via its public API (capability "simpleadmin:api"),
    ///   - Iks_Admin via its capability "iksadmin:core" (reflection, no DLL dependency),
    ///   - CS2-AdminPlus via its communication_data.json file.
    /// If none is present, logs a warning: VIP_Tag re-renders chat itself, so without a gag source
    /// a gagged player could still talk through the tag.
    /// </summary>
    private void DetectGagBackends()
    {
        try { _simpleAdmin = GetSimpleAdminCheck(); }
        catch { _simpleAdmin = null; }

        _iksAdmin = IksAdminGagReader.TryCreate();

        // AdminPlus has no API - detect it by its data file under the game root.
        var adminPlusPath = Path.Combine(GameRoot(_plugin.ModuleDirectory),
            "addons", "counterstrikesharp", "plugins", "AdminPlus", "communication_data.json");
        var reader = new AdminPlusGagReader(adminPlusPath);
        _adminPlus = reader.FileExists ? reader : null;

        var found = new List<string>();
        if (_simpleAdmin != null) found.Add("CS2-SimpleAdmin");
        if (_iksAdmin != null) found.Add("Iks_Admin");
        if (_adminPlus != null) found.Add("CS2-AdminPlus");

        if (found.Count > 0)
            _plugin.Logger.LogInformation("[VIP_Tag] Gag/silence source(s): {Sources}.", string.Join(", ", found));
        else
            _plugin.Logger.LogWarning("[VIP_Tag] No admin plugin found (CS2-SimpleAdmin / Iks_Admin / CS2-AdminPlus). " +
                                      "Gag and silence will NOT be enforced for the chat tag - a gagged player could still talk through it.");
    }

    /// <summary>True only when the player is VIP, has the feature, and it is toggled Enabled.</summary>
    private bool IsTagEnabled(CCSPlayerController player)
        => PlayerHasFeature(player) && GetPlayerFeatureState(player) == FeatureState.Enabled;

    /// <summary>True when the player is currently gagged or silenced by the detected admin plugin.</summary>
    private bool IsChatBlocked(CCSPlayerController player)
    {
        if (_simpleAdmin != null)
        {
            try
            {
                if (_simpleAdmin(player)) return true;
            }
            catch { /* ignore and fall through */ }
        }

        if (_iksAdmin != null && _iksAdmin.IsGaggedOrSilenced(player))
            return true;

        if (_adminPlus != null && _adminPlus.IsGagged(player.SteamID))
            return true;

        return false;
    }

    // Keep references to the optional assembly out of the caller's JIT compilation.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Func<CCSPlayerController, bool>? GetSimpleAdminCheck()
    {
        var api = ICS2_SimpleAdminApi.PluginCapability.Get();
        if (api == null) return null;

        return player =>
        {
            var status = api.GetPlayerMuteStatus(player);
            var now = DateTime.UtcNow;
            return HasActivePenalty(status, PenaltyType.Gag, now) ||
                HasActivePenalty(status, PenaltyType.Silence, now);
        };
    }

    private static bool HasActivePenalty(
        Dictionary<PenaltyType, List<(DateTime EndDateTime, int Duration, bool Passed)>> status,
        PenaltyType type, DateTime now)
    {
        if (!status.TryGetValue(type, out var list)) return false;
        foreach (var penalty in list)
            if (!penalty.Passed && (penalty.Duration == 0 || penalty.EndDateTime > now))
                return true;
        return false;
    }

    // --- Toggle from the !vip menu ------------------------------------------------------------

    public override void OnSelectItem(CCSPlayerController player, FeatureState state)
    {
        // Re-apply the scoreboard tag immediately so the change shows without waiting for a respawn.
        ApplyScoreboard(player);
    }

    // --- Chat rendering (standalone, coloured) ------------------------------------------------

    private HookResult OnSay(CCSPlayerController? player, CommandInfo info) => HandleChat(player, info, false);
    private HookResult OnSayTeam(CCSPlayerController? player, CommandInfo info) => HandleChat(player, info, true);

    private HookResult HandleChat(CCSPlayerController? player, CommandInfo info, bool teamOnly)
    {
        if (player is not { IsValid: true } || player.IsBot || player.IsHLTV)
            return HookResult.Continue;

        var message = info.GetArg(1);
        if (string.IsNullOrWhiteSpace(message))
            return HookResult.Continue;

        // Let chat command triggers pass through untouched. Use the triggers CounterStrikeSharp is
        // configured with (core.json: PublicChatTrigger / SilentChatTrigger) instead of hardcoding.
        if (IsChatTrigger(message))
            return HookResult.Continue;

        if (!IsTagEnabled(player))
            return HookResult.Continue;

        // A gagged / silenced player sends nothing - swallow it so the tag can't bypass the mute.
        if (IsChatBlocked(player))
            return HookResult.Handled;

        var group = Configuration.GetGroup(player);
        var tag = group?.GetTag(player);
        if (tag == null || string.IsNullOrEmpty(tag.Value.ChatTag))
            return HookResult.Continue;

        var team = player.Team;
        var selected = ReadColor(player, group!, "TagColor", "4ill_tag_color");
        var selectedMessage = ReadColor(player, group!, "TagMessageColor", "4ill_tag_message_color");
        var tagColor = (selected ?? tag.TagColor).ForTeam(team);
        var nameColor = (selected ?? tag.NameColor).ForTeam(team);
        var msgColor = (selectedMessage ?? tag.MessageColor).ForTeam(team);
        var line = $" {tagColor}{tag.Value.ChatTag} {nameColor}{player.PlayerName}{ChatColors.Default}: {msgColor}{message}";

        if (teamOnly)
        {
            var maxPlayers = Server.MaxPlayers;
            for (var slot = 0; slot < maxPlayers; slot++)
            {
                if (Utilities.GetPlayerFromSlot(slot) is not
                    { IsValid: true, Connected: PlayerConnectedState.Connected, IsBot: false } receiver)
                    continue;

                if (receiver.Handle == player.Handle || receiver.Team == team)
                    receiver.PrintToChat(line);
            }
        }
        else
        {
            Server.PrintToChatAll(line);
        }

        // We rendered the line ourselves, so swallow the default one.
        return HookResult.Handled;
    }

    private TagConfiguration.ChatColor? ReadColor(CCSPlayerController player, TagConfiguration.Group group,
        string feature, string cookie)
    {
        if (!_core.PlayerHasFeature(player, feature)) return null;
        var selected = GetPlayerCookie<string>(player.SteamID, cookie);
        if (selected == null) return null;
        var palette = group.GetPalette(player, feature);
        return palette != null && palette.Colors.TryGetValue(selected, out var color) ? color : null;
    }

    // --- Scoreboard tag -----------------------------------------------------------------------

    private void ApplyScoreboard(CCSPlayerController player)
    {
        if (player is not { IsValid: true } || player.IsBot || player.IsHLTV) return;

        var tag = IsTagEnabled(player) ? Configuration.GetGroup(player)?.GetTag(player) : null;
        var clan = tag?.Value.ScoreboardTag ?? string.Empty;
        if (string.Equals(player.Clan, clan, StringComparison.Ordinal)) return;

        player.Clan = clan;
        Utilities.SetStateChanged(player, "CCSPlayerController", "m_szClan");
    }

    public override void OnPlayerSpawn(CCSPlayerController player)
    {
        ApplyScoreboard(player);
    }

    /// <summary>
    /// True when the message starts with a chat command trigger, read from CounterStrikeSharp's
    /// own core.json (PublicChatTrigger / SilentChatTrigger).
    /// </summary>
    private static bool IsChatTrigger(string message)
    {
        var trimmed = message.AsSpan().TrimStart();
        if (trimmed.Length == 0) return false;

        foreach (var trigger in CoreConfig.PublicChatTrigger)
            if (!string.IsNullOrEmpty(trigger) && trimmed.StartsWith(trigger.AsSpan(), StringComparison.Ordinal))
                return true;

        foreach (var trigger in CoreConfig.SilentChatTrigger)
            if (!string.IsNullOrEmpty(trigger) && trimmed.StartsWith(trigger.AsSpan(), StringComparison.Ordinal))
                return true;

        return false;
    }

    /// <summary>The CS2 game root (the folder that contains "addons"), derived from a module dir.</summary>
    private static string GameRoot(string moduleDirectory)
    {
        var dir = new DirectoryInfo(moduleDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "addons")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return moduleDirectory;
    }
}


/// <summary>Optional premium palette; the separate Tag toggle remains available.</summary>
public class TagColor : VipFeatureBase
{
    private readonly string _cookieKey;
    private readonly string _title;
    internal TagConfiguration? Configuration { get; init; }
    public override string Feature { get; }

    public TagColor(IVipCoreApi api, string feature = "TagColor",
        string cookieKey = "4ill_tag_color", string title = "Цвет тега и ника в чате") : base(api)
    {
        Feature = feature;
        _cookieKey = cookieKey;
        _title = title;
        api.OnPlayerSpawn -= OnPlayerSpawn;
        api.PlayerLoaded -= OnPlayerLoaded;
        api.PlayerRemoved -= OnPlayerRemoved;
    }

    private List<string>? GetColors(CCSPlayerController player) => Configuration == null
        ? GetFeatureValue<List<string>>(player)
        : Configuration.GetGroup(player)?.GetPalette(player, Feature)?.Names;

    public override void OnSelectItem(CCSPlayerController player, FeatureState state)
    {
        if (!PlayerHasFeature(player)) return;
        var colors = GetColors(player);
        if (colors == null) return;
        var menu = CreateMenu(_title);
        menu.AddMenuOption("По умолчанию", (controller, _) =>
        {
            if (PlayerHasFeature(controller))
                SetPlayerCookie(controller.SteamID, _cookieKey, "");
        });
        foreach (var color in colors.Distinct())
        {
            menu.AddMenuOption(ColorLabel(color) ?? string.Empty, (controller, _) =>
            {
                if (PlayerHasFeature(controller) && GetColors(controller)?.Contains(color) == true)
                    SetPlayerCookie(controller.SteamID, _cookieKey, color);
            });
        }
        menu.Open(player);
    }

    private static string ColorLabel(string color) => color switch
    {
        "default" => "Белый", "darkred" => "Тёмно-красный", "green" => "Зелёный",
        "lightyellow" => "Светло-жёлтый", "lightblue" => "Голубой", "olive" => "Оливковый",
        "lime" => "Лаймовый", "red" => "Красный", "lightpurple" => "Светло-фиолетовый",
        "purple" => "Фиолетовый", "grey" => "Серый", "yellow" => "Жёлтый",
        "gold" => "Золотой", "silver" => "Серебряный", "blue" => "Синий",
        "darkblue" => "Тёмно-синий", "bluegrey" => "Серо-голубой", "magenta" => "Малиновый",
        "lightred" => "Светло-красный", "orange" => "Оранжевый", "teamcolor" => "Цвет команды",
        _ => color
    };
}
