using System.Globalization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Menu;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

namespace VIP_SmokeColor;

public class VipSmokeColor : BasePlugin
{
    public override string ModuleAuthor => "thesamefabius";
    public override string ModuleName => "[VIP] Smoke Color";
    public override string ModuleVersion => "1.1.0";

    private readonly PluginCapability<IVipCoreApi> _capability = new("vipcore:core");
    private IVipCoreApi? _api;
    private SmokeColor? _feature;
    private bool _unloaded;

    public override void Load(bool hotReload)
    {
        AddCommand("css_smokecolor", "Enter a custom smoke color selected from the VIP menu",
            (player, command) => _feature?.AcceptCustomColor(player, command));
        Server.NextWorldUpdate(Initialize);
    }

    public override void OnAllPluginsLoaded(bool hotReload) => Initialize();

    private void Initialize()
    {
        if (_unloaded || _api != null) return;

        try
        {
            _api = _capability.Get();
        }
        catch (KeyNotFoundException)
        {
            return;
        }

        if (_api == null) return;
        _api.OnCoreReady += RegisterFeature;
        RegisterFeature();
    }

    private void RegisterFeature()
    {
        if (_api == null || _feature != null || string.IsNullOrEmpty(_api.GetDatabaseConnectionString)) return;

        _feature = new SmokeColor(this, _api);
        _api.RegisterFeature(_feature, FeatureType.Selectable);
        Server.NextWorldUpdate(() => _feature?.RestorePlayers());
    }

    public override void Unload(bool hotReload)
    {
        _unloaded = true;
        if (_api == null) return;

        _api.OnCoreReady -= RegisterFeature;
        if (_feature == null) return;

        _feature.Stop();
        _api.UnRegisterFeature(_feature);
        _feature = null;
    }
}

internal sealed class SmokeColor : VipFeatureBase
{
    private const int GroupColor = -1;
    private const int Off = -2;

    private static readonly (string Name, int Color)[] Presets =
    [
        ("smoke.group", GroupColor), ("smoke.off", Off),
        ("smoke.red", 0xFF0000), ("smoke.orange", 0xFF8000), ("smoke.yellow", 0xFFFF00),
        ("smoke.green", 0x00FF00), ("smoke.cyan", 0x00FFFF), ("smoke.blue", 0x0000FF),
        ("smoke.purple", 0xA020F0), ("smoke.white", 0xFFFFFF)
    ];

    private sealed class Session(ulong steamId, uint controller)
    {
        public ulong SteamId { get; } = steamId;
        public uint Controller { get; } = controller;
        public int? Choice { get; set; }
        public bool Loaded { get; set; }
        public bool Loading { get; set; }
        public long RetryLoadAfter { get; set; }
        public long CustomUntil { get; set; }
    }

    private readonly VipSmokeColor _plugin;
    private readonly SmokeColorStore _store;
    private readonly Dictionary<int, Session> _sessions = new();
    private readonly Dictionary<ulong, Task> _writes = new();
    private bool _stopped;

    public override string Feature => "SmokeColor";

    public SmokeColor(VipSmokeColor plugin, IVipCoreApi api) : base(api)
    {
        _plugin = plugin;
        _store = new SmokeColorStore(api.GetDatabaseConnectionString);
        plugin.RegisterListener<Listeners.OnEntitySpawned>(OnEntitySpawned);
        plugin.RegisterListener<Listeners.OnClientDisconnectPost>(slot => _sessions.Remove(slot));
        plugin.RegisterListener<Listeners.OnMapEnd>(_sessions.Clear);
        plugin.RegisterListener<Listeners.OnMapStart>(_ => Server.NextWorldUpdate(RestorePlayers));
    }

    internal void RestorePlayers()
    {
        foreach (var player in Utilities.GetPlayers())
            OnPlayerSpawn(player);
    }

    internal void Stop()
    {
        _stopped = true;
        Api.OnPlayerSpawn -= OnPlayerSpawn;
        Api.PlayerLoaded -= OnPlayerLoaded;
        Api.PlayerRemoved -= OnPlayerRemoved;
        _sessions.Clear();
        _writes.Clear();
    }

