# Vehicle sample: a pretend car, and the template for a new one

A car plugin on [`Gleanvolt.Cars.Hosting`](https://github.com/mpospisil/gleanvolt/blob/main/src/Gleanvolt.Cars.Hosting/README.md)
that reports one pretend car: **plugged in and charging, 40 % when the sample starts, one point every 3 minutes,
capped at 80 %, then complete.** The range follows the SOC and the pack size from Gleanvolt's welcome (60 kWh when
Gleanvolt doesn't know it), at 18 kWh per 100 km.

It shows each part of a car plugin once, so it is where a new one starts:

| Part | Here |
|---|---|
| The read from the car's maker | `SimulatedCar.FetchAsync`, which makes the reading up |
| The owner is needed | no account yet: `Block(…, not-set-up)`; **Expire the sign-in**: `Block(…, needs-sign-in)` |
| The owner acted | **Sign in** on the page saves the account and calls `Resume()` |
| A setting the page saves | the account, through `PluginSettings`, in the data directory |
| The page | `Pages/Home.razor`: the shared `CarFrame`, a line of its own, and its account section in `Settings` |
| Texts in English and Czech | `Resources/PageText.resx` and `PageText.cs.resx` |
| Tests without Gleanvolt | `tests/`: `CarPluginHarness` and `VehicleTestHub` |

The clock, the gate that asks the maker once however many reasons to read arrive, pairing and the waiting view are
the car layer's, and need nothing here.

> **Not for a live installation.** With *A plugin* chosen as the car's feed on Gleanvolt's Car page, a target set as a
> percentage converts from this pretend SOC, and the Overview shows the pretend car. Use a test installation.

It is not released as an image or a zip.

## Run it

```sh
dotnet run --project sample/src/Gleanvolt.Plugin.Sample
```

Its page is at `http://localhost:8103`. Until the owner accepts it in Gleanvolt (**Settings → Plugins**), the page is
the waiting view, with the pairing code. In Gleanvolt, choose **A plugin** under *What reads this car* on the Car page.
The sample's own page then shows inside Gleanvolt's Car page: enter any account and press **Sign in**.

| Setting | Default | |
|---|---|---|
| `Urls` | `http://localhost:8103` | Where the page listens |
| `Gleanvolt:Endpoint` | found on the LAN | Gleanvolt's address, when it can't be found |
| `Gleanvolt:Token` | from pairing | A token made on Settings → Plugins, instead of pairing |
| `DataDirectory` | `data` | The account and the page's keys |
| `Sample:PollInterval`, `Sample:IdlePollInterval`, `Sample:MinimumTimeBetweenReads` | 5 min, 15 min, 30 s | The clock |
