using Gleanvolt.Cars;
using Gleanvolt.Plugin.Sample;
using Gleanvolt.Providers.Contracts;
using Gleanvolt.Providers.Contracts.Vehicle;
using Gleanvolt.Providers.Testing;
using Microsoft.Extensions.Time.Testing;

namespace Gleanvolt.Plugin.Sample.Tests;

/// <summary>The sample on the car layer: a pretend account to set up, a pretend car that charges, a clock.</summary>
public sealed class SampleTests : IAsyncDisposable
{
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly CarPluginHarness _harness = new(SimulatedCar.Plugin);

    public ValueTask DisposeAsync() => _harness.DisposeAsync();

    [Fact]
    public async Task WithoutAnAccountTheOwnerIsNeededAndNothingIsRead()
    {
        var car = NewCar();

        await car.ReadAsync(null, default);

        Assert.True(car.IsBlocked);
        Assert.True(car.Status!.NeedsOwner);
        Assert.Equal(ProviderStatusCodes.NotSetUp, car.Status.Code);
        Assert.Null(car.LastReading);
    }

    [Fact]
    public async Task AfterTheAccountItReadsAndPublishes()
    {
        var car = NewCar();
        car.SignIn("owner@example.com");

        var hub = await _harness.ConnectAsync(car, time: _time);
        var reading = await hub.WaitForReadingAsync();

        Assert.Equal(SimulatedCar.StartSocPercent, reading.SocPercent);
        Assert.Equal(CarPlugState.Connected, reading.PlugState);
        Assert.Equal(CarChargeState.Charging, reading.ChargeState);
        Assert.Equal("owner@example.com", _harness.Settings.Get("account").Current);
    }

    [Fact]
    public async Task UnpairedItStillReadsOnItsClock()
    {
        var car = NewCar();
        car.SignIn("owner@example.com");

        await _harness.StartAsync(car, _time);
        await PluginHarness.Eventually(() => car.LastReading is not null, "the read at start");
        var first = car.LastReadAt;

        // The car charges, so the clock is the charging one: five minutes. Moved a minute at a time until it has read.
        await PluginHarness.Eventually(
            () =>
            {
                _time.Advance(TimeSpan.FromMinutes(1));
                return car.LastReadAt > first;
            },
            "a read on the clock");
        Assert.False(_harness.Connection!.IsAttached);
    }

    [Fact]
    public async Task WhileChargingTheSocClimbsAPointEveryStep()
    {
        var car = NewCar();
        car.SignIn("owner@example.com");

        var first = await car.ReadAsync(null, default);
        _time.Advance(SimulatedCar.Step);
        var second = await car.ReadAsync(null, default);

        Assert.Equal(first!.SocPercent + 1, second!.SocPercent);
    }

    [Fact]
    public async Task AnExpiredSignInStopsReadingUntilTheOwnerSignsInAgain()
    {
        var car = NewCar();
        car.SignIn("owner@example.com");
        await car.ReadAsync(null, default);

        car.Expire();
        _time.Advance(SimulatedCar.Step);
        var during = await car.ReadAsync(null, default);

        Assert.Equal(ProviderStatusCodes.NeedsSignIn, car.Status!.Code);
        Assert.Equal(SimulatedCar.StartSocPercent, during!.SocPercent);

        car.SignIn("owner@example.com");
        var after = await car.ReadAsync(null, default);

        Assert.True(car.Status.Healthy);
        Assert.Equal(SimulatedCar.StartSocPercent + 1, after!.SocPercent);
    }

    private SimulatedCar NewCar() => new(new CarPollOptions(), _time, _harness.Settings);
}
