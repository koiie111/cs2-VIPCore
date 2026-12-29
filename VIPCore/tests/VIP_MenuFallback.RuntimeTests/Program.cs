using FourIll.UI.Contracts;
using VIP_MenuFallback;
using VIPCore;

static void Require(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException(name);
}

Require(!VipMenuRoute.TryOpen(null, 42), "no host");
var providerOnly = new Host(false, true);
Require(!VipMenuRoute.TryOpen(providerOnly, 42) && providerOnly.Calls == 0, "avoid missing screen");
var rejected = new Host(true, false);
Require(!VipMenuRoute.TryOpen(rejected, 42) && rejected.Calls == 1, "failed open falls back");
var ready = new Host(true, true);
Require(VipMenuRoute.TryOpen(ready, 42) && ready.Calls == 1, "native menu wins");
foreach (var value in new[] { "!vip", "/VIP", "!ViP" })
    Require(MenuFallback.IsShortcut(value), value);
foreach (var value in new[] { "", "vip", "!vips", "!viptest", "!vip_reload", "!vip add", "a!vip", "!vipsonline" })
    Require(!MenuFallback.IsShortcut(value), value);

Console.WriteLine("VIP menu routing tests passed.");

sealed class Host(bool native, bool accepts) : IHost
{
    public int Calls;
    public bool HandlesNotices => native;
    public bool Open(ulong player, string route)
    {
        Calls++;
        if (player != 42 || route != "vipControls") throw new InvalidOperationException("wrong destination");
        return accepts;
    }
    public bool Notify(ulong player, Notice notice) => throw new NotSupportedException();
    public void Removed(Provider provider) => throw new NotSupportedException();
}
