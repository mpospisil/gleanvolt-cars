using System.Globalization;
using Gleanvolt.Cars;
using Gleanvolt.Plugin.Skoda.Resources;
using Gleanvolt.Providers.Contracts;
using Gleanvolt.Providers.Contracts.Vehicle;

namespace Gleanvolt.Plugin.Skoda;

/// <summary>
/// The MyŠkoda Public API on the car layer (gleanvolt#193, #475): the built-in feed's rules around one request,
/// <c>GET /api/v1/vehicles/{vin}?include=charging</c>.
///
/// <para><b>It keeps asking between charges.</b> A key has no session, and reading this API reads Škoda's cloud rather
/// than waking the car, so an idle read costs one request of the quota and nothing else.</para>
///
/// <para><b>The quota is the service's to keep.</b> Twenty requests an hour per VIN, shared with checking a key and with
/// anybody asking for a reading. The clock takes four an hour idle and twelve while charging, stops for the window once
/// only <see cref="ReservedForAsks"/> are left, and honours <c>Retry-After</c> exactly, reading
/// <c>RateLimit-Remaining</c> from every response rather than counting locally.</para>
///
/// <para><b>A key problem stops the feed until a new key arrives:</b> the page writes the key into the same
/// <see cref="SkodaApiKeyStore"/> this reads, and a new one resumes the clock.</para>
/// </summary>
public sealed class SkodaCar : PluginCar
{
    /// <summary>Requests the clock leaves in the window for a person: a Read now or two and a key being pasted.</summary>
    public const int ReservedForAsks = 3;

    /// <summary>The shortest gap between two requests: the clock and an ask in the same minute share one answer.</summary>
    public static readonly TimeSpan MinimumSpacing = TimeSpan.FromMinutes(1);

    /// <summary>How long before the key's expiry the page starts saying so.</summary>
    public static readonly TimeSpan ExpiryWarning = TimeSpan.FromDays(7);

    /// <summary>The least a car that declined a request is left alone: it declines to protect its 12 V battery or its sleep.</summary>
    public static readonly TimeSpan VehicleDeclinedBackoff = TimeSpan.FromMinutes(30);

    /// <summary>How far repeated failures may push the idle cadence out.</summary>
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(1);

    private readonly CarPollOptions _options;
    private readonly TimeProvider _time;
    private readonly SkodaApiKeyStore _keys;
    private readonly SkodaApiClient _client;
    private readonly SavedSetting _vin;
    private readonly ILogger<SkodaCar> _logger;
    private int _consecutiveFailures;
    private DateTimeOffset? _lastRequestAt;
    private DateTimeOffset? _notBefore;
    private DateTimeOffset? _lastExpiryWarningAt;

    public SkodaCar(CarPollOptions options, TimeProvider time, SkodaApiKeyStore keys, SkodaApiClient client, PluginSettings settings, ILogger<SkodaCar> logger)
        : base(options, time)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(settings);
        _options = options;
        _time = time;
        _keys = keys;
        _client = client;
        _vin = settings.Get("vin");
        _logger = logger;

