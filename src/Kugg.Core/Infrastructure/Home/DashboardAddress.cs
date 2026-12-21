namespace Kugg.Infrastructure.Home;

/// <summary>Where the dashboard is served unless <c>--port</c> names another place. A board's README
/// and the handbook link to it, so the engine knows it without knowing the dashboard.</summary>
public static class DashboardAddress
{
    public const int DefaultPort = 5171;
}
