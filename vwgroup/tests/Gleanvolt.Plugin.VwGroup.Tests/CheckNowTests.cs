using System.Net;
using System.Runtime.CompilerServices;
using Gleanvolt.Cars;
using Gleanvolt.Providers.Client;
using Gleanvolt.Providers.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Gleanvolt.Plugin.VwGroup.Tests;

/// <summary>
/// Check now (gleanvolt#475): the portal read once with a fresh session, and what the delivery held, which field
/// names matched and which nothing knows, on the plugin's page. Rendered through the plugin's whole app as
/// <see cref="VwGroupPlugin"/> builds it, framed with a ticket as Gleanvolt frames it, with the portal faked.
/// </summary>
public sealed class CheckNowTests
{
    [Fact]
    public async Task CheckNowShowsTheDeliveryAndTheUnknownFieldNames()
    {
        await using var app = await PluginApp.StartAsync();
        var car = app.Get<VwGroupCar>();
        await Eventually(() => car.LastReadAt is not null, "the feed's first read");
        var delay = car.NextDelay;
        var readAt = car.LastReadAt;
        var sessions = car.Sessions;

        var reading = await app.Get<VwGroupCheck>().RunAsync(CancellationToken.None);

        Assert.True(reading.Succeeded);
        Assert.NotEmpty(reading.Unmapped);
        var raw = await app.PageAsync();

        // The portal's values are shown as text with break points, not as escaped markup.
        Assert.DoesNotContain("&lt;wbr&gt;", raw, StringComparison.Ordinal);
        Assert.Contains("battery_<wbr>state_<wbr>report.<wbr>soc", raw, StringComparison.Ordinal);
        var page = WebUtility.HtmlDecode(raw);
        Assert.Contains("id=\"diagnostics\"", page, StringComparison.Ordinal);
        Assert.Contains(reading.Vehicle!, page, StringComparison.Ordinal);
        foreach (var field in reading.Unmapped)
        {
            Assert.Contains(field, page, StringComparison.Ordinal);
        }

        // Its own session and none of the feed's clock.
        Assert.Equal(delay, car.NextDelay);
        Assert.Equal(readAt, car.LastReadAt);
        Assert.Equal(sessions, car.Sessions);
    }

