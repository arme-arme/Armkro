using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Armchro.App.Browser;
using Armchro.App.Infrastructure;
using Armchro.App.Services;
using Armchro.Core.Logging;
using Armchro.Core.Platform;
using Microsoft.Web.WebView2.Core;

namespace Armchro.App.Windows;

/// <summary>
/// Live memory and CPU of the browser engine's processes and of each tab (where the engine reports which
/// process renders a tab), with sleep / unload / restore controls. Values are measured, not estimated.
/// </summary>
public sealed class PerformanceWindow : Window
{
    private readonly MainWindow _owner;
    private readonly ProfileContext _context;
    private readonly CpuSampler _sampler = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly WrapPanel _summary = new();
    private readonly StackPanel _tabsPanel = new();
    private readonly StackPanel _processPanel = new();
    private bool _busy;

    public PerformanceWindow(MainWindow owner)
    {
        _owner = owner;
        _context = owner.Context;
        Title = "Performance manager - Armchro";
        Width = 980;
        Height = 720;
        MinWidth = 640;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Style = Ui.Style("ThemedWindow");

        var root = new StackPanel { Margin = new Thickness(24) };
        var header = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Ui.Button("Sleep all background tabs", () => _ = SleepAllAsync()));
        buttons.Children.Add(Ui.Button("Performance settings", () => owner.OpenSettings("performance")));
        DockPanel.SetDock(buttons, Dock.Right);
        header.Children.Add(buttons);
        header.Children.Add(Ui.Heading("Performance manager"));
        root.Children.Add(header);
        root.Children.Add(_summary);
        root.Children.Add(Ui.SubHeading("Tabs in this profile"));
        root.Children.Add(Ui.Card(_tabsPanel, new Thickness(0, 0, 0, 12)));
        root.Children.Add(Ui.SubHeading("Browser engine processes"));
        root.Children.Add(Ui.Card(_processPanel, new Thickness(0)));
        var note = Ui.Muted("Memory is the private working set reported by Windows. Tabs from the same site can share one renderer process; the shared total is then shown on each of them. Sleeping tabs keep their page but stop running; unloaded tabs release everything and reload when opened.");
        note.Margin = new Thickness(0, 12, 0, 0);
        root.Children.Add(note);
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        _timer.Tick += async (_, _) => await RefreshAsync();
        Loaded += async (_, _) =>
        {
            await RefreshAsync();
            _timer.Start();
        };
        Closed += (_, _) => _timer.Stop();
    }

    private IEnumerable<(MainWindow Window, BrowserTab Tab)> AllTabs()
        => _context.Windows.Where(w => !w.IsClosing).SelectMany(w => w.Tabs.Select(t => (w, t)));

    private async Task RefreshAsync()
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        try
        {
            var environment = _context.EnvironmentOrNull;
            var processes = new List<(CoreWebView2ProcessInfo Info, IReadOnlyList<CoreWebView2FrameInfo> Frames)>();
            if (environment != null)
            {
                try
                {
                    var infos = await environment.GetProcessExtendedInfosAsync();
                    processes.AddRange(infos.Select(i => (i.ProcessInfo, (IReadOnlyList<CoreWebView2FrameInfo>)i.AssociatedFrameInfos.ToList())));
                }
                catch (Exception ex)
                {
                    Log.Debug("Process info unavailable: " + ex.Message);
                    processes.AddRange(environment.GetProcessInfos().Select(p => (p, (IReadOnlyList<CoreWebView2FrameInfo>)Array.Empty<CoreWebView2FrameInfo>())));
                }
            }

            var samples = processes.ToDictionary(p => p.Info.ProcessId, p => _sampler.Sample(p.Info.ProcessId));
            _sampler.Retain(samples.Keys);
            var totalMemory = samples.Values.Sum(s => s.PrivateBytes);
            var totalCpu = samples.Values.Sum(s => s.CpuPercent);

            // Map main frames to renderer processes (by frame id, falling back to the page address).
            var processByFrame = new Dictionary<uint, int>();
            var processBySource = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var (info, frames) in processes)
            {
                foreach (var frame in frames)
                {
                    if (frame.FrameKind == CoreWebView2FrameKind.MainFrame || frame.ParentFrameInfo is null)
                    {
                        processByFrame.TryAdd(frame.FrameId, info.ProcessId);
                        if (!string.IsNullOrEmpty(frame.Source))
                        {
                            processBySource.TryAdd(frame.Source, info.ProcessId);
                        }
                    }
                }
            }

            int? ProcessOf(BrowserTab tab)
            {
                if (tab.WebView is null)
                {
                    return null;
                }

                if (tab.FrameId is uint id && processByFrame.TryGetValue(id, out var byId))
                {
                    return byId;
                }

                return processBySource.TryGetValue(tab.Url, out var bySource) ? bySource : null;
            }

            var tabs = AllTabs().ToList();
            var sharing = tabs.Select(t => ProcessOf(t.Tab)).OfType<int>()
                .GroupBy(pid => pid).ToDictionary(g => g.Key, g => g.Count());

            _summary.Children.Clear();
            var self = _sampler.Sample(Environment.ProcessId);
            _summary.Children.Add(Ui.Stat(CpuSampler.FormatBytes(self.PrivateBytes),
                $"Armchro interface (managed heap {CpuSampler.FormatBytes(GC.GetGCMemoryInfo().HeapSizeBytes)})"));
            _summary.Children.Add(Ui.Stat(CpuSampler.FormatBytes(totalMemory), "engine memory (all profiles)"));
            _summary.Children.Add(Ui.Stat($"{totalCpu:0.0}%", "engine CPU"));
            _summary.Children.Add(Ui.Stat(tabs.Count(t => t.Tab.Lifecycle == TabLifecycle.Live).ToString(), "active tabs"));
            _summary.Children.Add(Ui.Stat(tabs.Count(t => t.Tab.IsDormant || t.Tab.Lifecycle == TabLifecycle.NotLoaded).ToString(), "sleeping / unloaded tabs"));

            _tabsPanel.Children.Clear();
            foreach (var (window, tab) in tabs)
            {
                string usage;
                if (tab.WebView is null)
                {
                    usage = tab.Lifecycle == TabLifecycle.Crashed ? "crashed" : "not using memory";
                }
                else if (ProcessOf(tab) is int pid && samples.TryGetValue(pid, out var s))
                {
                    var shared = sharing.TryGetValue(pid, out var n) && n > 1 ? $" (shared by {n} tabs)" : string.Empty;
                    usage = $"{CpuSampler.FormatBytes(s.PrivateBytes)} · CPU {s.CpuPercent:0.0}%{shared}";
                }
                else
                {
                    usage = "measuring…";
                }

                var state = tab.IsActive ? "Active" : tab.Lifecycle switch
                {
                    TabLifecycle.Sleeping => "Sleeping",
                    TabLifecycle.Unloaded or TabLifecycle.NotLoaded => "Unloaded",
                    TabLifecycle.Crashed => "Crashed",
                    _ => tab.IsPlayingAudio ? "Playing audio" : "Background",
                };
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var actions = new StackPanel { Orientation = Orientation.Horizontal };
                var w = window;
                var t = tab;
                if (!tab.IsActive && tab.Lifecycle == TabLifecycle.Live)
                {
                    actions.Children.Add(Ui.Button("Sleep", () => _ = SleepAndRefresh(w, t), margin: new Thickness(4, 0, 0, 0)));
                }

                if (!tab.IsActive && tab.WebView != null)
                {
                    actions.Children.Add(Ui.Button("Unload", async () =>
                    {
                        await w.RequestUnloadTabAsync(t); // asks first if the page holds typed text
                        _ = RefreshAsync();
                    }, margin: new Thickness(4, 0, 0, 0)));
                }

                actions.Children.Add(Ui.Button("Show", () =>
                {
                    w.ActivateTab(t);
                    w.Activate();
                }, margin: new Thickness(4, 0, 0, 0)));
                DockPanel.SetDock(actions, Dock.Right);
                row.Children.Add(actions);
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = tab.Title, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = tab.IsActive ? FontWeights.SemiBold : FontWeights.Normal });
                text.Children.Add(Ui.Muted($"{state} · {usage}" + (window != _owner ? " · other window" : string.Empty) + (window.IsPrivate ? " · private" : string.Empty)));
                row.Children.Add(text);
                _tabsPanel.Children.Add(row);
            }

            _processPanel.Children.Clear();
            if (processes.Count == 0)
            {
                _processPanel.Children.Add(Ui.Muted("The browser engine for this profile is not running."));
            }

            foreach (var (info, frames) in processes.OrderBy(p => p.Info.Kind))
            {
                var sample = samples[info.ProcessId];
                var detail = frames.Count > 0
                    ? string.Join(", ", frames.Select(f => Core.Navigation.DomainUtils.GetHost(f.Source) ?? f.Source).Where(s => !string.IsNullOrEmpty(s)).Distinct().Take(4))
                    : string.Empty;
                _processPanel.Children.Add(Ui.Bar($"{info.Kind} ({info.ProcessId})", sample.PrivateBytes, Math.Max(1, samples.Values.Max(x => x.PrivateBytes)),
                    CpuSampler.FormatBytes(sample.PrivateBytes), (System.Windows.Media.Brush)FindResource("AccentBrush"), 160));
                if (detail.Length > 0)
                {
                    var muted = Ui.Muted("   " + detail + $" · CPU {sample.CpuPercent:0.0}%");
                    muted.Margin = new Thickness(160, 0, 0, 4);
                    _processPanel.Children.Add(muted);
                }
            }
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task SleepAndRefresh(MainWindow window, BrowserTab tab)
    {
        if (!await window.SleepTabAsync(tab))
        {
            Dialogs.Info(this, "Tab can't sleep right now", "The page is busy (for example playing media or using the camera). Try unloading it instead.");
        }

        await RefreshAsync();
    }

    private async Task SleepAllAsync()
    {
        foreach (var (window, tab) in AllTabs().ToList())
        {
            if (!tab.IsActive && !tab.IsPlayingAudio && tab.Lifecycle == TabLifecycle.Live)
            {
                await window.SleepTabAsync(tab);
            }
        }

        await RefreshAsync();
    }
}
