using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Gleanvolt.Cars;
using Gleanvolt.Plugin.Volkswagen.Resources;
using Gleanvolt.Providers.Client;
using Gleanvolt.Providers.Contracts;
using Gleanvolt.Providers.Contracts.Vehicle;
using Gleanvolt.Providers.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Gleanvolt.Plugin.Volkswagen.Tests;

/// <summary>
/// The plugin's copy of the built-in's lockout rule (#410), on the car layer: read on the car's clock, stopped for the
/// owner on any failure, nothing sent while stopped, and back on the clock after a sign-in on the page.
///
/// <para>A loopback socket stands in for volkswagen.de, as in the built-in's tests: every request is answered 200,
/// which the login reads as signed in, and <c>charging/status</c> with the capture or, when <see cref="_answering"/>
/// is off, with nothing usable.</para>
/// </summary>
public sealed class VolkswagenCarTests : IAsyncDisposable
{
    private static readonly PluginInfo Plugin = new("volkswagen", "Volkswagen", "Volkswagen", 8095);

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"gleanvolt-vw-plugin-{Guid.NewGuid():N}");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 9, 5, 9, 0, 0, TimeSpan.Zero));
    private readonly CarPollOptions _poll = new();
    private readonly VolkswagenOptions _options;
    private readonly ProviderSecretStore _files;
    private readonly AccountStore _account;
    private readonly VwWebsiteClient _client;
    private readonly VolkswagenCar _car;
    private readonly List<CarPluginHarness> _harnesses = [];
    private volatile bool _answering = true;
    private volatile string _chargingState = "notReadyForCharging";
    private volatile TaskCompletionSource? _hold;
    private volatile string? _lastStatusRequest;
    private int _requests;

    public VolkswagenCarTests()
    {
        _listener.Start();
        _ = ServeAsync();

        var baseUrl = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
        _options = new VolkswagenOptions
        {
            PortalBaseUrl = baseUrl,
            IdentityBaseUrl = baseUrl,
            Timeout = TimeSpan.FromSeconds(5),
        };

        _files = new ProviderSecretStore(_directory);
        _account = new AccountStore(_files);
        Assert.True(_account.Save("owner@example.com", "hunter2", "wvgzzze2zpe999999"));
        _client = new VwWebsiteClient(_options, _account, new VwWebsiteSessionStore(_files), time: _time);
        _car = new VolkswagenCar(_poll, _time, _account, _client, NullLogger<VolkswagenCar>.Instance);

        // A first save is a new account: the car waits for a sign-in, as the page asks.
        _car.Resume();
    }

    private int Requests => Volatile.Read(ref _requests);

    public async ValueTask DisposeAsync()
    {
        foreach (var harness in _harnesses)
        {
            await harness.DisposeAsync();
        }

        _listener.Stop();
        _client.Dispose();

        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public async Task A_parked_car_is_read_on_the_idle_clock()
    {
        var reading = await _car.ReadAsync(null, CancellationToken.None);

        Assert.Equal(55, reading!.SocPercent);
        Assert.True(_car.Status!.Healthy);
        Assert.Equal(_poll.IdlePollInterval, _car.NextDelay);
    }

    /// <summary>A charge started from the car or at a public charger is followed too.</summary>
    [Fact]
    public async Task A_car_that_says_it_is_charging_is_read_on_the_charging_clock()
    {
        _chargingState = "charging";

        await _car.ReadAsync(null, CancellationToken.None);

        Assert.Equal(_poll.PollInterval, _car.NextDelay);
    }

    /// <summary>Gleanvolt's session open, before the car has reported the charge (#414): the built-in's rule.</summary>
    [Fact]
    public async Task A_session_open_in_Gleanvolt_is_read_on_the_charging_clock_before_the_car_says_so()
    {
        var hub = await ConnectAsync();
        await hub.WaitForReadingAsync();
        Assert.Equal(_poll.IdlePollInterval, _car.NextDelay);

        await hub.SetSessionAsync(new ChargingSessionInfo(true, _time.GetUtcNow(), "SolarOnly"));

        await PluginHarness.Eventually(() => _car.ChargingSessionOpen, "the session reaches the car");
        Assert.Equal(_poll.PollInterval, _car.NextDelay);
    }

    [Fact]
    public async Task A_stopped_feed_reads_nothing_even_with_a_session_open()
    {
        var hub = await ConnectAsync();
        await hub.WaitForReadingAsync();

        _car.Stop(new Words("Stopped for the test.", "Zastaveno pro test."));
        await hub.SetSessionAsync(new ChargingSessionInfo(true, _time.GetUtcNow(), "SolarOnly"));
        await PluginHarness.Eventually(() => _car.ChargingSessionOpen, "the session reaches the car");

        Assert.Equal(Timeout.InfiniteTimeSpan, _car.NextDelay);
    }

    [Fact]
    public async Task No_usable_answer_stops_the_feed_and_needs_the_owner()
    {
        _answering = false;

        Assert.Null(await _car.ReadAsync(null, CancellationToken.None));

        Assert.True(_car.IsBlocked);
        Assert.Equal(new { Healthy = false, NeedsOwner = true }, new { _car.Status!.Healthy, _car.Status.NeedsOwner });
        Assert.Contains("signed in on the plugin's page", _car.Status.Message, StringComparison.Ordinal);
        Assert.Equal(Timeout.InfiniteTimeSpan, _car.NextDelay);

        // Gleanvolt words the code; the detail comes in both languages (#415).
        Assert.Equal(ProviderStatusCodes.NeedsSignIn, _car.Status.Code);
        Assert.Equal(
            "volkswagen.de did not answer with a reading. Reading resumes once you have signed in on the plugin's page. The charge is unaffected.",
            _car.Status.Messages!["en"]);
        Assert.StartsWith("volkswagen.de neodpověděl s údaji o autě.", _car.Status.Messages["cs"], StringComparison.Ordinal);
    }

    [Fact]
    public void The_page_and_the_status_follow_the_viewers_language()
    {
        _car.Stop(Say.Of(nameof(PageText.Forgotten)));
        var ui = CultureInfo.CurrentUICulture;

        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("cs-CZ");
            Assert.StartsWith("Relaci jste zapomněli.", _car.StatusWords!.ToString(), StringComparison.Ordinal);
            Assert.Equal("Přihlásit se", PageText.SignIn);
            Assert.StartsWith("Volkswagen vám poslal", VwWebsiteSignIn.Describe(VwWebsiteLoginStep.OneTimeCodeRequired, afterCode: false).Message!.ToString(), StringComparison.Ordinal);

            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
            Assert.StartsWith("You forgot the session.", _car.StatusWords!.ToString(), StringComparison.Ordinal);
            Assert.Equal("Sign in", PageText.SignIn);
        }
        finally
        {
            CultureInfo.CurrentUICulture = ui;
        }
    }

    [Fact]
    public async Task A_new_reading_clears_what_the_page_says_about_a_stop()
    {
        _car.Stop(Say.Of(nameof(PageText.AccountChanged)));
        _car.Resume();

        await _car.ReadAsync(null, CancellationToken.None);

        Assert.True(_car.Status!.Healthy);
        Assert.Null(_car.StatusWords);
    }

    [Fact]
    public async Task Once_stopped_nothing_is_sent_and_the_last_reading_answers()
    {
        var good = await _car.ReadAsync(null, CancellationToken.None);
        _time.Advance(TimeSpan.FromMinutes(15));
        _answering = false;
        await _car.ReadAsync(null, CancellationToken.None);
        var sent = Requests;

        _answering = true;
        _time.Advance(TimeSpan.FromHours(1));

        Assert.Equal(good, await _car.ReadAsync(null, CancellationToken.None));
        Assert.Equal(sent, Requests);
    }

    [Fact]
    public async Task Signing_in_on_the_page_puts_the_feed_back_on_its_clock_without_a_restart()
    {
        _answering = false;
        await _car.ReadAsync(null, CancellationToken.None);
        Assert.True(_car.IsBlocked);

        // What the page's Sign in does.
        Assert.Equal(VwWebsiteLoginStep.SignedIn, await _client.SignInAsync());
        _car.Resume();

        Assert.False(_car.IsBlocked);
        Assert.True(_car.Status!.Healthy);
        _answering = true;
        Assert.NotNull(await _car.ReadAsync(null, CancellationToken.None));
    }

    [Fact]
    public async Task An_unreachable_volkswagen_de_stops_the_feed_too()
    {
        _listener.Stop();

        Assert.Null(await _car.ReadAsync(null, CancellationToken.None));

        Assert.True(_car.Status!.NeedsOwner);
        Assert.True(_car.IsBlocked);
        Assert.Contains("unreachable", _car.Status.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Forgetting_the_session_needs_the_owner_and_sends_nothing()
    {
        await _car.ReadAsync(null, CancellationToken.None);
        var sent = Requests;

        _car.Stop(Say.Of(nameof(PageText.Forgotten)));
        _time.Advance(TimeSpan.FromHours(1));
        await _car.ReadAsync(null, CancellationToken.None);

        Assert.True(_car.Status!.NeedsOwner);
        Assert.Equal(sent, Requests);
    }

    [Fact]
    public async Task Asking_again_within_the_minimum_gap_answers_with_the_last_reading()
    {
        await _car.ReadAsync(null, CancellationToken.None);
        var sent = Requests;

        _time.Advance(_poll.MinimumTimeBetweenReads - TimeSpan.FromSeconds(1));
        Assert.NotNull(await _car.ReadAsync(null, CancellationToken.None));
        Assert.Equal(sent, Requests);

        _time.Advance(TimeSpan.FromSeconds(1));
        await _car.ReadAsync(null, CancellationToken.None);
        Assert.True(Requests > sent);
    }

    [Fact]
    public void Without_an_account_the_owner_is_needed()
    {
        var files = new ProviderSecretStore(Path.Combine(_directory, "empty"));
        var account = new AccountStore(files);
        using var client = new VwWebsiteClient(_options, account, new VwWebsiteSessionStore(files));
        var car = new VolkswagenCar(_poll, _time, account, client, NullLogger<VolkswagenCar>.Instance);

        Assert.True(car.IsBlocked);
        Assert.True(car.Status!.NeedsOwner);
        Assert.Contains("not entered yet", car.Status.Message, StringComparison.Ordinal);
        Assert.Equal(ProviderStatusCodes.NotSetUp, car.Status.Code);
    }

    [Fact]
    public async Task Another_account_stops_the_feed_until_the_owner_signs_in_but_a_new_password_does_not()
    {
        await _car.ReadAsync(null, CancellationToken.None);

        Assert.True(_account.Save("owner@example.com", "a-new-password", "WVGZZZE2ZPE999999"));
        Assert.False(_car.IsBlocked);

        Assert.True(_account.Save("owner@example.com", null, "WVGZZZE2ZPE000001"));
        Assert.True(_car.IsBlocked);
        Assert.Equal("a-new-password", _account.Current.Password);
    }

    [Fact]
    public void The_account_and_the_session_are_readable_only_by_the_plugins_user()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var mode = File.GetUnixFileMode(Path.Combine(_directory, "account.json"));

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
        Assert.DoesNotContain("hunter2", _account.Current.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// The Pi's data directory from before the car layer: <c>account.json</c> and <c>session.json</c>, as the plugin
    /// wrote them. The ported plugin reads both, is not blocked, and asks volkswagen.de with the saved session's cookie,
    /// so no new sign-in and no emailed code.
    /// </summary>
    [Fact]
    public async Task An_existing_data_directory_stays_signed_in()
    {
        var directory = Path.Combine(_directory, "existing");
        var before = new ProviderSecretStore(directory);
        Assert.True(new AccountStore(before).Save("owner@example.com", "hunter2", "WVGZZZE2ZPE999999"));
        var jar = new CookieContainer();
        jar.Add(new Cookie("vw-session", "kept-from-before", "/", "127.0.0.1"));
        Assert.True(new VwWebsiteSessionStore(before).Save(jar));
        Assert.True(File.Exists(Path.Combine(directory, "account.json")));
        Assert.True(File.Exists(Path.Combine(directory, "session.json")));

        // Started again: everything read back from the files.
        var files = new ProviderSecretStore(directory);
        var account = new AccountStore(files);
        using var client = new VwWebsiteClient(_options, account, new VwWebsiteSessionStore(files), time: _time);
        var car = new VolkswagenCar(_poll, _time, account, client, NullLogger<VolkswagenCar>.Instance);

        Assert.False(car.IsBlocked);
        Assert.Equal(55, (await car.ReadAsync(null, CancellationToken.None))!.SocPercent);
        Assert.Equal(0, client.SignIns);
        Assert.Contains("vw-session=kept-from-before", _lastStatusRequest, StringComparison.Ordinal);
    }

    /// <summary>
    /// The owner changes the account on the page while volkswagen.de is being asked: the answer is kept, and the car
    /// still waits for a sign-in with the new account (the car layer's block outlasts a read on its way).
    /// </summary>
    [Fact]
    public async Task An_account_changed_while_a_read_is_on_its_way_blocks_for_a_sign_in()
    {
        _hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = _car.ReadAsync(null, CancellationToken.None);
        await PluginHarness.Eventually(() => _lastStatusRequest is not null, "the read reaches volkswagen.de");

        Assert.True(_account.Save("someone-else@example.com", "other", "WVGZZZE2ZPE000002"));
        _hold.SetResult();
        await read;

        Assert.True(_car.IsBlocked);
        Assert.Equal(ProviderStatusCodes.NeedsSignIn, _car.Status!.Code);
        Assert.StartsWith("The account changed.", _car.Status.Message, StringComparison.Ordinal);
    }

    private async Task<VehicleTestHub> ConnectAsync()
    {
        var harness = new CarPluginHarness(Plugin);
        _harnesses.Add(harness);

        // The hub's rules on Gleanvolt's clock, set to the capture's day.
        return await harness.ConnectAsync(_car, new VehicleTestHubOptions { Time = _time }, time: _time);
    }

    private async Task ServeAsync()
    {
        try
        {
            while (true)
            {
                using var socket = await _listener.AcceptTcpClientAsync();
                var stream = socket.GetStream();
                var buffer = new byte[16384];
                var read = await stream.ReadAsync(buffer);
                var request = Encoding.ASCII.GetString(buffer, 0, read);
                var requestLine = request.Split('\n')[0];
                Interlocked.Increment(ref _requests);

                var status = requestLine.Contains("charging/status", StringComparison.Ordinal);
                if (status)
                {
                    _lastStatusRequest = request;
                    if (_hold is { } hold)
                    {
                        await hold.Task;
                    }
                }

                var body = status
                    ? (_answering ? MappingTests.Capture().Replace("notReadyForCharging", _chargingState, StringComparison.Ordinal) : "not a reading")
                    : "<html><body>My Volkswagen</body></html>";
                var bytes = Encoding.UTF8.GetBytes(body);
                var head = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\n"
                    + "Connection: close\r\n\r\n");

                await stream.WriteAsync(head);
                await stream.WriteAsync(bytes);
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or IOException)
        {
            // Stopped.
        }
    }
}
