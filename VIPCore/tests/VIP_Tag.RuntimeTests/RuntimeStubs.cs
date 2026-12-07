using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using CS2_SimpleAdminApi;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

namespace CounterStrikeSharp.API
{
    public static class Server
    {
        public static int MaxPlayers => Utilities.Slots.Length;
        public static readonly Queue<Action> Pending = new();
        public static string? Broadcast;
        public static int Reloads;
        public static void NextWorldUpdate(Action callback) => Pending.Enqueue(callback);
        public static void ExecuteCommand(string command) => Reloads++;
        public static void PrintToChatAll(string line) => Broadcast = line;
        public static void Drain()
        {
            while (Pending.TryDequeue(out var callback)) callback();
        }
    }

    public static class Utilities
    {
        public static readonly CCSPlayerController?[] Slots = new CCSPlayerController?[64];
        public static int Dirty;
        public static CCSPlayerController? GetPlayerFromSlot(int slot) => Slots[slot];
        public static List<CCSPlayerController> GetPlayers()
        {
            var players = new List<CCSPlayerController>();
            for (var slot = 0; slot < Server.MaxPlayers; slot++)
                if (GetPlayerFromSlot(slot) is { IsValid: true, Connected: PlayerConnectedState.Connected } player)
                    players.Add(player);
            return players;
        }
        public static void SetStateChanged(CCSPlayerController player, string type, string field) => Dirty++;
    }
}

namespace CounterStrikeSharp.API.Core
{
    public enum HookResult { Continue, Handled }
    public enum HookMode { Pre }
    public enum PlayerConnectedState { Connected, Disconnected }
    public class BasePlugin
    {
        public virtual string ModuleName => "";
        public virtual string ModuleAuthor => "";
        public virtual string ModuleVersion => "";
        public virtual void Load(bool hotReload) { }
        public virtual void OnAllPluginsLoaded(bool hotReload) { }
        public virtual void Unload(bool hotReload) { }
        public string ModuleDirectory { get; set; } = Path.GetTempPath();
        public object Logger { get; } = new();
        public Dictionary<string, Func<CCSPlayerController?, CommandInfo, HookResult>> Commands { get; } = new();
        public readonly List<Modules.Timers.Timer> Timers = new();
        public void AddCommandListener(string name, Func<CCSPlayerController?, CommandInfo, HookResult> callback,
            HookMode mode) => Commands.Add(name, callback);
        public Modules.Timers.Timer AddTimer(float period, Action callback, Modules.Timers.TimerFlags flags)
        {
            var timer = new Modules.Timers.Timer(callback);
            Timers.Add(timer);
            return timer;
        }
    }
    public static class CoreConfig
    {
        public static string[] PublicChatTrigger = ["!"];
        public static string[] SilentChatTrigger = ["/", "::"];
    }
    public sealed class CCSPlayerController
    {
        public bool IsValid { get; set; } = true;
        public bool IsBot { get; set; }
        public bool IsHLTV { get; set; }
        public PlayerConnectedState Connected { get; set; }
        public ulong SteamID { get; init; }
        public nint Handle => (nint)SteamID;
        public int Slot => (int)SteamID - 1;
        public SteamIdentity? AuthorizedSteamID { get; set; }
        public string PlayerName { get; init; } = "Тестер";
        public string Group { get; set; } = "PREMIUM";
        private CsTeam _team;
        public int TeamReads;
        public CsTeam Team { get { TeamReads++; return _team; } set => _team = value; }
        private string _clan = "";
        public int ClanWrites;
        public string Clan { get => _clan; set { ClanWrites++; _clan = value; } }
        public string? Chat;
        public void PrintToChat(string line) => Chat = line;
    }
    public sealed record SteamIdentity(ulong SteamId64);
}

