using System.Collections.Concurrent;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Entities;
using CounterStrikeSharp.API.Modules.Timers;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;
using CssTimer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace VIPCore;

public partial class VipCore : BasePlugin
{
    private const int ClientSlotCount = 70;

    public override string ModuleAuthor => "thesamefabius";
    public override string ModuleName => "[VIP] Core";
    public override string ModuleVersion => $"v{typeof(VipCore).Assembly.GetName().Version!.ToString(3)}";

    public Config Config { get; set; } = null!;
    public CoreConfig CoreConfig { get; set; } = null!;
    public VipCoreApi VipApi { get; set; } = null!;

    public Database Database = null!;

    public readonly bool[] IsClientVip = new bool[ClientSlotCount];
    private readonly uint[] _clientSessionGenerations = new uint[ClientSlotCount];
    private readonly uint[] _vipOperationVersions = new uint[ClientSlotCount];
    private readonly Dictionary<CssTimer, (int Slot, bool MapScoped)> _oneShots = new();
    private bool _unloaded;
    private int _refreshInProgress;

    public readonly ConcurrentDictionary<ulong, User> Users = new();
    public readonly ConcurrentDictionary<string, Feature> Features = new();

    public readonly HashSet<string> ForcedDisabledFeatures = new();

    private readonly PluginCapability<IVipCoreApi> _pluginCapability = new("vipcore:core");

    public readonly FakeConVar<bool> IsCoreEnableConVar = new("css_vip_enable", "", true);

    public string DbConnectionString = string.Empty;


    private string[] _sortedItems = [];

    public override void Load(bool hotReload)
    {
        VipApi = new VipCoreApi(this);
        Capabilities.RegisterPluginCapability(_pluginCapability, () => VipApi);
        Server.NextWorldUpdate(() =>
        {
            if (!_unloaded) VipApi.CoreReady();
        });

        LoadConfig();

        DbConnectionString = BuildConnectionString();
        Database = new Database(this, Logger, DbConnectionString);

        Task.Run(() => Database.CreateTable());

        RegisterEventHandlers();
        SetupTimers();
#if FOURILL_VIP
        AttachMenu();
#endif

        AddCommand("css_vip", "command that opens the VIP MENU", (player, _) => OpenVipMenu(player));
    }

#if FOURILL_VIP
    partial void UnloadVipRuntime()
#else
    public override void Unload(bool hotReload)
#endif
    {
        _unloaded = true;
        CancelOneShots();
    }

    private void ScheduleOneShot(float delay, int slot, bool mapScoped, Action callback)
    {
        CssTimer timer = null!;
        timer = AddTimer(delay, () =>
        {
            _oneShots.Remove(timer);
            Timers.Remove(timer);
            if (!_unloaded) callback();
        });
        // Only this plugin cancels these timers. This keeps the list of live native
        // handles accurate regardless of when CSS clears its map-scoped timers.
        _oneShots.Add(timer, (slot, mapScoped));
    }

    private void CancelOneShots(int? slot = null, bool mapOnly = false)
    {
        foreach (var (timer, owner) in _oneShots)
        {
            if (slot.HasValue && owner.Slot != slot || mapOnly && !owner.MapScoped) continue;
            _oneShots.Remove(timer);
            Timers.Remove(timer);
            timer.Kill();
        }
    }

    private void LoadConfig()
    {
        var coreConfigDirectory = VipApi.CoreConfigDirectory;

        Config = VipApi.LoadConfig<Config>("vip", coreConfigDirectory);
        CoreConfig = VipApi.LoadConfig<CoreConfig>("vip_core", coreConfigDirectory);

        var sortMenuPath = Path.Combine(coreConfigDirectory, "sort_menu.txt");

        if (!File.Exists(sortMenuPath))
            File.WriteAllLines(sortMenuPath, ["feature1", "feature2"]);

        _sortedItems = File.ReadAllLines(sortMenuPath);
    }

