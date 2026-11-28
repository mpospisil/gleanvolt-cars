using Gleanvolt.Cars;
using Gleanvolt.Plugin.Sample.Resources;
using Gleanvolt.Providers.Contracts;
using Gleanvolt.Providers.Contracts.Vehicle;

namespace Gleanvolt.Plugin.Sample;

/// <summary>
/// A pretend car, plugged in and charging: <see cref="StartSocPercent"/> when the sample starts, one point every
/// <see cref="Step"/>, capped at <see cref="LimitSocPercent"/>, then complete. The range follows the SOC and the pack
/// from Gleanvolt's welcome. Behind a pretend account: until one is entered on the page, the owner is needed, as a real
/// car's sign-in would make them.
/// </summary>
public sealed class SimulatedCar : PluginCar
{
    /// <summary>What the sample is: its id, its name, its section and its page's port.</summary>
    public static readonly PluginInfo Plugin = new("vehicle-sample", "Vehicle sample", "Sample", Port: 8103);

    public static readonly TimeSpan Step = TimeSpan.FromMinutes(3);
    public const double StartSocPercent = 40;
    public const double LimitSocPercent = 80;
    public const double DefaultCapacityKWh = 60;
    public const double KWhPerKm = 0.18;

    private readonly TimeProvider _time;
    private readonly DateTimeOffset _started;
    private readonly SavedSetting _account;

    public SimulatedCar(CarPollOptions options, TimeProvider time, PluginSettings settings)
        : base(options, time)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _time = time;
        _started = time.GetUtcNow();
        _account = settings.Get("account");

        if (_account.Current is null)
        {
            Block(Text(nameof(PageText.NotSetUp)), ProviderStatusCodes.NotSetUp);
        }
    }

    /// <summary>The pretend account, or null.</summary>
    public string? Account => _account.Current;

    /// <summary>Saves the account and reads again: what a real plugin does once the maker has accepted the sign-in.</summary>
    public void SignIn(string account)
    {
        _account.Save(account);
        if (_account.Current is not null)
        {
            Resume();
        }
    }

    /// <summary>As if the maker had signed the account out: nothing is read until the owner signs in again.</summary>
    public void Expire() => Block(Text(nameof(PageText.Expired)), ProviderStatusCodes.NeedsSignIn);

    protected override Task<VehicleReading?> FetchAsync(VehicleInfo? car, CancellationToken cancellationToken)
    {
        var steps = (int)((_time.GetUtcNow() - _started) / Step);
        var soc = Math.Min(LimitSocPercent, StartSocPercent + steps);
        var complete = soc >= LimitSocPercent;

        // Captured when the SOC last moved: once complete, the car stops reporting changes.
        var capturedSteps = complete ? (int)(LimitSocPercent - StartSocPercent) : steps;
        var capacity = car?.BatteryCapacityKWh is > 0 and var known ? known : DefaultCapacityKWh;

        return Task.FromResult<VehicleReading?>(new VehicleReading(
            CapturedAt: _started + capturedSteps * Step,
            SocPercent: soc,
            RangeMetres: Math.Round(soc / 100 * capacity / KWhPerKm) * 1000,
            ChargeTimeRemaining: (LimitSocPercent - soc) * Step,
            ChargeState: complete ? CarChargeState.Complete : CarChargeState.Charging,
            PlugState: CarPlugState.Connected));
    }

    private static Words Text(string key) => Words.From(PageText.ResourceManager, key);
}
