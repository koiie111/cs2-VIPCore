using System.Globalization;
using System.Reflection;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Entities;
using CounterStrikeSharp.API.Modules.Menu;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace VIP_SmokeColor;

public class VipSmokeColor : BasePlugin
{
    public override string ModuleAuthor => "thesamefabius";
    public override string ModuleName => "[VIP] Smoke Color";
    public override string ModuleVersion => "1.1.0";

    private readonly PluginCapability<IVipCoreApi> _capability = new("vipcore:core");
    private SmokeColor? _feature;
    private Timer? _providerRetry;
    private bool _stopped;

    public override void Load(bool hotReload)
    {
        AddCommand("css_smokecolor", "Enter a custom smoke color selected from the VIP menu",
            (player, command) => _feature?.AcceptCustomColor(player, command));
        Server.NextWorldUpdate(Initialize);
    }

    public override void OnAllPluginsLoaded(bool hotReload) => Initialize();

    private void Initialize()
    {
        if (_stopped || _feature is not null) return;

        IVipCoreApi? api = null;
        try
        {
            api = _capability.Get();
        }
        catch (KeyNotFoundException)
        {
            // CounterStrikeSharp 1.0.376 throws when a capability has no provider.
        }

        if (api is null || string.IsNullOrEmpty(api.GetDatabaseConnectionString))
        {
            _providerRetry ??= AddTimer(5f, Initialize, TimerFlags.REPEAT);
            return;
        }

        StopProviderRetry();
        if (api.GetAllRegisteredFeatures().Any(entry => entry.feature == SmokeColor.FeatureName))
        {
            Logger.LogWarning("Skipping SmokeColor registration because VIPCore already lists the feature");
            return;
        }

        var feature = new SmokeColor(this, api);
        try
        {
            api.RegisterFeature(feature, FeatureType.Selectable);
            feature.Start();
            _feature = feature;
            Server.NextWorldUpdate(feature.RestorePlayers);
        }
        catch
        {
            feature.Stop();
            api.UnRegisterFeature(feature);
            throw;
        }
    }

    private void StopProviderRetry()
    {
        if (_providerRetry is null) return;
        _providerRetry.Kill();
        Timers.Remove(_providerRetry);
        _providerRetry = null;
    }

    public override void Unload(bool hotReload)
    {
        _stopped = true;
        StopProviderRetry();
        if (_feature is not { } feature) return;

        _feature = null;
        feature.Stop();
        feature.Api.UnRegisterFeature(feature);
    }
}

internal sealed partial class SmokeColor : VipFeatureBase
{
    internal const string FeatureName = "SmokeColor";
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

    private EventInfo? _configReloaded;
    private Dictionary<string, (int Red, int Green, int Blue)?>? _groupColors;

    public override string Feature => FeatureName;

    public SmokeColor(VipSmokeColor plugin, IVipCoreApi api) : base(api)
    {
        _plugin = plugin;
        _store = new SmokeColorStore(api.GetDatabaseConnectionString);
    }

    internal void Start()
    {
        _plugin.RegisterListener<Listeners.OnEntitySpawned>(OnEntitySpawned);
        _plugin.RegisterListener<Listeners.OnClientDisconnectPost>(OnDisconnect);
        _plugin.RegisterListener<Listeners.OnMapEnd>(OnMapEnd);
        _plugin.RegisterListener<Listeners.OnMapStart>(OnMapStart);

        // The bundled VIP API reference predates IVipConfigReloadApi.
        var reload = Api.GetType().GetEvent("ConfigReloaded");
        if (reload?.EventHandlerType != typeof(Action)) return;

        reload.AddEventHandler(Api, ClearGroupColors);
        _configReloaded = reload;
        _groupColors = new(StringComparer.Ordinal);
    }

    private void OnDisconnect(int slot) => _sessions.Remove(slot);
    private void OnMapEnd() => _sessions.Clear();
    private void OnMapStart(string _) => Server.NextWorldUpdate(RestorePlayers);

    internal void RestorePlayers()
    {
        if (_stopped) return;

        foreach (var player in Utilities.GetPlayers())
            OnPlayerSpawn(player);
    }

