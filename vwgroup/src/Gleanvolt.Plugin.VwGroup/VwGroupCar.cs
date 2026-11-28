using System.Net;
using Gleanvolt.Cars;
using Gleanvolt.Plugin.VwGroup.Resources;
using Gleanvolt.Providers.Contracts;
using Gleanvolt.Providers.Contracts.Vehicle;

namespace Gleanvolt.Plugin.VwGroup;

/// <summary>
/// The VW Group Data Act portal on the car layer (gleanvolt#140, #475): one car, one session, the portal's own clock.
/// A port of Gleanvolt's built-in <c>VwGroupUpdateService</c>, rule for rule.
///
/// <para><b>It holds the session.</b> <see cref="VwGroupPortalReader"/> (Check now) builds a cookie jar and signs in
/// afresh on every press, which is right for a button and wrong for a feed: replaying a password at a real identity
/// provider on a schedule is how accounts get locked. This keeps one <see cref="HttpClient"/> and one cookie jar for
/// the life of the process, or until the owner saves the account, and the client signs in again only when the portal
/// bounces it. Every sign-in is timed against the previous one and logged: how long a session lives is known only
/// from that.</para>
///
/// <para><b>Fifteen minutes, whatever the car is doing.</b> The portal is a batch delivery whose continuous data
/// request runs every fifteen minutes, so asking faster achieves nothing, during a charge or not. Repeated failures
/// double it up to an hour; "nothing delivered yet" is not a failure and keeps it.</para>
///
/// <para><b>Blocked is a full stop.</b> A refused password, a consent screen, a one-time code, a car the account can't
/// see or a portal with no data request can't be fixed by asking again: nothing is asked until the owner saves the
/// account or presses Try again on the page.</para>
/// </summary>
public sealed class VwGroupCar : PluginCar, IDisposable
{
    /// <summary>The portal's own delivery cadence, the fastest that can ever be useful.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

    /// <summary>How far a repeated failure may push the interval out. Four missed deliveries.</summary>
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(1);

    private readonly TimeProvider _time;
    private readonly VwGroupAccount _account;
    private readonly ILogger<VwGroupCar> _logger;
    private readonly HttpMessageHandler? _transport;
    private readonly Lock _clientGate = new();

    private HttpMessageHandler? _handler;
    private HttpClient? _http;
    private VwGroupPortalClient? _client;

    private DateTimeOffset? _sessionStartedAt;
    private int _sessions;
    private int _consecutiveFailures;

    // Which account the client was built for: a save raises it, and a read that finishes under an older one reports
    // nothing, since its answer (a reading, a refusal) belongs to the account it was made with.
    private int _generation;
    private TimeSpan _nextDelay = Interval;

    /// <param name="transport">
    /// The HTTP transport, so a test can drive the whole feed against a stubbed portal. Null builds the real one, with
    /// the cookie jar that <b>is</b> the session; a supplied one is the caller's to dispose.
    /// </param>
    public VwGroupCar(
        CarPollOptions options, TimeProvider time, VwGroupAccount account, ILogger<VwGroupCar> logger, HttpMessageHandler? transport = null)
        : base(options, time)
    {
        ArgumentNullException.ThrowIfNull(account);
        _time = time;
        _account = account;
        _logger = logger;
        _transport = transport;

        account.Changed += OnAccountChanged;
        if (!account.IsComplete)
        {
            BlockForTheAccount();
        }
    }

    /// <summary>How long the current portal session has been alive, or null when there is none. A lower bound.</summary>
    public TimeSpan? SessionAge => _sessionStartedAt is { } started ? _time.GetUtcNow() - started : null;

    /// <summary>How many times the feed has signed in since it started.</summary>
    public int Sessions => _sessions;

    /// <summary>The car's own charge limit from the last delivery that had it. The reading has no place for it.</summary>
    public double? TargetSocPercent { get; private set; }

    /// <summary>Never while blocked; otherwise the portal's fifteen minutes, pushed out by failures.</summary>
    public override TimeSpan NextDelay => IsBlocked ? Timeout.InfiniteTimeSpan : _nextDelay;

    protected override async Task<VehicleReading?> FetchAsync(VehicleInfo? car, CancellationToken cancellationToken)
    {
        if (!_account.IsComplete)
        {
            BlockForTheAccount();
            return null;
        }

        var (client, generation) = Client();

        try
        {
            var result = await client.GetVehicleStateAsync(cancellationToken).ConfigureAwait(false);
            if (generation != Volatile.Read(ref _generation))
            {
                return null;
            }

            _consecutiveFailures = 0;
            _nextDelay = Interval;
            if (result.TargetSocPercent is { } target)
            {
                TargetSocPercent = target;
            }

            if (result.UnmappedFields.Count > 0)
            {
                _logger.LogDebug(
                    "The VW portal sent {Count} field(s) nothing here reads: {Fields}.",
                    result.UnmappedFields.Count, string.Join(", ", result.UnmappedFields));
            }

            return result.State;
        }
        catch (VwGroupPortalException failure)
        {
            if (generation == Volatile.Read(ref _generation))
            {
                Record(failure);
            }

            return null;
        }
    }

