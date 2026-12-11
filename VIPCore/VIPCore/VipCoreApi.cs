using System.Runtime.CompilerServices;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Entities;
using CounterStrikeSharp.API.Modules.Menu;
using Microsoft.Extensions.Logging;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

namespace VIPCore;

public class VipCoreApi : IVipCoreApi, IVipFeatureAvailabilityApi, IVipConfigReloadApi
{
    private static readonly Action<ILogger, string, object, Exception?> LogFeatureRead = LoggerMessage.Define<string, object>(
        LogLevel.Debug, new EventId(0), "Checking feature: {feature} - {value}");

    private readonly VipCore _vipCore;
    // The box is the exact current entry in VipGroup.Values. Replacing the value
    // or reloading the configuration naturally drops the old cache entry.
    private readonly ConditionalWeakTable<object, string> _stringValues = new();
    private ConditionalWeakTable<VipFeatureBase, FeatureSubscriptions>? _detachedFeatures;
    private Dictionary<ulong, PlayerCookie> _playersCookie = [];

    public event Action<CCSPlayerController>? OnPlayerSpawn;
    public event Action<CCSPlayerController, string>? PlayerLoaded;
    public event Action<CCSPlayerController, string>? PlayerRemoved;
    public event Action? OnCoreReady;
    public event Action? ConfigReloaded;
    public event Action? FeatureAvailabilityChanged;
    internal void NotifyFeatureAvailabilityChanged() => FeatureAvailabilityChanged?.Invoke();
    public event Action<CCSPlayerController, string, FeatureState>? PlayerFeatureStateSet;
    public event Func<CCSPlayerController, string, FeatureState, FeatureType, HookResult?>? OnPlayerUseFeature;

    public string GetTranslatedText(string name, params object[] args) => _vipCore.Localizer[name, args];

    public string CoreConfigDirectory { get; }
    public string ModulesConfigDirectory => Path.Combine(CoreConfigDirectory, "Modules/");
    public string GetDatabaseConnectionString => _vipCore.DbConnectionString;
    private JsonSerializerOptions _jsonSerializerOptions = new JsonSerializerOptions { 
        ReadCommentHandling = JsonCommentHandling.Skip,
        WriteIndented = true
    };

    public VipCoreApi(VipCore vipCore)
        : this(vipCore, Path.Combine(Application.RootDirectory, "configs/plugins/VIPCore/"))
    {
    }

    internal VipCoreApi(VipCore vipCore, string coreConfigDirectory)
    {
        _vipCore = vipCore;
        CoreConfigDirectory = coreConfigDirectory;
    }

    public void CoreReady()
    {
        OnCoreReady?.Invoke();
    }

    internal void NotifyConfigReloaded() => ConfigReloaded?.Invoke();

    public int GetServerId()
    {
        return _vipCore.CoreConfig.ServerId;
    }

    public void RegisterFeature(VipFeatureBase vipFeatureBase, FeatureType featureType = FeatureType.Toggle)
    {
        var key = vipFeatureBase.Feature;
        if (string.IsNullOrEmpty(key)) return;
        foreach (var group in _vipCore.Config.Groups.Values)
            group.Values.TryAdd(key, string.Empty);

        if (!_vipCore.Features.TryAdd(key, new Feature
            {
                FeatureType = featureType,
                OnSelectItem = vipFeatureBase.OnSelectItem
            })) return;

        if (_detachedFeatures?.TryGetValue(vipFeatureBase, out var detached) == true)
        {
            _detachedFeatures.Remove(vipFeatureBase);
            if (detached.Spawn) OnPlayerSpawn += vipFeatureBase.OnPlayerSpawn;
            if (detached.Loaded) PlayerLoaded += vipFeatureBase.OnPlayerLoaded;
            if (detached.Removed) PlayerRemoved += vipFeatureBase.OnPlayerRemoved;
        }

        foreach (var (steamId, user) in _vipCore.Users)
        {
            if (user.FeatureState.ContainsKey(key)) continue;
            var group = _vipCore.Config.Groups.GetValueOrDefault(user.group);
            user.FeatureState[key] = _vipCore.InitialFeatureState(steamId, group, key);
        }

        _vipCore.PrintLogInfo("Feature '{feature}' registered successfully", vipFeatureBase.Feature);
    }

