var builder = DistributedApplication.CreateBuilder(args);

// The dashboard answers only to localhost:<its own port>, so Aspire must not put a proxy with another
// port in front of it: the endpoint is the port Kugg.Server listens on. 5180, not the CLI's 5171,
// so it runs beside `kugg start`.
const int port = 5180;

builder.AddDotnetProject("kugg", "../Kugg.Server/Kugg.Server.csproj")
    .WithArgs("--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture))
    .WithHttpEndpoint(port: port, name: "http", isProxied: false)
    .WithHttpHealthCheck("/health")
    .WithUrlForEndpoint("http", url => url.DisplayText = "Boards")
    .WithUrl("http://localhost:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/mcp", "MCP");

builder.Build().Run();
