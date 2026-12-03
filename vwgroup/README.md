# VW Group Data Act: the EU Data Act portal as a Gleanvolt plugin

Reads one Volkswagen Group car (Volkswagen, Audi, Škoda, SEAT, Cupra, Bentley) from the portal the EU Data Act obliges
the Group to run for owners, and publishes what the car said to [Gleanvolt](https://github.com/mpospisil/gleanvolt)
with the car's own capture time. It signs in with the brand account you already use for the app. Its own page, which
Gleanvolt shows on its **Car** page, holds the account.

It is a port of Gleanvolt's built-in Data Act feed (`Vehicle:DataAct`, gleanvolt#137, #140) onto
[`Gleanvolt.Cars.Hosting`](https://github.com/mpospisil/gleanvolt/blob/main/src/Gleanvolt.Cars.Hosting/README.md)
(gleanvolt#475), rule for rule.

> **Batches, not a live feed.** The portal delivers data every fifteen minutes at best, so the state of charge is
> often hours old, and it sends no plug state. For a Volkswagen, the [Volkswagen plugin](../volkswagen/README.md) reads
> the car live; this one is for a Group brand with no live feed of its own.

> **Looking for testers.** The vocabulary of field names was written from VW's data dictionary and one ID.4. If you
> have another Group car, the plugin's **Check now** lists the field names it didn't recognise: those, and what the
> page and the log say, help. Never send the password.

> **One feed at a time.** Run it with **A plugin** chosen under *What reads this car* on Gleanvolt's Car page.

## What it does

- **Reads the car** once at start and then every 15 minutes, the portal's own delivery cadence, whether the car is
  charging or not: asking faster achieves nothing.
- **Holds one session** for as long as the portal keeps it, and signs in again only when the portal bounces it. Each
  sign-in is logged with how long the last session lasted. A password replayed on a clock is how accounts get locked.
- **Merges deliveries.** A delivery carries only the reports that changed, so a read merges up to the newest four
  (`VwGroup:MaxDatasetsPerRead`) until it has the battery.
- **Backs off on failures,** doubling from 15 minutes up to an hour. "Nothing delivered yet" is not a failure: a new
  data request takes hours to fill, and the feed keeps its fifteen minutes.
- **Stops for you** on a refused password, a consent screen, a one-time code or a CAPTCHA, a car the account can't
  see, or a portal with no data request. It reads nothing and tells Gleanvolt it needs you until you save the account,
  or, once you've dealt with it in the portal, press **Try again** on the page.
- **Check now** signs in once with a fresh session and shows what the portal delivered: the delivery, the fields it
  recognised with what each said and when, and the field names nothing here reads. It leaves the feed's own session
  and schedule alone, so it works while the feed is waiting for you.

The status Gleanvolt shows uses its own words for the code (`not-set-up`, `refused`, `needs-sign-in`, `unreachable`,
`service-changed`), with the plugin's sentence in English and Czech beside it.

## Before you start: the portal, in a browser

The portal delivers nothing until you have done these, and only you can:

1. Open <https://eu-data-act.drivesomethinggreater.com/de/en> and sign in with your brand ID. Accept the consent screen
   and link the car. A car missing from the portal's own vehicle list can't be read, even if the brand app has it.
2. Create a continuous data request: **Data clusters → Vehicle overview → Get customised data**, **All data**, every
   **15 minutes**. The first delivery can take hours, sometimes a couple of days.

Gleanvolt's [portal guide](https://github.com/mpospisil/gleanvolt/blob/main/docs/VW_PORTAL_SETUP.md) has the details and
what to do when it doesn't work.

## Run it

Gleanvolt 1.3.3 or later. Started, it looks for Gleanvolt on the network and asks to be accepted: accept it in
Gleanvolt under **Settings → Plugins**.

```sh
docker run -d --name gleanvolt-plugin-vwgroup --restart unless-stopped \
  --network host \
  -v gleanvolt-plugin-vwgroup:/data \
  ghcr.io/mpospisil/gleanvolt-plugin-vwgroup:latest
```

**Debian, Ubuntu, Raspberry Pi OS (.deb):**

```sh
curl -fsSL https://github.com/mpospisil/gleanvolt-plugin-release/releases/latest/download/install.sh | sudo sh -s vwgroup
```

This installs the newest `gleanvolt-plugin-vwgroup` package and starts its systemd service at once (amd64 and arm64). Run
it again to upgrade. Without the one-liner, download `gleanvolt-plugin-vwgroup_<version>_arm64.deb` (or `amd64`) from the
[releases](https://github.com/mpospisil/gleanvolt-cars/releases) and run `sudo apt install ./gleanvolt-plugin-vwgroup_<version>_arm64.deb`.

The page is on port 8102. The service then waits to be accepted under Gleanvolt's **Settings → Plugins**.
Settings are in `/etc/gleanvolt-plugin-vwgroup/plugin.env`; the detected page address is in `page-url.env` beside it, and
`plugin.env` overrides it. The account is entered on the plugin's own page, not in `plugin.env`. Data is in `/var/lib/gleanvolt-plugin-vwgroup`. Check it with
`systemctl status gleanvolt-plugin-vwgroup` and `journalctl -u gleanvolt-plugin-vwgroup`. The page's own requests aren't logged; to log them too, add
`Logging__LogLevel__Microsoft=Information` to `plugin.env` and restart the service.

Only one car plugin is installed at a time: installing another replaces it, and `install.sh` refuses while a Docker
copy of a car plugin is running.

**Windows (winget):**

```sh
winget install MartinPospisil.Gleanvolt.Plugin.VwGroup
```

Then run `gleanvolt-plugin-vwgroup` in a terminal. It stops when the window closes. It keeps its settings in a `data`
folder beside the program, wherever it is started from, or wherever `--DataDirectory=<path>` points. winget has it once the plugin's first submission is accepted; until then use the zip. Only one car plugin runs at a time.

**From a zip** (`win-x64`, `linux-x64`, `linux-arm64`): unpack it (one folder named for the platform, such as
`linux-arm64/`) and run `Gleanvolt.Plugin.VwGroup` from inside it.

Then, on its page in Gleanvolt's **Car** page, enter your VW ID, the password and the brand, and the VIN if the account
sees more than one car, and press **Save the account**. **Check now** proves the account and shows what the portal
delivers.

## Configuration

| Key | Default | |
| --- | --- | --- |
| `VwGroup:Username` | | The VW ID (the brand account's e-mail). A value saved on the page wins over it |
| `VwGroup:Brand` | | `vw`, `vwn`, `audi`, `skoda`, `seat`, `cupra` or `bentley`. The page wins |
| `VwGroup:ClientId` | | The brand's sign-in id, only when the built-in one has stopped working. The page wins |
| `VwGroup:Vin` | | The car, when the account sees more than one. The page wins |
| `VwGroup:MaxDatasetsPerRead` | `4` | How many deliveries one read may merge |
| `VwGroup:PauseBetweenDownloads`, `VwGroup:Timeout` | `00:00:01`, `00:01:00` | Between two downloads of a merge; how long one request may take |
| `VwGroup:PortalBaseUrl`, `VwGroup:IdentityBaseUrl` | the portal's | |
| `VwGroup:DataDirectory`, or `DataDirectory` | `data` (the image: `/data`) | Where the settings and the password are kept |
| `Gleanvolt:Endpoint`, `Gleanvolt:Token`, `Urls`, `Gleanvolt:PageUrl` | | As for every plugin: see the Volkswagen plugin's README |

The password is not configuration: you enter it on the page.

## The password is a secret

It is your brand account's password, the one the app uses. It is kept in `password.json` in the data directory,
through the SDK's secret store: readable by the plugin's user alone (`0600`) on Linux, DPAPI on Windows. It is never
logged and never shown back. **Forget the password** deletes it here; the account itself is untouched. The portal
session's cookies are kept in memory only.

## Building

```sh
dotnet test vwgroup/Gleanvolt.Plugin.VwGroup.slnx
docker build -f docker/Dockerfile --build-arg PLUGIN=VwGroup --build-arg PORT=8102 -t gleanvolt-plugin-vwgroup .
```

The tests fake the portal and its identity provider with a message handler that keeps a session, from sanitised
fixtures (`tests/…/Fixtures/VwGroup`, one of them a real ID.4 delivery), check the readings against Gleanvolt's own
rules through the SDK's `VehicleTestHub`, and render the page through the plugin's whole app.

## What changed from Gleanvolt's built-in feed

| What | Built-in | Plugin | Why |
| --- | --- | --- | --- |
| The account | On Gleanvolt's Car page (`Vehicle:DataAct:*`, `VW_*`), the password in Gleanvolt's secret store | On the plugin's page, `VwGroup:*` and `password.json` | A plugin has no Gleanvolt settings |
| After a stop | Ask the car re-tests; a restart resumes the feed | Saving the account or Try again resumes it at once | The page and the feed share one process |
| A car the account can't see | Kept asking, backing off | Stops for you | The plugin's status codes: a VIN the service doesn't know is `refused` |
| A 429 from the portal | Degraded, backing off | `unreachable`, backing off | The client reports it as a transient failure, as before |
| Status | `VehicleSourceHealth` with Gleanvolt's phrases | A code Gleanvolt words, and the detail in English and Czech | |
| Diagnostics | On Gleanvolt's Car page | Check now on the plugin's page | |

The cadence, the backoff, the session handling, the merge and the field vocabulary are the built-in's.
