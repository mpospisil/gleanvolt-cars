namespace Gleanvolt.Plugin.VwGroup;

/// <summary>
/// <b>Check now</b> on the plugin's page: the portal read once through <see cref="VwGroupPortalReader"/>, with a fresh
/// cookie jar and the account as saved, and the answer kept for the page to show. It never touches
/// <see cref="VwGroupCar"/>'s session or clock, so it works, and changes nothing, while the feed is blocked.
/// </summary>
public sealed class VwGroupCheck(VwGroupAccount account, ILogger<VwGroupPortalReader> logger, HttpMessageHandler? transport = null)
{
    private int _running;

    /// <summary>Raised when a check starts and when it ends.</summary>
    public event Action? Changed;

    /// <summary>The last check's answer, or null before the first.</summary>
    public VehiclePortalReading? Last { get; private set; }

    /// <summary>Whether a check is on its way.</summary>
    public bool Running => Volatile.Read(ref _running) == 1;

    /// <summary>Reads the portal once. A second press while one is on its way waits for nothing and returns the last.</summary>
    public async Task<VehiclePortalReading> RunAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1)
        {
            return Last ?? VehiclePortalReading.Failed("Busy", "A check is already on its way.", worthRetrying: true);
        }

        Last = null;
        Changed?.Invoke();

        try
        {
            Last = await new VwGroupPortalReader(account.Options, logger, transport).ReadAsync(cancellationToken).ConfigureAwait(false);
            return Last;
        }
        finally
        {
            Volatile.Write(ref _running, 0);
            Changed?.Invoke();
        }
    }
}
