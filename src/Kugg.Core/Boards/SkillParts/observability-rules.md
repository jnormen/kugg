**Errors.** Handle an unexpected error in one place at the edge, record it once with its cause and return a safe response. Do not swallow it, or log and rethrow it in every layer. Keep cancellation and expected refusals apart from faults.

**Logs.** Write structured messages with a fixed template and named fields. Choose the level by who must act. Log a decision, a state change or a fault with the identifiers needed to find the case, never each step or each turn of a loop. On hot paths use the platform's efficient logging, such as source-generated messages in .NET, and skip work for a disabled level.

**Traces.** Use the automatic spans for incoming requests, outgoing calls and storage. Add a span only for a meaningful operation of its own that can be slow or fail, set its error status and end it on every path. Carry the context across queues, background work and retries.

**Metrics.** Use a counter for how often, a histogram for how long or how large and a gauge for how much right now. Give each a unit. Do not measure again what the framework already reports. Tag values come from a small, fixed set, such as outcome or operation. Never tag a metric with an ID, address, full URL, message or other open-ended value: each new value creates another time series (high cardinality). Put those on the span or the log.

**Names and tags.** One concept has one name and one type in every signal. Follow the OpenTelemetry semantic conventions where they cover it. Service name, version and environment belong to the resource and are not repeated as tags. Do not add two tags with the same meaning, or one that automatic instrumentation already sets.

**Safety.** Keep secrets, personal data and payloads out of every signal. A failing exporter must not fail the operation.
