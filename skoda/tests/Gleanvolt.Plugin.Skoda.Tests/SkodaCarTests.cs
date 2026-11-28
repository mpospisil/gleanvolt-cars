using System.Net;
using Gleanvolt.Cars;
using Gleanvolt.Providers.Client;
using Gleanvolt.Providers.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using static Gleanvolt.Plugin.Skoda.Tests.SkodaFixtures;

namespace Gleanvolt.Plugin.Skoda.Tests;

/// <summary>
/// The MyŠkoda feed on its own clock (gleanvolt#193), on the car layer (#475): one request per reading, inside twenty
/// an hour, a quota spent by us told apart from a car that declined, and a key problem that waits for a new key rather
/// than a restart.
/// </summary>
public sealed class SkodaCarTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 9, 15, 18, 40, 0, TimeSpan.Zero);
    private static readonly PluginInfo Plugin = new("skoda", "MyŠkoda", "Skoda", 8101);

    private readonly ProviderSecretStore _secrets = SecretStore();
    private readonly TestClock _clock = new(Now);
    private readonly FakeApi _api = new(_ => Json(HttpStatusCode.OK, "connect-cable.json", Now.AddMonths(6)));
    private readonly SkodaApiKeyStore _store;
    private readonly SkodaApiClient _client;
    private readonly SkodaCar _car;

    public SkodaCarTests()
    {
        _store = new SkodaApiKeyStore(_secrets);
        _client = new SkodaApiClient(Options(), _clock, _api);
        _car = NewCar(Settings(Vin));
    }

    public void Dispose()
    {
        _client.Dispose();
        if (Directory.Exists(_secrets.Directory))
        {
            Directory.Delete(_secrets.Directory, recursive: true);
        }
    }

    private PluginSettings Settings(string? vin) => new(
        _secrets,
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Skoda:Vin"] = vin }).Build(),
        Plugin);

    private SkodaCar NewCar(PluginSettings settings) =>
        new(new CarPollOptions(), _clock, _store, _client, settings, NullLogger<SkodaCar>.Instance);

    private void PasteKey(string key = Key) => _store.Save(new SkodaApiKey(key, Now.AddMonths(6), "My Enyaq"));

    [Fact]
    public async Task With_no_key_it_needs_the_owner_and_sends_nothing()
    {
        Assert.True(_car.IsBlocked);
        Assert.True(_car.Status!.NeedsOwner);
        Assert.Equal(ProviderStatusCodes.NotSetUp, _car.Status.Code);
        Assert.Contains("plugin's page", _car.Status.Message, StringComparison.Ordinal);
        Assert.Null(await _car.ReadAsync(null, CancellationToken.None));
        Assert.Empty(_api.Requests);
    }

    [Fact]
    public async Task With_no_vin_it_needs_the_owner_and_sends_nothing()
    {
        PasteKey();
        var car = NewCar(Settings(vin: null));

        Assert.True(car.IsBlocked);
        Assert.Equal(ProviderStatusCodes.NotSetUp, car.Status!.Code);
        Assert.Contains("VIN", car.Status.Message, StringComparison.Ordinal);
        Assert.Null(await car.ReadAsync(null, CancellationToken.None));
        Assert.Empty(_api.Requests);
    }

    [Fact]
    public async Task A_healthy_feed_needs_nobody()
    {
        PasteKey();

        await _car.ReadAsync(null, CancellationToken.None);

        Assert.True(_car.Status!.Healthy);
        Assert.False(_car.Status.NeedsOwner);
    }

    [Fact]
    public async Task One_request_per_reading()
    {
        PasteKey();

        var reading = await _car.ReadAsync(null, CancellationToken.None);

        Assert.Equal(48, reading?.SocPercent);
        Assert.True(_car.Status!.Healthy);
        var request = Assert.Single(_api.Requests);
        Assert.Equal($"{BaseUrl}/api/v1/vehicles/{Vin}?include=charging", request.Url);
        Assert.Equal(Key, request.Key);
    }

    [Fact]
    public async Task Idle_it_asks_every_fifteen_minutes_and_while_charging_every_five()
    {
        PasteKey();
        await _car.ReadAsync(null, CancellationToken.None);
        Assert.Equal(TimeSpan.FromMinutes(15), _car.NextDelay);

        _api.Answer = _ => Json(HttpStatusCode.OK, "charging.json");
        _clock.Advance(TimeSpan.FromMinutes(15));
        await _car.ReadAsync(null, CancellationToken.None);

        Assert.Equal(TimeSpan.FromMinutes(5), _car.NextDelay);
    }

    /// <summary>The clock and an ask in the same minute share one request.</summary>
    [Fact]
    public async Task Two_asks_in_the_same_minute_spend_one_request()
    {
        PasteKey();

        var first = await _car.ReadAsync(null, CancellationToken.None);
        _clock.Advance(TimeSpan.FromSeconds(20));
        var second = await _car.ReadAsync(null, CancellationToken.None);
        _clock.Advance(TimeSpan.FromSeconds(20));
        var third = await _car.ReadAsync(null, CancellationToken.None);

        Assert.Same(first, second);
        Assert.Same(first, third);
        Assert.Single(_api.Requests);
    }

    /// <summary>Review focus 1: the clock stops with three left, and a person may still spend them.</summary>
    [Fact]
    public async Task Near_the_end_of_the_quota_the_clock_waits_for_the_window_and_leaves_the_rest_to_people()
    {
        PasteKey();
        _api.Answer = _ => Json(HttpStatusCode.OK, "connect-cable.json", remaining: 3, reset: 2400);

        await _car.ReadAsync(null, CancellationToken.None);
        Assert.Equal(TimeSpan.FromSeconds(2400), _car.NextDelay);

        // An ask can still spend what is left.
        _clock.Advance(TimeSpan.FromMinutes(2));
        Assert.NotNull(await _car.ReadAsync(null, CancellationToken.None));
        Assert.Equal(2, _api.Requests.Count);
    }

    [Fact]
    public async Task With_the_quota_spent_nothing_is_sent_until_it_resets()
    {
        PasteKey();
        _api.Answer = _ => Json(HttpStatusCode.OK, "connect-cable.json", remaining: 0, reset: 600);
        await _car.ReadAsync(null, CancellationToken.None);

        _clock.Advance(TimeSpan.FromMinutes(2));
        await _car.ReadAsync(null, CancellationToken.None);
        Assert.Single(_api.Requests);
        Assert.Equal(ProviderStatusCodes.RateLimited, _car.Status!.Code);
        Assert.Contains("used up", _car.Status.Message, StringComparison.Ordinal);

        _clock.Advance(TimeSpan.FromMinutes(9));
        await _car.ReadAsync(null, CancellationToken.None);
        Assert.Equal(2, _api.Requests.Count);
    }

    [Fact]
    public async Task A_rate_limit_backs_off_per_retry_after_without_dropping_the_reading()
    {
        PasteKey();
        var good = await _car.ReadAsync(null, CancellationToken.None);
        _api.Answer = _ => Json(
            HttpStatusCode.TooManyRequests, "problem-rate-limit-exceeded.json", retryAfter: TimeSpan.FromMinutes(40));

        _clock.Advance(TimeSpan.FromMinutes(15));
        Assert.Same(good, await _car.ReadAsync(null, CancellationToken.None));

        Assert.False(_car.Status!.Healthy);
        Assert.False(_car.Status.NeedsOwner);
        Assert.Equal(ProviderStatusCodes.RateLimited, _car.Status.Code);
        Assert.Contains("limit", _car.Status.Message, StringComparison.Ordinal);
        Assert.Contains("last reading still applies", _car.Status.Message, StringComparison.Ordinal);
        Assert.True(_car.NextDelay >= TimeSpan.FromMinutes(40));

        // Honoured for an ask too: nothing is sent inside the window.
        _clock.Advance(TimeSpan.FromMinutes(10));
        await _car.ReadAsync(null, CancellationToken.None);
        Assert.Equal(2, _api.Requests.Count);
    }

    [Fact]
    public async Task A_car_that_declines_is_its_own_sentence_and_is_left_alone_longer()
    {
        PasteKey();
        _api.Answer = _ => Json(
            HttpStatusCode.TooManyRequests, "problem-vehicle-not-accepting-requests.json", retryAfter: TimeSpan.FromMinutes(1));

        await _car.ReadAsync(null, CancellationToken.None);

        Assert.False(_car.Status!.Healthy);
        Assert.Contains("car itself", _car.Status.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("limit", _car.Status.Message, StringComparison.Ordinal);
        Assert.True(_car.NextDelay >= SkodaCar.VehicleDeclinedBackoff);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "problem-api-key-expired.json", "has expired")]
    [InlineData(HttpStatusCode.Unauthorized, "problem-unauthorized.json", "no longer recognises")]
    [InlineData(HttpStatusCode.Forbidden, "problem-api-key-not-authorized.json", "not allowed for VIN")]
    public async Task A_key_problem_needs_the_owner_and_is_not_retried(HttpStatusCode status, string fixture, string sentence)
    {
        PasteKey();
        _api.Answer = _ => Json(status, fixture);

        await _car.ReadAsync(null, CancellationToken.None);

        Assert.True(_car.IsBlocked);
        Assert.Equal(ProviderStatusCodes.Refused, _car.Status!.Code);
        Assert.Contains(sentence, _car.Status.Message, StringComparison.Ordinal);
        Assert.Equal(Timeout.InfiniteTimeSpan, _car.NextDelay);

        _clock.Advance(TimeSpan.FromHours(1));
        await _car.ReadAsync(null, CancellationToken.None);
        Assert.Single(_api.Requests);
    }

    /// <summary>Review focus 2: the page writes the key into the store this reads; no restart stands between them.</summary>
    [Fact]
    public async Task A_new_key_unblocks_the_feed_at_once()
    {
        PasteKey();
        _api.Answer = _ => Json(HttpStatusCode.Unauthorized, "problem-api-key-expired.json");
        await _car.ReadAsync(null, CancellationToken.None);
        Assert.True(_car.IsBlocked);

        PasteKey("sk-live-new");
        _api.Answer = _ => Json(HttpStatusCode.OK, "charging.json");
        _clock.Advance(TimeSpan.FromMinutes(2));

        Assert.False(_car.IsBlocked);
        Assert.Equal(71, (await _car.ReadAsync(null, CancellationToken.None))?.SocPercent);
        Assert.Equal("sk-live-new", _api.Requests[^1].Key);
    }

    /// <summary>
    /// The car layer has no "healthy, but" status, so the warning is the page's and the log's, and Gleanvolt is told the
    /// feed works (it does, for a week yet).
    /// </summary>
    [Fact]
    public async Task A_key_expiring_within_a_week_is_said_on_the_page()
    {
        _store.Save(new SkodaApiKey(Key, Now.AddDays(3), "My Enyaq"));
        _api.Answer = _ => Json(HttpStatusCode.OK, "connect-cable.json", Now.AddDays(3));

        Assert.NotNull(await _car.ReadAsync(null, CancellationToken.None));

        Assert.True(_car.Status!.Healthy);
        Assert.Contains("expires on 2026-09-18", _car.KeyExpiringSoon!.En, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_expiry_the_api_reports_is_kept()
    {
        PasteKey();
        var renewed = Now.AddYears(1);
        _api.Answer = _ => Json(HttpStatusCode.OK, "connect-cable.json", renewed);

        await _car.ReadAsync(null, CancellationToken.None);

        Assert.Equal(renewed, _store.Current?.ExpiresAt);
        Assert.Equal(renewed, new SkodaApiKeyStore(_secrets).Current?.ExpiresAt);
    }

    [Fact]
    public async Task An_unreachable_api_is_reported_and_backs_off()
    {
        PasteKey();
        _api.Answer = _ => throw new HttpRequestException("name resolution failed");

        await _car.ReadAsync(null, CancellationToken.None);

        Assert.False(_car.Status!.Healthy);
        Assert.Equal(ProviderStatusCodes.Unreachable, _car.Status.Code);
        Assert.Contains("did not answer", _car.Status.Message, StringComparison.Ordinal);
        Assert.True(_car.NextDelay >= TimeSpan.FromMinutes(15));
    }

    /// <summary>Review focus 5: the VIN from configuration, or from the page, which wins.</summary>
    [Fact]
    public async Task The_vin_comes_from_configuration_and_the_page_wins()
    {
        PasteKey();
        var settings = Settings(Vin);
        var car = NewCar(settings);

        await car.ReadAsync(null, CancellationToken.None);
        Assert.EndsWith($"/vehicles/{Vin}?include=charging", _api.Requests[^1].Url, StringComparison.Ordinal);

        settings.Get("vin").Save("TMBJB9NY5RF000001");
        _clock.Advance(TimeSpan.FromMinutes(2));
        await car.ReadAsync(null, CancellationToken.None);
        Assert.EndsWith("/vehicles/TMBJB9NY5RF000001?include=charging", _api.Requests[^1].Url, StringComparison.Ordinal);
    }

    /// <summary>
    /// A refusal is the key's it was refused with: a key saved while that request was on its way is not blocked by it,
    /// and is tried next.
    /// </summary>
    [Fact]
    public async Task A_key_saved_while_the_old_keys_refusal_is_on_its_way_is_not_blocked()
    {
        PasteKey();
        _api.Answer = _ =>
        {
            PasteKey("sk-live-new");
            return Json(HttpStatusCode.Unauthorized, "problem-api-key-expired.json");
        };

        await _car.ReadAsync(null, CancellationToken.None);

        Assert.False(_car.IsBlocked);

        // The next read after the car layer's own 30 s between reads, which this plugin doesn't hold back further.
        _api.Answer = _ => Json(HttpStatusCode.OK, "charging.json");
        _clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal(71, (await _car.ReadAsync(null, CancellationToken.None))?.SocPercent);
        Assert.Equal("sk-live-new", _api.Requests[^1].Key);
    }

    /// <summary>Inside the minute after a failed request an ask is answered with the last reading, and nobody is told the feed works.</summary>
    [Fact]
    public async Task An_ask_within_the_minute_after_a_failure_keeps_the_failure()
    {
        PasteKey();
        await _car.ReadAsync(null, CancellationToken.None);
        _api.Answer = _ => throw new HttpRequestException("name resolution failed");
        _clock.Advance(TimeSpan.FromMinutes(2));
        await _car.ReadAsync(null, CancellationToken.None);

        _clock.Advance(TimeSpan.FromSeconds(40));
        await _car.ReadAsync(null, CancellationToken.None);

        Assert.False(_car.Status!.Healthy);
        Assert.Equal(ProviderStatusCodes.Unreachable, _car.Status.Code);
        Assert.Equal(2, _api.Requests.Count);
    }

    /// <summary>Review focus 2, on the page's own path: a key pasted within the minute of the refusal is tried at once.</summary>
    [Fact]
    public async Task A_key_pasted_after_a_refusal_is_tried_at_once()
    {
        PasteKey();
        await _car.ReadAsync(null, CancellationToken.None);
        _api.Answer = _ => Json(HttpStatusCode.Unauthorized, "problem-api-key-expired.json");
        _clock.Advance(TimeSpan.FromMinutes(15));
        await _car.ReadAsync(null, CancellationToken.None);
        Assert.True(_car.IsBlocked);

        _api.Answer = request => Json(HttpStatusCode.OK, request.RequestUri!.Query.Contains("info", StringComparison.Ordinal) ? "info.json" : "charging.json", Now.AddMonths(6));
        _clock.Advance(TimeSpan.FromSeconds(10));
        var key = new SkodaKey(_store, _client, Settings(Vin), NullLogger<SkodaKey>.Instance);
        Assert.True((await key.SubmitAsync("sk-live-new")).SignedIn);

        Assert.False(_car.IsBlocked);
        Assert.Equal(71, (await _car.ReadAsync(null, CancellationToken.None))?.SocPercent);
        Assert.EndsWith("?include=charging", _api.Requests[^1].Url, StringComparison.Ordinal);
        Assert.Equal("sk-live-new", _api.Requests[^1].Key);
    }
}