    public override void OnPlayerLoaded(CCSPlayerController player, string group) => OnPlayerSpawn(player);

    public override void OnPlayerSpawn(CCSPlayerController player)
    {
        if (CanUse(player))
            GetSession(player);
    }

    public override void OnPlayerRemoved(CCSPlayerController player, string group)
    {
        if (player.IsValid)
            _sessions.Remove(player.Slot);
    }

    public override void OnSelectItem(CCSPlayerController player, FeatureState state)
    {
        if (!CanUse(player)) return;

        var session = GetSession(player);
        session.CustomUntil = 0;
        var current = session.Loading ? Text("smoke.loading") : Describe(EffectiveChoice(player, session));
        var menu = CreateMenu(Text("smoke.menu", current));
        menu.PostSelectAction = PostSelectAction.Close;
        foreach (var (name, color) in Presets)
            menu.AddMenuOption(Text(name), (controller, _) => Select(controller, session, color));

        menu.AddMenuOption(Text("smoke.custom"), (controller, _) => BeginCustomColor(controller, session));
        menu.Open(player);
    }

    private void BeginCustomColor(CCSPlayerController player, Session session)
    {
        if (!IsCurrent(player, session)) return;

        var prefix = CoreConfig.SilentChatTrigger.FirstOrDefault(value => !string.IsNullOrEmpty(value));
        if (prefix == null)
        {
            PrintToChat(player, Text("smoke.no_silent_prefix"));
            return;
        }

        session.CustomUntil = Environment.TickCount64 + 30_000;
        PrintToChat(player, Text("smoke.prompt", prefix));
    }

    internal void AcceptCustomColor(CCSPlayerController? player, CommandInfo command)
    {
        if (player == null || !CanUse(player)) return;

        if (!_sessions.TryGetValue(player.Slot, out var session) || !IsCurrent(player, session) ||
            session.CustomUntil <= Environment.TickCount64)
        {
            PrintToChat(player, Text("smoke.open_custom"));
            return;
        }

        if (command.ArgCount != 2 || !TryParseCustomColor(command.GetArg(1), out var color))
        {
            PrintToChat(player, Text("smoke.invalid"));
            return;
        }

        Select(player, session, color);
    }

    internal static bool TryParseCustomColor(string input, out int color)
    {
        color = 0;
        return input.Length == 7 && input[0] == '#' &&
               int.TryParse(input.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out color);
    }

    private bool CanUse(CCSPlayerController player) =>
        !_stopped && player is { IsValid: true, IsBot: false, IsHLTV: false, AuthorizedSteamID: not null } &&
        IsClientVip(player) && PlayerHasFeature(player) && GetPlayerFeatureState(player) != FeatureState.NoAccess;

    private bool MatchesSession(CCSPlayerController player, Session session) =>
        !_stopped && player.IsValid && player.AuthorizedSteamID?.SteamId64 == session.SteamId &&
        player.EntityHandle.Raw == session.Controller && _sessions.GetValueOrDefault(player.Slot) == session;

    private bool IsCurrent(CCSPlayerController player, Session session) =>
        MatchesSession(player, session) && CanUse(player);

    private Session GetSession(CCSPlayerController player)
    {
        if (!_sessions.TryGetValue(player.Slot, out var session) || !MatchesSession(player, session))
        {
            session = new Session(player.AuthorizedSteamID!.SteamId64, player.EntityHandle.Raw);
            _sessions[player.Slot] = session;
        }

        if (!session.Loaded && !session.Loading && Environment.TickCount64 >= session.RetryLoadAfter)
        {
            session.Loading = true;
            _ = LoadAsync(player, session, _writes.GetValueOrDefault(session.SteamId));
        }

        return session;
    }

