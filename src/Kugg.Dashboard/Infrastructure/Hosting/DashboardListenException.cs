namespace Kugg.Dashboard.Infrastructure.Hosting;

/// <summary>The dashboard could not take its port: another process has it, or the address cannot be used.</summary>
public sealed class DashboardListenException(string message, Exception inner) : Exception(message, inner);
