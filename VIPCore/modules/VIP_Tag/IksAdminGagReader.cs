using System.Collections;
using System.Linq.Expressions;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;

namespace VIP_Tag;

/// <summary>Reads optional Iks_Admin chat penalties without referencing IksAdminApi.dll.</summary>
public sealed class IksAdminGagReader
{
    private readonly object _api;
    private readonly Func<object, IList> _comms;
    private readonly Func<object, string?> _steamId;
    private readonly Func<object, int> _muteType;
    private readonly Func<object, bool> _isExpired;
    private readonly Func<object, bool> _isUnbanned;

    private IksAdminGagReader(object api, Type apiType)
    {
        _api = api;
        var commsType = apiType.GetProperty("Comms")!.PropertyType;
        var recordType = commsType.GetGenericArguments()[0];
        _comms = CompileGetter<IList>(apiType, "Comms");
        _steamId = CompileGetter<string?>(recordType, "SteamId");
        _muteType = CompileGetter<int>(recordType, "MuteType");
        _isExpired = CompileGetter<bool>(recordType, "IsExpired");
        _isUnbanned = CompileGetter<bool>(recordType, "IsUnbanned");
    }

    public static IksAdminGagReader? TryCreate()
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.GetName().Name != "IksAdminApi") continue;

            try
            {
                var apiType = assembly.GetType("IksAdminApi.IIksAdminApi");
                if (apiType == null) continue;
                var capabilityType = typeof(PluginCapability<>).MakeGenericType(apiType);
                var capability = Activator.CreateInstance(capabilityType, "iksadmin:core");
                var api = capabilityType.GetMethod("Get")!.Invoke(capability, null);
                if (api != null) return new IksAdminGagReader(api, apiType);
            }
            catch (Exception)
            {
                // Optional provider. Another load context may contain the registered API.
            }
        }

        return null;
    }

    public bool IsGaggedOrSilenced(CCSPlayerController player) => GetGagStatus(player) == true;

    internal bool? GetGagStatus(CCSPlayerController player)
    {
        try
        {
            var steamId = (player.AuthorizedSteamID?.SteamId64 ?? player.SteamID).ToString();
            var comms = _comms(_api);
            for (var index = 0; index < comms.Count; index++)
            {
                if (comms[index] is { } comm && _steamId(comm) == steamId &&
                    _muteType(comm) is 1 or 2 && !_isExpired(comm) && !_isUnbanned(comm))
                    return true;
            }
        }
        catch (Exception)
        {
            return null;
        }

        return false;
    }

    private static Func<object, T> CompileGetter<T>(Type owner, string property)
    {
        var instance = Expression.Parameter(typeof(object));
        var member = Expression.Property(Expression.Convert(instance, owner), property);
        return Expression.Lambda<Func<object, T>>(Expression.Convert(member, typeof(T)), instance).Compile();
    }
}
