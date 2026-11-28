using Gleanvolt.Cars;
using Gleanvolt.Plugin.Sample;

// A pretend car as a Gleanvolt car plugin: the template for a new one. See README.md.

var builder = CarPluginHost.CreateBuilder<SimulatedCar>(args, SimulatedCar.Plugin);
CarPluginHost.Build(builder).Run();