    public void UnRegisterFeature(VipFeatureBase vipFeatureBase)
    {
        // Group values belong to vip.json and are needed when the module registers again.
        var key = vipFeatureBase.Feature;
        // A feature may have detached some of its default handlers itself.
        // Remember only those we removed, in case this same instance registers again.
        if (_detachedFeatures?.TryGetValue(vipFeatureBase, out _) != true)
        {
            var spawn = RemoveSubscription(ref OnPlayerSpawn, vipFeatureBase.OnPlayerSpawn);
            var loaded = RemoveSubscription(ref PlayerLoaded, vipFeatureBase.OnPlayerLoaded);
            var removed = RemoveSubscription(ref PlayerRemoved, vipFeatureBase.OnPlayerRemoved);
            (_detachedFeatures ??= new()).Add(vipFeatureBase, new(spawn, loaded, removed));
        }

        if (!_vipCore.Features.TryGetValue(key, out var registered) ||
            registered.OnSelectItem != vipFeatureBase.OnSelectItem ||
            !_vipCore.Features.TryRemove(new KeyValuePair<string, Feature>(key, registered))) return;

        _vipCore.PrintLogInfo(
            "Feature '{feature}' unregistered successfully", vipFeatureBase.Feature);
    }

    private sealed record FeatureSubscriptions(bool Spawn, bool Loaded, bool Removed);

    private static bool RemoveSubscription<T>(ref T? handlers, T handler) where T : Delegate
    {
        while (true)
        {
            var before = Volatile.Read(ref handlers);
            var after = (T?)Delegate.Remove(before, handler);
            if (ReferenceEquals(before, after)) return false;
            if (ReferenceEquals(Interlocked.CompareExchange(ref handlers, after, before), before)) return true;
        }
    }

    public IEnumerable<(string feature, object value)> GetAllRegisteredFeatures()
    {
        var configured = new HashSet<string>();
        foreach (var config in _vipCore.Config.Groups)
        {
            foreach (var (key, value) in config.Value.Values)
            {
                if (!_vipCore.Features.ContainsKey(key)) continue;
                configured.Add(key);
                yield return (key, value);
            }
        }

        // A config reload can remove every group value while the module still owns the key.
        foreach (var entry in _vipCore.Features)
            if (!configured.Contains(entry.Key)) yield return (entry.Key, string.Empty);
    }

    public FeatureState GetPlayerFeatureState(CCSPlayerController player, string feature) =>
        GetPlayerFeatureState(VipCore.GetPlayerSteamId(player), feature);

    internal FeatureState GetPlayerFeatureState(ulong steamId, string feature)
    {
        if (!_vipCore.Users.TryGetValue(steamId, out var user))
            throw new InvalidOperationException("player not found");

        return user.FeatureState.GetValueOrDefault(feature, FeatureState.NoAccess);
    }

    public FeatureState GetPlayerFeatureStateOrDefault(CCSPlayerController player, string feature) =>
        _vipCore.Users.TryGetValue(VipCore.GetPlayerSteamId(player), out var user)
            ? user.FeatureState.GetValueOrDefault(feature, FeatureState.NoAccess)
            : FeatureState.NoAccess;

    public void SetPlayerFeatureState(CCSPlayerController player, string feature, FeatureState newState)
    {
        if (!_vipCore.Users.TryGetValue(VipCore.GetPlayerSteamId(player), out var user))
            throw new InvalidOperationException("player not found");

        if (!user.FeatureState.TryGetValue(feature, out var oldState))
            throw new InvalidOperationException("feature not found");

        if (oldState == newState) return;
        user.FeatureState[feature] = newState;
        PlayerFeatureStateSet?.Invoke(player, feature, newState);
    }

    public void DisableAllFeatures()
    {
        _vipCore.ForcedDisabledFeatures.Clear();

        foreach (var feature in _vipCore.Features.Keys)
            _vipCore.ForcedDisabledFeatures.Add(feature);

        NotifyFeatureAvailabilityChanged();
    }

    public void EnableAllFeatures()
    {
        if (_vipCore.ForcedDisabledFeatures.Count == 0) return;
        _vipCore.ForcedDisabledFeatures.Clear();
        NotifyFeatureAvailabilityChanged();
    }

