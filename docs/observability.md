# Follow a Kugg run

An attempt keeps up to 20 reported `phases`. When available, `phaseStartedMs` gives the matching offsets in milliseconds from the start of the attempt. The dashboard shows elapsed time between successive reports. Older records can have names alone. These observations do not determine outcomes or billable time.

## Try it with Aspire

1. Start Docker or Podman and run `aspire run` from the solution root. Open the Aspire dashboard URL printed by the command. Wait for the four resources to become healthy. Open **Boards** on the `kugg` resource at [localhost:5180](http://localhost:5180/).
2. Select that server in your MCP client using `http://localhost:5180/mcp`. Call `list_boards` for a read-only check. In **Traces**, expand `POST /mcp/` and find `tools/call list_boards`. A tool error can have HTTP status 200. Look at the tool's status and the correlated `ToolFailed` log.
3. In a test workspace, start a normal card via MCP. Follow the trace below. With the web UI, look for a separate `card run` trace linked to the request. A later answer can start another trace. MCP `get_card` returns the distinct `traceIds` recorded on agent runs. A missing trace can mean sampling, no exporter, an unfinished span or expired data.
4. In **Metrics**, select the `Kugg` meter. Check queue age while a step waits. After the agent finishes, compare attempts, model and reported cost with **Insights**. Allow one export interval. Some CLIs omit prices or tokens.

```text
POST /mcp/
  tools/call create_card
    card run
      step <step-id>
        run step <step-id>           runner receives the step's W3C traceparent
          invoke_agent <member-id>
            kugg.agent.attempt      one event for each model attempt
```

Aspire starts a server with its own worker. Both appear under the same resource. The CLI's usual Docker or Podman server on port 5171 runs separately. Keep the two servers from processing the same workspace concurrently. For an isolated trial, set `KUGG_FACTORY_HOME` to an empty temporary directory before starting Aspire and use a disposable checkout.

## Local Grafana and Prometheus

Open **Factory overview** on the **grafana** resource in Aspire. The local browser has viewer access. Use the URL on **prometheus** to inspect raw queries and the five example alert rules. Aspire assigns ports at startup.

```text
Kugg.Server and its worker
  └─ OTLP → otel-collector
              ├─ traces, logs and metrics → Aspire dashboard
              └─ metrics → Prometheus ← Grafana
```

In another terminal, run `pwsh -File tools/check-observability.ps1`. It checks the provisioned dashboard and executes its queries through Grafana. It then calls the read-only MCP tool `list_boards` and verifies that the same trace appears in Aspire and the call counter advances in Prometheus. This creates no cards and needs no agent login.

### Reading the overview

- The first row shows runner availability, active leases, queued steps and the oldest wait. The second row shows card runs, technical step errors, MCP calls and tool failures. These counters reflect the reporting processes. A restart can reset them.
- Select **Workspace** and **Board**, or select a slow step to focus on its board. **All boards** clears the filters. Runner availability, oldest wait, MCP and runtime panels are server-wide.
- Compare **Known spend by model** with **Attempts with a price**. A low total can reflect incomplete pricing. Rolling panels need multiple samples. An empty panel is normal before its first relevant event.
- Local storage is disposable. Stop the AppHost to release the containers. Keep production credentials and private data out of this local viewer setup.

### Adding a dashboard

Put a Grafana dashboard JSON document with its own stable `uid` under
[`src/Kugg.AppHost/observability/grafana/dashboards/<folder>/`](../src/Kugg.AppHost/observability/grafana/dashboards).
Grafana creates the folder and rescans every 15 seconds. Refresh the browser to see an updated dashboard.
Edit the files in the repository. Removing a file removes its provisioned dashboard on the next scan.
Use datasource UID `kugg-prometheus` or the Prometheus datasource variable in the
[Kugg example](../src/Kugg.AppHost/observability/grafana/dashboards/Kugg/factory.json).
An export with unresolved `__inputs` requires an interactive import. Replace those placeholders before file provisioning.
See [Grafana provisioning](https://grafana.com/docs/grafana/latest/administration/provisioning/) for the folder and polling options.

### Local configuration

[LocalObservability.cs](../src/Kugg.AppHost/LocalObservability.cs) wires container addresses from Aspire endpoint references.
Aspire supplies the dashboard endpoint and, when enabled, its OTLP key. The Collector receives the key as a secret parameter.
The [Collector configuration](../src/Kugg.AppHost/observability/otel-collector/config.yaml) maps it to the dashboard's gRPC header.
The supplied local profile uses HTTP on the development network. Keep the listeners local. No key belongs in Git.
The [Prometheus configuration](../deploy/observability/prometheus.yml) is shared with the standalone example.

To skip all three containers and export directly to Aspire, set `Observability:Enabled` to `false` in
[AppHost settings](../src/Kugg.AppHost/appsettings.json) or set the environment variable in the launching shell.

```powershell
$env:Observability__Enabled = 'false'
aspire run
# After stopping, restore the default for the next run.
Remove-Item Env:Observability__Enabled
```

## Choose the exporting processes

The [shared setup](../src/Kugg.Core/Infrastructure/Observability/TelemetrySetup.cs) and [instruments](../src/Kugg.Core/Infrastructure/Observability/KuggTelemetry.cs) live in Kugg.Core. The server owns cards, steps, queue and MCP. The process running an agent owns its attempts, tokens and cost. A runner reports files and state over Kugg's existing API. Replaying a report does not call the agent counters again. MCP does not poll for telemetry. File-based execution and Insights work independently of OTLP and PostgreSQL.

| Process | Default service | Resource `kugg.role` |
|---|---|---|
| Server, including an in-process worker | `kugg-server` | `server` |
| Personal background runner or `kugg runner` | `kugg-runner` | `personal` |
| Standalone runner | `kugg-runner` | `standalone` |
| Runner with `--team` | `kugg-runner` | `team` |

Set the following in each exporting process **before startup**. A detached runner inherits the launching environment. Restart an existing runner after changing settings, when idle. Use the same backend for both sides. A server-only installation needs no additional runner to export its own signals.

```powershell
$env:OTEL_EXPORTER_OTLP_ENDPOINT = 'http://localhost:4318'
$env:OTEL_EXPORTER_OTLP_PROTOCOL = 'http/protobuf'
$env:OTEL_RESOURCE_ATTRIBUTES = 'deployment.environment.name=development'
```

This example expects a local OTLP receiver. Aspire supplies its own settings. For gRPC use the receiver's gRPC address and `grpc`. Without a base endpoint Kugg sends nothing over OTLP. `OTEL_SDK_DISABLED=true` disables the SDK setup. Use TLS and authenticated ingestion outside a trusted local environment. Keep headers in a secret store. The runner removes inherited `OTEL_EXPORTER_OTLP_*` variables when invoking the agent CLI.

For the CLI-managed container, explicitly set `KUGG_CONTAINER_OTLP=true` before creating it. Only the base endpoint, protocol and SDK disable flag pass through. Pick an address reachable from the host **and** the container. Container localhost refers to the container. Use a secured local relay if credentials are needed. Recreate an idle CLI-managed server with `kugg down` followed by `kugg dashboard` to change startup settings.

## Kubernetes and service identity

Each process shares one `service.instance.id` across signals. The entry assembly supplies `service.version`. Aspire or the operator can supply `OTEL_SERVICE_NAME` and `OTEL_RESOURCE_ATTRIBUTES`. Explicit resource settings take precedence. Keep instance IDs unique across replicas. Use a unique environment and cluster per deployment.

| Input | Resource attribute |
|---|---|
| `OTEL_DEPLOYMENT_ENVIRONMENT`, then `DOTNET_ENVIRONMENT` or `ASPNETCORE_ENVIRONMENT` | `deployment.environment.name` |
| `K8S_CLUSTER_NAME`, `K8S_NAMESPACE_NAME` | `k8s.cluster.name`, `k8s.namespace.name` |
| `K8S_POD_NAME`, `K8S_POD_UID` | `k8s.pod.name`, `k8s.pod.uid` |
| `K8S_NODE_NAME`, `K8S_CONTAINER_NAME`, `K8S_DEPLOYMENT_NAME` | `k8s.node.name`, `k8s.container.name`, `k8s.deployment.name` |

The [AKS example](../deploy/aks/server.yaml) uses the downward API for pod, UID, namespace and node. Set cluster and deployment names in the deployment environment or enrich at the Collector. Missing values stay absent. Kugg needs no Kubernetes API permissions. Keep pod and instance details on resources and limit promotion to metric labels. Follow the [OpenTelemetry resource conventions](https://opentelemetry.io/docs/specs/semconv/resource/k8s/).

## What to measure

| Question | Instruments | Interpretation |
|---|---|---|
| Did a tool fail? | `kugg.mcp.calls`, `kugg.mcp.duration` | Registered tool or `unknown`, technical result and handler duration in seconds |
| Where do cards stop? | `kugg.card.runs` | Stage at the end of each run, including pauses. A card can run more than once |
| Which step fails or slows down? | `kugg.step.runs`, `kugg.step.duration` | Count by technical result. Duration in seconds includes waiting and has a separate board outcome |
| Is work stuck? | `kugg.runner.online`, `kugg.runner.queue.oldest`, `kugg.runner.steps.waiting`, `kugg.runner.steps.leased`, `kugg.runner.step.wait` | Online includes active polls or contact in the last two minutes. Oldest measures unleased seconds. Waiting includes leased steps. Check eligibility on the board |
| Are runners losing work? | `kugg.runner.leases.lost`, `kugg.runner.steps.abandoned` | Expired leases and exhausted attempts |
| What did each attempt use? | `kugg.agent.attempts`, `kugg.agent.duration`, `kugg.agent.tokens`, `kugg.agent.cost` | All attempts, including retries. Seconds, uncached input, output, cache read/write, known USD or converted credits |

Agent series use workspace, board, step, agent, CLI and model. `gen_ai.request.model` prefers the requested model, falls back to the reported model and then `default`. The trace can also show `gen_ai.response.model`. Check `kugg.cost.known` on attempts. A missing price differs from a reported zero. A new counter may already have a nonzero first sample. Export gaps, sampling of traces, process exits and counter resets limit reconstruction. Use persisted records and provider billing for reconciliation. Kugg's existing `maxCostUsd` check runs between steps.

## Alerts and investigation

1. Route metrics from a Collector to [Prometheus OTLP ingestion](https://prometheus.io/docs/guides/opentelemetry/) at `/api/v1/otlp/v1/metrics`. Start Prometheus with `--web.enable-otlp-receiver` and the [sample configuration](../deploy/observability/prometheus.yml). Keep the [rules](../deploy/observability/kugg.rules.yml) beside it. The example uses underscore translation without suffixes. Send logs and traces to a backend that stores them.
2. From `deploy/observability`, run `promtool check config prometheus.yml` and `promtool test rules kugg.test.yml`. Outside Aspire, import [the Grafana dashboard](../src/Kugg.AppHost/observability/grafana/dashboards/Kugg/factory.json) and select the Prometheus data source in **Metrics**. Use one environment per source. Tune the example thresholds and configure an [Alertmanager](https://prometheus.io/docs/alerting/latest/overview/) destination separately. Test both notification and recovery. No destination is installed by Kugg.
3. For Azure, configure [Azure Monitor OTLP ingestion](https://learn.microsoft.com/en-us/azure/azure-monitor/fundamentals/opentelemetry-protocol-ingestion) for the target tenant. Check resource mapping and the trace in Application Insights. Verify the received metric names before attaching an alert rule and action group.
4. From an alert, narrow the time range to the workspace, board and step. Inspect the trace for board version, attempt, error type and agent model. Resolve a card through its authorised details. Check runner connectivity and any missing prices. Lost export is different from zero activity. Monitor the receiver and its export failures separately.

## Privacy boundary

The OTLP log processor exports named events and selected fields. It omits free text, exception messages, stack traces and scopes. Traces exclude HTTP paths, query strings, MCP arguments and responses. A shortened SHA-256 digest replaces the title-bearing card ID. Card and trace identifiers stay out of metric labels. Use stable technical IDs for workspaces, boards, steps, models and members. Keep secrets and personal names out of configuration, including resource attributes. Review custom labels and series counts before shared deployment.

Treat correlation IDs, hashes and infrastructure metadata as potentially identifying. Local console output, step logs, uploaded card files, pulse data and diagnostics collected by the host have separate handling. Restrict access, define purpose and retention, check deletion and choose the receiving region before sharing. See [IMY's guidance on logging](https://www.imy.se/verksamhet/dataskydd/det-har-galler-enligt-gdpr/informationssakerhet/sakerhetsloggning-och-logganalys/) and the [remaining work](spec-delad-server.html#telemetri).

## Design references

[Warp](https://docs.warp.dev/factories/self-hosting/monitoring/) informed the worker health and queue checks. [Factory](https://docs.factory.com/enterprise/telemetry) informed the separation of operational signals from session content. [Machinist](https://github.com/owainlewis/machinist) and [Claude Code](https://code.claude.com/docs/en/monitoring-usage) informed model usage and spending comparisons. Kugg uses the SDK's server span and [MCP conventions](https://github.com/open-telemetry/semantic-conventions-genai/blob/main/docs/gen-ai/mcp.md). Recheck span names and privacy tests on SDK upgrades.
