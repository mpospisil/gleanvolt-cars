using Gleanvolt.Providers.Client;

namespace Gleanvolt.Plugin.VwGroup;

/// <summary>
/// The owner's portal account (gleanvolt#475): the VW ID, the brand, an explicit client id and the VIN as the plugin's
/// settings, so configuration (<c>VwGroup:Username</c>, <c>VwGroup:Brand</c>, <c>VwGroup:ClientId</c>,
/// <c>VwGroup:Vin</c>) starts it without the page and a value saved on the page wins; the password in
/// <c>password.json</c> through the SDK's secret store, never from configuration, never logged, never shown back.
///
/// <para>The rest of <see cref="VwGroupPortalOptions"/> (the portal's addresses, the timeout, how far a read merges)
/// is configuration only, and comes from the options it is built with.</para>
/// </summary>
public sealed class VwGroupAccount
{
    /// <summary>The file the password is kept in, in the data directory.</summary>
    public const string PasswordFile = "password.json";

    private readonly IProviderSecretStore _files;
    private readonly VwGroupPortalOptions _configured;
    private readonly SavedSetting _username;
    private readonly SavedSetting _brand;
    private readonly SavedSetting _clientId;
    private readonly SavedSetting _vin;

    public VwGroupAccount(PluginSettings settings, IProviderSecretStore files, VwGroupPortalOptions configured)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(configured);
        _files = files;
        _configured = configured;
        _username = settings.Get("username");
        _brand = settings.Get("brand");
        _clientId = settings.Get("clientId");
        _vin = settings.Get("vin");
    }

    /// <summary>Raised once when the page saves the account or forgets the password.</summary>
    public event Action? Changed;

    public string? Username => _username.Current;

    public string? Brand => _brand.Current;

    public string? ClientId => _clientId.Current;

    public string? Vin => _vin.Current;

    /// <summary>Whether a password is kept. What it is is never given out but to the portal client.</summary>
    public bool HasPassword => !string.IsNullOrEmpty(_files.Read(PasswordFile));

    /// <summary>What the client signs in with, built afresh from the settings and the password.</summary>
    public VwGroupPortalOptions Options => new()
    {
        PortalBaseUrl = _configured.PortalBaseUrl,
        IdentityBaseUrl = _configured.IdentityBaseUrl,
        Brand = Brand ?? string.Empty,
        ClientId = ClientId ?? string.Empty,
        Username = Username ?? string.Empty,
        Password = _files.Read(PasswordFile) ?? string.Empty,
        Vin = Vin ?? string.Empty,
        MaxDatasetsPerRead = _configured.MaxDatasetsPerRead,
        PauseBetweenDownloads = _configured.PauseBetweenDownloads,
        Timeout = _configured.Timeout,
        Scope = _configured.Scope,
        Country = _configured.Country,
        Language = _configured.Language,
    };

    /// <summary>A VW ID, a password and a client id, from the brand or stated.</summary>
    public bool IsComplete => Options.IsConfigured;

    /// <summary>
    /// Saves what the page holds. An empty field falls back to the configuration's value; an empty
    /// <paramref name="password"/> keeps the saved one. False when a file couldn't be written.
    /// </summary>
    public bool Save(string? username, string? brand, string? clientId, string? vin, string? password)
    {
        var written = _username.Save(username ?? string.Empty);
        written &= _brand.Save(brand ?? string.Empty);
        written &= _clientId.Save(clientId ?? string.Empty);
        written &= _vin.Save((vin ?? string.Empty).Trim().ToUpperInvariant());

        // Not trimmed: a password is what it is.
        if (!string.IsNullOrEmpty(password))
        {
            written &= _files.Write(PasswordFile, password);
        }

        Changed?.Invoke();
        return written;
    }

    /// <summary>Deletes the password here. The account itself is untouched at the portal.</summary>
    public void ForgetPassword()
    {
        _files.Delete(PasswordFile);
        Changed?.Invoke();
    }
}
