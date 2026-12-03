# MyŠkoda: the MyŠkoda Public API as a Gleanvolt plugin

Reads one Škoda from Škoda's MyŠkoda Public API with an API key you create in the MySkoda app, and publishes what the
car said to [Gleanvolt](https://github.com/mpospisil/gleanvolt) with the car's own capture time. Its own page, which
Gleanvolt shows on its **Car** page, holds the key and the car's VIN.

It is a port of Gleanvolt's built-in MyŠkoda feed (`Vehicle:Skoda`, gleanvolt#193) onto
[`Gleanvolt.Cars.Hosting`](https://github.com/mpospisil/gleanvolt/blob/main/src/Gleanvolt.Cars.Hosting/README.md)
(gleanvolt#475), rule for rule.

> **Looking for testers.** The built-in feed and this port were written from Škoda's published API and its examples,
> not yet from a real car. If you have a Škoda, a report of what the plugin's page and its log say helps. Never send
> the key.

> **One feed at a time.** Run it with **A plugin** chosen under *What reads this car* on Gleanvolt's Car page.

## What it does

- **Reads the car** with one request per reading, `GET /api/v1/vehicles/{vin}?include=charging`: once at start, every
  5 minutes while Gleanvolt has a charging session open or the car says it is charging, every 15 minutes otherwise,
  and at once when a session opens. It reads between charges too: a key has no session, and the request reads Škoda's
  cloud rather than waking the car.
- **Keeps inside Škoda's quota:** twenty requests an hour for the car, shared with checking a key and with every
  *Ask the car* and **Read now**.
  - It reads what is left from each answer and stops its own clock with three left, until the hour resets. A person
    can still spend those three.
  - It honours `Retry-After` exactly.
  - Two reasons to read within a minute share one request.
- **Leaves a car that declines alone** for at least 30 minutes. A car declines to protect its 12 V battery or its
  sleep.
- **Backs off on failures,** doubling from 15 minutes up to an hour.
- **Stops for you on a key problem** (expired, unknown, not allowed for this VIN) or a VIN Škoda doesn't know. It
  reads nothing and tells Gleanvolt it needs you. A new key or VIN saved on the page puts it back on its clock at once.
- **Says when the key expires within a week,** on its page and once a day in its log.

The status Gleanvolt shows uses its own words for the code (`not-set-up`, `refused`, `rate-limited`, `unreachable`,
`service-changed`), with the plugin's sentence in English and Czech beside it.

## Run it

Gleanvolt 1.3.3 or later. Started, it looks for Gleanvolt on the network and asks to be accepted: accept it in
Gleanvolt under **Settings → Plugins**.

```sh
docker run -d --name gleanvolt-plugin-skoda --restart unless-stopped \
  --network host \
  -v gleanvolt-plugin-skoda:/data \
  ghcr.io/mpospisil/gleanvolt-plugin-skoda:latest
```

**Debian, Ubuntu, Raspberry Pi OS (.deb):**

```sh
curl -fsSL https://github.com/mpospisil/gleanvolt-plugin-release/releases/latest/download/install.sh | sudo sh -s skoda
```

This installs the newest `gleanvolt-plugin-skoda` package and starts its systemd service at once (amd64 and arm64). Run
it again to upgrade. Without the one-liner, download `gleanvolt-plugin-skoda_<version>_arm64.deb` (or `amd64`) from the
[releases](https://github.com/mpospisil/gleanvolt-cars/releases) and run `sudo apt install ./gleanvolt-plugin-skoda_<version>_arm64.deb`.

The page is on port 8101. The service then waits to be accepted under Gleanvolt's **Settings → Plugins**.
Settings are in `/etc/gleanvolt-plugin-skoda/plugin.env`; the detected page address is in `page-url.env` beside it, and
`plugin.env` overrides it. The API key is pasted on the plugin's own page, not in `plugin.env`. Data is in `/var/lib/gleanvolt-plugin-skoda`. Check it with
`systemctl status gleanvolt-plugin-skoda` and `journalctl -u gleanvolt-plugin-skoda`. The page's own requests aren't logged; to log them too, add
`Logging__LogLevel__Microsoft=Information` to `plugin.env` and restart the service.

Only one car plugin is installed at a time: installing another replaces it, and `install.sh` refuses while a Docker
copy of a car plugin is running.

**Windows (winget):**

```sh
winget install MartinPospisil.Gleanvolt.Plugin.Skoda
```

Then run `gleanvolt-plugin-skoda` in a terminal. It stops when the window closes. It keeps its settings in a `data`
folder beside the program, wherever it is started from, or wherever `--DataDirectory=<path>` points. winget has it once the plugin's first submission is accepted; until then use the zip. Only one car plugin runs at a time.

**From a zip** (`win-x64`, `linux-x64`, `linux-arm64`): unpack it (one folder named for the platform, such as
`linux-arm64/`) and run `Gleanvolt.Plugin.Skoda` from inside it.

Then, on its page in Gleanvolt's **Car** page:
1. Enter the VIN and save it.
2. In the MySkoda app, create an API key for this car.
3. Paste the key and press **Check and save**. One request checks it with Škoda, and only a key Škoda accepts is kept.

## Configuration

| Key | Default | |
| --- | --- | --- |
| `Skoda:Vin` | | The car's VIN. A VIN saved on the page wins over it |
| `Skoda:BaseUrl` | `https://public.api.connect.skoda-auto.cz` | The API |
| `Skoda:Timeout` | `00:00:30` | How long one request may take |
| `Skoda:PollInterval`, `Skoda:IdlePollInterval` | `00:05:00`, `00:15:00` | The clock while charging, and otherwise |
| `Skoda:DataDirectory`, or `DataDirectory` | `data` (the image: `/data`) | Where the key is kept |
| `Gleanvolt:Endpoint`, `Gleanvolt:Token`, `Urls`, `Gleanvolt:PageUrl` | | As for every plugin: see the Volkswagen plugin's README |

The key is not configuration: you paste it on the page.

## The key is a secret

The key is not read-only: with it, the API can also start and stop charging. This plugin never does either; its
client only reads. It is kept in `api-key.json` in the data directory, through the SDK's secret store: readable by the
plugin's user alone (`0600`) on Linux, DPAPI on Windows. It is never logged and never shown back. **Forget the key**
deletes it here, but it keeps working at Škoda until you revoke it in the MySkoda app.

## Building

```sh
dotnet test skoda/Gleanvolt.Plugin.Skoda.slnx
docker build -f docker/Dockerfile --build-arg PLUGIN=Skoda --build-arg PORT=8101 -t gleanvolt-plugin-skoda .
```

The tests fake the API with a message handler, from fixtures built from Škoda's published spec, and check the
readings against Gleanvolt's own rules through the SDK's `VehicleTestHub`.

## What changed from Gleanvolt's built-in feed

| What | Built-in | Plugin | Why |
| --- | --- | --- | --- |
| The key and the VIN | On Gleanvolt's Car page (`Vehicle:Skoda:Vin`), in Gleanvolt's secret store | On the plugin's page, `Skoda:Vin` and `api-key.json` | A plugin has no Gleanvolt settings |
| Status | `VehicleSourceHealth` with Gleanvolt's phrases | A code Gleanvolt words, and the detail in English and Czech | |
| The key expiring within a week | The feed's health turned *degraded* | Said on the plugin's page and in its log; the status stays healthy | The car layer has no "healthy, with a warning" status |
| A new VIN | Takes a restart | Resumes the clock at once | The page and the feed share one process |

The quota rules, the spacing, the backoffs and the sentences are the built-in's.
