namespace Gleanvolt.Plugin.Volkswagen;

/// <summary>
/// What the plugin reads from its configuration (#410), under <c>Volkswagen</c>. The account itself (VW
/// ID, password, VIN) is not here: the owner enters it on the plugin's page and it is kept in the data
/// directory. The clock (PollInterval, IdlePollInterval, MinimumTimeBetweenReads) is the car layer's CarPollOptions, from
/// the same section.
///
/// <para>Copied from the built-in <c>VwWebsiteOptions</c>. Changed: no <c>Enabled</c> (running the plugin is
/// the switch), and no <c>Username</c>, <c>Password</c> or <c>Vin</c> (see <see cref="VolkswagenAccount"/>).</para>
/// </summary>
public sealed class VolkswagenOptions
{
    public const string SectionName = "Volkswagen";

    public string PortalBaseUrl { get; set; } = "https://www.volkswagen.de";

    public string IdentityBaseUrl { get; set; } = "https://identity.vwgroup.io";

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The floor between credential re-logins. A broken session must never hammer VW's login: that is
    /// how an account gets locked.
    /// </summary>
    public TimeSpan MinimumTimeBetweenLogins { get; set; } = TimeSpan.FromMinutes(5);
}
