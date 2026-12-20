using Armchro.Core.Privacy;

namespace Armchro.Core.Settings;

/// <summary>Application-wide settings (shared by all profiles). Stored as app.json.</summary>
public sealed class AppSettings
{
    public int Version { get; set; } = 1;

    public string? LastProfileId { get; set; }

    public bool ShowProfilePickerOnStartup { get; set; }

    /// <summary>GPU acceleration for web pages. Applied when the browser engine starts (restart needed).</summary>
    public bool HardwareAcceleration { get; set; } = true;

    /// <summary>
    /// Draw Armchro's own interface (tabs, toolbar, panels) with the GPU. Off by default: measured on the
    /// development PC, GPU interface rendering added ~0.8 s to startup and ~55 MB of memory; web pages are
    /// GPU-accelerated either way.
    /// </summary>
    public bool GpuInterfaceRendering { get; set; }

    public bool StartWithWindows { get; set; }

    /// <summary>Look for new signed Armchro builds, download them in the background and install them when Armchro closes (Windows).</summary>
    public bool AutomaticUpdates { get; set; } = true;

    public int FilterListUpdateIntervalHours { get; set; } = 96;

    public List<FilterListSubscription> FilterLists { get; set; } = new();

    /// <summary>
    /// Ids of deleted profiles whose engine data folder (cookies, storage, cache) still has to be removed. The
    /// engine is asked to delete it when its process exits, but measured on WebView2 150 that sometimes leaves
    /// the folder (or locked parts of it) behind, so Armchro removes it itself at the next start.
    /// </summary>
    public List<string> PendingEngineProfileDeletions { get; set; } = new();

    public AppSettings Normalize()
    {
        FilterLists ??= new();
        PendingEngineProfileDeletions ??= new();
        FilterListUpdateIntervalHours = Math.Clamp(FilterListUpdateIntervalHours, 6, 24 * 30);

        // Add any default list that is missing (new versions may ship new defaults); keep user choices.
        foreach (var def in FilterListSubscription.Defaults())
        {
            var existing = FilterLists.FirstOrDefault(l => l.Id == def.Id);
            if (existing is null)
            {
                FilterLists.Add(def);
            }
            else if (def.IsBuiltIn)
            {
                existing.IsBuiltIn = true;
                existing.Url = null;
                existing.Name = def.Name;
            }
        }

        return this;
    }
}