    private void RegisterEventHandlers()
    {
        RegisterListener<Listeners.OnClientDisconnect>(slot =>
        {
            if ((uint)slot >= ClientSlotCount) return;
            _clientSessionGenerations[slot]++;
            CancelOneShots(slot);
        });

        RegisterListener<Listeners.OnClientAuthorized>((slot, id) =>
        {
            var player = Utilities.GetPlayerFromSlot(slot);
            if (player is null || !player.IsValid) return;

            _ = OnClientAuthorizedAsync(player, id);
        });

        RegisterListener<Listeners.OnMapStart>(_ => VipApi.LoadCookies());
        RegisterListener<Listeners.OnMapEnd>(() =>
        {
            CancelOneShots(mapOnly: true);
            VipApi.SaveCookies();
        });
        RegisterEventHandler<EventServerShutdown>((@event, info) =>
        {
            VipApi.SaveCookies();
            return HookResult.Continue;
        });

        RegisterEventHandler<EventPlayerDisconnect>(EventPlayerDisconnect);
        RegisterEventHandler<EventPlayerSpawn>(EventPlayerSpawn);
    }

    private HookResult EventPlayerDisconnect(EventPlayerDisconnect @event, GameEventInfo info)
    {
        var player = @event.Userid;
        if (player == null) return HookResult.Continue;

        var slot = player.Slot;
        if ((uint)slot >= ClientSlotCount) return HookResult.Continue;
        IsClientVip[slot] = false;
        var authAccId = player.AuthorizedSteamID;
        var steamId = authAccId?.SteamId64 ?? player.SteamID;
        if (!Users.TryRemove(steamId, out var user)) return HookResult.Continue;

        foreach (var (key, state) in user.FeatureState)
        {
            if (state != FeatureState.NoAccess && Features.TryGetValue(key, out var feature) &&
                feature.FeatureType == FeatureType.Toggle)
                VipApi.SetPlayerCookie(steamId, key, (int)state);
        }

        if (authAccId == null) return HookResult.Continue;

        var accountId = authAccId.AccountId;
        var playerName = player.PlayerName;
        if (playerName.Length > 0) _ = Database.UpdatePlayerName(accountId, playerName);

        return HookResult.Continue;
    }

    private HookResult EventPlayerSpawn(EventPlayerSpawn @event, GameEventInfo info)
    {
        var player = @event.Userid;
        if (player is null || !player.IsValid || player.Handle == IntPtr.Zero || player.UserId == null)
            return HookResult.Continue;

        var slot = player.Slot;
        if ((uint)slot >= ClientSlotCount || player.IsBot || !IsClientVip[slot])
            return HookResult.Continue;

        // CS2 can reuse the same controller handle when a client reconnects to its slot.
        var sessionGeneration = _clientSessionGenerations[slot];
        var userId = player.UserId;
        ScheduleOneShot(Config.Delay, slot, mapScoped: true, () =>
        {
            if (sessionGeneration != _clientSessionGenerations[slot] || !IsClientVip[slot]) return;
            var current = Utilities.GetPlayerFromSlot(slot);
            if (current is not { IsValid: true, Connected: PlayerConnectedState.Connected } ||
                current.UserId != userId) return;

            try
            {
                VipApi.PlayerSpawn(current);
            }
            catch (Exception ex)
            {
                Logger.LogError($"Exception in VipApi.PlayerSpawn: {ex}");
            }
        });

        return HookResult.Continue;
    }

    private void SetupTimers()
    {
        IsCoreEnableConVar.ValueChanged += (_, enabled) =>
        {
            if (enabled)
                foreach (var player in Utilities.GetPlayers()) RefreshVipStatus(player);
            VipApi.NotifyFeatureAvailabilityChanged();
        };
        AddTimer(300.0f, RefreshOnlineVipStatuses, TimerFlags.REPEAT);
    }

    private void RefreshOnlineVipStatuses()
    {
        var checkDatabase = Volatile.Read(ref _refreshInProgress) == 0;
        Dictionary<int, PlayerOperation>? online = checkDatabase ? new() : null;
        var now = DateTime.UtcNow.GetUnixEpoch();
        var lostAccess = false;
        foreach (var player in Utilities.GetPlayers())
        {
            if (!player.IsValid || player.AuthorizedSteamID is not { } authId) continue;

            var slot = player.Slot;
            if ((uint)slot >= ClientSlotCount) continue;
            online?.TryAdd(authId.AccountId, CaptureOperation(slot, authId.SteamId64));
            lostAccess |= RefreshVipStatus(player, slot, authId.SteamId64, now);
        }

        // Temporary grants have no database row to trigger PlayerRemoved on expiry.
        if (lostAccess) VipApi.NotifyFeatureAvailabilityChanged();

        if (online is not { Count: > 0 } || Interlocked.Exchange(ref _refreshInProgress, 1) != 0) return;
        var accountIds = online.Keys.ToArray();
        _ = Task.Run(() => RemoveExpiredOnlineUsersAsync(online, accountIds, now));
    }

