# Linux deployment

Samples for installing the Web host as a systemd service, and for choosing the telemetry backend of each
customer. For a local telemetry backend during development, see [`../telemetry`](../telemetry/README.md).

| File                          | Installed as                              |
|-------------------------------|-------------------------------------------|
| `androd.service`              | `/etc/systemd/system/androd.service`      |
| `telemetry.env`               | `/etc/androd/telemetry.env` (mode `0600`) |
| `appsettings.Production.json` | `/opt/androd/appsettings.Production.json` |

## Install

```sh
dotnet publish src/AndRod.Solutions.Web -c Release -o publish

sudo useradd --system --no-create-home --shell /usr/sbin/nologin androd
sudo mkdir -p /opt/androd /etc/androd
sudo cp -r publish/. /opt/androd/

sudo install -m 600 -o root -g root tools/deploy/telemetry.env /etc/androd/telemetry.env
sudo install -m 644 tools/deploy/androd.service /etc/systemd/system/androd.service
sudo systemctl daemon-reload
sudo systemctl enable --now androd
journalctl -u androd -f
```

The data protection certificate (`/etc/androd/dp-cert.pfx`, see `appsettings.json`) must be readable by the
`androd` user, e.g. `sudo chown root:androd /etc/androd/dp-cert.pfx && sudo chmod 640 /etc/androd/dp-cert.pfx`.

## Telemetry backend

The app exports logs, metrics and traces over OTLP to whatever `OTEL_EXPORTER_OTLP_ENDPOINT` names, and
exports nothing without it. Each customer gets their own values, in either place:

- **`/etc/androd/telemetry.env`** (recommended): survives app updates, and is the only place for the API key
  in `OTEL_EXPORTER_OTLP_HEADERS`, since only root can read it.
- **`/opt/androd/appsettings.Production.json`**: the same keys as JSON, for settings that are not secret.
  It sits in the app folder, so do not delete it when replacing the app on an update.

Environment variables override `appsettings.Production.json`, which overrides `appsettings.json`.

Point the endpoint either at the customer's backend directly, if it accepts OTLP, or at an OpenTelemetry
Collector at the customer, which forwards to backends that do not, or to several at once.

If the endpoint or key is wrong the app keeps running and only the export fails, so check that telemetry
arrives in the backend after installing.
