using Armchro.App.Infrastructure;
using Microsoft.Web.WebView2.Core;

namespace Armchro.App.Services;

/// <summary>A pending "Allow this site to use your camera?" question shown above the page.</summary>
public sealed class PermissionPrompt : ObservableObject
{
    private readonly TaskCompletionSource<bool?> _result = new();
    private bool _remember = true;

    public PermissionPrompt(string origin, CoreWebView2PermissionKind kind)
    {
        Origin = origin;
        Kind = kind;
    }

    public string Origin { get; }

    public CoreWebView2PermissionKind Kind { get; }

    public string Host => Uri.TryCreate(Origin, UriKind.Absolute, out var u) ? u.Host : Origin;

    public string Message => $"{Host} wants to {PermissionInfo.Verb(Kind)}";

    public string Glyph => PermissionInfo.Glyph(Kind);

    public bool Remember
    {
        get => _remember;
        set => Set(ref _remember, value);
    }

    public Task<bool?> Result => _result.Task;

    public void Complete(bool? allow) => _result.TrySetResult(allow);
}

public static class PermissionInfo
{
    public static readonly CoreWebView2PermissionKind[] Managed =
    [
        CoreWebView2PermissionKind.Camera,
        CoreWebView2PermissionKind.Microphone,
        CoreWebView2PermissionKind.Geolocation,
        CoreWebView2PermissionKind.Notifications,
        CoreWebView2PermissionKind.ClipboardRead,
        CoreWebView2PermissionKind.OtherSensors,
        CoreWebView2PermissionKind.MultipleAutomaticDownloads,
        CoreWebView2PermissionKind.FileReadWrite,
        CoreWebView2PermissionKind.LocalFonts,
        CoreWebView2PermissionKind.MidiSystemExclusiveMessages,
        CoreWebView2PermissionKind.WindowManagement,
    ];

    /// <summary>Pseudo-permission stored alongside real ones: whether pop-ups are allowed for a site.</summary>
    public const string Popups = "Popups";

    public static bool IsManaged(CoreWebView2PermissionKind kind) => Managed.Contains(kind);

    public static string Name(string kind) => Enum.TryParse<CoreWebView2PermissionKind>(kind, out var k) ? Name(k) : kind == Popups ? "Pop-ups and redirects" : kind;

    public static string Name(CoreWebView2PermissionKind kind) => kind switch
    {
        CoreWebView2PermissionKind.Camera => "Camera",
        CoreWebView2PermissionKind.Microphone => "Microphone",
        CoreWebView2PermissionKind.Geolocation => "Location",
        CoreWebView2PermissionKind.Notifications => "Notifications",
        CoreWebView2PermissionKind.ClipboardRead => "Clipboard",
        CoreWebView2PermissionKind.OtherSensors => "Motion sensors",
        CoreWebView2PermissionKind.MultipleAutomaticDownloads => "Automatic downloads",
        CoreWebView2PermissionKind.FileReadWrite => "File editing",
        CoreWebView2PermissionKind.LocalFonts => "Fonts on this device",
        CoreWebView2PermissionKind.MidiSystemExclusiveMessages => "MIDI devices",
        CoreWebView2PermissionKind.WindowManagement => "Window management",
        _ => kind.ToString(),
    };

    public static string Verb(CoreWebView2PermissionKind kind) => kind switch
    {
        CoreWebView2PermissionKind.Camera => "use your camera",
        CoreWebView2PermissionKind.Microphone => "use your microphone",
        CoreWebView2PermissionKind.Geolocation => "know your location",
        CoreWebView2PermissionKind.Notifications => "show notifications",
        CoreWebView2PermissionKind.ClipboardRead => "see text and images copied to the clipboard",
        CoreWebView2PermissionKind.OtherSensors => "use your device's motion sensors",
        CoreWebView2PermissionKind.MultipleAutomaticDownloads => "download multiple files",
        CoreWebView2PermissionKind.FileReadWrite => "edit files on your device",
        CoreWebView2PermissionKind.LocalFonts => "use the fonts installed on your device",
        CoreWebView2PermissionKind.MidiSystemExclusiveMessages => "control your MIDI devices",
        CoreWebView2PermissionKind.WindowManagement => "manage windows on all your displays",
        _ => "use " + kind,
    };

    public static string Glyph(CoreWebView2PermissionKind kind) => kind switch
    {
        CoreWebView2PermissionKind.Camera => Glyphs.Camera,
        CoreWebView2PermissionKind.Microphone => Glyphs.Microphone,
        CoreWebView2PermissionKind.Geolocation => Glyphs.Location,
        CoreWebView2PermissionKind.Notifications => Glyphs.Bell,
        CoreWebView2PermissionKind.ClipboardRead => Glyphs.Paste,
        CoreWebView2PermissionKind.MultipleAutomaticDownloads => Glyphs.Download,
        _ => Glyphs.Permissions,
    };
}
