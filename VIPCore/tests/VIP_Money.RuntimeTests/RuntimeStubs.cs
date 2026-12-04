using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;

namespace CounterStrikeSharp.API
{
    internal static class Utilities
    {
        public static CCSGameRulesProxy? Proxy { get; set; }
        public static int Searches { get; set; }
        public static int Notifications { get; set; }

        public static IEnumerable<T> FindAllEntitiesByDesignerName<T>(string name) where T : class
        {
            if (name != "cs_gamerules") throw new ArgumentException(name);
            Searches++;
            if (Proxy is T proxy) yield return proxy;
        }

        public static void SetStateChanged(CCSPlayerController player, string className, string fieldName)
        {
            if (className != "CCSPlayerController_InGameMoneyServices" || fieldName != "m_iAccount")
                throw new InvalidOperationException("Unexpected network field");
            Notifications++;
        }
    }
}

namespace CounterStrikeSharp.API.Core
{
    public class BasePlugin
    {
        private Listeners.OnMapEnd? _mapEnd;
        public virtual string ModuleAuthor => "";
        public virtual string ModuleName => "";
        public virtual string ModuleVersion => "";
        public virtual void Load(bool hotReload) { }
        public virtual void OnAllPluginsLoaded(bool hotReload) { }
        public virtual void Unload(bool hotReload) { }
        public void RegisterListener<T>(T listener) where T : Delegate => _mapEnd = (Listeners.OnMapEnd)(Delegate)listener;
        public void EndMap() => _mapEnd?.Invoke();
    }

    public static class Listeners { public delegate void OnMapEnd(); }
    public sealed class CCSGameRulesProxy
    {
        public bool IsValid { get; set; } = true;
        public CCSGameRules? GameRules { get; set; } = new();
    }

    public sealed class CCSGameRules
    {
        public int TotalRoundsPlayed { get; set; } = 1;
        public bool GameRestart { get; set; }
    }

    public sealed class CCSPlayerController
    {
        public MoneyServices? Services { get; set; } = new();
        public int ServiceReads { get; private set; }
        public MoneyServices? InGameMoneyServices
        {
            get { ServiceReads++; return Services; }
        }
    }

    public sealed class MoneyServices
    {
        public int Balance;
        public int AccountLookups { get; private set; }
        public ref int Account
        {
            get { AccountLookups++; return ref Balance; }
        }
    }
}

namespace CounterStrikeSharp.API.Core.Capabilities
{
    public sealed class PluginCapability<T>(string name)
    {
        public static T? Provider { get; set; }
        public T? Get() => name == "vipcore:core" && Provider is { } api ? api : throw new KeyNotFoundException(name);
    }
}

namespace CounterStrikeSharp.API.Modules.Cvars
{
    internal abstract class ConVar
    {
        public static Dictionary<string, ConVar> Variables { get; } = new();
        public static List<string> Searches { get; } = new();
        public static ConVar? Find(string name)
        {
            Searches.Add(name);
            return Variables.GetValueOrDefault(name);
        }

        public ref T GetPrimitiveValue<T>() => ref ((TestConVar<T>)this).Value;
    }

    internal sealed class TestConVar<T>(T value) : ConVar { public T Value = value; }
}

namespace CounterStrikeSharp.API.Modules.Menu { public interface IMenu; }

namespace VipCoreApi
{
    using CounterStrikeSharp.API.Modules.Menu;

    public interface IVipCoreApi
    {
        public enum FeatureState { Enabled, Disabled, NoAccess }
        event Action<CCSPlayerController>? OnPlayerSpawn;
        event Action<CCSPlayerController, string>? PlayerLoaded;
        event Action<CCSPlayerController, string>? PlayerRemoved;
        void RegisterFeature(VipFeatureBase feature);
        void UnRegisterFeature(VipFeatureBase feature);
        IEnumerable<(string feature, object value)> GetAllRegisteredFeatures();
        bool PlayerHasFeature(CCSPlayerController player, string feature);
        FeatureState GetPlayerFeatureState(CCSPlayerController player, string feature);
        T GetFeatureValue<T>(CCSPlayerController player, string feature);
        string CoreConfigDirectory => throw new NotSupportedException();
        string ModulesConfigDirectory => throw new NotSupportedException();
        string GetDatabaseConnectionString => throw new NotSupportedException();
        bool IsClientVip(CCSPlayerController player) => throw new NotSupportedException();
        void SetPlayerFeatureState(CCSPlayerController player, string feature, FeatureState state) => throw new NotSupportedException();
        void DisableAllFeatures() => throw new NotSupportedException();
        void EnableAllFeatures() => throw new NotSupportedException();
        string GetClientVipGroup(CCSPlayerController player) => throw new NotSupportedException();
        string[] GetVipGroups() => throw new NotSupportedException();
        void UpdateClientVip(CCSPlayerController player, string name, string group, int time) => throw new NotSupportedException();
        void SetClientVip(CCSPlayerController player, string group, int time) => throw new NotSupportedException();
        void GiveClientVip(CCSPlayerController player, string group, int time) => throw new NotSupportedException();
        void GiveClientTemporaryVip(CCSPlayerController player, string group, int time) => throw new NotSupportedException();
        void RemoveClientVip(CCSPlayerController player) => throw new NotSupportedException();
        void SetPlayerCookie<T>(ulong steamId, string key, T value) => throw new NotSupportedException();
        T GetPlayerCookie<T>(ulong steamId, string key) => throw new NotSupportedException();
        T LoadConfig<T>(string name, string path) => throw new NotSupportedException();
        T LoadConfig<T>(string name) => throw new NotSupportedException();
        IMenu CreateMenu(string title) => throw new NotSupportedException();
        void PrintToChat(CCSPlayerController player, string message) => throw new NotSupportedException();
        void PrintToChatAll(string message) => throw new NotSupportedException();
        string GetTranslatedText(string name, params object[] args) => throw new NotSupportedException();
        bool IsPistolRound() => throw new NotSupportedException("Money should use its cached proxy.");
    }
}