    private async Task RemoveExpiredOnlineUsersAsync(Dictionary<int, PlayerOperation> online, int[] accountIds, int now)
    {
        try
        {
            var removed = await Database.RemoveExpiredOnlineUsers(accountIds, now);
            if (removed.Count == 0) return;

            await Server.NextWorldUpdateAsync(() =>
            {
                var currentTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                foreach (var user in removed)
                {
                    var operation = online[user.account_id];
                    if (ResolveOperation(operation, requireLatest: false) is not { } player) continue;
                    if (Users.TryGetValue(operation.SteamId, out var current) &&
                        (current.expires == 0 || current.expires > currentTime)) continue;

                    try
                    {
                        PrintToChat(player, Localizer["vip.Expired", user.group]);
                        VipApi.OnPlayerRemoved(player, user.group);
                    }
                    catch (Exception ex)
                    {
                        Logger.LogError(ex, "Failed to notify player of expired VIP account {AccountId}", user.account_id);
                    }
                }
            });
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to clean up expired online VIP records");
        }
        finally
        {
            Volatile.Write(ref _refreshInProgress, 0);
        }
    }

    private bool RefreshVipStatus(CCSPlayerController player)
    {
        if (!player.IsValid) return false;
        var slot = player.Slot;
        if ((uint)slot >= ClientSlotCount) return false;
        var steamId = player.IsBot ? null : player.AuthorizedSteamID?.SteamId64;
        return RefreshVipStatus(player, slot, steamId, DateTime.UtcNow.GetUnixEpoch());
    }

    private bool RefreshVipStatus(CCSPlayerController player, int slot, ulong? steamId, int now)
    {
        var wasVip = IsClientVip[slot];
        var isVip = IsUserActiveVip(player, steamId, now);
        IsClientVip[slot] = isVip;
        // Authorization while css_vip_enable was off left modules without a PlayerLoaded event.
        if (!wasVip && isVip && steamId is { } id && Users.TryGetValue(id, out var user))
            VipApi.OnPlayerLoaded(player, user.group);
        return wasVip && !isVip;
    }

    internal readonly record struct PlayerOperation(int Slot, ulong SteamId, uint Session, uint Version);

    private PlayerOperation CaptureOperation(int slot, ulong steamId) =>
        new(slot, steamId, _clientSessionGenerations[slot], _vipOperationVersions[slot]);

    internal void InvalidateVipOperation(int slot)
    {
        if ((uint)slot < ClientSlotCount) _vipOperationVersions[slot]++;
    }

    internal PlayerOperation BeginVipOperation(int slot, ulong steamId)
    {
        InvalidateVipOperation(slot);
        return CaptureOperation(slot, steamId);
    }

    internal bool IsCurrentOperation(PlayerOperation operation, bool requireLatest = true) =>
        !_unloaded && operation.Session == _clientSessionGenerations[operation.Slot] &&
        (!requireLatest || operation.Version == _vipOperationVersions[operation.Slot]);

    internal CCSPlayerController? ResolveOperation(PlayerOperation operation, bool requireLatest = true)
    {
        if (!IsCurrentOperation(operation, requireLatest)) return null;

        var player = Utilities.GetPlayerFromSlot(operation.Slot);
        return player is { IsValid: true } && player.AuthorizedSteamID?.SteamId64 == operation.SteamId
            ? player
            : null;
    }

    public Task OnClientAuthorizedAsync(CCSPlayerController player, SteamID steamId)
    {
        var slot = player.Slot;
        if ((uint)slot >= ClientSlotCount || _unloaded) return Task.CompletedTask;
        var operation = BeginVipOperation(slot, steamId.SteamId64);
        var accountId = steamId.AccountId;
        return LoadVipAsync(operation, accountId);
    }

