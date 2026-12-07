namespace IksAdminApi;

public interface IIksAdminApi
{
    List<PlayerComm> Comms { get; }
}

public sealed class Api : IIksAdminApi
{
    public List<PlayerComm> Comms { get; } = new();
}

public sealed class PlayerComm
{
    public string SteamId { get; set; } = "";
    public int MuteType { get; set; }
    public bool IsExpired { get; set; }
    public bool IsUnbanned { get; set; }
}
