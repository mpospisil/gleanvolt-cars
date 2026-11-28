using Gleanvolt.Cars;
using Gleanvolt.Plugin.VwGroup;

// The VW Group EU Data Act portal as a Gleanvolt car plugin: the account on its own page, which Gleanvolt shows on its
// Car page. See README.md.

var plugin = new PluginInfo("vwgroup", "VW Group Data Act", "VwGroup", Port: 8102);
var builder = CarPluginHost.CreateBuilder<VwGroupCar>(args, plugin);

// The portal's addresses, the timeout and how far a read merges: configuration only. The account is the page's.
var configured = builder.Configuration.GetSection(plugin.Section).Get<VwGroupPortalOptions>() ?? new VwGroupPortalOptions();
builder.Services.AddSingleton(configured);
builder.Services.AddSingleton<VwGroupAccount>();

CarPluginHost.Build(builder).Run();
