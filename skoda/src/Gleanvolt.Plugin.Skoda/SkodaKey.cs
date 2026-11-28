using System.Globalization;
using Gleanvolt.Plugin.Skoda.Resources;

namespace Gleanvolt.Plugin.Skoda;

/// <summary>What the page says about the key: whether one is in use, and the sentence for it.</summary>
public sealed record SkodaKeyState(bool SignedIn, Words Message);

/// <summary>
/// Pasting a MyŠkoda API key on the plugin's page (gleanvolt#193, #475). Nothing to sign in to, only a key to check:
/// the owner creates it in the MySkoda app, pastes it, and one <c>GET …?include=info</c> proves the key, the VIN, and
/// that one is bound to the other, for one request of the hour's quota. Only a key that passes is stored; a refused one
/// is forgotten with a sentence saying which refusal it was. Opening the page sends nothing.
/// </summary>
public sealed class SkodaKey(SkodaApiKeyStore store, SkodaApiClient client, PluginSettings settings, ILogger<SkodaKey> logger)
{
    // The last answer, when it was something other than what the store implies: a refusal, or the sign-out's reminder
    // that the key still works at Škoda. Cleared by the next change to the store.
    private SkodaKeyState? _said;
    private int _saidAtVersion = -1;

    /// <summary>The car's VIN, from <c>Skoda:Vin</c> or the page, or null.</summary>
    public string? Vin => settings.Get("vin").Current;

    /// <summary>Whether there is a VIN to check a key against.</summary>
    public bool IsConfigured => Vin is not null;

    /// <summary>Where the key stands now, with no network.</summary>
    public SkodaKeyState State
    {
        get
        {
            if (!IsConfigured)
            {
                return new SkodaKeyState(false, Say.Of(nameof(PageText.NoVin)));
            }

            if (_said is { } said && _saidAtVersion == store.Version)
            {
                return said;
            }

            return store.Current is { } key ? SignedIn(key, saved: true) : new SkodaKeyState(false, Say.Of(nameof(PageText.SignInAskForKey)));
        }
    }

    /// <summary>Checks a pasted key with Škoda and keeps it only when Škoda accepts it for this VIN.</summary>
    public async Task<SkodaKeyState> SubmitAsync(string answer, CancellationToken cancellationToken = default)
    {
        if (Vin is not { } vin)
        {
            return State;
        }

        if (string.IsNullOrWhiteSpace(answer))
        {
            return Remember(new SkodaKeyState(false, Say.Of(nameof(PageText.SignInPasteKey))));
        }

        var key = answer.Trim();
        var response = await client.GetVehicleAsync(key, vin, "info", cancellationToken).ConfigureAwait(false);

        if (response.Outcome != SkodaApiOutcome.Ok)
        {
            logger.LogWarning(
                "Škoda refused the pasted API key for VIN {Vin} ({Outcome}, {Detail}); nothing was saved.",
                vin, response.Outcome, response.Detail);
            return Remember(new SkodaKeyState(false, ForSignIn(response.Outcome, vin)));
        }

        var stored = new SkodaApiKey(key, response.KeyExpiresAt, SkodaVehicleResponse.Name(response.Body));
        var saved = store.Save(stored);
        logger.LogInformation("Škoda accepted the API key for VIN {Vin}; it expires {ExpiresAt:u}.", vin, stored.ExpiresAt);

        if (!saved)
        {
            logger.LogWarning(
                "The Škoda API key is in use but could not be saved to the data directory ({Directory}); a restart will ask for it again.",
                store.Directory);
        }

        return Remember(SignedIn(stored, saved));
    }

    /// <summary>Deletes the stored key. Said plainly that it still works: only the MySkoda app can revoke it.</summary>
    public void SignOut()
    {
        store.Clear();
        Remember(new SkodaKeyState(false, Say.Of(nameof(PageText.SignInSignedOut))));
        logger.LogInformation("The Škoda API key for VIN {Vin} was deleted from this plugin.", Vin);
    }

    /// <summary>The page's sentence for a refused key.</summary>
    public static Words ForSignIn(SkodaApiOutcome outcome, string vin) => outcome switch
    {
        SkodaApiOutcome.KeyExpired => Say.Of(nameof(PageText.KeyExpired)),
        SkodaApiOutcome.KeyUnknown => Say.Of(nameof(PageText.KeyUnknown)),
        SkodaApiOutcome.KeyNotAuthorized => Say.Of(nameof(PageText.KeyNotAuthorized)).Format(vin),
        SkodaApiOutcome.VehicleNotFound => Say.Of(nameof(PageText.VehicleNotFound)).Format(vin),
        _ => Say.Of(nameof(PageText.NoAnswer)),
    };

    /// <summary>The feed's version of a key problem: the same fact, and where to go to fix it.</summary>
    public static Words ForFeed(SkodaApiOutcome outcome, string vin) => outcome switch
    {
        SkodaApiOutcome.KeyExpired => Say.Of(nameof(PageText.FeedKeyExpired)),
        SkodaApiOutcome.KeyUnknown => Say.Of(nameof(PageText.FeedKeyUnknown)),
        SkodaApiOutcome.KeyNotAuthorized => Say.Of(nameof(PageText.FeedKeyNotAuthorized)).Format(vin),
        SkodaApiOutcome.VehicleNotFound => Say.Of(nameof(PageText.VehicleNotFound)).Format(vin),
        _ => ForSignIn(outcome, vin),
    };

    private SkodaKeyState Remember(SkodaKeyState state)
    {
        _said = state;
        _saidAtVersion = store.Version;
        return state;
    }

    private static SkodaKeyState SignedIn(SkodaApiKey key, bool saved)
    {
        // The car's name with its separator, or nothing: a name, not words to translate.
        var car = string.IsNullOrWhiteSpace(key.VehicleName) ? string.Empty : $" · {key.VehicleName}";
        var words = key.ExpiresAt is { } until
            ? Say.Of(saved ? nameof(PageText.SignInValidUntil) : nameof(PageText.SignInValidUntilUnsaved))
                .Format(until.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), car)
            : Say.Of(saved ? nameof(PageText.SignInAccepted) : nameof(PageText.SignInAcceptedUnsaved)).Format(car);
        return new SkodaKeyState(true, words);
    }
}
