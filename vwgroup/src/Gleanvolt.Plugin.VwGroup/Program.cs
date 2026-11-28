using Gleanvolt.Cars;
using Gleanvolt.Plugin.VwGroup;

// The VW Group EU Data Act portal as a Gleanvolt car plugin: the account on its own page, which Gleanvolt shows on its
// Car page. See README.md.

var builder = CarPluginHost.CreateBuilder<VwGroupCar>(args, VwGroupPlugin.Info);
VwGroupPlugin.AddServices(builder);

CarPluginHost.Build(builder).Run();