    public bool IsClientVip(CCSPlayerController player)
    {
        return _vipCore.IsPlayerVip(player) && _vipCore.IsCoreEnableConVar.Value;
    }

    public bool PlayerHasFeature(CCSPlayerController player, string feature)
    {
        if (_vipCore.ForcedDisabledFeatures.Contains(feature)) return false;

        if (!_vipCore.Users.TryGetValue(VipCore.GetPlayerSteamId(player), out var user)) return false;

        if (user is null or { group: null }) return false;

        if (!_vipCore.Config.Groups.TryGetValue(user.group, out var vipGroup)) return false;

        return vipGroup.HasFeature(feature);
    }

    public string GetClientVipGroup(CCSPlayerController player)
    {
        if (!_vipCore.Users.TryGetValue(VipCore.GetPlayerSteamId(player), out var user))
            throw new InvalidOperationException("player not found");

        return user.group;
    }

    public string[] GetVipGroups()
    {
        var groups = _vipCore.Config.Groups;
        if (groups.Count == 0)
            return [];

        return groups.Keys.ToArray();
    }

    public void UpdateClientVip(CCSPlayerController player, string name = "", string group = "", int time = -1)
    {
        var steamId = new SteamID(VipCore.GetPlayerSteamId(player));
        _vipCore.InvalidateVipOperation(player.Slot);

        Task.Run(() => _vipCore.Database.UpdateUserVip(steamId.AccountId, name, group, time));

        var user = _vipCore.Users.GetOrAdd(steamId.SteamId64, _ =>
            _vipCore.CreateNewUser(steamId.AccountId, name, group, time));
        if (name.Length > 0) user.name = name;
        if (group.Length > 0) user.group = group;
        if (time >= 0) user.expires = time == 0 ? 0 : _vipCore.CalculateEndTimeInSeconds(time);
        _vipCore.SetClientFeature(steamId.SteamId64, user.group);
        OnPlayerLoaded(player, user.group);
    }

    public void SetClientVip(CCSPlayerController player, string group, int time)
    {
        var name = player.PlayerName;

        var authSteamId = player.AuthorizedSteamID;
        if (authSteamId == null)
        {
            _vipCore.Logger.LogError($"AuthorizedSteamId is null");
            return;
        }

        var operation = _vipCore.BeginVipOperation(player.Slot, authSteamId.SteamId64);
        var user = _vipCore.CreateNewUser(authSteamId.AccountId, name, group, time);
        _ = Task.Run(() => SetClientVipAsync(operation, user));
    }

    private async Task SetClientVipAsync(VipCore.PlayerOperation operation, User user)
    {
        try
        {
            if (!await _vipCore.Database.UpdateUserInDb(user)) return;

            await Server.NextFrameAsync(() =>
            {
                if (_vipCore.ResolveOperation(operation) is not { } player ||
                    !_vipCore.Users.TryGetValue(operation.SteamId, out var previous) ||
                    !_vipCore.Users.TryUpdate(operation.SteamId, user, previous)) return;
                _vipCore.SetClientFeature(operation.SteamId, user.group);
                OnPlayerLoaded(player, user.group);
            });
        }
        catch (Exception ex)
        {
            _vipCore.Logger.LogError(ex, "Failed to set VIP for account {AccountId}", user.account_id);
        }
    }

    public void GiveClientTemporaryVip(CCSPlayerController player, string group, int time)
    {
        GiveClientVip(player, group, time, true);
    }

    public void GiveClientVip(CCSPlayerController player, string group, int time)
    {
        GiveClientVip(player, group, time, false);
    }

    private void GiveClientVip(CCSPlayerController player, string group, int time, bool isTemporary)
    {
        if (IsClientVip(player))
            throw new Exception($"Player {player.PlayerName} already has a VIP");

        var name = player.PlayerName;

        var authSteamId = player.AuthorizedSteamID;
        if (authSteamId == null)
        {
            _vipCore.Logger.LogError($"AuthorizedSteamId is null");
            return;
        }

        var accountId = authSteamId.AccountId;
        var steamId64 = authSteamId.SteamId64;

        var user = _vipCore.CreateNewUser(accountId, name, group, time);
        _vipCore.InvalidateVipOperation(player.Slot);
        _vipCore.Users.TryAdd(steamId64, user);
        _vipCore.SetClientFeature(steamId64, group);
        _vipCore.IsClientVip[player.Slot] = true;
        OnPlayerLoaded(player, group);

        if (!isTemporary)
        {
            var snapshot = user.CopyDatabaseFields();
            _ = Task.Run(() => _vipCore.Database.AddUserToDb(snapshot));
        }
    }

