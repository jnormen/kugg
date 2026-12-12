# Evidence for a failed operation

| Question | Evidence to follow |
| --- | --- |
| Did the request arrive? | Entry span and operation name. |
| Where did it wait? | Time queued, time executing and downstream latency. |
| Did a retry change the result? | Attempt number, correlation ID and one terminal outcome. |
| Can support find the failure? | A stable error category and a linkable trace with restricted access. |

Keep identifiers out of metric labels. Never put prompts, tokens or customer payloads in telemetry. Verify cancellation is distinguishable from failure.
