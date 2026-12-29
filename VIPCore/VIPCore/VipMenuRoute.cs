#if FOURILL_VIP
using FourIll.UI.Contracts;

namespace VIPCore;

internal static class VipMenuRoute
{
    // FourIll.UI 0.19.x exposes active && native via HandlesNotices. In provider-only
    // mode Open would print a second "section unavailable" message before returning false.
    internal static bool TryOpen(IHost? host, ulong steamId) =>
        host is { HandlesNotices: true } && host.Open(steamId, "vipControls");
}
#endif
