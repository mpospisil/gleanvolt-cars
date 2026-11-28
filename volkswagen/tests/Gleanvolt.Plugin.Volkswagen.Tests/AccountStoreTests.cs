using Gleanvolt.Providers.Client;
using Microsoft.Extensions.Configuration;

namespace Gleanvolt.Plugin.Volkswagen.Tests;

/// <summary>
/// The account's username and VIN from configuration (gleanvolt#476): what Gleanvolt's compose hands over from the
/// built-in's VW_WEBSITE_USERNAME and VW_WEBSITE_VIN. The password never comes from there, and an account saved on the
/// page wins.
/// </summary>
public sealed class AccountStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gleanvolt-vw-account-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private static IConfiguration Configured(string? username = "configured@example.com", string? vin = "WVGZZZE2ZPE000001", string? password = "from-env") =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Volkswagen:Username"] = username,
            ["Volkswagen:Vin"] = vin,
            ["Volkswagen:Password"] = password,
        }).Build();

    [Fact]
    public void TheUsernameAndVinComeFromConfigurationUntilTheAccountIsSaved()
    {
        var account = new AccountStore(new ProviderSecretStore(_directory), Configured());

        Assert.Equal("configured@example.com", account.Current.Username);
        Assert.Equal("WVGZZZE2ZPE000001", account.Current.Vin);
        Assert.Equal(string.Empty, account.Current.Password);
        Assert.False(account.Current.IsComplete);

        Assert.True(account.Save("page@example.com", "hunter2", "WVGZZZE2ZPE000002"));

        var restarted = new AccountStore(new ProviderSecretStore(_directory), Configured());
        Assert.Equal("page@example.com", restarted.Current.Username);
        Assert.Equal("WVGZZZE2ZPE000002", restarted.Current.Vin);
        Assert.Equal("hunter2", restarted.Current.Password);
    }

    [Fact]
    public void AnAccountSavedBeforeIsKept()
    {
        Assert.True(new AccountStore(new ProviderSecretStore(_directory)).Save("owner@example.com", "hunter2", "WVGZZZE2ZPE999999"));

        var account = new AccountStore(new ProviderSecretStore(_directory), Configured());

        Assert.Equal("owner@example.com", account.Current.Username);
        Assert.Equal("WVGZZZE2ZPE999999", account.Current.Vin);
        Assert.True(account.Current.IsComplete);
    }
}