    [Fact]
    public async Task CheckNowWorksWhileTheFeedIsBlocked()
    {
        var consent = true;
        await using var app = await PluginApp.StartAsync(portal =>
            portal.Intercept = _ => consent ? FakePortal.Html("<html><body>Please give consent to continue</body></html>") : null);
        var car = app.Get<VwGroupCar>();
        await Eventually(() => car.IsBlocked, "the consent screen blocks the feed");

        consent = false;
        var reading = await app.Get<VwGroupCheck>().RunAsync(CancellationToken.None);

        Assert.True(reading.Succeeded);
        Assert.True(car.IsBlocked);
        Assert.Equal(Timeout.InfiniteTimeSpan, car.NextDelay);
        Assert.Equal(ProviderStatusCodes.NeedsSignIn, car.Status!.Code);
        Assert.Contains("id=\"try-again\"", await app.PageAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_check_says_why_and_opens_the_diagnostics()
    {
        await using var app = await PluginApp.StartAsync(portal => portal.Bundle = VwGroupFixtures.Bundle("undated.json"));

        var reading = await app.Get<VwGroupCheck>().RunAsync(CancellationToken.None);

        Assert.False(reading.Succeeded);
        var page = WebUtility.HtmlDecode(await app.PageAsync());
        Assert.Contains("id=\"check-failed\"", page, StringComparison.Ordinal);
        Assert.Contains(reading.Message!, page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ThePageHoldsTheAccountAndNeverThePassword()
    {
        await using var app = await PluginApp.StartAsync();

        var page = await app.PageAsync();

        Assert.Contains("value=\"owner@example.com\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"password-kept\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain(FakePortal.Password, page, StringComparison.Ordinal);
        Assert.Contains("id=\"check-now\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public void The_real_app_gives_the_feed_and_the_check_no_shared_transport()
    {
        // The car and the check each build their own handler and cookie jar unless a transport is registered; the
        // tests register the fake, and nothing in the plugin's own app may.
        var builder = CarPluginHost.CreateBuilder<VwGroupCar>(["--DataDirectory=" + Path.GetTempPath()], VwGroupPlugin.Info);
        VwGroupPlugin.AddServices(builder);

        Assert.DoesNotContain(builder.Services, service => service.ServiceType == typeof(HttpMessageHandler));
    }

    private static async Task Eventually(Func<bool> condition, string what)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(25);
        }

        Assert.True(condition(), $"Waited for {what}.");
    }

    // The plugin's whole app on a test server, paired with a Gleanvolt nothing listens on, and a fake portal.
    private sealed class PluginApp : IAsyncDisposable
    {
        private readonly string _directory;

        private PluginApp(WebApplication app, string directory, FakePortal portal)
        {
            App = app;
            _directory = directory;
            Portal = portal;
            Client = app.GetTestClient();
        }

        public WebApplication App { get; }

        public FakePortal Portal { get; }

        public HttpClient Client { get; }

        public static async Task<PluginApp> StartAsync(Action<FakePortal>? arrange = null)
        {
            var directory = Path.Combine(Path.GetTempPath(), "gleanvolt-vwgroup-app-" + Guid.NewGuid().ToString("N"));
            var portal = new FakePortal();
            arrange?.Invoke(portal);

            // Saved by an earlier run: the password is on disk before the plugin starts.
            new ProviderSecretStore(directory).Write(VwGroupAccount.PasswordFile, FakePortal.Password);

            var builder = CarPluginHost.CreateBuilder<VwGroupCar>(
                [
                    $"--DataDirectory={directory}", "--applicationName=Gleanvolt.Plugin.VwGroup", "--environment=Development",
                    "--VwGroup:Username=owner@example.com", "--VwGroup:ClientId=brand-client-id",
                    $"--VwGroup:PortalBaseUrl={FakePortal.Portal}", $"--VwGroup:IdentityBaseUrl={FakePortal.Identity}",
                ],
                VwGroupPlugin.Info);
            VwGroupPlugin.AddServices(builder);
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton<IGleanvoltFinder, NoGleanvolt>();
            builder.Services.AddSingleton<HttpMessageHandler>(portal);

            var app = CarPluginHost.Build(builder);
            // An endpoint nothing listens on: the connection that starts with the token fails at once and keeps it.
            app.Services.GetRequiredService<ProviderCredentials>().Save(new Uri("http://127.0.0.1:9"), "gvp_paired");
            await app.StartAsync();
            return new PluginApp(app, directory, portal);
        }

        public T Get<T>() where T : notnull => App.Services.GetRequiredService<T>();

        // As a browser opens it: the ticket buys a cookie and a redirect to the clean address (gleanvolt#492, #493),
        // which the cookie then opens. The test client follows neither by itself.
        public async Task<string> PageAsync()
        {
            using var sent = await Client.GetAsync("/?" + ProviderPage.TicketParameter + "="
                + Uri.EscapeDataString(ProviderPage.CreateTicket("gvp_paired", VwGroupPlugin.Info.ProviderId, DateTimeOffset.UtcNow.AddMinutes(2))));
            Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);

            using var clean = new HttpRequestMessage(HttpMethod.Get, sent.Headers.Location);
            clean.Headers.Add("Cookie", sent.Headers.GetValues("Set-Cookie").Select(cookie => cookie.Split(';')[0]));
            using var page = await Client.SendAsync(clean);
            page.EnsureSuccessStatusCode();
            return await page.Content.ReadAsStringAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await App.StopAsync();
            await App.DisposeAsync();
            Portal.Dispose();
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
    }

    private sealed class NoGleanvolt : IGleanvoltFinder
    {
        public async IAsyncEnumerable<Uri> CandidatesAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            yield break;
        }
    }
}