    private async Task LoadAsync(CCSPlayerController player, Session session, Task? pendingWrite)
    {
        int? choice = null;
        var loaded = false;
        try
        {
            if (pendingWrite != null)
                await pendingWrite.ConfigureAwait(false);

            choice = await _store.LoadAsync(session.SteamId).ConfigureAwait(false);
            loaded = true;
        }
        catch (Exception ex)
        {
            _plugin.Logger.LogWarning("Smoke color lookup failed ({ErrorType}).", ex.GetType().Name);
        }

        await Server.NextWorldUpdateAsync(() =>
        {
            if (!MatchesSession(player, session)) return;

            session.Loading = false;
            session.Loaded = loaded;
            session.Choice = choice;
            session.RetryLoadAfter = Environment.TickCount64 + 5_000;
        });
    }

    private void Select(CCSPlayerController player, Session session, int choice)
    {
        if (!IsCurrent(player, session)) return;
        if (session.Loading || _writes.ContainsKey(session.SteamId))
        {
            PrintToChat(player, Text("smoke.wait"));
            return;
        }

        var write = WriteAsync(session.SteamId, choice);
        _writes.Add(session.SteamId, write);
        _ = CompleteWriteAsync(player, session, choice, write);
    }

    private async Task<bool> WriteAsync(ulong steamId, int choice)
    {
        try
        {
            await _store.SaveAsync(steamId, choice).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            _plugin.Logger.LogWarning("Smoke color save failed ({ErrorType}).", ex.GetType().Name);
            return false;
        }
    }

    private async Task CompleteWriteAsync(CCSPlayerController player, Session session, int choice, Task<bool> write)
    {
        var saved = await write.ConfigureAwait(false);
        await Server.NextWorldUpdateAsync(() =>
        {
            _writes.Remove(session.SteamId);
            if (!MatchesSession(player, session)) return;

            if (saved)
            {
                session.Choice = choice;
                session.Loaded = true;
                session.CustomUntil = 0;
            }

            if (CanUse(player))
                PrintToChat(player, saved ? Text("smoke.saved", Describe(choice)) : Text("smoke.failed"));
        });
    }

    private int EffectiveChoice(CCSPlayerController player, Session? session) =>
        session?.Choice ?? (GetPlayerFeatureState(player) == FeatureState.Disabled ? Off : GroupColor);

    private string Describe(int choice)
    {
        foreach (var preset in Presets)
            if (preset.Color == choice)
                return Text(preset.Name);

        return $"#{choice:X6}";
    }

    private string Text(string name, params object[] args) => _plugin.Localizer[name, args];

    private void OnEntitySpawned(CEntityInstance entity)
    {
        if (entity.DesignerName != "smokegrenade_projectile") return;

        var handle = new CHandle<CSmokeGrenadeProjectile>(entity.EntityHandle.Raw);
        Server.NextFrame(() =>
        {
            if (_stopped || handle.Value is not { IsValid: true } grenade ||
                grenade.Thrower.Value is not { IsValid: true } thrower ||
                thrower.Controller.Value is not { IsValid: true } controller) return;

            var player = new CCSPlayerController(controller.Handle);
            if (!CanUse(player)) return;

            _sessions.TryGetValue(player.Slot, out var session);
            if (session != null && !MatchesSession(player, session))
                session = null;

            var choice = EffectiveChoice(player, session);
            if (choice == Off) return;

            if (choice == GroupColor)
            {
                ApplyGroupColor(player, grenade);
                return;
            }

            grenade.SmokeColor.X = (choice >> 16) & 255;
            grenade.SmokeColor.Y = (choice >> 8) & 255;
            grenade.SmokeColor.Z = choice & 255;
        });
    }

    private void ApplyGroupColor(CCSPlayerController player, CSmokeGrenadeProjectile grenade)
    {
        int[]? rgb;
        try
        {
            rgb = GetFeatureValue<int[]>(player);
        }
        catch (System.Text.Json.JsonException)
        {
            return;
        }

        if (rgb is not { Length: >= 3 } ||
            rgb[0] is < -1 or > 255 || rgb[1] is < -1 or > 255 || rgb[2] is < -1 or > 255) return;

        grenade.SmokeColor.X = ResolveChannel(rgb[0]);
        grenade.SmokeColor.Y = ResolveChannel(rgb[1]);
        grenade.SmokeColor.Z = ResolveChannel(rgb[2]);
    }

    private static float ResolveChannel(int value) => value == -1 ? Random.Shared.NextSingle() * 255f : value;
}