    public void RemoveClientVip(CCSPlayerController player)
    {
        var steamId = new SteamID(VipCore.GetPlayerSteamId(player));

        if (!_vipCore.Users.TryGetValue(steamId.SteamId64, out var user))
            throw new InvalidOperationException("player not found");

        _vipCore.InvalidateVipOperation(player.Slot);
        OnPlayerRemoved(player, user.group);
        _vipCore.IsClientVip[player.Slot] = false;
        _vipCore.Users.TryRemove(new KeyValuePair<ulong, User>(steamId.SteamId64, user));
        var accountId = steamId.AccountId;
        _ = Task.Run(() => _vipCore.Database.RemoveUserFromDb(accountId));
    }

    public void PrintToChat(CCSPlayerController player, string message)
    {
        _vipCore.PrintToChat(player, message);
    }

    public void PrintToChatAll(string message)
    {
        _vipCore.PrintToChatAll(message);
    }

    public bool IsPistolRound()
    {
        var gamerules = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").First().GameRules;
        var halftime = ConVar.Find("mp_halftime")!.GetPrimitiveValue<bool>();
        var maxrounds = ConVar.Find("mp_maxrounds")!.GetPrimitiveValue<int>();

        if (gamerules == null) return false;
        return gamerules.TotalRoundsPlayed == 0 || (halftime && maxrounds / 2 == gamerules.TotalRoundsPlayed) ||
               gamerules.GameRestart;
    }

    // public void Startup()
    // {
    //     OnCoreReady?.Invoke();
    // }

    public void PlayerSpawn(CCSPlayerController player)
    {
        OnPlayerSpawn?.Invoke(player);
    }

    public void OnPlayerLoaded(CCSPlayerController player, string group)
    {
        PlayerLoaded?.Invoke(player, group);
    }

    public void OnPlayerRemoved(CCSPlayerController player, string group)
    {
        PlayerRemoved?.Invoke(player, group);
    }

    public HookResult? PlayerUseFeature(CCSPlayerController player, string feature, FeatureState state,
        FeatureType type)
    {
        return OnPlayerUseFeature?.Invoke(player, feature, state, type);
    }

    public T GetFeatureValue<T>(CCSPlayerController player, string feature) =>
        GetFeatureValue<T>(VipCore.GetPlayerSteamId(player), feature);

    internal T GetFeatureValue<T>(ulong steamId, string feature)
    {
        if (!_vipCore.Users.TryGetValue(steamId, out var user))
            throw new InvalidOperationException("User not found.");

        if (_vipCore.Config.Groups.TryGetValue(user.group, out var vipGroup))
        {
            if (vipGroup.Values.TryGetValue(feature, out var value))
            {
                if (_vipCore.CoreConfig.VipLogging)
                    LogFeatureRead(_vipCore.Logger, feature, value, null);
                try
                {
                    if (typeof(T) == typeof(string) && value is JsonElement { ValueKind: JsonValueKind.String })
                    {
                        var parsed = _stringValues.GetValue(value, static raw => ReadString((JsonElement)raw)!);
                        return Unsafe.As<string, T>(ref parsed);
                    }

                    return ReadJsonValue<T>((JsonElement)value);
                }
                catch (JsonException)
                {
                    _vipCore.PrintLogError(
                        "Failed to deserialize feature '{feature}' value: {value}", feature, value);
                    throw new JsonException($"Failed to deserialize feature '{feature}' value: {value}");
                }
            }
        }

        _vipCore.PrintLogError("Feature not found, returning default value: {empty}", "Empty");
        throw new KeyNotFoundException($"Feature '{feature}' not found.");
    }