    internal void Stop()
    {
        _stopped = true;
        Api.OnPlayerSpawn -= OnPlayerSpawn;
        Api.PlayerLoaded -= OnPlayerLoaded;
        Api.PlayerRemoved -= OnPlayerRemoved;
        _configReloaded?.RemoveEventHandler(Api, ClearGroupColors);
        _plugin.RemoveListener<Listeners.OnEntitySpawned>(OnEntitySpawned);
        _plugin.RemoveListener<Listeners.OnClientDisconnectPost>(OnDisconnect);
        _plugin.RemoveListener<Listeners.OnMapEnd>(OnMapEnd);
        _plugin.RemoveListener<Listeners.OnMapStart>(OnMapStart);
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
        state = AccessibleState(player);
        if (state == FeatureState.NoAccess) return;

        var session = GetSession(player);
        session.CustomUntil = 0;
        var current = session.Loading ? Text("smoke.loading") : Describe(EffectiveChoice(state, session));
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

    private bool CanUse(CCSPlayerController player) => AccessibleState(player) != FeatureState.NoAccess;

    private FeatureState AccessibleState(CCSPlayerController player) =>
        !_stopped && player is { IsValid: true, IsBot: false, IsHLTV: false, AuthorizedSteamID: not null } &&
        IsClientVip(player) && PlayerHasFeature(player)
            ? GetPlayerFeatureState(player)
            : FeatureState.NoAccess;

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

    private static int EffectiveChoice(FeatureState state, Session? session) =>
        session?.Choice ?? (state == FeatureState.Disabled ? Off : GroupColor);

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

        QueueColorUpdate(entity.EntityHandle);
    }

    // Keep the capturing delegate out of the path taken by every other entity.
    private void QueueColorUpdate(CEntityHandle handle) => Server.NextFrame(() => ApplyColor(handle));

    private void ApplyColor(CEntityHandle handle)
    {
        if (_stopped || EntitySystem.GetEntityByHandle(handle) is not { } projectilePointer ||
            projectilePointer == IntPtr.Zero)
            return;

        var projectile = new CSmokeGrenadeProjectile(projectilePointer);
        if (projectile.Thrower.Value is not { } thrower ||
            EntitySystem.GetEntityByHandle(thrower.Controller) is not { } controllerPointer ||
            controllerPointer == IntPtr.Zero)
            return;

        var player = new CCSPlayerController(controllerPointer);
        var state = AccessibleState(player);
        if (state == FeatureState.NoAccess) return;

        _sessions.TryGetValue(player.Slot, out var session);
        if (session != null && !MatchesSession(player, session))
            session = null;

        // A stored choice supersedes the legacy disabled cookie. Honor a disable with no legacy cookie.
        if (state == FeatureState.Disabled &&
            GetPlayerCookie<int>(player.AuthorizedSteamID!.SteamId64, Feature) != (int)FeatureState.Disabled)
            return;

        var choice = EffectiveChoice(state, session);
        if (choice == Off) return;

        if (choice == GroupColor)
        {
            if (GetColor(player) is not { } rgb) return;

            var color = projectile.SmokeColor;
            color.X = ResolveChannel(rgb.Red);
            color.Y = ResolveChannel(rgb.Green);
            color.Z = ResolveChannel(rgb.Blue);
            return;
        }

        var selectedColor = projectile.SmokeColor;
        selectedColor.X = (choice >> 16) & 255;
        selectedColor.Y = (choice >> 8) & 255;
        selectedColor.Z = choice & 255;
    }

    private void ClearGroupColors() => _groupColors?.Clear();

    private (int Red, int Green, int Blue)? GetColor(CCSPlayerController controller)
    {
        if (_groupColors is not { } colors) return ReadColor(controller);

        var group = GetClientVipGroup(controller);
        if (colors.TryGetValue(group, out var rgb)) return rgb;

        rgb = ReadColor(controller);
        colors.Add(group, rgb);
        return rgb;
    }

    private (int Red, int Green, int Blue)? ReadColor(CCSPlayerController controller)
    {
        try
        {
            var values = GetFeatureValue<int[]>(controller);
            if (values is not { Length: >= 3 } ||
                values[0] is < -1 or > 255 || values[1] is < -1 or > 255 || values[2] is < -1 or > 255)
                return null;

            return (values[0], values[1], values[2]);
        }
        catch (JsonException)
        {
            // VIPCore reports malformed JSON. Leave all channels at their engine defaults.
            return null;
        }
        catch (InvalidCastException)
        {
            // Some cores can expose a non-JSON placeholder as a feature value.
            return null;
        }
    }

    private static float ResolveChannel(int value) => value == -1 ? Random.Shared.NextSingle() * 255f : value;
}