    internal bool TryRegisterGrant(int slot, ulong steamId, User user, bool isTemporary)
    {
        user.IsTemporary = isTemporary;
        if (!Users.TryAdd(steamId, user)) return false;
        if (!isTemporary) InvalidateVipOperation(slot);
        return true;
    }

    internal bool ShouldApplyVipLoad(PlayerOperation operation, User? loaded)
    {
        if (!IsCurrentOperation(operation)) return false;
        // A session grant can arrive while the login query is pending. A stored VIP
        // takes precedence, but an empty result must not revoke the temporary grant.
        return loaded != null || !Users.TryGetValue(operation.SteamId, out var current) || !current.IsTemporary;
    }

    private async Task LoadVipAsync(PlayerOperation operation, int accountId)
    {
        try
        {
            var user = await Database.GetActiveUser(accountId);
            await Server.NextFrameAsync(() =>
            {
                if (!ShouldApplyVipLoad(operation, user) || ResolveOperation(operation) is not { } player) return;
                var steamId = operation.SteamId;
                var slot = operation.Slot;
                if (user == null || user.sid != CoreConfig.ServerId)
                {
                    IsClientVip[slot] = false;
                    if (Users.TryRemove(steamId, out var previous))
                        VipApi.OnPlayerRemoved(player, previous.group);
                    return;
                }

                ApplyStoredVip(player, operation, user);
                if (!IsClientVip[slot] || !IsCurrentOperation(operation)) return;
#if FOURILL_VIP
                if (FourIll.UI.Contracts.Ui.Host?.HandlesNotices == true) return;
#endif
                var timeRemaining = DateTimeOffset.FromUnixTimeSeconds(user.expires);
                ScheduleOneShot(5.0f, slot, mapScoped: false, () =>
                {
#if FOURILL_VIP
                    if (FourIll.UI.Contracts.Ui.Host?.HandlesNotices == true) return;
#endif
                    if (ResolveOperation(operation) is { } current)
                        PrintToChat(current, Localizer["vip.WelcomeToTheServer", user.name] + (user.expires == 0
                            ? string.Empty
                            : Localizer["vip.Expires", user.group, timeRemaining.ToString("G")]));
                });
            });
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to load VIP data for account {AccountId}", accountId);
        }
    }

    internal void ApplyStoredVip(CCSPlayerController player, PlayerOperation operation, User user)
    {
        Users[operation.SteamId] = user;
        SetClientFeature(operation.SteamId, user.group);
        IsClientVip[operation.Slot] = IsUserActiveVip(player, operation.SteamId, DateTime.UtcNow.GetUnixEpoch());
        if (IsClientVip[operation.Slot])
            VipApi.OnPlayerLoaded(player, user.group);
        else
            VipApi.OnPlayerRemoved(player, user.group);
    }

    public void SetClientFeature(ulong steamId, string vipGroup)
    {
        if (!Config.Groups.TryGetValue(vipGroup, out var group) ||
            !Users.TryGetValue(steamId, out var user)) return;

        foreach (var (key, _) in Features)
        {
            user.FeatureState[key] = InitialFeatureState(steamId, group, key);
        }
    }

    internal FeatureState InitialFeatureState(ulong steamId, VipGroup? group, string key)
    {
        if (group == null || !group.HasFeature(key))
            return FeatureState.NoAccess;
        var cookie = VipApi.GetPlayerCookie<int>(steamId, key);
        return cookie == 2 ? FeatureState.Enabled : (FeatureState)cookie;
    }

    public User CreateNewUser(int accountId, string username, string group, int endTime)
    {
        return new User
        {
            account_id = accountId,
            name = username,
            lastvisit = DateTime.UtcNow.GetUnixEpoch(),
            sid = CoreConfig.ServerId,
            group = group,
            expires = endTime == 0 ? 0 : CalculateEndTimeInSeconds(endTime)
        };
    }