namespace CounterStrikeSharp.API.Core.Capabilities
{
    public sealed class PluginCapability<T>(string name)
    {
        public static Dictionary<string, T> Providers { get; } = new();
        public T Get() => Providers[name];
    }
}
namespace CounterStrikeSharp.API.Modules.Commands
{
    public sealed record CommandInfo(string Message) { public string GetArg(int index) => Message; }
}
namespace CounterStrikeSharp.API.Modules.Timers
{
    public enum TimerFlags { REPEAT }
    public sealed record Timer(Action Callback)
    {
        public bool Killed;
        public void Kill() => Killed = true;
    }
}
namespace CounterStrikeSharp.API.Modules.Utils
{
    public enum CsTeam { None, Spectator, Terrorist, CounterTerrorist }
    public static class ChatColors
    {
        public const char Default = (char)1;
        public const char White = (char)2;
        public const char DarkRed = (char)3;
        public const char Green = (char)4;
        public const char LightYellow = (char)5;
        public const char LightBlue = (char)6;
        public const char Olive = (char)7;
        public const char Lime = (char)8;
        public const char Red = (char)9;
        public const char LightPurple = (char)10;
        public const char Purple = (char)11;
        public const char Grey = (char)12;
        public const char Yellow = (char)13;
        public const char Gold = (char)14;
        public const char Silver = (char)15;
        public const char Blue = (char)16;
        public const char DarkBlue = (char)17;
        public const char BlueGrey = (char)18;
        public const char Magenta = (char)19;
        public const char LightRed = (char)20;
        public const char Orange = (char)21;
        public static char ForTeam(CsTeam team) => team switch
        {
            CsTeam.Terrorist => Gold,
            CsTeam.CounterTerrorist => Blue,
            _ => Default
        };
    }
}
namespace Microsoft.Extensions.Logging
{
    public static class LoggerExtensions
    {
        public static void LogInformation(this object logger, string message, params object[] args) { }
        public static void LogWarning(this object logger, string message) { }
    }
}
namespace CS2_SimpleAdmin.Infrastructure
{
    internal static class ChatGuard
    {
        internal static bool MayPublish(CCSPlayerController player)
        {
            var admin = (SimpleAdmin)ICS2_SimpleAdminApi.PluginCapability.Get();
            return admin.LastAllowed = admin.Ready && !IsActive(PenaltyType.Gag) && !IsActive(PenaltyType.Silence);

            bool IsActive(PenaltyType type)
            {
                if (!admin.Status.TryGetValue(type, out var penalties)) return false;
                foreach (var penalty in penalties)
                    if (penalty.Duration == 0 || (admin.OnlineTime ? !penalty.Passed : penalty.EndDateTime > DateTime.UtcNow))
                        return true;
                return false;
            }
        }
    }
}
namespace CS2_SimpleAdminApi
{
    public enum PenaltyType { Mute, Gag, Silence }
    public interface ICS2_SimpleAdminApi
    {
        static PluginCapability<ICS2_SimpleAdminApi> PluginCapability { get; } = new("simpleadmin:api");
        Dictionary<PenaltyType, List<(DateTime EndDateTime, int Duration, bool Passed)>>
            GetPlayerMuteStatus(CCSPlayerController player);
    }
}
namespace VipCoreApi
{
    public interface IVipCoreApi
    {
        enum FeatureType { Toggle, Selectable }
        enum FeatureState { Enabled, Disabled, NoAccess }
        event Action? OnCoreReady;
        event Action<CCSPlayerController>? OnPlayerSpawn;
        event Action<CCSPlayerController, string>? PlayerLoaded;
        event Action<CCSPlayerController, string>? PlayerRemoved;
        void RegisterFeature(VipFeatureBase feature, FeatureType type);
        void UnRegisterFeature(VipFeatureBase feature);
        bool IsClientVip(CCSPlayerController player);
        bool PlayerHasFeature(CCSPlayerController player, string feature);
        FeatureState GetPlayerFeatureState(CCSPlayerController player, string feature);
        string GetClientVipGroup(CCSPlayerController player);
        T GetFeatureValue<T>(CCSPlayerController player, string feature);
        T GetPlayerCookie<T>(ulong steamId, string key);
        void SetPlayerCookie<T>(ulong steamId, string key, T value);
        TestMenu CreateMenu(string title);
    }

    public abstract class VipFeatureBase
    {
        private readonly IVipCoreApi _api;
        protected VipFeatureBase(IVipCoreApi api)
        {
            _api = api;
            api.OnPlayerSpawn += OnPlayerSpawn;
            api.PlayerLoaded += OnPlayerLoaded;
            api.PlayerRemoved += OnPlayerRemoved;
        }
        public abstract string Feature { get; }
        public virtual void OnPlayerSpawn(CCSPlayerController player) { }
        public virtual void OnPlayerLoaded(CCSPlayerController player, string group) { }
        public virtual void OnPlayerRemoved(CCSPlayerController player, string group) { }
        public virtual void OnSelectItem(CCSPlayerController player, FeatureState state) { }
        protected bool PlayerHasFeature(CCSPlayerController player) => _api.PlayerHasFeature(player, Feature);
        protected FeatureState GetPlayerFeatureState(CCSPlayerController player) =>
            _api.GetPlayerFeatureState(player, Feature);
        protected T GetFeatureValue<T>(CCSPlayerController player) => _api.GetFeatureValue<T>(player, Feature);
        protected T GetPlayerCookie<T>(ulong steamId, string key) => _api.GetPlayerCookie<T>(steamId, key);
        protected void SetPlayerCookie<T>(ulong steamId, string key, T value) => _api.SetPlayerCookie(steamId, key, value);
        protected TestMenu CreateMenu(string title) => _api.CreateMenu(title);
    }

    public sealed class TestMenu
    {
        public Dictionary<string, Action<CCSPlayerController, object?>> Options { get; } = new();
        public void AddMenuOption(string label, Action<CCSPlayerController, object?> callback) => Options.Add(label, callback);
        public void Open(CCSPlayerController player) { }
    }
}
