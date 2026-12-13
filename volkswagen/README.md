# Volkswagen: the volkswagen.de car feed as a Gleanvolt plugin

Reads one Volkswagen ID. car from volkswagen.de with your VW ID account, publishes what the car said to
[Gleanvolt](https://github.com/mpospisil/gleanvolt) with the car's own capture time, and serves its own page for the
account, the sign-in and the emailed one-time code, which Gleanvolt shows on its **Car** page.

It began as a copy of Gleanvolt's built-in volkswagen.de feed (`Vehicle:Website`, gleanvolt#410) and now runs on
[`Gleanvolt.Cars.Hosting`](https://github.com/mpospisil/gleanvolt/blob/main/src/Gleanvolt.Cars.Hosting/README.md), the
car layer every car plugin shares (gleanvolt#474). A Czech VW ID account works against volkswagen.de too.

> **One feed at a time.** Run it with **A plugin** chosen under *What reads this car* on Gleanvolt's Car page. Gleanvolt
> then doesn't start its own volkswagen.de feed, so the two never use the VW account at the same time.

**Not the app API VW closed.** In May 2026 VW shut third-party access to its app interface for the ID. family, which
broke most third-party VW tools. This plugin uses the website's own sign-in instead. That is still undocumented, so VW
can change it without notice; then the [VW Group Data Act plugin](../vwgroup/README.md) is the fallback, and
charging itself is not affected.

## What it does

- **Reads the car** from volkswagen.de's `charging/status`: once at start, every 5 minutes while Gleanvolt has a
  charging session open or the car says it is charging, every 15 minutes otherwise, and at once when a session opens.
- **Answers *Ask the car*** at once. A second ask within 30 seconds answers with the reading it has.
- **Stops for you on any failure**: a code wanted, an answer it can't read, no answer at all. It then reads nothing,
  tells Gleanvolt it needs you (the band on every page, and `NeedsOwner` on the Home Assistant **Car feed** entity),
  writes why in its log, and **never signs in again on a clock**: a replayed login is how an account gets locked.
  Signing in on its page puts it back on its clock without a restart.
- **Stops for another account or car** too, until you sign in with it. A new password alone doesn't.
- **Remembers the session** across restarts, so a restart doesn't ask for another code.

Its page shows the status, Gleanvolt's car and whether it is charging, the last reading and when the car captured it,
**Read now**, then the sign-in (with the one-time code when Volkswagen asks for one) and **Forget the session**, and the
account: VW ID, password and VIN. The password is never shown back.

## Run it

Gleanvolt 1.4.0 or later. The plugin needs no token and no address: started, it looks for Gleanvolt on the network and
asks to be accepted. Accept it in Gleanvolt under **Settings → Plugins**, after checking that the code there matches the
one on the plugin's page.

**From the image** (`linux/amd64`, `linux/arm64`), beside Gleanvolt on the same machine:

```sh
docker run -d --name gleanvolt-plugin-volkswagen --restart unless-stopped \
  --network host \
  -v gleanvolt-plugin-volkswagen:/data \
  ghcr.io/mpospisil/gleanvolt-plugin-volkswagen:latest
```

**Debian, Ubuntu, Raspberry Pi OS (.deb):**

```sh
curl -fsSL https://github.com/mpospisil/gleanvolt-plugin-release/releases/latest/download/install.sh | sudo sh -s volkswagen
```

This installs the newest `gleanvolt-plugin-volkswagen` package and starts its systemd service at once (amd64 and arm64). Run
it again to upgrade. Without the one-liner, download `gleanvolt-plugin-volkswagen_<version>_arm64.deb` (or `amd64`) from the
[releases](https://github.com/mpospisil/gleanvolt-cars/releases) and run `sudo apt install ./gleanvolt-plugin-volkswagen_<version>_arm64.deb`.

The page is on port 8095. The service then waits to be accepted under Gleanvolt's **Settings → Plugins**.
Settings are in `/etc/gleanvolt-plugin-volkswagen/plugin.env`; the detected page address is in `page-url.env` beside it, and
`plugin.env` overrides it. The account is entered on the plugin's own page, not in `plugin.env`. Data is in `/var/lib/gleanvolt-plugin-volkswagen`. Check it with
`systemctl status gleanvolt-plugin-volkswagen` and `journalctl -u gleanvolt-plugin-volkswagen`. The page's own requests aren't logged; to log them too, add
`Logging__LogLevel__Microsoft=Information` to `plugin.env` and restart the service.

Only one car plugin is installed at a time: installing another replaces it, and `install.sh` refuses while a Docker
copy of a car plugin is running.

**Windows (winget):**

```sh
winget install MartinPospisil.Gleanvolt.Plugin.Volkswagen
```

Then run `gleanvolt-plugin-volkswagen` in a terminal. It stops when the window closes. It keeps its settings in a `data`
folder beside the program, wherever it is started from, or wherever `--DataDirectory=<path>` points. winget has it once the plugin's first submission is accepted; until then use the zip. Only one car plugin runs at a time.

**From a zip** (`win-x64`, `linux-x64`, `linux-arm64`): unpack it (one folder named for the platform, such as
`linux-arm64/`) and run `Gleanvolt.Plugin.Volkswagen` (`.exe` on Windows) from inside it. Its data directory is `data`
beside it.

Then open Gleanvolt's **Car** page: the plugin's page is in the frame. Enter the account, save, press **Sign in**, and
enter the code Volkswagen emails.

## Configuration

| Key | Default | |
| --- | --- | --- |
| `Gleanvolt:Endpoint` | found on the network | Gleanvolt's address, when it can't be found (another network, a bridge network) |
| `Gleanvolt:Token` | from pairing | A token from Gleanvolt's **Settings → Plugins**, instead of pairing |
| `Urls` | `http://localhost:8095` | Where the page listens. In the image, `http://0.0.0.0:8095` |
| `Gleanvolt:PageUrl` | `Urls`, with `0.0.0.0` read as `localhost` | The page's address **as the owner's browser reaches it**, when the plugin is on another machine than Gleanvolt |
| `Gleanvolt:FrameAncestors` | Gleanvolt's origin, any name on its port once paired | Who may show the page in a frame |
| `Volkswagen:Username`, `Volkswagen:Vin` | | The VW ID and the car's VIN until an account is saved on the page, which then wins. Gleanvolt's compose fills them from the built-in feed's `VW_WEBSITE_USERNAME` and `VW_WEBSITE_VIN`. The password is never configuration |
| `Volkswagen:DataDirectory`, or `DataDirectory` | `data` (the image: `/data`) | Where the account and the session are kept |
| `Volkswagen:PollInterval` | `00:05:00` | How often to read while Gleanvolt has a charging session open, or the car says it is charging |
| `Volkswagen:IdlePollInterval` | `00:15:00` | How often to read otherwise |
| `Volkswagen:MinimumTimeBetweenReads` | `00:00:30` | A read asked for sooner answers with the last reading |
| `Volkswagen:MinimumTimeBetweenLogins` | `00:05:00` | The floor between credential sign-ins |

Any key can be an environment variable (`Gleanvolt__Token`), a command-line argument (`--Gleanvolt:Token=…`) or a user
secret. The account is not configuration: you enter it on the page.

## The data directory holds passwords

The data directory holds two files:

- `account.json`: the VW ID, **the password** and the VIN.
- `session.json`: the signed-in session's cookies. **Whoever has them is signed in as you.**

That account also unlocks and locates the car. Both go through the SDK's secret store. On Linux they are plain JSON,
readable and writable by the plugin's user alone (`0600`), in a directory only that user can open (`0700`): nothing is
encrypted. What protects them is those permissions, and who can read the disk or the Docker volume. On Windows they are
encrypted with DPAPI for the user the plugin runs as. Never put the directory in a backup or a share you wouldn't give
the password to, and never in a repository. Neither file is ever logged.

`keys/` beside them holds the page's own ASP.NET Core keys (its Blazor circuits), not your account.

The image runs as the non-root `app` user (UID 1654), and `/data` is that user's alone. A named volume takes those
permissions over; a bind-mounted host directory must be `chown 1654:1654` and `chmod 700`.

## Moving from the plugin built in Gleanvolt's repository

Before gleanvolt#474 this plugin lived in Gleanvolt's repository (`plugins/Gleanvolt.Plugin.Volkswagen`) and was built
by hand. Its data directory reads unchanged: the same file names, the same section, the same port. Run the image with
the old volume (`-v gleanvolt-volkswagen:/data`) and it stays signed in.

## Building

```sh
dotnet test volkswagen/Gleanvolt.Plugin.Volkswagen.slnx
docker build -f docker/Dockerfile --build-arg PLUGIN=Volkswagen --build-arg PORT=8095 -t gleanvolt-plugin-volkswagen .
```

The tests stand a loopback socket in for volkswagen.de and check every reading against Gleanvolt's own rules through
the SDK's `VehicleTestHub`.

## What changed from Gleanvolt's built-in feed

The volkswagen.de client, its three-rung sign-in, the single cookie jar, `rememberBrowser`, the per-car routing lookup,
the 5-minute floor between credential sign-ins and the rule that a failure stops the feed until you sign in are the
built-in's. What differs:

| What | Built-in | Plugin | Why |
| --- | --- | --- | --- |
| Dependencies | `Gleanvolt.Core`, `Gleanvolt.Infrastructure` | `Gleanvolt.Cars.Hosting` only | A plugin sees only the SDK |
| The reading | `VehicleState`, with a source id | The contract's `VehicleReading` | Gleanvolt names a provider's reading after the provider |
| Time to full over 48 hours | Kept, up to 7 days | Left out; the rest of the reading is sent | Gleanvolt refuses a whole reading over 48 hours |
| The car's target SOC | Parsed, unused | Not copied | Nothing used it, and the contract has no field for it |
| Account | On Gleanvolt's Car page, in its secret store | On the plugin's page, in `account.json` | A plugin has no Gleanvolt settings. A new VW ID or VIN needs a sign-in; a new password alone doesn't |
| Texts | Gleanvolt's phrases | `Resources/PageText.resx` and `.cs.resx`, chosen by the `culture` Gleanvolt opens the page with | Gleanvolt's phrases are its own |
| Status | `VehicleSourceHealth` with phrases | A code (`not-set-up`, `needs-sign-in`) Gleanvolt words itself, and the detail in English and Czech | |
| How often to read | 5 min while Gleanvolt's charge control has a session open, 15 otherwise | The same, **or** while the car says it is charging; a read at once when a session opens | A charge started from the car or at a public charger is followed |
| What stops it | A code wanted, no reading, an HTTP failure or a timeout | **Any** exception too | An unexpected failure must not become a sign-in on a clock |
| A changed account | Takes a restart | Stops reading until you sign in | No credentials are replayed that you didn't ask to use |
| Reads close together | Each *Ask the car* reads | A read within 30 s answers with the last reading | A reconnecting Gleanvolt must not mean a burst at VW |
| Where you sign in | Gleanvolt's Car page | The plugin's page, in a frame on the Car page | The protocol carries no sign-in |