    private T ReadJsonValue<T>(JsonElement element)
    {
        // Keep the serializer on mismatched types so callers get the original errors.
        if (typeof(T) == typeof(int) && element.ValueKind == JsonValueKind.Number &&
            element.TryGetInt32(out var integer))
            return Unsafe.As<int, T>(ref integer);
        if (typeof(T) == typeof(float) && element.ValueKind == JsonValueKind.Number &&
            element.TryGetSingle(out var number))
            return Unsafe.As<float, T>(ref number);
        if (typeof(T) == typeof(bool) && element.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            var boolean = element.ValueKind == JsonValueKind.True;
            return Unsafe.As<bool, T>(ref boolean);
        }
        if (typeof(T) == typeof(string) && element.ValueKind is JsonValueKind.String or JsonValueKind.Null)
        {
            var value = ReadString(element);
            return Unsafe.As<string?, T>(ref value);
        }
        if (typeof(T) == typeof(JsonElement) && element.ValueKind != JsonValueKind.Undefined)
        {
            var value = element.Clone();
            return Unsafe.As<JsonElement, T>(ref value);
        }

        return element.Deserialize<T>(_jsonSerializerOptions)!;
    }

    private static string? ReadString(JsonElement element)
    {
        try
        {
            return element.GetString();
        }
        catch (InvalidOperationException)
        {
            // The serializer reports malformed escaped strings as JsonException.
            return element.Deserialize<string>();
        }
    }

    public T LoadConfig<T>(string name, string path)
    {
        var configFilePath = Path.Combine(path, $"{name}.json");

        if (!File.Exists(configFilePath))
        {
            var defaultConfig = Activator.CreateInstance<T>();

            File.WriteAllText(configFilePath,
                JsonSerializer.Serialize(defaultConfig, _jsonSerializerOptions));
            return defaultConfig;
        }

        var configJson = File.ReadAllText(configFilePath);
        var config = JsonSerializer.Deserialize<T>(configJson, _jsonSerializerOptions);

        if (config == null)
            throw new FileNotFoundException($"File {name}.json not found or cannot be deserialized");

        return config;
    }

    public T LoadConfig<T>(string name)
    {
        return LoadConfig<T>(name, ModulesConfigDirectory);
    }

    public IMenu CreateMenu(string title)
    {
        return _vipCore.CoreConfig.UseCenterHtmlMenu ? new CenterHtmlMenu(title, _vipCore) : new ChatMenu(title);
    }

    public void SetPlayerCookie<T>(ulong steamId64, string key, T value)
    {
        if (!_playersCookie.TryGetValue(steamId64, out var cookie))
        {
            cookie = new PlayerCookie
            {
                SteamId64 = steamId64,
                Features = new Dictionary<string, object>()
            };

            _playersCookie[steamId64] = cookie;
        }

        cookie.Features[key] = value!;
    }

    public T GetPlayerCookie<T>(ulong steamId64, string key)
    {
        if (_playersCookie.TryGetValue(steamId64, out var cookie) &&
            cookie.Features.TryGetValue(key, out var featureValue))
        {
            try
            {
                switch (featureValue)
                {
                    case T typedValue:
                        return typedValue;
                    case JsonElement jsonElement:
                        return ReadJsonValue<T>(jsonElement);
                }

                var jsonString = featureValue.ToString();
                if (jsonString != null)
                {
                    return JsonSerializer.Deserialize<T>(jsonString, _jsonSerializerOptions)!;
                }
            }
            catch (Exception e)
            {
                _vipCore.PrintLogError($"Failed to deserialize cookie value: {key}, {e}");
            }
        }

        return default!;
    }


    public void LoadCookies()
    {
        var filePath = Path.Combine(CoreConfigDirectory, "vip_core_cookie.json");

        if (!File.Exists(filePath))
        {
            File.WriteAllText(filePath, "[]");
            return;
        }

        var fileContent = File.ReadAllText(filePath);
        var cookies = JsonSerializer.Deserialize<List<PlayerCookie>>(fileContent, _jsonSerializerOptions);

        if (cookies != null)
        {
            _playersCookie = cookies.ToDictionary(c => c.SteamId64, c => c);
        }
    }

    public void SaveCookies()
    {
        var filePath = Path.Combine(CoreConfigDirectory, "vip_core_cookie.json");

        // Serialize before opening the file, so a failed converter leaves the previous file intact.
        var json = JsonSerializer.SerializeToUtf8Bytes(_playersCookie.Values, _jsonSerializerOptions);
        File.WriteAllBytes(filePath, json);
    }
}
