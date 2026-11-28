using System.Net;
using Microsoft.Extensions.Configuration;
using static Gleanvolt.Plugin.Skoda.Tests.SkodaFixtures;

namespace Gleanvolt.Plugin.Skoda.Tests;

/// <summary>
/// Pasting a MyŠkoda API key on the plugin's page (gleanvolt#193, #475): one request proves it, only a key that passes
/// is kept, and each refusal is its own sentence.
/// </summary>
public sealed class SkodaKeyTests : IDisposable
{
    private static readonly DateTimeOffset Expiry = new(2027, 3, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly PluginInfo Plugin = new("skoda", "MyŠkoda", "Skoda", 8101);

    private readonly Gleanvolt.Providers.Client.ProviderSecretStore _secrets = SecretStore();
    private readonly FakeApi _api = new(_ => Json(HttpStatusCode.OK, "info.json", Expiry));
    private readonly CapturingLogger<SkodaKey> _log = new();
    private readonly SkodaApiKeyStore _store;
    private readonly SkodaApiClient _client;
    private readonly SkodaKey _key;

    public SkodaKeyTests()
    {
        _store = new SkodaApiKeyStore(_secrets);
        _client = new SkodaApiClient(Options(), transport: _api);
        _key = new SkodaKey(_store, _client, Settings(Vin), _log);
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

    [Fact]
    public void With_no_key_it_asks_for_one_and_sends_nothing()
    {
        Assert.False(_key.State.SignedIn);
        Assert.Contains("paste it here", _key.State.Message.En, StringComparison.Ordinal);
        Assert.Empty(_api.Requests);
    }

    [Fact]
    public async Task A_valid_key_is_checked_once_stored_and_signed_in_with_its_expiry_and_the_cars_name()
    {
        var state = await _key.SubmitAsync($"  {Key}  ");

        Assert.True(state.SignedIn);
        Assert.Contains("Key valid until 2027-03-01", state.Message.En, StringComparison.Ordinal);
        Assert.Contains("My Enyaq", state.Message.En, StringComparison.Ordinal);
        var request = Assert.Single(_api.Requests);
        Assert.Equal($"{BaseUrl}/api/v1/vehicles/{Vin}?include=info", request.Url);
        Assert.Equal(Key, request.Key);
        Assert.Equal(Key, _store.Current?.Key);
        Assert.True(_key.State.SignedIn);
    }

    [Fact]
    public async Task The_key_survives_a_restart_in_an_owner_only_file()
    {
        await _key.SubmitAsync(Key);

        var restarted = new SkodaApiKeyStore(_secrets);
        Assert.Equal(Key, restarted.Current?.Key);
        Assert.Equal(Expiry, restarted.Current?.ExpiresAt);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(Path.Combine(_secrets.Directory, "api-key.json")));
        }

        // Signed in after the restart without asking Škoda again.
        using var client = new SkodaApiClient(Options(), transport: _api);
        Assert.True(new SkodaKey(restarted, client, Settings(Vin), _log).State.SignedIn);
        Assert.Single(_api.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "problem-api-key-expired.json", "That key has expired")]
    [InlineData(HttpStatusCode.Unauthorized, "problem-unauthorized.json", "did not recognise that key")]
    [InlineData(HttpStatusCode.Forbidden, "problem-api-key-not-authorized.json", $"not allowed for VIN {Vin}")]
    [InlineData(HttpStatusCode.NotFound, "problem-not-found.json", $"has no car with VIN {Vin}")]
    [InlineData(HttpStatusCode.TooManyRequests, "problem-rate-limit-exceeded.json", "did not answer; nothing was saved")]
    [InlineData(HttpStatusCode.InternalServerError, "problem-unauthorized.json", "did not answer; nothing was saved")]
    public async Task Each_refusal_has_its_own_sentence_and_stores_nothing(HttpStatusCode status, string fixture, string sentence)
    {
        _api.Answer = _ => Json(status, fixture);

        var state = await _key.SubmitAsync(Key);

        Assert.False(state.SignedIn);
        Assert.Contains(sentence, state.Message.En, StringComparison.Ordinal);
        Assert.Null(_store.Current);
        Assert.False(File.Exists(Path.Combine(_secrets.Directory, "api-key.json")));
    }

    [Fact]
    public async Task An_unreachable_api_stores_nothing()
    {
        _api.Answer = _ => throw new HttpRequestException("connection refused");

        var state = await _key.SubmitAsync(Key);

        Assert.Contains("did not answer; nothing was saved", state.Message.En, StringComparison.Ordinal);
        Assert.Null(_store.Current);
    }

    [Fact]
    public async Task Sign_out_deletes_the_key_and_says_it_still_works_until_revoked()
    {
        await _key.SubmitAsync(Key);

        _key.SignOut();

        Assert.Null(_store.Current);
        Assert.False(File.Exists(Path.Combine(_secrets.Directory, "api-key.json")));
        Assert.False(_key.State.SignedIn);
        Assert.Contains("revoke it in the MySkoda app", _key.State.Message.En, StringComparison.Ordinal);
    }

    /// <summary>Bearer-equivalent: not in a sentence for the page, and not in a log line.</summary>
    [Fact]
    public async Task The_key_never_reaches_a_message_or_a_log()
    {
        await _key.SubmitAsync(Key);
        var signedIn = _key.State.Message;
        _api.Answer = _ => Json(HttpStatusCode.Unauthorized, "problem-unauthorized.json");
        var refused = (await _key.SubmitAsync(Key + "x")).Message;

        Assert.DoesNotContain(Key, signedIn.En + signedIn.Cs, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, refused.En + refused.Cs, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, _store.Current!.ToString(), StringComparison.Ordinal);
        Assert.NotEmpty(_log.Messages);
        Assert.All(_log.Messages, message => Assert.DoesNotContain(Key, message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_a_vin_it_asks_for_one_and_sends_nothing()
    {
        var key = new SkodaKey(_store, _client, Settings(vin: null), _log);

        Assert.False(key.IsConfigured);
        Assert.Contains("VIN", key.State.Message.En, StringComparison.Ordinal);
        await key.SubmitAsync(Key);
        Assert.Empty(_api.Requests);
    }
}
