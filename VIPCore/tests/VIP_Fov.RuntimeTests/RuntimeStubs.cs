using System.Text.Json;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Menu;
using CounterStrikeSharp.API.Modules.Commands;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

namespace CounterStrikeSharp.API
{
    public static class Utilities
    {
        public static void SetStateChanged(CCSPlayerController player, string className, string fieldName)
        {
            if (className != "CBasePlayerController" || fieldName != "m_iDesiredFOV")
                throw new ArgumentException("Expected the replicated DesiredFOV field.");
            player.NetworkMarks++;
        }
    }
}

namespace CounterStrikeSharp.API.Core
{
    public static class Listeners
    {
        public delegate void OnClientDisconnect(int playerSlot);
    }

    // The old event is included so the same measurement driver can run against v1.0.1.
    public enum HookResult { Continue }
    public enum HookMode { Post }
    public sealed class GameEventInfo;
    public sealed class EventPlayerDisconnect { public CCSPlayerController? Userid { get; init; } }

    public abstract class BasePlugin
    {
        private readonly Dictionary<Type, Delegate> _listeners = [];
        public int ListenerCount => _listeners.Count;
        private Func<CCSPlayerController?, CommandInfo, HookResult>? _reload;
        public bool ListensForReload => _reload != null;
        public void AddCommandListener(string cmd, Func<CCSPlayerController?, CommandInfo, HookResult> callback, HookMode mode)
        {
            if (cmd != "css_vip_reload" || mode != HookMode.Post) throw new ArgumentException(cmd);
            _reload += callback;
        }
        public void RemoveCommandListener(string cmd, Func<CCSPlayerController?, CommandInfo, HookResult> callback, HookMode mode) =>
            _reload -= callback;
        public void ReloadConfig() => _reload?.Invoke(null, new());
        public abstract string ModuleAuthor { get; }
        public abstract string ModuleName { get; }
        public abstract string ModuleVersion { get; }
        public virtual void OnAllPluginsLoaded(bool hotReload) { }
        public virtual void Unload(bool hotReload) { }

        public void RegisterListener<T>(T listener) where T : Delegate => _listeners.Add(typeof(T), listener);

        public void RemoveListener<T>(T listener) where T : Delegate
        {
            if (_listeners.GetValueOrDefault(typeof(T)) == (Delegate)listener)
                _listeners.Remove(typeof(T));
        }

        public void RegisterEventHandler<T>(Func<T, GameEventInfo, HookResult> handler) =>
            _listeners.Add(typeof(T), handler);

        public void Disconnect(int slot) =>
            ((Listeners.OnClientDisconnect?)_listeners.GetValueOrDefault(typeof(Listeners.OnClientDisconnect)))?.Invoke(slot);
    }

    public sealed record AuthorizedId(ulong SteamId64);
    public sealed class CCSPlayerController(int slot, ulong steamId)
    {
        private uint _desiredFov = 90;

        public int Slot { get; } = slot;
        public AuthorizedId? AuthorizedSteamID { get; init; }
        public int SteamIdReads { get; private set; }
        public ulong SteamID
        {
            get
            {
                SteamIdReads++;
                return steamId;
            }
        }

        public ref uint DesiredFOV => ref _desiredFov;
        public int NetworkMarks { get; set; }
        public List<string> Chat { get; } = [];
    }
}

namespace CounterStrikeSharp.API.Core.Capabilities
{
    public sealed class PluginCapability<T>(string name) where T : class
    {
        public static Dictionary<string, Func<T?>> Providers { get; } = [];
        public T? Get() => Providers[name]();
    }
}

namespace CounterStrikeSharp.API.Modules.Commands { public sealed class CommandInfo; }
namespace CounterStrikeSharp.API.Modules.Admin
{
    public static class AdminManager
    {
        public static bool PlayerHasPermissions(CCSPlayerController player, string permission) => false;
    }
}

namespace CounterStrikeSharp.API.Modules.Menu
{
    internal sealed record MenuOption(string Text, Action<CCSPlayerController, MenuOption> Select, bool Disabled);

    internal sealed class TestMenu
    {
        public List<MenuOption> Options { get; } = [];
        public CCSPlayerController? Owner { get; private set; }
        public void AddMenuOption(string text, Action<CCSPlayerController, MenuOption> select, bool disabled) =>
            Options.Add(new MenuOption(text, select, disabled));

        public void Open(CCSPlayerController player) => Owner = player;

        public void Select(string text, CCSPlayerController player)
        {
            var option = Options.Single(option => option.Text == text);
            if (option.Disabled) throw new InvalidOperationException("Menu option is disabled.");
            option.Select(player, option);
        }
    }
}

namespace VipCoreApi
{
    public interface IVipCoreApi
    {
        enum FeatureState { Enabled }
        enum FeatureType { Selectable }

        event Action<CCSPlayerController>? OnPlayerSpawn;
        event Action<CCSPlayerController, string>? PlayerLoaded;
        event Action<CCSPlayerController, string>? PlayerRemoved;
        void RegisterFeature(VipFeatureBase feature, FeatureType type);
        void UnRegisterFeature(VipFeatureBase feature);
        IEnumerable<(string feature, object value)> GetAllRegisteredFeatures();
    }

