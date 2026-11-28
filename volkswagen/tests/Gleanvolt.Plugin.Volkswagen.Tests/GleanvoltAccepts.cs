using Gleanvolt.Cars;
using Gleanvolt.Providers.Contracts.Vehicle;
using Gleanvolt.Providers.Testing;
using Microsoft.Extensions.Time.Testing;

namespace Gleanvolt.Plugin.Volkswagen.Tests;

/// <summary>
/// Whether Gleanvolt would take a reading: published through the SDK to its test hub, which checks every reading by
/// Gleanvolt's own rules, on a clock set to <paramref name="now"/>.
/// </summary>
internal static class GleanvoltAccepts
{
    public static async Task<IReadOnlyList<string>> ProblemsAsync(VehicleReading reading, DateTimeOffset now)
    {
        var time = new FakeTimeProvider(now);
        await using var harness = new CarPluginHarness(new PluginInfo("volkswagen", "Volkswagen", "Volkswagen", 8095));
        var hub = await harness.ConnectAsync(new FixedCar(reading, time), new VehicleTestHubOptions { Time = time }, time: time);

        await PluginHarness.Eventually(() => hub.Readings.Count + hub.Refusals.Count > 0, "the reading reaches the hub");
        return hub.Refusals.Count == 0 ? [] : hub.Refusals[0].Problems;
    }

    private sealed class FixedCar(VehicleReading reading, TimeProvider time) : PluginCar(new CarPollOptions(), time)
    {
        protected override Task<VehicleReading?> FetchAsync(VehicleInfo? car, CancellationToken cancellationToken) =>
            Task.FromResult<VehicleReading?>(reading);
    }
}
