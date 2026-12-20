namespace ServiceLib.Enums;

public enum EInboundProtocol
{
    socks = 0,
    socks2,
    socks3,
    pac,
    api,
    api2,
    mixed,
    perAppApi, // SaeidN S17: Xray RoutingService API for the Per-App hot toggle
    speedtest = 21
}
