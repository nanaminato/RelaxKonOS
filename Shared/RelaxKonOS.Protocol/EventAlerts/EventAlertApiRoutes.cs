using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.EventAlerts;

/// <summary>All public Event & Alert Center routes. Consumers must not reconstruct these strings.</summary>
public static class EventAlertApiRoutes
{
    public const string Hub = "/hubs/event-alerts";
    public const string Root = "/" + RelaxKonOsEndpoints.ApiVersionPrefix + "/event-alerts";
    public const string Events = Root + "/events";
    public const string Alerts = Root + "/alerts";
    public const string Alert = Alerts + "/{alertId:guid}";
    public const string Acknowledgement = Alert + "/acknowledgement";
    public const string Resolve = Alert + "/resolve";
    public const string Suppression = Alert + "/suppression";
}
