using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Configuration;

var builder = DistributedApplication.CreateBuilder(args);

// The dashboard answers only to localhost:<its own port>, so Aspire must not put a proxy with another
// port in front of it: the endpoint is the port Kugg.Server listens on. 5180, not the CLI's 5171,
// so it runs beside `kugg start`.
const int port = 5180;

var kugg = builder.AddDotnetProject("kugg", "../Kugg.Server/Kugg.Server.csproj")
    .WithArgs("--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture))
    .WithHttpEndpoint(port: port, name: "http", isProxied: false)
    .WithHttpHealthCheck("/health")
    .WithUrlForEndpoint("http", url => url.DisplayText = "Boards")
    .WithUrl("http://localhost:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/mcp", "MCP");

if (builder.ExecutionContext.IsRunMode && builder.Configuration.GetValue<bool>("Storage:Postgres"))
{
    // Keep the normal factory, the managed volume and an externally supplied database independent.
    // Starting outside a checkout also avoids registering the AppHost's source repository.
    var external = !string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("postgres"));
    var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
    if (!Path.IsPathFullyQualified(local))
        throw new InvalidOperationException("The PostgreSQL profile needs a local application data directory.");
    var home = builder.Configuration["Storage:Home"] ??
        Path.Combine(local, "Kugg.Aspire", external ? "PostgresExternal" : "Postgres");
    if (!Path.IsPathFullyQualified(home)) throw new InvalidOperationException("Storage:Home must be an absolute path.");
    kugg.WithEnvironment("KUGG_FACTORY_HOME", home)
        .WithArgs("--runners", "--repo", home);

    if (external)
    {
        kugg.WithReference(builder.AddConnectionString("postgres"), connectionName: "kugg");
    }
    else
    {
        var password = builder.AddParameter("postgres-password", new GenerateParameterDefault { MinLength = 32 },
            secret: true, persist: true);
        var database = builder.AddPostgres("postgres", password: password)
            .WithImagePullPolicy(ImagePullPolicy.Missing)
            .WithDataVolume()
            .AddDatabase("kugg-db", databaseName: "kugg");
        kugg.WithReference(database, connectionName: "kugg").WaitFor(database);
    }
}

if (builder.ExecutionContext.IsRunMode && builder.Configuration.GetValue("Observability:Enabled", true))
    builder.AddLocalObservability(kugg);

builder.Build().Run();
