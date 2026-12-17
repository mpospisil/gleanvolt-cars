# Gleanvolt car plugins

[Gleanvolt](https://github.com/mpospisil/gleanvolt) charges an electric car from your own solar power. It charges any
car with a Type 2 socket without knowing anything about it. A **car plugin** adds the car's own battery level: a small
program for one car maker's service, which reads the state of charge, whether the car is plugged in and whether it is
charging. Then a target can be set in percent ("80% by seven"), not only in kWh. Gleanvolt plans the charge; the plugin
only reads the car. A car fix ships here without a Gleanvolt release.

## The plugins

Each plugin's README is its setup page: the account it needs, how to sign in, and how to start the plugin.

| Plugin | Cars | How fresh | Status |
|---|---|---|---|
| [MyŠkoda](skoda/README.md) | Škoda, with an API key from the MySkoda app | 5–15 minutes | Expected, not yet run on a car |
| [Volkswagen](volkswagen/README.md) | Volkswagen ID. cars, with a VW ID account | About 20 seconds, with the plug state | **Verified** on an ID.4 |
| [VW Group Data Act](vwgroup/README.md) | Any VW Group brand (Audi, Bentley, Cupra, SEAT, Škoda, Volkswagen), through the EU Data Act portal | Hours behind the car; no plug state | Expected: verified on an ID.4 as Gleanvolt's built-in feed, the plugin not yet run on a car |

For a Volkswagen, take the Volkswagen plugin; for a Škoda, MyŠkoda; for the other brands, the Data Act plugin. One
car plugin reads the car at a time. Without one, Gleanvolt still charges, with targets in kWh ("Another manufacturer —
charge only" on its Car page).

## Plugins by other authors

| Plugin | Cars | Repository |
|---|---|---|

None yet. Wrote one in your own repository? [Open an issue](https://github.com/mpospisil/gleanvolt-cars/issues) to
have it listed here.

## Your car isn't here?

You can add it: anything that can read your car (the maker's API, an OBD dongle, Bluetooth, another app) can be a
plugin. Start from the [sample](sample/README.md), a simulated car made to be copied. An AI agent such as Claude Code
can do that work with you; a skill for cars is coming, like the one for inverters.
[Add your own device](https://mpospisil.github.io/gleanvolt/latest/en/devices/add-your-own/) in Gleanvolt's manual has
the steps. Then hand it in as a pull request here: it is reviewed and released with the others.

A plugin kept here should read the car through an interface the maker documents for owners, so it doesn't break
overnight. By late 2025, **BMW and MINI's CarData** (an API and a live stream, free) was the best candidate for the next
one; Tesla's Fleet API may do but wakes the car. Hyundai, Kia, Stellantis, Renault, Porsche, Volvo and Mazda offered
no continuous feed yet. Their cars still charge; a plugin in your own repository can read them anyway.

## Images and pages

| Plugin | Over | Image | Page |
|---|---|---|---|
| skoda | the MyŠkoda Public API | `ghcr.io/mpospisil/gleanvolt-plugin-skoda` | 8101 |
| volkswagen | volkswagen.de | `ghcr.io/mpospisil/gleanvolt-plugin-volkswagen` | 8095 |
| vwgroup | the EU Data Act portal | `ghcr.io/mpospisil/gleanvolt-plugin-vwgroup` | 8102 |
| sample | — | not released | 8103 |

Each released plugin is released on its own, by a tag `<name>-v<version>` such as `volkswagen-v1.0.0`, through
[gleanvolt-plugin-release](https://github.com/mpospisil/gleanvolt-plugin-release), as an image (`linux/amd64`,
`linux/arm64`), a `.deb` (amd64, arm64), a winget package and a self-contained zip (`win-x64`, `linux-x64`,
`linux-arm64`). Each folder's README says how to run it. Gleanvolt 1.4.0 or later for pairing.

## Layout: a solution per car

Each car is a folder of its own, laid out as a plugin in its own repository is:

```
volkswagen/
  Gleanvolt.Plugin.Volkswagen.slnx
  README.md
  src/Gleanvolt.Plugin.Volkswagen/      the plugin: Program.cs, its car, Pages/Home.razor
  tests/Gleanvolt.Plugin.Volkswagen.Tests/
```

A car references only packages from nuget.org: `Gleanvolt.Cars.Hosting` (the host, the page, the settings, the car's
base with its clock) and, for its tests, `Gleanvolt.Providers.Testing` (`CarPluginHarness`, `VehicleTestHub`). Nothing
is shared between the folders but `Directory.Build.props`, `Directory.Build.targets` and `NuGet.config`, so any one of
them can be lifted into a repository of its own unchanged, with those files beside it.

A plugin's page and status texts live in `Resources/PageText.resx` (English, the neutral file) and
`Resources/PageText.cs.resx` (Czech) under its `src` folder. The root `Directory.Build.targets` generates an internal
`PageText` class from the neutral file, so a missing key is a compile error. A language the plugin lacks falls back to
English. Statuses use `Words.From(PageText.ResourceManager, nameof(PageText.Key))`.

## Your own car, in your own repository

You don't need this repository to support another car. Start a repository with a folder like the ones here (the
[sample](sample/README.md) is the place to start), and follow the
[Gleanvolt.Cars.Hosting README](https://github.com/mpospisil/gleanvolt/blob/main/src/Gleanvolt.Cars.Hosting/README.md).
A plugin is a `PluginCar` with one method, the read from the car's maker, a page in the shared `CarFrame`, and a
`Program.cs` that names it. Gleanvolt takes any car plugin the owner accepts, or one given its token by hand; the owner
runs it. The contract is in Gleanvolt's
[Writing a plugin](https://github.com/mpospisil/gleanvolt/blob/main/docs/WRITING_A_PLUGIN.md#the-vehicle-kind). A car worth
having here is welcome as a pull request.

## Building

```sh
dotnet test volkswagen/Gleanvolt.Plugin.Volkswagen.slnx      # one car
dotnet test Gleanvolt.Cars.slnx                              # every car
```

The tests run each plugin against the SDK's `VehicleTestHub` over a real socket, with a fake of the car's service.

The packages come from nuget.org (`GleanvoltSdkVersion` in `Directory.Build.props`). To build against ones not
released yet, pack them from Gleanvolt's source into `artifacts/feed/`, which `NuGet.config` also reads:

```sh
cd ../gleanvolt
for p in Gleanvolt.Providers.Contracts Gleanvolt.Providers.Client Gleanvolt.Providers.Testing Gleanvolt.Plugins.Hosting Gleanvolt.Chargers.Hosting Gleanvolt.Cars.Hosting Gleanvolt.Modbus; do
  dotnet pack src/$p -c Release -p:BuildNumber=3 -p:VersionSuffix=preview.6 -o ../gleanvolt-cars/artifacts/feed
done
```

An image, from the repository root: `docker build -f docker/Dockerfile --build-arg PLUGIN=Volkswagen --build-arg PORT=8095 .`

## Releasing

Push a tag `<name>-v<version>`, such as `volkswagen-v1.0.1`. To try everything without publishing:

```sh
gh workflow run release.yml -f tag=<name>-v<version> -f dry-run=true
```

A dry run builds the branch it is dispatched on; the tag only names the plugin and version, so it need not exist yet.
A dispatch without `dry-run` rebuilds the tag only when its run failed before the Release existed; otherwise delete
the Release (not the tag) first, then re-run.

The secrets are `RELEASE_TAG_TOKEN` and `WINGET_TOKEN`. A plugin goes on winget once its first manual submission is
merged and `"winget": true` is set in its row of `plugins.json`.

## Licence

MIT (`LICENSE`). Third-party components: `THIRD-PARTY-NOTICES.md`.
