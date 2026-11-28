using Gleanvolt.Cars;
using Gleanvolt.Plugin.Volkswagen.Resources;
using Gleanvolt.Providers.Contracts;
using Gleanvolt.Providers.Contracts.Vehicle;

namespace Gleanvolt.Plugin.Volkswagen;

/// <summary>
/// The car, read from volkswagen.de (#410), on the car layer (gleanvolt#474): the layer's gate, clock and status around
/// one request, <see cref="VwWebsiteClient.GetReadingAsync"/>.
///
/// <para><b>The built-in's lockout rule, kept.</b> Any failure (volkswagen.de unreachable, a code wanted, an answer
/// that is no reading) stops reading until the owner signs in on the page: retrying on a clock is how a VW ID account
/// gets a stream of emailed codes, and then locked. Another account or car stops it too, and so does a missing
/// account. A new password alone doesn't.</para>
/// </summary>
public sealed class VolkswagenCar : PluginCar
{
    private readonly AccountStore _account;
    private readonly VwWebsiteClient _client;
    private readonly ILogger<VolkswagenCar> _logger;

    public VolkswagenCar(CarPollOptions options, TimeProvider time, AccountStore account, VwWebsiteClient client, ILogger<VolkswagenCar> logger)
        : base(options, time)
    {
        ArgumentNullException.ThrowIfNull(account);
        _account = account;
        _client = client;
        _logger = logger;

        if (!account.Current.IsComplete)
        {
            NotSetUp();
        }

        // Another account or car: read nothing until the owner has signed in with it.
        account.IdentityChanged += () =>
        {
            if (account.Current.IsComplete)
            {
                Stop(Say.Of(nameof(PageText.AccountChanged)));
            }
            else
            {
                NotSetUp();
            }
        };
    }

    /// <summary>
    /// Stops reading until the owner signs in on the page, and tells Gleanvolt the owner is needed, with what happened
    /// in both languages. Nothing is sent to VW until then.
    /// </summary>
    public void Stop(Words what)
    {
        ArgumentNullException.ThrowIfNull(what);
        _logger.LogWarning("Stopped reading the car until the owner signs in on the plugin's page: {What}", what.En);
        Block(what.Then(Say.Of(nameof(PageText.ResumesAfterSignIn))), ProviderStatusCodes.NeedsSignIn);
    }

    protected override async Task<VehicleReading?> FetchAsync(VehicleInfo? car, CancellationToken cancellationToken)
    {
        if (!_account.Current.IsComplete)
        {
            NotSetUp();
            return null;
        }

        if (await _client.GetReadingAsync(cancellationToken).ConfigureAwait(false) is { } reading)
        {
            return reading;
        }

        Stop(Say.Of(_client.AwaitingCode ? nameof(PageText.WantsCode) : nameof(PageText.NoReading)));
        return null;
    }

    protected override void OnFetchFailed(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        _logger.LogWarning("Asking volkswagen.de for the car failed ({Reason}).", exception.Message);
        Stop(Say.Of(nameof(PageText.Unreachable)).Format(exception.Message));
    }

    // Gleanvolt words the code itself (#415); the detail is for a Gleanvolt older than vehicle 1.3, and the page.
    private void NotSetUp() => Block(Say.Of(nameof(PageText.NotSetUp)), ProviderStatusCodes.NotSetUp);
}
