namespace Gleanvolt.Plugin.Skoda;

/// <summary>
/// Where the MyŠkoda Public API is, and how long to wait for it, under <c>Skoda</c> (gleanvolt#193). The VIN is a
/// setting of the page (<c>Skoda:Vin</c>), the key is entered on the page, and the clock is the car layer's.
/// </summary>
public sealed class SkodaApiOptions
{
    public const string SectionName = "Skoda";

    /// <summary>The API's origin.</summary>
    public string BaseUrl { get; set; } = "https://public.api.connect.skoda-auto.cz";

    /// <summary>How long one request may take.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
}