    [RequiresPermissions("@css/root")]
    [ConsoleCommand("css_vip_adduser")]
    public void OnCmdAddUser(CCSPlayerController? controller, CommandInfo command)
    {
        if (command.ArgCount != 4)
        {
            ReplyToCommand(controller, $"Usage: css_vip_adduser <steamid or accountid> <group> <time_{GetTimeUnitName}>");
            return;
        }

        var accountId = Utils.GetAccountIdFromCommand(command.GetArg(1), out var player);
        if (accountId == -1)
        {
            ReplyToCommand(controller, $"Invalid SteamID/AccountID: {command.GetArg(1)}");
            return;
        }

        var vipGroup = command.GetArg(2);
        var endVipTime = Convert.ToInt32(command.GetArg(3));

        if (!Config.Groups.ContainsKey(vipGroup))
        {
            ReplyToCommand(controller, $"VIP group '{vipGroup}' was not found!");
            return;
        }

        var username = player == null ? "unknown" : player.PlayerName;

        var user = CreateNewUser(accountId, username, vipGroup, endVipTime);

        AddVip(player, user);

        var timeText = endVipTime == 0 ? "permanent" : $"{endVipTime} {GetTimeUnitName}";
        ReplyToCommand(controller, $"VIP added: {username} (AccountID {accountId}) -> group '{vipGroup}', time: {timeText}.");
    }

    public void AddVip(CCSPlayerController? player, User user) // :)
    {
        var snapshot = user.CopyDatabaseFields();
        _ = Database.AddUserToDb(snapshot);

        if (player == null) return;

        var steamId = GetPlayerSteamId(player);
        if (Users.TryGetValue(steamId, out var existing) && !existing.IsTemporary) return;
        InvalidateVipOperation(player.Slot);
        Users[steamId] = user;
        IsClientVip[player.Slot] = true;

        SetClientFeature(steamId, user.group);
        VipApi.OnPlayerLoaded(player, user.group);
    }

    [RequiresPermissions("@css/root")]
    [ConsoleCommand("css_vip_deleteuser")]
    public void OnCmdDeleteVipUser(CCSPlayerController? controller, CommandInfo command)
    {
        if (command.ArgCount != 2)
        {
            ReplyToCommand(controller, "Usage: css_vip_deleteuser <steamid or accountid>");
            return;
        }

        var accountId = Utils.GetAccountIdFromCommand(command.GetArg(1), out var player);
        if (accountId == -1)
        {
            ReplyToCommand(controller, $"Invalid SteamID/AccountID: {command.GetArg(1)}");
            return;
        }

        RemoveVip(player, accountId);

        ReplyToCommand(controller, $"VIP removed: AccountID {accountId}{(player != null ? $" ({player.PlayerName})" : "")}.");
    }

    public void RemoveVip(CCSPlayerController? player, int accountId) // :)
    {
        _ = Database.RemoveUserFromDb(accountId);
        if (player == null) return;

        var steamId = GetPlayerSteamId(player);
        InvalidateVipOperation(player.Slot);
        try
        {
            if (Users.TryGetValue(steamId, out var user))
                VipApi.OnPlayerRemoved(player, user.group);
        }
        finally
        {
            Users.TryRemove(steamId, out _);
            IsClientVip[player.Slot] = false;
        }
    }

    [RequiresPermissions("@css/root")]
    [ConsoleCommand("css_vip_updateuser")]
    public void OnCmdUpdateUserGroup(CCSPlayerController? controller, CommandInfo command)
    {
        if (command.ArgCount != 4)
        {
            ReplyToCommand(controller, "Usage: css_vip_updateuser <steamid or accountid> <group or -s> <time or -s>");
            ReplyToCommand(controller, "Use '-' or '-s' to keep a field unchanged. Example: css_vip_updateuser \"STEAM_0:0:123456\" -s 3600");
            return;
        }

        var accountId = Utils.GetAccountIdFromCommand(command.GetArg(1), out var player);
        if (accountId == -1)
        {
            ReplyToCommand(controller, $"Invalid SteamID/AccountID: {command.GetArg(1)}");
            return;
        }

        var vipGroup = command.GetArg(2);

        if (vipGroup is not ("-" or "-s"))
        {
            if (!Config.Groups.ContainsKey(vipGroup))
            {
                ReplyToCommand(controller, $"VIP group '{vipGroup}' was not found!");
                return;
            }
        }
        else
            vipGroup = string.Empty;

        var time = int.TryParse(command.GetArg(3), out var arg) ? arg : -1;

        _ = Database.UpdateUserVip(accountId, group: vipGroup, time: time);
        if (player?.AuthorizedSteamID is { } auth)
        {
            if (!Users.TryGetValue(auth.SteamId64, out var user))
            {
                _ = OnClientAuthorizedAsync(player, auth);
            }
            else
            {
                InvalidateVipOperation(player.Slot);
                if (time >= 0) user.expires = time == 0 ? 0 : CalculateEndTimeInSeconds(time);
                if (vipGroup.Length > 0 && vipGroup != user.group)
                {
                    user.group = vipGroup;
                    SetClientFeature(auth.SteamId64, vipGroup);
                    VipApi.OnPlayerLoaded(player, vipGroup);
                }
            }
        }

        var groupText = string.IsNullOrEmpty(vipGroup) ? "unchanged" : $"'{vipGroup}'";
        var timeText = time == -1 ? "unchanged" : (time == 0 ? "permanent" : $"{time} {GetTimeUnitName}");
        ReplyToCommand(controller, $"VIP updated: AccountID {accountId} -> group: {groupText}, time: {timeText}.");
    }

