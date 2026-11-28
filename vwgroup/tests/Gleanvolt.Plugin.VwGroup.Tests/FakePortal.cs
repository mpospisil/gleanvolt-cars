using System.Net;
using System.Text;
using Gleanvolt.Providers.Client;
using Microsoft.Extensions.Logging;

namespace Gleanvolt.Plugin.VwGroup.Tests;

/// <summary>
/// The portal, the identity provider and the delivery, in one handler, as Gleanvolt's built-in feed's tests had it.
/// It has a session: the one thing a stub of this flow must model, since holding one is the whole subject.
/// </summary>
internal sealed class FakePortal : HttpMessageHandler
{
    public const string Portal = "https://portal.test";
    public const string Identity = "https://identity.test";
    public const string Vin = "WVWZZZE2ZMP012345";
    public const string Password = "hunter2";

    public List<string> Requests { get; } = [];

    public int SignIns { get; private set; }

    public bool SignedIn { get; private set; }

    /// <summary>The password the identity provider takes; any other is refused.</summary>
    public string AcceptedPassword { get; set; } = Password;

    /// <summary>Answers everything with this instead, when a test is about a failure.</summary>
    public Func<HttpRequestMessage, HttpResponseMessage?>? Intercept { get; set; }

    /// <summary>The ZIP the download hands back. A test about the mapping supplies its own.</summary>
    public byte[]? Bundle { get; set; }

    /// <summary>What the delivery list holds. Empty is "the request exists and has not filled yet".</summary>
    public string ListJson { get; set; } =
        """[{"name":"dataset-2.zip","createdOn":"2026-09-01T10:00:00Z"}]""";

    /// <summary>What an expiry looks like from here: the cookie stops working, nothing announces it.</summary>
    public void Expire() => SignedIn = false;

    /// <summary>The configured part of the options, pointed at this fake.</summary>
    public static VwGroupPortalOptions Configured() => new()
    {
        PortalBaseUrl = Portal,
        IdentityBaseUrl = Identity,
        Timeout = TimeSpan.FromSeconds(5),
        PauseBetweenDownloads = TimeSpan.Zero,
    };

    public static ProviderSecretStore SecretStore() => new(
        Path.Combine(Path.GetTempPath(), "gleanvolt-vwgroup-tests", Guid.NewGuid().ToString("N")));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        Requests.Add($"{request.Method} {uri.AbsolutePath}");

        if (Intercept?.Invoke(request) is { } forced)
        {
            forced.RequestMessage ??= request;
            return forced;
        }

        return uri.Host == new Uri(Identity).Host ? await SignInAsync(request, cancellationToken) : Serve(uri);
    }

    private async Task<HttpResponseMessage> SignInAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;

        if (path.EndsWith("/login/identifier", StringComparison.Ordinal))
        {
            return Page(
                VwGroupFixtures.Read("signin-authenticate.html"),
                $"{Identity}/signin-service/v1/client/login/authenticate?relayState=x");
        }

        if (path.EndsWith("/login/authenticate", StringComparison.Ordinal))
        {
            var form = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            if (!form.Contains("password=" + Uri.EscapeDataString(AcceptedPassword), StringComparison.Ordinal))
            {
                // A wrong password: the provider answers with a page and no form to post.
                return Page("<html><body>Invalid credentials</body></html>", $"{Identity}/signin-service/v1/client/login/error");
            }

            SignedIn = true;
            SignIns++;

            // Landing back on the portal is what completing the flow looks like.
            return Page("<html><body>dashboard</body></html>", $"{Portal}/de/en/user.html");
        }

        return Page(VwGroupFixtures.Read("signin-identifier.html"), $"{Identity}/signin-service/v1/client?relayState=x");
    }

    private HttpResponseMessage Serve(Uri uri)
    {
        if (!SignedIn)
        {
            // The portal does not say "your session expired"; it hands back the login page.
            return Page("<html><body>sign in</body></html>", $"{Portal}/login");
        }

        var path = uri.AbsolutePath;

        if (path.Contains("/consent/me/vehicles", StringComparison.Ordinal))
        {
            return Json($$"""[{"vin":"{{Vin}}"}]""");
        }

        if (path.Contains("/datarequest/", StringComparison.Ordinal))
        {
            return Json("""{"Identifier":"request-1"}""");
        }

        if (path.EndsWith("/list", StringComparison.Ordinal))
        {
            return Json(ListJson);
        }

        if (path.EndsWith("/download", StringComparison.Ordinal))
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Bundle ?? VwGroupFixtures.Bundle("id4-live-capture.json"))
                {
                    Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/zip") },
                },
            };
        }

        return Json("{}", HttpStatusCode.NotFound);
    }

    public static HttpResponseMessage Html(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/html") };

    private static HttpResponseMessage Page(string body, string landedAt) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "text/html"),
            RequestMessage = new HttpRequestMessage(HttpMethod.Get, landedAt),
        };

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}

/// <summary>A clock the test moves by hand, so a session's measured life is stated rather than waited for.</summary>
internal sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>Keeps every message, so the measurement can be asserted rather than eyeballed.</summary>
internal sealed class CapturingLogger<T> : ILogger<T>
{
    public List<string> Messages { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Messages.Add(formatter(state, exception));
}
