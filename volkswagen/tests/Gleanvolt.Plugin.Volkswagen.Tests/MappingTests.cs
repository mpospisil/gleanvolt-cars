using Gleanvolt.Providers.Contracts.Vehicle;

namespace Gleanvolt.Plugin.Volkswagen.Tests;

/// <summary>
/// The plugin's status → <see cref="VehicleReading"/> mapping (#410), against the built-in feed's real capture from the
/// reference ID.4, and checked by Gleanvolt's own rules through the SDK's test hub: what Gleanvolt would do with it.
/// </summary>
public class MappingTests
{
    private static readonly DateTimeOffset Captured = new(2026, 9, 5, 8, 39, 1, TimeSpan.Zero);

    internal static string Capture() => File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "VwWebsite", "charging-status.json"));

    [Fact]
    public void The_real_payload_maps_to_a_reading()
    {
        var reading = VwWebsiteChargingStatus.Parse(Capture(), out var error);

        Assert.Null(error);
        Assert.Equal(new VehicleReading(
            Captured,
            SocPercent: 55,
            RangeMetres: 220_000,
            ChargeTimeRemaining: TimeSpan.Zero,
            ChargeState: CarChargeState.Idle,
            PlugState: CarPlugState.Disconnected), reading);
    }

    /// <summary>The reason for the whole client: the car's own capture time, not the time it was read.</summary>
    [Fact]
    public void The_capture_time_is_the_cars_own()
    {
        Assert.Equal(Captured, VwWebsiteChargingStatus.Parse(Capture(), out _)!.CapturedAt);
    }

    [Fact]
    public async Task The_reading_passes_gleanvolts_validator()
    {
        var reading = VwWebsiteChargingStatus.Parse(Capture(), out _)!;

        Assert.Empty(await GleanvoltAccepts.ProblemsAsync(reading, Captured.AddMinutes(10)));
    }

    [Theory]
    [InlineData("charging", CarChargeState.Charging)]
    [InlineData("readyForCharging", CarChargeState.Idle)]
    [InlineData("notReadyForCharging", CarChargeState.Idle)]
    [InlineData("conservation", CarChargeState.Idle)]
    [InlineData("chargePurposeReachedAndNotConservationCharging", CarChargeState.Complete)]
    [InlineData("chargePurposeReachedAndConservation", CarChargeState.Complete)]
    [InlineData("somethingNew", CarChargeState.Unknown)]
    public async Task Charge_states_map_and_an_unknown_one_costs_only_itself(string value, CarChargeState expected)
    {
        var reading = VwWebsiteChargingStatus.Parse(Payload(chargingState: value), out var error);

        Assert.Null(error);
        Assert.Equal(expected, reading!.ChargeState);
        Assert.Equal(55, reading.SocPercent);
        Assert.Empty(await GleanvoltAccepts.ProblemsAsync(reading, Captured));
    }

    [Theory]
    [InlineData("connected", CarPlugState.Connected)]
    [InlineData("disconnected", CarPlugState.Disconnected)]
    [InlineData("invalid", CarPlugState.Unknown)]
    public void Plug_states_map(string value, CarPlugState expected)
    {
        Assert.Equal(expected, VwWebsiteChargingStatus.Parse(Payload(plug: value), out _)!.PlugState);
    }

    /// <summary>
    /// The built-in kept up to 7 days; the contract refuses a whole reading over 48 hours, so the plugin
    /// leaves the time out and sends the rest.
    /// </summary>
    [Fact]
    public async Task A_remaining_time_over_48_hours_is_left_out_and_the_reading_still_passes()
    {
        var reading = VwWebsiteChargingStatus.Parse(Payload(remainingMinutes: 49 * 60), out _)!;

        Assert.Null(reading.ChargeTimeRemaining);
        Assert.Equal(55, reading.SocPercent);
        Assert.Empty(await GleanvoltAccepts.ProblemsAsync(reading, Captured));
        Assert.Equal(TimeSpan.FromHours(48), VwWebsiteChargingStatus.Parse(Payload(remainingMinutes: 48 * 60), out _)!.ChargeTimeRemaining);
    }

    [Fact]
    public async Task A_charging_reading_with_time_to_full_passes()
    {
        var reading = VwWebsiteChargingStatus.Parse(Payload(chargingState: "charging", plug: "connected", remainingMinutes: 95), out _)!;

        Assert.Equal(TimeSpan.FromMinutes(95), reading.ChargeTimeRemaining);
        Assert.Equal(CarPlugState.Connected, reading.PlugState);
        Assert.Empty(await GleanvoltAccepts.ProblemsAsync(reading, Captured));
    }

    /// <summary>#73's rule: a body we cannot believe is refused whole rather than half-trusted.</summary>
    [Theory]
    [InlineData(null, "empty")]
    [InlineData("", "empty")]
    [InlineData("not json", "not JSON")]
    [InlineData("""{"nothing":1}""", "no 'data'")]
    [InlineData("""{"data":{"batteryStatus":{"currentSOC_pct":55}}}""", "carCapturedTimestamp")]
    public void An_unusable_body_is_refused_with_a_reason(string? json, string expected)
    {
        Assert.Null(VwWebsiteChargingStatus.Parse(json, out var error));
        Assert.Contains(expected, error);
    }

    private static string Payload(string chargingState = "notReadyForCharging", string plug = "disconnected", int remainingMinutes = 0) =>
        "{\"data\":{\"batteryStatus\":{\"carCapturedTimestamp\":\"2026-09-05T08:39:01Z\",\"currentSOC_pct\":55,\"cruisingRangeElectric_km\":220},"
        + "\"chargingStatus\":{\"carCapturedTimestamp\":\"2026-09-05T08:39:01Z\",\"chargingState\":\"" + chargingState + "\","
        + "\"remainingChargingTimeToComplete_min\":" + remainingMinutes + "},"
        + "\"plugStatus\":{\"carCapturedTimestamp\":\"2026-09-05T08:39:01Z\",\"plugConnectionState\":\"" + plug + "\"}}}";
}