    // What a failure does: whether the owner has to act, and when to ask again.
    private void Record(VwGroupPortalException failure)
    {
        var why = Sentence(failure);

        // Named rather than derived from IsWorthRetrying, which is a different question. UnusableData is not worth
        // retrying this instant and is still not the owner's to fix: it wants a code change, and the next delivery
        // may carry the fields.
        if (BlockCode(failure.Failure) is { } code)
        {
            Block(why, code);
            _logger.LogWarning(
                "The VW portal feed needs you ({Failure}): {Reason} Nothing is asked until the account is saved or "
                + "Try again is pressed on the plugin's page.",
                failure.Failure, failure.Message);
            return;
        }

        _consecutiveFailures++;

        // "Nothing to download yet" is not a fault and must not slow the feed: a new data request takes hours to fill,
        // and backing off would take hours more to notice it had.
        _nextDelay = failure.Failure == VwGroupFailure.NoDataAvailable ? Interval : Backoff(_consecutiveFailures);
        Problem(
            why,
            failure.Failure == VwGroupFailure.UnusableData ? ProviderStatusCodes.ServiceChanged : ProviderStatusCodes.Unreachable,
            needsOwner: false);

        _logger.LogWarning(
            "The VW portal feed produced no reading ({Failure}): {Reason} Next attempt in {Delay}.",
            failure.Failure, failure.Message, _nextDelay);
    }

    private static string? BlockCode(VwGroupFailure failure) => failure switch
    {
        VwGroupFailure.NotConfigured => ProviderStatusCodes.NotSetUp,
        VwGroupFailure.SignInRejected or VwGroupFailure.VehicleNotFound => ProviderStatusCodes.Refused,
        VwGroupFailure.OwnerActionRequired or VwGroupFailure.NoDataRequest => ProviderStatusCodes.NeedsSignIn,
        _ => null,
    };

    // The client's own detail travels as text: it quotes what the portal said, and never a credential.
    private static Words Sentence(VwGroupPortalException failure) => Say.Of(failure.Failure switch
    {
        VwGroupFailure.SignInRejected => nameof(PageText.SignInRejected),
        VwGroupFailure.OwnerActionRequired => nameof(PageText.OwnerAction),
        VwGroupFailure.NoDataRequest => nameof(PageText.NoDataRequest),
        VwGroupFailure.VehicleNotFound => nameof(PageText.CarNotFound),
        VwGroupFailure.NotConfigured => nameof(PageText.Detail),
        VwGroupFailure.NoDataAvailable => nameof(PageText.NoData),
        VwGroupFailure.UnusableData => nameof(PageText.Unusable),
        _ => nameof(PageText.NoReading),
    }).Format(failure.Message);

    private void BlockForTheAccount() =>
        Block(Say.Of(nameof(PageText.AccountNeeds)).Format(_account.Options.DescribeWhatIsMissingWords()), ProviderStatusCodes.NotSetUp);

    // The owner saved the account or forgot the password: a new session with what is saved now, tried at once.
    private void OnAccountChanged()
    {
        DropClient();
        _consecutiveFailures = 0;
        _nextDelay = Interval;

        if (!_account.IsComplete)
        {
            BlockForTheAccount();
        }
        else
        {
            // Blocked or not: a read on its way belongs to the old account, and the poller may be asleep for an hour.
            Resume();
        }
    }

    /// <summary>Doubling from the natural interval, capped. Deterministic, so a test can state it.</summary>
    private static TimeSpan Backoff(int consecutiveFailures)
    {
        var delay = Interval * Math.Pow(2, Math.Min(consecutiveFailures, 8) - 1);
        return delay > MaxBackoff ? MaxBackoff : delay;
    }

    // The one client, built on first use and kept: the cookie jar is the session.
    private (VwGroupPortalClient Client, int Generation) Client()
    {
        lock (_clientGate)
        {
            if (_client is not null)
            {
                return (_client, _generation);
            }

            _handler = _transport ?? VwGroupSignIn.CreateHandler(new CookieContainer());
            _http = new HttpClient(_handler, disposeHandler: false);
            _client = new VwGroupPortalClient(_http, _account.Options, logger: _logger);
            _client.SignedIn += OnSignedIn;
            return (_client, _generation);
        }
    }

    private void OnSignedIn()
    {
        var now = _time.GetUtcNow();
        _sessions++;

        if (_sessionStartedAt is { } started)
        {
            // A lower bound: the session was alive at the previous read and gone at this one.
            _logger.LogInformation(
                "The VW portal session lasted at least {Lifetime} before it was bounced (session {Count}).",
                now - started, _sessions);
        }
        else
        {
            _logger.LogInformation("Signed in to the VW portal; timing how long the session lasts.");
        }

        _sessionStartedAt = now;
    }

    private void DropClient()
    {
        lock (_clientGate)
        {
            _generation++;
            if (_client is not null)
            {
                _client.SignedIn -= OnSignedIn;
                _client = null;
            }

            // A read on its way keeps the client it took; its HttpClient goes with the next collection, not here.
            _http = null;
            if (!ReferenceEquals(_handler, _transport))
            {
                _handler = null;
            }

            _sessionStartedAt = null;
        }
    }

    public void Dispose()
    {
        _account.Changed -= OnAccountChanged;
        lock (_clientGate)
        {
            if (_client is not null)
            {
                _client.SignedIn -= OnSignedIn;
                _client = null;
            }

            _http?.Dispose();
            if (!ReferenceEquals(_handler, _transport))
            {
                _handler?.Dispose();
            }

            _http = null;
            _handler = null;
        }
    }
}