    [RequiresPermissions("@css/root")]
    [CommandHelper(1, "<steamid>")]
    [ConsoleCommand("css_reload_vip_player")]
    public void OnCommandVipReloadInfractions(CCSPlayerController? player, CommandInfo command)
    {
        var target = Utils.GetPlayerFromSteamId(command.GetArg(1));

        if (target?.AuthorizedSteamID is { } steamId)
            _ = OnClientAuthorizedAsync(target, steamId);
    }

    [RequiresPermissions("@css/root")]
    [ConsoleCommand("css_vip_reload")]
    public void OnCommandReloadConfig(CCSPlayerController? controller, CommandInfo command)
    {
        var previous = Config;
        LoadConfig();
        foreach (var player in Utilities.GetPlayers())
        {
            var steamId = GetPlayerSteamId(player);
            if (!Users.TryGetValue(steamId, out var user)) continue;
            RefreshGroupAccess(steamId, user, previous, (key, state) =>
                VipApi.SetPlayerFeatureState(player, key, state));
        }
        VipApi.NotifyConfigReloaded();

        VipApi.NotifyFeatureAvailabilityChanged();
        const string msg = "configuration successfully rebooted!";

        ReplyToCommand(controller, msg);
    }

    internal void RefreshGroupAccess(ulong steamId, User user, Config previous, Action<string, FeatureState> setState)
    {
        var oldGroup = previous.Groups.GetValueOrDefault(user.group);
        var newGroup = Config.Groups.GetValueOrDefault(user.group);
        foreach (var (key, feature) in Features)
        {
            var hadAccess = oldGroup?.HasFeature(key) == true;
            var hasAccess = newGroup?.HasFeature(key) == true;
            if (hadAccess == hasAccess) continue;

            user.FeatureState.TryAdd(key, FeatureState.NoAccess);
            var state = user.FeatureState[key];
            if (!hasAccess && state != FeatureState.NoAccess && feature.FeatureType == FeatureType.Toggle)
                VipApi.SetPlayerCookie(steamId, key, (int)state);
            setState(key, InitialFeatureState(steamId, newGroup, key));
        }
    }

    [RequiresPermissions("@css/root")]
    [ConsoleCommand("css_vip_help", "Lists all VIPCore admin commands.")]
    public void OnCommandHelp(CCSPlayerController? controller, CommandInfo command)
    {
        var t = GetTimeUnitName;
        var lines = new[]
        {
            "===== VIPCore commands =====",
            $"css_vip_adduser <steamid or accountid> <group> <time_{t}>  - add a VIP (time 0 = permanent)",
            "css_vip_updateuser <steamid or accountid> <group or -s> <time or -s>  - update a VIP (-s keeps a field)",
            "css_vip_deleteuser <steamid or accountid>  - remove a VIP",
            "css_reload_vip_player <steamid>  - reload a player's VIP data from the database",
            "css_vip_reload  - reload the VIPCore configuration",
            "css_vip_help  - show this list",
            "============================="
        };

        foreach (var line in lines)
            ReplyToCommand(controller, line);
    }