        // A new key, a cleared key or a new VIN: the owner acted on the page, so the feed tries again (or says what is
        // still missing).
        keys.Changed += Reconsider;
        _vin.Changed += Reconsider;
        Reconsider();
    }

    /// <summary>The car's VIN, or null.</summary>
    public string? Vin => _vin.Current;

    /// <summary>The page's warning that the key expires within a week, or null.</summary>
    public Words? KeyExpiringSoon =>
        _keys.Current?.ExpiresAt is { } expires && expires - _time.GetUtcNow() <= ExpiryWarning
            ? Say.Of(nameof(PageText.KeyExpiresSoon)).Format(expires.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            : null;

    /// <summary>
    /// Never while blocked; otherwise the car layer's 5 or 15 minutes, pushed out by failures, by <c>Retry-After</c> or a
    /// car that declined, and to the end of the window once only <see cref="ReservedForAsks"/> requests are left.
    /// </summary>
    public override TimeSpan NextDelay
    {
        get
        {
            var delay = base.NextDelay;
            if (delay == Timeout.InfiniteTimeSpan)
            {
                return delay;
            }

            var now = _time.GetUtcNow();
            if (_consecutiveFailures > 0)
            {
                delay = Longest(delay, Backoff(_consecutiveFailures));
            }

            if (_notBefore is { } notBefore && notBefore > now)
            {
                delay = Longest(delay, notBefore - now);
            }

            // The clock yields the end of the window to people. An ask can still spend it.
            if (_client.Quota is { Remaining: <= ReservedForAsks, ResetsAt: { } resets } && resets > now)
            {
                delay = Longest(delay, resets - now);
            }

            return delay;
        }
    }

    protected override async Task<VehicleReading?> FetchAsync(VehicleInfo? car, CancellationToken cancellationToken)
    {
        if (_keys.Current is not { } key || Vin is not { } vin)
        {
            Reconsider();
            return null;
        }

        var now = _time.GetUtcNow();
        if (_notBefore is { } notBefore && notBefore > now)
        {
            // Retry-After is a promise kept for asks as well as the clock; the status already says why.
            return null;
        }

        if (_client.Quota is { Remaining: <= 0, ResetsAt: { } resets } && resets > now)
        {
            Problem(Say.Of(nameof(PageText.QuotaUsedUp)).Format(Clock(resets)), ProviderStatusCodes.RateLimited, needsOwner: false);
            return null;
        }

        if (_lastRequestAt is { } last && now - last < MinimumSpacing)
        {
            // The clock and an ask in the same minute share one request. Null, not the last reading: the car layer
            // answers with that anyway, and the status the last request left stands.
            return null;
        }

        _lastRequestAt = now;

        // Which key this request is made with: a refusal blocks that key, not one the owner saves meanwhile.
        var version = _keys.Version;
        var response = await _client.GetVehicleAsync(key.Key, vin, "charging", cancellationToken).ConfigureAwait(false);

        switch (response.Outcome)
        {
            case SkodaApiOutcome.Ok:
                return Read(response, now);

            case SkodaApiOutcome.KeyExpired
                or SkodaApiOutcome.KeyUnknown
                or SkodaApiOutcome.KeyNotAuthorized
                or SkodaApiOutcome.VehicleNotFound:
                if (_keys.Version != version)
                {
                    // A new key arrived while the old one was being refused: try the new one, not block it.
                    _lastRequestAt = null;
                    return null;
                }

                var why = SkodaKey.ForFeed(response.Outcome, vin);
                Block(why, ProviderStatusCodes.Refused);
                _logger.LogWarning(
                    "The Škoda feed needs you ({Outcome}): {Reason} Nothing is asked until a new key or VIN is saved on the plugin's page.",
                    response.Outcome, why.En);
                return null;

            case SkodaApiOutcome.RateLimited:
                _notBefore = now + (response.RetryAfter
                                    ?? (_client.Quota?.ResetsAt is { } reset && reset > now ? reset - now : _options.IdlePollInterval));
                Problem(Say.Of(nameof(PageText.QuotaAskingAgain)).Format(Clock(_notBefore.Value)), ProviderStatusCodes.RateLimited, needsOwner: false);
                _logger.LogWarning("The Škoda feed hit the rate limit; waiting until {NotBefore:u}.", _notBefore);
                return null;

            case SkodaApiOutcome.VehicleNotAccepting:
                _notBefore = now + Longest(response.RetryAfter ?? TimeSpan.Zero, VehicleDeclinedBackoff);
                Problem(Say.Of(nameof(PageText.CarDeclining)).Format(Clock(_notBefore.Value)), ProviderStatusCodes.Unreachable, needsOwner: false);
                _logger.LogWarning("The Škoda feed: the car declined the request; waiting until {NotBefore:u}.", _notBefore);
                return null;

            default:
                _consecutiveFailures++;
                if (response.RetryAfter is { } retryAfter)
                {
                    _notBefore = now + retryAfter;
                }

                Problem(Say.Of(nameof(PageText.FeedNoAnswer)).Format(response.Detail ?? string.Empty), ProviderStatusCodes.Unreachable, needsOwner: false);
                _logger.LogWarning("Asking Škoda failed ({Detail}); next attempt in {Delay}.", response.Detail, NextDelay);
                return null;
        }
    }

    private VehicleReading? Read(SkodaApiResponse response, DateTimeOffset now)
    {
        if (response.KeyExpiresAt is { } expires)
        {
            _keys.Refresh(expires);
        }

        var reading = SkodaVehicleResponse.Parse(response.Body, out var error);
        if (reading is null)
        {
            // Not a fault the owner can fix and not one worth hammering: the next capture may well be whole. It counts
            // towards the backoff so a car that has stopped reporting is asked less.
            _consecutiveFailures++;
            Problem(Say.Of(nameof(PageText.Unusable)).Format(error ?? string.Empty), ProviderStatusCodes.ServiceChanged, needsOwner: false);
            _logger.LogWarning("Škoda answered with something unusable: {Reason}", error);
            return null;
        }

        _consecutiveFailures = 0;
        if (KeyExpiringSoon is { } warning && (_lastExpiryWarningAt is not { } warned || now - warned >= TimeSpan.FromDays(1)))
        {
            _lastExpiryWarningAt = now;
            _logger.LogWarning("{Warning}", warning.En);
        }

        return reading;
    }

    // What the page and Gleanvolt are told about a missing key or VIN, or the clock resumed when both are there.
    private void Reconsider()
    {
        if (_keys.Current is null)
        {
            Block(Say.Of(nameof(PageText.NoKey)), ProviderStatusCodes.NotSetUp);
        }
        else if (Vin is null)
        {
            Block(Say.Of(nameof(PageText.NoVin)), ProviderStatusCodes.NotSetUp);
        }
        else if (IsBlocked)
        {
            // The owner's fix is tried at once, not after the minute the refused request started.
            _notBefore = null;
            _consecutiveFailures = 0;
            _lastRequestAt = null;
            Resume();
        }
    }

    private string Clock(DateTimeOffset at) =>
        TimeZoneInfo.ConvertTime(at, _time.LocalTimeZone).ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Doubling from the idle interval, capped. Deterministic, so a test can state it.</summary>
    private TimeSpan Backoff(int failures)
    {
        var delay = _options.IdlePollInterval * Math.Pow(2, Math.Min(failures, 8) - 1);
        return delay > MaxBackoff ? MaxBackoff : delay;
    }

    private static TimeSpan Longest(TimeSpan a, TimeSpan b) => a > b ? a : b;
}
