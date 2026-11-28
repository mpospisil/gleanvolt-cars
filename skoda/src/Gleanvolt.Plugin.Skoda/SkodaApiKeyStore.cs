using System.Text.Json;
using System.Text.Json.Serialization;
using Gleanvolt.Providers.Client;

namespace Gleanvolt.Plugin.Skoda;

/// <summary>
/// The pasted MyŠkoda API key, in memory and — through <see cref="IProviderSecretStore"/> — on disk (issue #193).
///
/// <para><b>One holder, shared.</b> The sign-in writes it and the feed reads it on every fetch, so a
/// key submitted on the page is in use by the next fetch without a restart. <see cref="Version"/>
/// moves on every save and every clear, which is how the feed tells "the key it was refused" from "a
/// new key the owner has just pasted" without keeping a second copy of the secret.</para>
///
/// <para><b>Treated as a secret, because it is one.</b> The key is not read-only — it starts and stops
/// charging — so it is never logged and never rendered, and a failure to save is not allowed to take
/// the process down: the key in memory still works until the process ends. <b>Where</b> it is kept and
/// what protects it is no longer this type's business (issue #215): it keeps the key's shape and its
/// semantics — an expiring key, a version that moves — and the store keeps the bytes.</para>
/// </summary>
public sealed class SkodaApiKeyStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly IProviderSecretStore _secrets;
    private const string FileName = "api-key.json";
    private volatile SkodaApiKey? _current;
    private int _version;

    public SkodaApiKeyStore(IProviderSecretStore secrets)
    {
        _secrets = secrets;
        _current = Load(secrets);
    }

    /// <summary>Whether the saved key is encrypted (DPAPI on Windows) rather than an owner-only file. Never the key itself.</summary>
    public bool IsEncrypted => _secrets.IsEncrypted;

    /// <summary>The data directory the key is kept in, for the page's sentence about where.</summary>
    public string Directory => _secrets.Directory;

    /// <summary>The key in use, or null when none has been pasted.</summary>
    public SkodaApiKey? Current => _current;

    /// <summary>Moves on every save and clear, so a reader can tell a new key from the one it had.</summary>
    public int Version => Volatile.Read(ref _version);

    /// <summary>A key was saved or cleared: a feed blocked on the old one may try again.</summary>
    public event Action? Changed;

    /// <summary>
    /// Makes this the key in use and writes it to the secret store. Returns whether it stuck — the key
    /// is in use either way, and the caller says a restart will want it again when it did not.
    /// </summary>
    public bool Save(SkodaApiKey key)
    {
        _current = key;
        Interlocked.Increment(ref _version);
        var written = Write(key);
        Changed?.Invoke();
        return written;
    }

    /// <summary>
    /// Records a newer expiry for the key already in use, as the API reports it on every response. Does
    /// not move <see cref="Version"/>: it is the same key.
    /// </summary>
    public void Refresh(DateTimeOffset expiresAt)
    {
        if (_current is not { } key || key.ExpiresAt == expiresAt)
        {
            return;
        }

        var refreshed = key with { ExpiresAt = expiresAt };
        _current = refreshed;
        Write(refreshed);
    }

    /// <summary>Forgets the key, in memory and on disk. It still works at Škoda until revoked in the app.</summary>
    public void Clear()
    {
        _current = null;
        Interlocked.Increment(ref _version);
        _secrets.Delete(FileName);
        Changed?.Invoke();
    }

    /// <summary>
    /// The saved key, or none. A stored value that cannot be read back is not worth stopping for: it
    /// means the page asks for a key, which it already knows how to do.
    /// </summary>
    private static SkodaApiKey? Load(IProviderSecretStore secrets)
    {
        if (secrets.Read(FileName) is not { } stored)
        {
            return null;
        }

        try
        {
            var saved = JsonSerializer.Deserialize<SkodaApiKey>(stored, Json);
            return string.IsNullOrWhiteSpace(saved?.Key) ? null : saved;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private bool Write(SkodaApiKey key) =>
        _secrets.Write(FileName, JsonSerializer.Serialize(key, Json));
}

/// <summary>A pasted key and what Škoda said about it when it was checked.</summary>
/// <param name="Key">The secret. Never logged, never rendered, never published.</param>
/// <param name="ExpiresAt">From <c>X-API-Key-Expires-At</c>, when Škoda sent it.</param>
/// <param name="VehicleName">The car's name as the app knows it, for the page to confirm the right car.</param>
public sealed record SkodaApiKey(string Key, DateTimeOffset? ExpiresAt, string? VehicleName)
{
    /// <summary>Kept out of <c>ToString</c>, which a log template or a debugger would otherwise print whole.</summary>
    public override string ToString() => $"SkodaApiKey {{ ExpiresAt = {ExpiresAt:u}, VehicleName = {VehicleName} }}";
}