    private void OpenVipMenu(CCSPlayerController? player)
    {
        if (player is not { IsValid: true, IsBot: false } || _unloaded) return;

#if FOURILL_VIP
        // A loaded host can still be running without native screens on this server.
        if (VipMenuRoute.TryOpen(FourIll.UI.Contracts.Ui.Host, player.SteamID)) return;
        var viewer = new FourIll.UI.Contracts.Viewer(player.SteamID, player.Slot, 0);
        if (!Active(viewer, out _, out var user))
        {
            PrintToChat(player, Localizer["vip.NoAccess"]);
            return;
        }
#else
        if (!VipApi.IsClientVip(player))
        {
            PrintToChat(player, Localizer["vip.NoAccess"]);
            return;
        }

        if (!Users.TryGetValue(GetPlayerSteamId(player), out var user)) return;
#endif

        var menu = VipApi.CreateMenu(Localizer["menu.Title", user.group]);
        if (Config.Groups.TryGetValue(user.group, out var vipGroup))
        {
            var sortedFeatures = Features.Where(setting => setting.Value.FeatureType is not FeatureType.Hide)
                .OrderBy(setting => Array.IndexOf(_sortedItems, setting.Key))
                .ThenBy(setting => setting.Key);

            foreach (var (key, feature) in sortedFeatures)
            {
                if (!vipGroup.HasFeature(key)) continue;
                if (!user.FeatureState.TryGetValue(key, out var featureState)) continue;

                var value = string.Empty;
                if (feature.FeatureType is FeatureType.Toggle)
                {
                    value = featureState switch
                    {
                        FeatureState.Enabled => $"{Localizer["chat.Enabled"]}",
                        FeatureState.Disabled => $"{Localizer["chat.Disabled"]}",
                        FeatureState.NoAccess => $"{Localizer["chat.NoAccess"]}",
                        _ => throw new ArgumentOutOfRangeException()
                    };
                }

                var featureType = feature.FeatureType;

                menu.AddMenuOption(
                    Localizer[key] + (featureType == FeatureType.Selectable
                        ? string.Empty
                        : $" [{value}]"),
                    (controller, _) =>
                    {
                        if (_unloaded || controller is not { IsValid: true, IsBot: false }) return;
#if FOURILL_VIP
                        if (!Active(viewer, out var owner, out var activeUser) || owner.Handle != controller.Handle ||
                            activeUser != user) return;
#endif
                        // An open menu can outlive its module, VIP record or displayed toggle state.
                        if (!VipApi.IsClientVip(controller) || !VipApi.PlayerHasFeature(controller, key) ||
                            !Features.TryGetValue(key, out var currentFeature) || currentFeature != feature ||
                            !Users.TryGetValue(GetPlayerSteamId(controller), out var currentUser) || currentUser != user ||
                            !user.FeatureState.TryGetValue(key, out var currentState) || currentState != featureState)
                        {
                            OpenVipMenu(controller);
                            return;
                        }

                        var result = VipApi.PlayerUseFeature(controller, key, featureState, featureType);

                        if (result == HookResult.Handled || result == HookResult.Stop)
                        {
                            OpenVipMenu(controller);
                            return;
                        }

                        var returnState = featureState;
                        if (featureType != FeatureType.Selectable)
                        {
                            returnState = featureState switch
                            {
                                FeatureState.Enabled => FeatureState.Disabled,
                                FeatureState.Disabled => FeatureState.Enabled,
                                _ => returnState
                            };

                            VipApi.PrintToChat(controller,
                                $"{Localizer[key]}: {(returnState == FeatureState.Enabled ? $"{Localizer["chat.Enabled"]}" : $"{Localizer["chat.Disabled"]}")}");
                        }

                        user.FeatureState[key] = returnState;
                        feature.OnSelectItem?.Invoke(controller, returnState);

                        if (CoreConfig.ReOpenMenuAfterItemClick && featureType != FeatureType.Selectable)
                        {
                            OpenVipMenu(controller);
                        }
                    }, featureState == FeatureState.NoAccess || ForcedDisabledFeatures.Contains(key));
            }
        }

        menu.Open(player);
    }


