# Telemetry dashboard

A local backend for the logs, metrics and traces the Web host exports with OpenTelemetry: the
[.NET Aspire Dashboard](https://learn.microsoft.com/dotnet/aspire/fundamentals/dashboard/standalone) (MIT).

```sh
docker compose -f tools/telemetry/compose.yaml up -d   # start
docker compose -f tools/telemetry/compose.yaml down    # stop
```

Then run the Web host with the `http` or `https` launch profile, which set
`OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317`, and open <http://localhost:18888>.

| Port    | Purpose                    |
|---------|----------------------------|
| `18888` | Dashboard UI               |
| `4317`  | OTLP over gRPC             |
| `4318`  | OTLP over HTTP/protobuf    |

The dashboard keeps everything in memory: restarting it clears all telemetry. It is unsecured (no login, no OTLP
API key) and therefore only listens on `localhost`. It is meant for development, not production.

The app's metrics are under the meters `AndRod.Solutions.OpcUa` and `AndRod.Solutions.Mqtt`.
