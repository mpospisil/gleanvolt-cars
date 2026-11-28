using Gleanvolt.Cars;
using Gleanvolt.Providers.Contracts.Vehicle;
using Gleanvolt.Providers.Testing;
using Microsoft.Extensions.Time.Testing;

namespace Gleanvolt.Plugin.Skoda.Tests;

/// <summary>
/// The fixtures' readings as Gleanvolt takes them: published through the SDK to its test hub, which checks every
/// reading by Gleanvolt's own rules, on a clock set to the capture's day.
/// </summary>
public sealed class MappingTests
{
    [Theory]
    [InlineData("charging.json")]
    [InlineData("connect-cable.json")]
    public async Task Gleanvolt_takes_the_reading(string fixture)
    {
        var reading = SkodaVehicleResponse.Parse(SkodaFixtures.Read(fixture), out _)!;
        var time = new FakeTimeProvider(reading.CapturedAt.AddMinutes(5));
        await using var harness = new CarPluginHarness(new PluginInfo("skoda", "MyŠkoda", "Skoda", 8101));

        var hub = await harness.ConnectAsync(new FixedCar(reading, time), new VehicleTestHubOptions { Time = time }, time: time);
        await PluginHarness.Eventually(() => hub.Readings.Count + hub.Refusals.Count > 0, "the reading reaches the hub");

        Assert.Empty(hub.Refusals);
        Assert.Equal(reading.SocPercent, hub.Readings[0].SocPercent);
    }

    private sealed class FixedCar(VehicleReading reading, TimeProvider time) : PluginCar(new CarPollOptions(), time)
    {
        protected override Task<VehicleReading?> FetchAsync(VehicleInfo? car, CancellationToken cancellationToken) =>
            Task.FromResult<VehicleReading?>(reading);
    }
}
