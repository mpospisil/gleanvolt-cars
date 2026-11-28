using System.Net;
using System.Text;
using Gleanvolt.Cars;
using Gleanvolt.Providers.Client;
using Gleanvolt.Providers.Contracts;
using Microsoft.Extensions.Configuration;

namespace Gleanvolt.Plugin.VwGroup.Tests;

/// <summary>
/// The portal on a clock (gleanvolt#140), on the car layer (#475): one held session across many reads, a re-sign-in
/// that is <b>timed</b>, failures that become either a backoff or a full stop, and an account on the plugin's page
/// that lifts the stop.
///
/// <para>No network. A fake portal answers the whole flow (the identity provider's two forms, the vehicle list, the
/// data request, the delivery list and a real ZIP built from the committed fixtures), so the thing under test is the
/// car's policy rather than a mocked client's.</para>
/// </summary>
public sealed class VwGroupCarTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 9, 2, 6, 0, 0, TimeSpan.Zero);
    private static readonly PluginInfo Plugin = new("vwgroup", "VW Group Data Act", "VwGroup", 8102);

    private readonly ProviderSecretStore _secrets = FakePortal.SecretStore();
    private readonly TestClock _clock = new(Start);
    private readonly CapturingLogger<VwGroupCar> _logger = new();
    private readonly FakePortal _portal = new();
    private readonly List<VwGroupCar> _cars = [];

    public void Dispose()
    {
        foreach (var car in _cars)
        {
            car.Dispose();
        }

        _portal.Dispose();
        if (Directory.Exists(_secrets.Directory))
        {
            Directory.Delete(_secrets.Directory, recursive: true);
        }
    }

    private static Dictionary<string, string?> Account(string? username = "owner@example.com", string? clientId = "brand-client-id") =>
        new() { ["VwGroup:Username"] = username, ["VwGroup:ClientId"] = clientId };

    private VwGroupAccount NewAccount(Dictionary<string, string?>? configuration = null, string? password = FakePortal.Password)
    {
        if (password is not null)
        {
            _secrets.Write(VwGroupAccount.PasswordFile, password);
        }

        var settings = new PluginSettings(
            _secrets, new ConfigurationBuilder().AddInMemoryCollection(configuration ?? Account()).Build(), Plugin);
        return new VwGroupAccount(settings, _secrets, FakePortal.Configured());
    }

    private VwGroupCar NewCar(VwGroupAccount? account = null)
    {
        var car = new VwGroupCar(new CarPollOptions(), _clock, account ?? NewAccount(), _logger, _portal);
        _cars.Add(car);
        return car;
    }

    // The car layer lets one read through every 30 seconds; the portal's clock is fifteen minutes.
    private Task<Providers.Contracts.Vehicle.VehicleReading?> ReadLaterAsync(VwGroupCar car)
    {
        _clock.Advance(VwGroupCar.Interval);
        return car.ReadAsync(null, CancellationToken.None);
    }

    private static HttpResponseMessage Consent() =>
        FakePortal.Html("<html><body>Please give consent to continue</body></html>");

    private Func<HttpRequestMessage, HttpResponseMessage?> PortalDown(Func<bool>? down = null) =>
        request => (down?.Invoke() ?? true) && request.RequestUri!.Host == new Uri(FakePortal.Portal).Host
            ? new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("{}", Encoding.UTF8, "application/json") }
            : null;

    [Fact]
    public async Task A_reading_arrives_and_the_feed_reports_itself_healthy()
    {
        var car = NewCar();

        var reading = await car.ReadAsync(null, CancellationToken.None);

        Assert.NotNull(reading);
        Assert.Equal(57, reading.SocPercent);
        Assert.True(car.Status!.Healthy);
        Assert.Equal(VwGroupCar.Interval, car.NextDelay);
    }

    [Fact]
    public async Task The_car_s_own_charge_limit_is_kept_even_though_the_reading_cannot_carry_it()
    {
        // The reading has no target SOC, and the delivery is the only thing that ever sees it: kept for the page.
        var car = NewCar();

        await car.ReadAsync(null, CancellationToken.None);

        Assert.Equal(80, car.TargetSocPercent);
    }

    [Fact]
    public async Task The_session_is_held_across_fetches_rather_than_replayed()
    {
        // Three reads, one sign-in. Replaying a password at a real identity provider every quarter of an hour is how
        // accounts get locked.
        var car = NewCar();

        await car.ReadAsync(null, CancellationToken.None);
        await ReadLaterAsync(car);
        await ReadLaterAsync(car);

        Assert.Equal(1, _portal.SignIns);
    }

    [Fact]
    public async Task An_expired_session_is_signed_in_again_and_how_long_it_lasted_is_recorded()
    {
        var car = NewCar();

        await car.ReadAsync(null, CancellationToken.None);

        _clock.Advance(TimeSpan.FromHours(3));
        _portal.Expire();

        var reading = await car.ReadAsync(null, CancellationToken.None);

        Assert.NotNull(reading);
        Assert.Equal(2, _portal.SignIns);
        Assert.Contains(_logger.Messages, message => message.Contains("lasted at least 03:00:00", StringComparison.Ordinal));

        // A lower bound: the session was alive at the last read and gone at this one.
        Assert.Equal(TimeSpan.Zero, car.SessionAge);
    }

    [Fact]
    public async Task TheSessionIsKeptAndSignInHappensOnlyWhenBounced()
    {
        var car = NewCar();

        await car.ReadAsync(null, CancellationToken.None);
        await ReadLaterAsync(car);
        Assert.Equal(1, _portal.SignIns);

        _portal.Expire();
        Assert.NotNull(await ReadLaterAsync(car));
        Assert.Equal(2, _portal.SignIns);

        // No clock of its own for signing in: an hour of reads on a live session signs in no more.
        for (var i = 0; i < 4; i++)
        {
            await ReadLaterAsync(car);
        }

        Assert.Equal(2, _portal.SignIns);
        Assert.Equal(2, car.Sessions);
    }

    [Fact]
    public async Task A_screen_only_the_owner_can_answer_stops_the_feed_asking()
    {
        _portal.Intercept = _ => Consent();
        var car = NewCar();

        Assert.Null(await car.ReadAsync(null, CancellationToken.None));
        Assert.True(car.IsBlocked);
        Assert.Equal(ProviderStatusCodes.NeedsSignIn, car.Status!.Code);
        Assert.True(car.Status.NeedsOwner);
        Assert.Contains("browser", car.Status.Message, StringComparison.Ordinal);

        // Never again, and not merely later: a second read reaches no network.
        Assert.Equal(Timeout.InfiniteTimeSpan, car.NextDelay);

        var asked = _portal.Requests.Count;
        Assert.Null(await ReadLaterAsync(car));
        Assert.Equal(asked, _portal.Requests.Count);
    }

    [Fact]
    public async Task A_portal_that_is_down_is_degraded_and_backs_off()
    {
        _portal.Intercept = PortalDown();
        var car = NewCar();

        Assert.Null(await car.ReadAsync(null, CancellationToken.None));
        Assert.Equal(ProviderStatusCodes.Unreachable, car.Status!.Code);
        Assert.False(car.Status.NeedsOwner);
        Assert.False(car.IsBlocked);
        Assert.Equal(VwGroupCar.Interval, car.NextDelay);

        Assert.Null(await ReadLaterAsync(car));
        Assert.Equal(TimeSpan.FromMinutes(30), car.NextDelay);

        Assert.Null(await ReadLaterAsync(car));
        Assert.Equal(TimeSpan.FromHours(1), car.NextDelay);

        // Capped: an outage that lasts a day must not push the next attempt into next week.
        Assert.Null(await ReadLaterAsync(car));
        Assert.Equal(VwGroupCar.MaxBackoff, car.NextDelay);
    }

    [Fact]
    public async Task The_portal_s_cadence_is_kept_while_a_charge_is_on()
    {
        // The car layer reads every 5 minutes during a charge; a batch delivery every fifteen achieves nothing faster.
        _portal.Bundle = VwGroupFixtures.Bundle("meb-dotted.json");
        var car = NewCar();

        var reading = await car.ReadAsync(null, CancellationToken.None);

        Assert.Equal(Providers.Contracts.Vehicle.CarChargeState.Charging, reading!.ChargeState);
        Assert.Equal(VwGroupCar.Interval, car.NextDelay);
    }

    [Fact]
    public async Task Nothing_delivered_yet_keeps_the_natural_cadence()
    {
        // A newly created data request takes hours to fill, and that is not a fault.
        _portal.ListJson = "[]";
        var car = NewCar();

        Assert.Null(await car.ReadAsync(null, CancellationToken.None));
        Assert.Equal(ProviderStatusCodes.Unreachable, car.Status!.Code);
        Assert.False(car.IsBlocked);
        Assert.Equal(VwGroupCar.Interval, car.NextDelay);
    }

    [Fact]
    public async Task A_recovered_portal_is_healthy_again_and_back_on_its_own_interval()
    {
        var down = true;
        _portal.Intercept = PortalDown(() => down);
        var car = NewCar();

        await car.ReadAsync(null, CancellationToken.None);
        await ReadLaterAsync(car);
        Assert.Equal(TimeSpan.FromMinutes(30), car.NextDelay);

        down = false;

        Assert.NotNull(await ReadLaterAsync(car));
        Assert.True(car.Status!.Healthy);
        Assert.Equal(VwGroupCar.Interval, car.NextDelay);
    }

    [Fact]
    public async Task A_delivery_nothing_can_be_read_out_of_degrades_rather_than_blaming_the_owner()
    {
        // Observed live: the portal answers, the bundle parses, and not one field name matches. A code change, not a
        // browser, and the next delivery may carry the fields: it keeps asking.
        _portal.Bundle = VwGroupFixtures.Bundle("undated.json");
        var car = NewCar();

        Assert.Null(await car.ReadAsync(null, CancellationToken.None));
        Assert.Equal(ProviderStatusCodes.ServiceChanged, car.Status!.Code);
        Assert.False(car.Status.NeedsOwner);
        Assert.NotEqual(Timeout.InfiniteTimeSpan, car.NextDelay);
    }

    [Fact]
    public async Task A_feed_without_credentials_asks_nobody()
    {
        var car = NewCar(NewAccount(password: null));

        Assert.True(car.IsBlocked);
        Assert.Equal(ProviderStatusCodes.NotSetUp, car.Status!.Code);
        Assert.Contains("a password", car.Status.Message, StringComparison.Ordinal);
        Assert.Contains("plugin's page", car.Status.Message, StringComparison.Ordinal);

        Assert.Null(await car.ReadAsync(null, CancellationToken.None));
        Assert.Empty(_portal.Requests);
    }

    [Fact]
    public async Task It_reports_how_its_own_running_is_going()
    {
        // Is it reading on its clock, and is it holding one session? One sign-in across many reads is the healthy
        // answer.
        var car = NewCar();

        await car.ReadAsync(null, CancellationToken.None);
        await ReadLaterAsync(car);

        Assert.Equal(1, car.Sessions);
        Assert.Equal(TimeSpan.FromMinutes(15), car.SessionAge);
        Assert.Equal(_clock.GetUtcNow(), car.LastReadAt);
    }

    [Fact]
    public async Task A_blocked_feed_has_no_next_read_rather_than_a_distant_one()
    {
        _portal.Intercept = _ => Consent();
        var car = NewCar();

        await car.ReadAsync(null, CancellationToken.None);

        Assert.Equal(Timeout.InfiniteTimeSpan, car.NextDelay);
    }

    [Fact]
    public async Task ARefusalStopsTheClockAndASavedAccountResumesIt()
    {
        var account = NewAccount(password: "wrong");
        var car = NewCar(account);

        Assert.Null(await car.ReadAsync(null, CancellationToken.None));
        Assert.True(car.IsBlocked);
        Assert.Equal(ProviderStatusCodes.Refused, car.Status!.Code);
        Assert.Contains("password", car.Status.Message, StringComparison.Ordinal);
        Assert.Equal(Timeout.InfiniteTimeSpan, car.NextDelay);

        // Not replayed: a refused password asked again is how an account gets locked.
        var asked = _portal.Requests.Count;
        Assert.Null(await ReadLaterAsync(car));
        Assert.Equal(asked, _portal.Requests.Count);

        account.Save("owner@example.com", brand: null, "brand-client-id", vin: null, FakePortal.Password);

        Assert.False(car.IsBlocked);
        Assert.NotEqual(Timeout.InfiniteTimeSpan, car.NextDelay);
        Assert.NotNull(await car.ReadAsync(null, CancellationToken.None));
        Assert.Equal(1, _portal.SignIns);
        Assert.True(car.Status!.Healthy);
    }

    [Fact]
    public async Task Try_again_after_the_owner_cleared_the_screen_resumes_the_feed()
    {
        var consent = true;
        _portal.Intercept = _ => consent ? Consent() : null;
        var car = NewCar();

        await car.ReadAsync(null, CancellationToken.None);
        Assert.True(car.IsBlocked);

        consent = false;
        car.Resume();

        Assert.NotNull(await car.ReadAsync(null, CancellationToken.None));
        Assert.True(car.Status!.Healthy);
    }

    [Fact]
    public async Task A_saved_account_signs_in_with_what_was_saved()
    {
        // New credentials are a new client, not the session the old ones opened. (The fake keeps its session on its
        // side rather than in the cookie jar, so the bounce is stated.)
        var account = NewAccount();
        var car = NewCar(account);

        await car.ReadAsync(null, CancellationToken.None);
        account.Save("owner@example.com", brand: null, "brand-client-id", FakePortal.Vin, "rotated");
        _portal.AcceptedPassword = "rotated";
        _portal.Expire();

        Assert.NotNull(await ReadLaterAsync(car));
        Assert.Equal(2, _portal.SignIns);
        Assert.True(car.Status!.Healthy);
    }

    [Fact]
    public async Task An_account_the_portal_cannot_find_the_car_in_waits_for_the_owner()
    {
        var car = NewCar(NewAccount(new Dictionary<string, string?>(Account()) { ["VwGroup:Vin"] = "WVWZZZE2ZMP099999" }));

        Assert.Null(await car.ReadAsync(null, CancellationToken.None));
        Assert.True(car.IsBlocked);
        Assert.Equal(ProviderStatusCodes.Refused, car.Status!.Code);
        Assert.Contains("VIN", car.Status.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_password_saved_while_the_old_one_is_being_refused_is_not_blocked()
    {
        // The owner corrects the password while the read with the wrong one is on its way: that read's refusal
        // belongs to the old account, not to the one just saved.
        var account = NewAccount(password: "wrong");
        var car = NewCar(account);
        _portal.Intercept = request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/login/authenticate", StringComparison.Ordinal) && !account.Options.Password.Equals(FakePortal.Password, StringComparison.Ordinal))
            {
                account.Save("owner@example.com", brand: null, "brand-client-id", vin: null, FakePortal.Password);
            }

            return null;
        };

        await car.ReadAsync(null, CancellationToken.None);

        Assert.False(car.IsBlocked);
        Assert.NotEqual(ProviderStatusCodes.Refused, car.Status?.Code);
        Assert.NotNull(await car.ReadAsync(null, CancellationToken.None));
        Assert.True(car.Status!.Healthy);
    }

    [Fact]
    public async Task A_reading_of_the_old_account_finishing_after_a_save_is_not_published()
    {
        // A new VIN saved while a read of the old car is on its way: that reading is not this car's.
        var account = NewAccount();
        var car = NewCar(account);
        var saved = false;
        _portal.Intercept = request =>
        {
            if (!saved && request.RequestUri!.AbsolutePath.EndsWith("/download", StringComparison.Ordinal))
            {
                saved = true;
                account.Save("owner@example.com", brand: null, "brand-client-id", "WVWZZZE2ZMP099999", password: null);
            }

            return null;
        };

        Assert.Null(await car.ReadAsync(null, CancellationToken.None));
        Assert.Null(car.LastReading);
        Assert.Null(car.TargetSocPercent);
    }

    [Fact]
    public async Task A_saved_account_is_tried_at_once_when_the_feed_is_not_blocked()
    {
        // In backoff after an outage, the owner saves the account: the poller is woken now, not in an hour.
        _portal.Intercept = PortalDown();
        var account = NewAccount();
        var car = NewCar(account);
        await car.ReadAsync(null, CancellationToken.None);
        await ReadLaterAsync(car);
        Assert.Equal(TimeSpan.FromMinutes(30), car.NextDelay);

        account.Save("owner@example.com", brand: null, "brand-client-id", FakePortal.Vin, password: null);

        Assert.Null(car.LastReadAt);
        Assert.Equal(VwGroupCar.Interval, car.NextDelay);
    }

    [Fact]
    public void TheAccountComesFromConfigurationAndThePageWins()
    {
        var account = NewAccount(new Dictionary<string, string?>
        {
            ["VwGroup:Username"] = "configured@example.com",
            ["VwGroup:Brand"] = "cupra",
            ["VwGroup:ClientId"] = "configured-client-id",
            ["VwGroup:Vin"] = "WVWZZZE2ZMP000001",
        });

        Assert.Equal("configured@example.com", account.Options.Username);
        Assert.Equal("cupra", account.Options.Brand);
        Assert.Equal("configured-client-id", account.Options.ResolvedClientId);
        Assert.Equal("WVWZZZE2ZMP000001", account.Options.Vin);
        Assert.Equal(FakePortal.Password, account.Options.Password);
        Assert.True(account.IsComplete);

        // The configuration's portal addresses and timeouts stay under what the page saves.
        Assert.Equal(FakePortal.Portal, account.Options.PortalBaseUrl);

        account.Save("page@example.com", "skoda", "page-client-id", "TMBZZZNY0RP000002", password: null);

        Assert.Equal("page@example.com", account.Options.Username);
        Assert.Equal("skoda", account.Options.Brand);
        Assert.Equal("page-client-id", account.Options.ResolvedClientId);
        Assert.Equal("TMBZZZNY0RP000002", account.Options.Vin);

        // An empty password field keeps the saved one; a new one replaces it.
        Assert.Equal(FakePortal.Password, account.Options.Password);
        account.Save("page@example.com", "skoda", "page-client-id", "TMBZZZNY0RP000002", "new-password");
        Assert.Equal("new-password", account.Options.Password);
    }

    [Fact]
    public void A_forgotten_password_is_gone_and_the_feed_waits_for_a_new_one()
    {
        var account = NewAccount();
        var car = NewCar(account);

        account.ForgetPassword();

        Assert.False(account.HasPassword);
        Assert.Null(_secrets.Read(VwGroupAccount.PasswordFile));
        Assert.True(car.IsBlocked);
        Assert.Equal(ProviderStatusCodes.NotSetUp, car.Status!.Code);
    }
}