    private string BuildConnectionString()
    {
        var connection = CoreConfig.Connection;
        var builder = new MySqlConnectionStringBuilder
        {
            Database = connection.Database,
            UserID = connection.User,
            Password = connection.Password,
            Server = connection.Host,
            Port = (uint)connection.Port,
            Pooling = true,
            MinimumPoolSize = 0,
            MaximumPoolSize = 640,
            ConnectionIdleTimeout = 30
        };

        Console.WriteLine("OK!");
        return builder.ConnectionString;
    }

    internal static ulong GetPlayerSteamId(CCSPlayerController player) =>
        player.AuthorizedSteamID?.SteamId64 ?? player.SteamID;

    internal static ulong GetPlayerSteamId(ulong? authorizedSteamId, ulong controllerSteamId) =>
        authorizedSteamId ?? controllerSteamId;

    public bool IsPlayerVip(CCSPlayerController player)
    {
        return IsClientVip[player.Slot];
    }

    private bool IsUserActiveVip(CCSPlayerController player, ulong? steamId, int now)
    {
        if (!IsCoreEnableConVar.Value || !player.IsValid || player.IsBot)
            return false;

        if (steamId is not { } authorizedSteamId)
        {
            PrintLogError("{steamid} is null", "AuthorizedSteamId");
            return false;
        }

        if (!Users.TryGetValue(authorizedSteamId, out var user))
            return false;

        if (user.expires == 0) return true;

        if (now > user.expires)
        {
            Users.Remove(authorizedSteamId, out _);
            return false;
        }

        return now < user.expires;
    }

    private void ReplyToCommand(CCSPlayerController? controller, string msg)
    {
        if (controller != null)
            PrintToChat(controller, msg);
        else
            // Always echo command feedback to the server console, regardless of VipLogging.
            Server.PrintToConsole($"[VIPCore] {msg}");
    }

    public void PrintToChat(CCSPlayerController player, string msg)
    {
        if (!player.IsValid) return;

        player.PrintToChat($"{Localizer["vip.Prefix"]} {msg}");
    }

    public void PrintToChatAll(string msg)
    {
        Server.PrintToChatAll($"{Localizer["vip.Prefix"]} {msg}");
    }

    public void PrintLogError(string? message, params object?[] args)
    {
        if (!CoreConfig.VipLogging) return;

        Logger.LogError($"{message}", args);
    }

    public void PrintLogInfo(string? message, params object?[] args)
    {
        if (!CoreConfig.VipLogging) return;

        Logger.LogInformation($"{message}", args);
    }

    public void PrintLogWarning(string? message, params object?[] args)
    {
        if (!CoreConfig.VipLogging) return;

        Logger.LogWarning($"{message}", args);
    }

    private string GetTimeUnitName => CoreConfig.TimeMode switch
    {
        0 => "second",
        1 => "minute",
        2 => "hours",
        3 => "days",
        _ => throw new KeyNotFoundException("No such number was found!")
    };

    public int CalculateEndTimeInSeconds(int time) => DateTime.UtcNow.AddSeconds(CoreConfig.TimeMode switch
    {
        1 => time * 60,
        2 => time * 3600,
        3 => time * 86400,
        _ => time
    }).GetUnixEpoch();
}

public class User
{
    public int account_id { get; set; }
    public required string name { get; set; }
    public int lastvisit { get; set; }
    public int sid { get; set; }
    public required string group { get; set; }
    public int expires { get; set; }
    internal bool IsTemporary { get; set; }
    public Dictionary<string, FeatureState> FeatureState { get; set; } = new();

    internal User CopyDatabaseFields() => new()
    {
        account_id = account_id,
        name = name,
        lastvisit = lastvisit,
        sid = sid,
        group = group,
        expires = expires
    };
}

public class PlayerCookie
{
    public ulong SteamId64 { get; set; }
    public Dictionary<string, object> Features { get; set; } = new();
}

public class Feature
{
    public FeatureType FeatureType { get; set; }
    public Action<CCSPlayerController, FeatureState>? OnSelectItem { get; set; }
}

public static class GetUnixTime
{
    public static int GetUnixEpoch(this DateTime dateTime)
    {
        var unixTime = dateTime.ToUniversalTime() -
                       new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        return (int)unixTime.TotalSeconds;
    }
}
