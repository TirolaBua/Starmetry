using Microsoft.AspNetCore.Components;
using ScTelemetrie.Core.Settings;
using ScTelemetrie.Web.Services;

namespace ScTelemetrie.Web.Components.Shared;

/// <summary>
/// Base for pages with live values: checks at the configured rate (default 8/s)
/// whether anything changed in the hub, and only then re-renders. So the browser
/// never gets more updates than configured, no matter how fast the game sends.
/// </summary>
public abstract class LiveComponent : ComponentBase, IDisposable
{
    [Inject] protected TelemetryHub Hub { get; set; } = default!;
    [Inject] protected SettingsStore SettingsStore { get; set; } = default!;
    [CascadingParameter(Name = "IsLocal")] protected bool IsLocal { get; set; }

    private readonly CancellationTokenSource _cts = new();
    private long _seen = -1;

    protected override void OnInitialized()
    {
        var hz = Math.Clamp(SettingsStore.Current.UiUpdatesPerSecond, 1, 30);
        _ = LoopAsync(TimeSpan.FromMilliseconds(1000.0 / hz), _cts.Token);
    }

    private async Task LoopAsync(TimeSpan interval, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                var v = Hub.Version;
                if (v == _seen) continue;
                _seen = v;
                await InvokeAsync(StateHasChanged);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    public virtual void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }
}
