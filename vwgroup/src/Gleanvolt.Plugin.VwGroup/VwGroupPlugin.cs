using Gleanvolt.Cars;

namespace Gleanvolt.Plugin.VwGroup;

/// <summary>What the plugin is and what it adds to the car plugin host: <c>Program.cs</c> and the tests build the same app.</summary>
public static class VwGroupPlugin
{
    public static PluginInfo Info { get; } =
        new("vwgroup", "VW Group Data Act", "VwGroup", Port: 8102) { PageAssembly = typeof(VwGroupPlugin).Assembly };

    public static void AddServices(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // The portal's addresses, the timeout and how far a read merges: configuration only. The account is the page's.
        var configured = builder.Configuration.GetSection(Info.Section).Get<VwGroupPortalOptions>() ?? new VwGroupPortalOptions();
        builder.Services.AddSingleton(configured);
        builder.Services.AddSingleton<VwGroupAccount>();
        builder.Services.AddSingleton<VwGroupCheck>();
    }
}