    public abstract class VipFeatureBase
    {
        protected VipFeatureBase(IVipCoreApi api)
        {
            Api = api;
            api.OnPlayerSpawn += OnPlayerSpawn;
            api.PlayerLoaded += OnPlayerLoaded;
            api.PlayerRemoved += OnPlayerRemoved;
        }

        public IVipCoreApi Api { get; set; }
        private TestApi Boundary => (TestApi)Api;
        public abstract string Feature { get; }
        public virtual void OnPlayerSpawn(CCSPlayerController player) { }
        public virtual void OnPlayerLoaded(CCSPlayerController player, string group) { }
        public virtual void OnPlayerRemoved(CCSPlayerController player, string group) { }
        public virtual void OnSelectItem(CCSPlayerController player, FeatureState state) { }

        public bool IsClientVip(CCSPlayerController player) => Boundary.IsVip();
        public bool PlayerHasFeature(CCSPlayerController player) => Boundary.HasFeature();
        public T GetPlayerCookie<T>(ulong id, string key) => Boundary.ReadCookie<T>(id, key);
        public void SetPlayerCookie<T>(ulong id, string key, T value) => Boundary.WriteCookie(id, key, value);
        public T GetFeatureValue<T>(CCSPlayerController player) => (T)(object)Boundary.ReadOptions();
        private protected TestMenu CreateMenu(string title) => Boundary.Menu = new TestMenu();
        public string GetTranslatedText(string key, params object[] args) =>
            args.Length == 0 ? key : $"{key} {args[0]}";

        public void PrintToChat(CCSPlayerController player, string message) => player.Chat.Add(message);
    }
}

internal sealed class TestApi : IVipCoreApi
{
    public event Action<CCSPlayerController>? OnPlayerSpawn;
    public event Action<CCSPlayerController, string>? PlayerLoaded;
    public event Action<CCSPlayerController, string>? PlayerRemoved;

    public (int Spawn, int Loaded, int Removed) Subscribers =>
        (OnPlayerSpawn?.GetInvocationList().Length ?? 0, PlayerLoaded?.GetInvocationList().Length ?? 0,
            PlayerRemoved?.GetInvocationList().Length ?? 0);

    public Dictionary<ulong, object> Cookies { get; } = [];
    public List<int> Options { get; } = [80, 120, 137, 0];
    public int OptionReads { get; private set; }
    public List<int> ReadOptions() { OptionReads++; return Options; }
    public VipFeatureBase? Registered { get; private set; }
    public TestMenu? Menu { get; set; }
    public bool FailRegistration { get; set; }
    public bool ActiveVip { get; set; } = true;
    public bool Access { get; set; } = true;
    public bool ForcedDisabled { get; set; }
    public int SpawnCalls { get; private set; }
    public int VipChecks { get; private set; }
    public int CookieReads { get; private set; }
    public int CookieWrites { get; private set; }

    public void Spawn(CCSPlayerController player)
    {
        SpawnCalls += Subscribers.Spawn;
        OnPlayerSpawn?.Invoke(player);
    }
    public void Load(CCSPlayerController player) => PlayerLoaded?.Invoke(player, "test");
    public void Remove(CCSPlayerController player) => PlayerRemoved?.Invoke(player, "test");
    public TestMenu OpenMenu(CCSPlayerController player)
    {
        Registered!.OnSelectItem(player, FeatureState.Enabled);
        return Menu!;
    }

    public void RegisterFeature(VipFeatureBase feature, FeatureType type)
    {
        if (feature.Feature != "Fov" || type != FeatureType.Selectable)
            throw new ArgumentException("Expected the selectable Fov feature.");
        Registered ??= feature;
        if (FailRegistration) throw new InvalidOperationException("Registration failed.");
    }

    public void UnRegisterFeature(VipFeatureBase feature)
    {
        if (ReferenceEquals(Registered, feature)) Registered = null;
    }

    public IEnumerable<(string feature, object value)> GetAllRegisteredFeatures()
    {
        if (Registered is { } feature) yield return (feature.Feature, Options);
    }

    public bool IsVip()
    {
        VipChecks++;
        return ActiveVip;
    }

    public bool HasFeature()
    {
        return Access && !ForcedDisabled;
    }

    public T ReadCookie<T>(ulong id, string key)
    {
        CheckCookieKey(key);
        CookieReads++;
        return Cookies.GetValueOrDefault(id) switch
        {
            T typed => typed,
            JsonElement json => json.Deserialize<T>()!,
            uint numeric when typeof(T) == typeof(int) && numeric <= int.MaxValue => (T)(object)(int)numeric,
            _ => default!
        };
    }

    public void WriteCookie<T>(ulong id, string key, T value)
    {
        CheckCookieKey(key);
        if (value is not uint numeric) throw new ArgumentException("Expected a uint FOV.");
        CookieWrites++;
        Cookies[id] = numeric;
    }

    private static void CheckCookieKey(string key)
    {
        if (key != "player_fov") throw new ArgumentException("Expected the player_fov cookie.");
    }
}
