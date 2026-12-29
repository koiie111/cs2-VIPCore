using System.Reflection;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Menu;
using FourIll.UI.Contracts;
using VIPCore;
using VipCoreApi;

namespace VIP_MenuFallback;

// Temporary compatibility module for the already loaded integrated core. Replacing
// that core would orphan the API instances held by the other VIP modules.
public sealed class MenuFallback : BasePlugin
{
    public override string ModuleName => "[VIP] Menu Fallback";
    public override string ModuleVersion => "1.0.0";
    private const string Affected = "1.0.0+d66b08eb1d2f43d699f226194a46c2dacd7886a8";
    private readonly PluginCapability<IVipCoreApi> _core = new("vipcore:core");
    private IVipCoreApi? _api;
    private int _opened;

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        if (_api != null) return;
        var version = Ui.VipRead?.Method.Module.Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (version != Affected || Ui.VipSelect == null || _core.Get() is not { } api) return;
        _api = api;
        AddCommandListener("css_vip", Command);
        AddCommandListener("say", Chat);
        AddCommandListener("say_team", TeamChat);
        AddCommand("css_vip_menu_status", "VIP menu routing (server only)", (player, info) =>
        {
            if (player != null) return;
            var menu = api.CreateMenu("VIP");
            info.ReplyToCommand($"VIP route native={Ui.Host?.HandlesNotices == true} " +
                $"provider={Ui.VipRead != null && Ui.VipSelect != null} fallback={menu.GetType().Name} opened={_opened}");
        });
    }

    public override void Unload(bool hotReload) => _api = null;

    // CSS tracks listeners by delegate. Use distinct handlers for the two chat channels.
    private HookResult TeamChat(CCSPlayerController? player, CommandInfo info) => Chat(player, info);

    private HookResult Chat(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || Ui.Host?.HandlesNotices == true) return HookResult.Continue;
        var text = info.ArgString.Trim('"', ' ');
        return IsShortcut(text) ? Command(player, info) : HookResult.Continue;
    }

    internal static bool IsShortcut(string text) => text.Length == 4 && text[0] is '!' or '/' &&
        text.AsSpan(1).Equals("vip", StringComparison.OrdinalIgnoreCase);

    private HookResult Command(CCSPlayerController? player, CommandInfo info)
    {
        if (_api == null || player is not { IsValid: true, IsBot: false } ||
            AdminManager.CommandIsOverriden("css_vip")) return HookResult.Continue;
        if (!VipMenuRoute.TryOpen(Ui.Host, player.SteamID))
            Open(player, new Viewer(player.SteamID, player.Slot, 0));
        return HookResult.Stop;
    }

    private void Open(CCSPlayerController player, Viewer viewer)
    {
        if (_api is not { } api) return;
        if (Ui.VipRead?.Invoke(viewer) is not { } snapshot)
        {
            api.PrintToChat(player, api.GetTranslatedText("vip.NoAccess"));
            return;
        }

        var menu = api.CreateMenu(api.GetTranslatedText("menu.Title", snapshot.Group));
        menu.PostSelectAction = PostSelectAction.Nothing;
        foreach (var (row, index) in snapshot.Rows.Select((row, i) => (row, i)))
        {
            var suffix = row.Enabled is bool on ? $" [{(on ? "Вкл" : "Выкл")}]" : "";
            menu.AddMenuOption(row.Name + suffix, (p, _) =>
            {
                if (!Current(p, viewer)) return;
                MenuManager.CloseActiveMenu(p);
                if (row.Choices != null) Choices(p, viewer, snapshot, index);
                else Select(p, viewer, snapshot, index, null);
            }, row.Locked);
        }
        menu.Open(player);
        _opened++;
    }

    private void Choices(CCSPlayerController player, Viewer viewer, VipOptions snapshot, int index)
    {
        if (_api == null) return;
        var row = snapshot.Rows[index];
        var menu = _api.CreateMenu(row.Name);
        menu.PostSelectAction = PostSelectAction.Nothing;
        foreach (var (item, i) in row.Choices!.Select((item, i) => (item, i)))
        {
            menu.AddMenuOption(item.Label + (item.Selected ? " ✓" : ""), (p, _) =>
            {
                if (!Current(p, viewer)) return;
                MenuManager.CloseActiveMenu(p);
                Select(p, viewer, snapshot, index, i);
            }, item.Disabled || item.Pending || item.CustomColor);
        }
        menu.Open(player);
    }

    private bool Current(CCSPlayerController p, Viewer viewer) => _api != null &&
        p is { IsValid: true, IsBot: false } && p.Slot == viewer.Slot && p.AuthorizedSteamID?.SteamId64 == viewer.SteamId;

    private void Select(CCSPlayerController p, Viewer viewer, VipOptions snapshot, int index, int? choice)
    {
        // The owner revalidates the session, feature revision, group, state and choices.
        var applied = Ui.VipSelect?.Invoke(viewer, snapshot, index, choice) == true;
        if ((!applied || snapshot.Rows[index].Enabled != null || choice != null) && Current(p, viewer))
            Open(p, viewer);
    }
}
