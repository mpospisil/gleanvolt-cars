using Gleanvolt.Cars;
using Gleanvolt.Plugin.Volkswagen;
using Gleanvolt.Providers.Client;

// The volkswagen.de car feed as a Gleanvolt car plugin: the account, the sign-in and the emailed code on its own page,
// which Gleanvolt shows on its Car page. See README.md.

var plugin = new PluginInfo("volkswagen", "Volkswagen", VolkswagenOptions.SectionName, Port: 8095);
var builder = CarPluginHost.CreateBuilder<VolkswagenCar>(args, plugin);

builder.Services.AddSingleton(builder.Configuration.GetSection(VolkswagenOptions.SectionName).Get<VolkswagenOptions>() ?? new VolkswagenOptions());

// The account and the session in the data directory, through the SDK's secret store (#416): 0600 files on Linux,
// DPAPI on Windows. The file names are the ones the plugin has always used, so an existing data directory still reads.
builder.Services.AddSingleton<AccountStore>();
builder.Services.AddSingleton<VwWebsiteSessionStore>();
builder.Services.AddSingleton(provider => new VwWebsiteClient(
    provider.GetRequiredService<VolkswagenOptions>(),
    provider.GetRequiredService<AccountStore>(),
    provider.GetRequiredService<VwWebsiteSessionStore>(),
    provider.GetRequiredService<ILogger<VwWebsiteClient>>(),
    provider.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton<VwWebsiteSignIn>();

CarPluginHost.Build(builder).Run();
