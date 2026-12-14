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
        Server.NextWorldUpdate(() => VipApi.CoreReady());

        LoadConfig();

        DbConnectionString = BuildConnectionString();
        Database = new Database(this, Logger, DbConnectionString);

        Task.Run(() => Database.CreateTable());

        RegisterEventHandlers();
        SetupTimers();
#if FOURILL_VIP
        AttachMenu();
#endif

        AddCommand("css_vip", "command that opens the VIP MENU", (player, _) => CreateMenu(player));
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
            if ((uint)slot < ClientSlotCount)
                _clientSessionGenerations[slot]++;
        });

        RegisterListener<Listeners.OnClientAuthorized>((slot, id) =>
        {
            var player = Utilities.GetPlayerFromSlot(slot);
            if (player is null || !player.IsValid) return;

            Task.Run(() => OnClientAuthorizedAsync(player, id));
        });

        RegisterListener<Listeners.OnMapStart>(_ => VipApi.LoadCookies());
        RegisterListener<Listeners.OnMapEnd>(() => VipApi.SaveCookies());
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

        IsClientVip[player.Slot] = false;
        var steamId = GetPlayerSteamId(player);
        if (!Users.TryRemove(steamId, out var user)) return HookResult.Continue;

        foreach (var (key, state) in user.FeatureState)
        {
            if (state != FeatureState.NoAccess && Features.TryGetValue(key, out var feature) &&
                feature.FeatureType == FeatureType.Toggle)
                VipApi.SetPlayerCookie(steamId, key, (int)state);
        }

        var authAccId = player.AuthorizedSteamID;
        if (authAccId == null) return HookResult.Continue;

        var playerName = player.PlayerName;
        Task.Run(() => Database.UpdateUserVip(authAccId.AccountId, name: playerName));

        return HookResult.Continue;
    }

    private HookResult EventPlayerSpawn(EventPlayerSpawn @event, GameEventInfo info)
    {
        var player = @event.Userid;
        if (player is null || !player.IsValid || player.Handle == IntPtr.Zero || player.UserId == null)
            return HookResult.Continue;

        var slot = player.Slot;
        if (player.IsBot || !IsClientVip[slot])
            return HookResult.Continue;

        // CS2 can reuse the same controller handle when a client reconnects to its slot.
        var sessionGeneration = _clientSessionGenerations[slot];
        AddTimer(Config.Delay, () =>
        {
            if (sessionGeneration != _clientSessionGenerations[slot] ||
                !player.IsValid || player.Connected != PlayerConnectedState.Connected) return;

            try
            {
                VipApi.PlayerSpawn(player);
            }
            catch (Exception ex)
            {
                Logger.LogError($"Exception in VipApi.PlayerSpawn: {ex}");
            }
        }, TimerFlags.STOP_ON_MAPCHANGE);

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
        var lostAccess = false;
        foreach (var player in Utilities.GetPlayers())
        {
            if (!player.IsValid || player.AuthorizedSteamID is not { } authId) continue;

            Task.Run(() => Database.RemoveExpiredUsers(player, authId));
            lostAccess |= RefreshVipStatus(player);
        }

        // Temporary grants have no database row to trigger PlayerRemoved on expiry.
        if (lostAccess) VipApi.NotifyFeatureAvailabilityChanged();
    }

    private bool RefreshVipStatus(CCSPlayerController player)
    {
        var slot = player.Slot;
        var wasVip = IsClientVip[slot];
        var isVip = IsUserActiveVip(player);
        IsClientVip[slot] = isVip;
        // Authorization while css_vip_enable was off left modules without a PlayerLoaded event.
        if (!wasVip && isVip && Users.TryGetValue(GetPlayerSteamId(player), out var user))
            VipApi.OnPlayerLoaded(player, user.group);
        return wasVip && !isVip;
    }

    public async Task OnClientAuthorizedAsync(CCSPlayerController player, SteamID steamId)
    {
        try
        {
            var userFromDb = await Database.GetUserFromDb(steamId.AccountId);
            if (userFromDb == null) return;

            var user = userFromDb.OfType<User>().FirstOrDefault(u => u.sid == CoreConfig.ServerId);
            await Server.NextFrameAsync(() =>
            {
                if (!player.IsValid || player.AuthorizedSteamID?.SteamId64 != steamId.SteamId64) return;
                if (user == null)
                {
                    IsClientVip[player.Slot] = false;
                    if (Users.TryRemove(steamId.SteamId64, out var previous))
                        VipApi.OnPlayerRemoved(player, previous.group);
                    return;
                }

                Users[steamId.SteamId64] = user;
                SetClientFeature(steamId.SteamId64, user.group);
                IsClientVip[player.Slot] = IsUserActiveVip(player);
                if (!IsClientVip[player.Slot])
                {
                    VipApi.OnPlayerRemoved(player, user.group);
                    return;
                }

                VipApi.OnPlayerLoaded(player, user.group);
#if FOURILL_VIP
                if (FourIll.UI.Contracts.Ui.Host?.HandlesNotices == true) return;
#endif
                var timeRemaining = DateTimeOffset.FromUnixTimeSeconds(user.expires);
                AddTimer(5.0f, () =>
                {
#if FOURILL_VIP
                    if (FourIll.UI.Contracts.Ui.Host?.HandlesNotices == true) return;
#endif
                    if (player.IsValid && player.AuthorizedSteamID?.SteamId64 == steamId.SteamId64)
                        PrintToChat(player, Localizer["vip.WelcomeToTheServer", user.name] + (user.expires == 0
                            ? string.Empty
                            : Localizer["vip.Expires", user.group, timeRemaining.ToString("G")]));
                });
            });
        }
        catch (Exception e)
        {
            Logger.LogError(e.ToString());
        }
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
        Task.Run(() => Database.AddUserToDb(user));

        if (player == null) return;

        Users.TryAdd(GetPlayerSteamId(player), user);
        IsClientVip[player.Slot] = true;

        SetClientFeature(GetPlayerSteamId(player), user.group);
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
        if (player != null)
        {
            var steamId = GetPlayerSteamId(player);
            VipApi.OnPlayerRemoved(player, Users[steamId].group);

            Users.TryRemove(steamId, out _);
            IsClientVip[player.Slot] = false;
        }

        Task.Run(() => Database.RemoveUserFromDb(accountId));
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

        if (player != null)
        {
            var steamId = GetPlayerSteamId(player);
            if (!Users.TryGetValue(steamId, out var user)) return;

            if (time >= 0) user.expires = time == 0 ? 0 : CalculateEndTimeInSeconds(time);
            if (vipGroup.Length > 0 && vipGroup != user.group)
            {
                user.group = vipGroup;
                SetClientFeature(steamId, vipGroup);
                VipApi.OnPlayerLoaded(player, vipGroup);
            }
        }

        Task.Run(() => Database.UpdateUserVip(accountId, group: vipGroup, time: time));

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

        if (target == null) return;
        if (target.AuthorizedSteamID == null) return;

        var steamid = target.AuthorizedSteamID;

        Task.Run(async () => await OnClientAuthorizedAsync(target, steamid));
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

    private void CreateMenu(CCSPlayerController? player)
    {
        if (player == null) return;

        if (!VipApi.IsClientVip(player))
        {
            PrintToChat(player, Localizer["vip.NoAccess"]);
            return;
        }

        if (!Users.TryGetValue(GetPlayerSteamId(player), out var user)) return;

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
                        // An open menu can outlive its module, VIP record or displayed toggle state.
                        if (!VipApi.IsClientVip(controller) || !VipApi.PlayerHasFeature(controller, key) ||
                            !Features.TryGetValue(key, out var currentFeature) || currentFeature != feature ||
                            !Users.TryGetValue(GetPlayerSteamId(controller), out var currentUser) || currentUser != user ||
                            !user.FeatureState.TryGetValue(key, out var currentState) || currentState != featureState)
                        {
                            CreateMenu(controller);
                            return;
                        }

                        var result = VipApi.PlayerUseFeature(player, key, featureState, featureType);

                        if (result == HookResult.Handled || result == HookResult.Stop)
                        {
                            CreateMenu(player);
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

                            VipApi.PrintToChat(player,
                                $"{Localizer[key]}: {(returnState == FeatureState.Enabled ? $"{Localizer["chat.Enabled"]}" : $"{Localizer["chat.Disabled"]}")}");
                        }

                        user.FeatureState[key] = returnState;
                        feature.OnSelectItem?.Invoke(controller, returnState);

                        if (CoreConfig.ReOpenMenuAfterItemClick && featureType != FeatureType.Selectable)
                        {
                            CreateMenu(controller);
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
        GetPlayerSteamId(player.AuthorizedSteamID?.SteamId64, player.SteamID);

    internal static ulong GetPlayerSteamId(ulong? authorizedSteamId, ulong controllerSteamId) =>
        authorizedSteamId ?? controllerSteamId;

    public bool IsPlayerVip(CCSPlayerController player)
    {
        return IsClientVip[player.Slot];
    }

    private bool IsUserActiveVip(CCSPlayerController player)
    {
        if (!IsCoreEnableConVar.Value || !Utils.IsValidEntity(player) || !player.IsValid || player.IsBot)
            return false;

        var authorizedSteamId = player.AuthorizedSteamID;
        if (authorizedSteamId == null)
        {
            PrintLogError("{steamid} is null", "AuthorizedSteamId");
            return false;
        }

        if (!Users.TryGetValue(authorizedSteamId.SteamId64, out var user))
            return false;

        if (user.expires != 0 && DateTime.UtcNow.GetUnixEpoch() > user.expires)
        {
            Users.Remove(authorizedSteamId.SteamId64, out _);
            return false;
        }

        return user.expires == 0 || DateTime.UtcNow.GetUnixEpoch() < user.expires;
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
    public Dictionary<string, FeatureState> FeatureState { get; set; } = new();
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
