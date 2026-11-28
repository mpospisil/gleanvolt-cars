using Gleanvolt.Cars;
using Gleanvolt.Providers.Contracts.Vehicle;
using Gleanvolt.Providers.Testing;
using Microsoft.Extensions.Time.Testing;

namespace Gleanvolt.Plugin.VwGroup.Tests;

/// <summary>
/// The live capture's reading as Gleanvolt takes it: published through the SDK to its test hub, which checks every
/// reading by Gleanvolt's own rules, on a clock set to the capture's day.
/// </summary>
public sealed class MappingTests
{
    [Fact]
    public async Task Gleanvolt_takes_the_live_capture()
    {
        Assert.True(VwGroupReportBundle.TryRead(VwGroupFixtures.Bundle("id4-live-capture.json"), out var snapshots, out var error), error);
        var reading = VwGroupVehicleStateMapper.Map(snapshots).State!;
        var time = new FakeTimeProvider(reading.CapturedAt.AddMinutes(5));
        await using var harness = new CarPluginHarness(new PluginInfo("vwgroup", "VW Group Data Act", "VwGroup", 8102));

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
