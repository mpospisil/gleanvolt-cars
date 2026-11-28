using Gleanvolt.Cars;
using Gleanvolt.Plugin.Skoda;

// The MyŠkoda Public API as a Gleanvolt car plugin: the VIN and the API key on its own page, which Gleanvolt shows on
// its Car page. See README.md.

var plugin = new PluginInfo("skoda", "MyŠkoda", SkodaApiOptions.SectionName, Port: 8101);
var builder = CarPluginHost.CreateBuilder<SkodaCar>(args, plugin);

var options = builder.Configuration.GetSection(SkodaApiOptions.SectionName).Get<SkodaApiOptions>() ?? new SkodaApiOptions();
builder.Services.AddSingleton(options);

// The key in the data directory, through the SDK's secret store: an owner-only file on Linux, DPAPI on Windows.
builder.Services.AddSingleton<SkodaApiKeyStore>();
builder.Services.AddSingleton(provider => new SkodaApiClient(options, provider.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton<SkodaKey>();

CarPluginHost.Build(builder).Run();
