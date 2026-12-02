# Gleanvolt car plugins

The car plugins for [Gleanvolt](https://github.com/mpospisil/gleanvolt), the solar EV-charging controller. A car
plugin is a small program for one car maker's service. It reads the car's state of charge, whether it is plugged in
and whether it is charging, so that a charge target can be set in percent. It has its own page for the account and the
sign-in, and it connects to Gleanvolt and asks to be paired. Gleanvolt plans the charge; the plugin only reads the car.
A car fix ships here, without a Gleanvolt release.

Without a car plugin Gleanvolt still charges ("Another manufacturer — charge only" on its Car page): targets are then
set in kWh.

| Plugin | Cars | Over | Image | Page |
|---|---|---|---|---|
| [Volkswagen](volkswagen/README.md) | Volkswagen ID. cars, with a VW ID account | volkswagen.de | `ghcr.io/mpospisil/gleanvolt-plugin-volkswagen` | 8095 |
| [MyŠkoda](skoda/README.md) | Škoda, with an API key from the MySkoda app | the MyŠkoda Public API | `ghcr.io/mpospisil/gleanvolt-plugin-skoda` | 8101 |
| [VW Group Data Act](vwgroup/README.md) | any VW Group brand (Cupra, Audi, SEAT, …), with its brand account | the EU Data Act portal | `ghcr.io/mpospisil/gleanvolt-plugin-vwgroup` | 8102 |
| [Sample](sample/README.md) | a simulated car, the template for a new one | — | not released | 8103 |

Each released plugin is released on its own, by a tag `<name>-v<version>` such as `volkswagen-v1.0.0`, through
[gleanvolt-plugin-release](https://github.com/mpospisil/gleanvolt-plugin-release), as an image (`linux/amd64`,
`linux/arm64`), a `.deb` (amd64, arm64), a winget package and a self-contained zip (`win-x64`, `linux-x64`,
`linux-arm64`). Each folder's README says how to run it. Gleanvolt 1.3.3 or later for pairing.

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
[docs/PROVIDERS.md](https://github.com/mpospisil/gleanvolt/blob/main/docs/PROVIDERS.md#the-vehicle-kind). A car worth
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
