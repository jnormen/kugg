using Aspire.Hosting.ApplicationModel;

internal static class LocalObservability
{
    internal static void AddLocalObservability<T>(this IDistributedApplicationBuilder builder, IResourceBuilder<T> server)
        where T : IResourceWithEnvironment
    {
        var prometheus = builder.AddContainer("prometheus", "docker.io/prom/prometheus", "v3.16.0")
            .WithImagePullPolicy(ImagePullPolicy.Missing)
            .WithBindMount("../../deploy/observability", "/etc/prometheus", isReadOnly: true)
            .WithArgs("--config.file=/etc/prometheus/prometheus.yml", "--storage.tsdb.path=/prometheus",
                "--web.enable-otlp-receiver")
            .WithHttpEndpoint(targetPort: 9090, name: "http")
            .WithHttpHealthCheck("/-/ready");

        // Aspire resolves the dashboard address on the container network. The Collector
        // also needs separate gRPC transport and header settings in its YAML.
        var plainHttp = Uri.TryCreate(builder.Configuration["ASPIRE_DASHBOARD_OTLP_ENDPOINT_URL"],
            UriKind.Absolute, out var dashboard) && dashboard.Scheme == Uri.UriSchemeHttp;
        var collector = builder.AddContainer("otel-collector",
                "ghcr.io/open-telemetry/opentelemetry-collector-releases/opentelemetry-collector-contrib", "0.165.0")
            .WithImagePullPolicy(ImagePullPolicy.Missing)
            .WithBindMount("observability/otel-collector/config.yaml", "/etc/kugg/collector.yaml", isReadOnly: true)
            .WithArgs("--config=/etc/kugg/collector.yaml")
            .WithHttpEndpoint(targetPort: 4317, name: "grpc")
            .WithHttpEndpoint(targetPort: 13133, name: "health")
            .WithHttpHealthCheck("/", endpointName: "health")
            .WithUrlForEndpoint("grpc", url => url.DisplayLocation = UrlDisplayLocation.DetailsOnly)
            .WithUrlForEndpoint("health", url => url.DisplayLocation = UrlDisplayLocation.DetailsOnly)
            .WithOtlpExporter(OtlpProtocol.Grpc)
            .WithEnvironment("PROMETHEUS_ENDPOINT", prometheus.GetEndpoint("http"))
            .WithEnvironment("ASPIRE_PLAIN_HTTP", plainHttp ? "true" : "false");
        if (!string.IsNullOrEmpty(builder.Configuration["AppHost:OtlpApiKey"]))
            collector.WithEnvironment("ASPIRE_OTLP_KEY",
                builder.AddParameterFromConfiguration("aspire-otlp-key", "AppHost:OtlpApiKey", secret: true));

        // Keep Aspire's identity on the server. Only the Collector talks to the dashboard.
        server.WithEnvironment("OTEL_EXPORTER_OTLP_ENDPOINT", collector.GetEndpoint("grpc"))
            .WithEnvironment("OTEL_EXPORTER_OTLP_PROTOCOL", "grpc")
            .WithEnvironment(context => { context.EnvironmentVariables.Remove("OTEL_EXPORTER_OTLP_HEADERS"); })
            .WithEnvironment("OTEL_METRIC_EXPORT_INTERVAL", "5000");

        var password = builder.AddParameter("grafana-password", () => Guid.NewGuid().ToString("N"), secret: true);
        builder.AddContainer("grafana", "docker.io/grafana/grafana", "13.3.1")
            .WithImagePullPolicy(ImagePullPolicy.Missing)
            .WithBindMount("observability/grafana/provisioning/datasources", "/etc/grafana/provisioning/datasources", isReadOnly: true)
            .WithBindMount("observability/grafana/provisioning/dashboards", "/etc/grafana/provisioning/dashboards", isReadOnly: true)
            .WithBindMount("observability/grafana/dashboards", "/var/lib/grafana/dashboards", isReadOnly: true)
            .WithEnvironment("PROMETHEUS_ENDPOINT", prometheus.GetEndpoint("http"))
            .WithEnvironment("GF_SECURITY_ADMIN_PASSWORD", password)
            .WithEnvironment("GF_AUTH_ANONYMOUS_ENABLED", "true")
            .WithEnvironment("GF_AUTH_ANONYMOUS_ORG_ROLE", "Viewer")
            .WithEnvironment("GF_ANALYTICS_REPORTING_ENABLED", "false")
            .WithEnvironment("GF_PLUGINS_PREINSTALL_DISABLED", "true")
            .WithEnvironment("GF_DASHBOARDS_DEFAULT_HOME_DASHBOARD_PATH", "/var/lib/grafana/dashboards/Kugg/factory.json")
            .WithHttpEndpoint(targetPort: 3000, name: "http")
            .WithHttpHealthCheck("/api/health")
            .WithUrlForEndpoint("http", url =>
            {
                url.DisplayText = "Factory overview";
                url.Url = "/d/kugg-factory/factory";
            })
            .WaitFor(prometheus);
    }
}
