#if ARMCHRO_TESTHOOKS
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using Armchro.App.Infrastructure;
using Armchro.App.Windows;
using Armchro.Core.Logging;

namespace Armchro.App.Testing;

/// <summary>
/// Automation channel for the end-to-end tests (tests/Armchro.E2E). Compiled only into the test build
/// (-p:ArmchroTestHooks=true) and started only when ARMCHRO_TEST_PIPE names a pipe. Requests and replies
/// are one JSON object per line.
/// </summary>
internal static class TestHooks
{
    private static readonly object Gate = new();
    private static readonly List<JsonObject> Events = new();

    /// <summary>InitializeComponent time of every main window created (0.4.1 profiling: first window versus later ones).</summary>
    internal static readonly List<double> WindowXamlMs = new();

    public static bool? DialogAnswer { get; set; }

    public static void Record(string kind, string text)
    {
        lock (Gate)
        {
            Events.Add(new JsonObject { ["kind"] = kind, ["text"] = text, ["time"] = DateTime.Now.ToString("O") });
        }
    }

    private static bool _started;

    public static void Start()
    {
        var pipeName = Environment.GetEnvironmentVariable("ARMCHRO_TEST_PIPE");
        if (string.IsNullOrWhiteSpace(pipeName) || _started)
        {
            return;
        }

        _started = true;

        Log.Warn("TEST BUILD: automation pipe enabled (" + pipeName + ").");
        _ = Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync();
                    using var reader = new StreamReader(server, new UTF8Encoding(false), leaveOpen: true);
                    await using var writer = new StreamWriter(server, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                    while (server.IsConnected)
                    {
                        var line = await reader.ReadLineAsync();
                        if (line is null)
                        {
                            break;
                        }

                        JsonObject reply;
                        try
                        {
                            var request = JsonNode.Parse(line)!.AsObject();
                            var result = await Application.Current.Dispatcher.InvokeAsync(() => HandleAsync(request)).Task.Unwrap();
                            reply = new JsonObject { ["ok"] = true, ["result"] = result };
                        }
                        catch (Exception ex)
                        {
                            reply = new JsonObject { ["ok"] = false, ["error"] = ex.GetType().Name + ": " + ex.Message };
                        }

                        await writer.WriteLineAsync(reply.ToJsonString());
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("Test pipe error.", ex);
                    await Task.Delay(200);
                }
            }
        });
    }

    private static MainWindow Window(JsonObject request)
    {
        var index = request["window"]?.GetValue<int>() ?? 0;
        return App.Services.Windows[index];
    }

    private static async Task<JsonNode?> HandleAsync(JsonObject request)
    {
        var cmd = request["cmd"]!.GetValue<string>();
        switch (cmd)
        {
            case "ping":
                return "pong";
            case "runtime":
            {
                var info = GC.GetGCMemoryInfo();
                return new JsonObject
                {
                    ["gen0"] = GC.CollectionCount(0),
                    ["gen1"] = GC.CollectionCount(1),
                    ["gen2"] = GC.CollectionCount(2),
                    ["gcPauseMs"] = Math.Round(GC.GetTotalPauseDuration().TotalMilliseconds, 1),
                    ["allocatedMB"] = Math.Round(GC.GetTotalAllocatedBytes() / 1048576.0, 1),
                    ["heapMB"] = Math.Round(info.HeapSizeBytes / 1048576.0, 1),
                    ["committedMB"] = Math.Round(info.TotalCommittedBytes / 1048576.0, 1),
                    ["fragmentedMB"] = Math.Round(info.FragmentedBytes / 1048576.0, 1),
                    ["jitMethods"] = System.Runtime.JitInfo.GetCompiledMethodCount(),
                    ["jitMs"] = Math.Round(System.Runtime.JitInfo.GetCompilationTime().TotalMilliseconds, 1),
                    ["windowXamlMs"] = new JsonArray(WindowXamlMs.Select(ms => (JsonNode)ms).ToArray()),
                };
            }

            case "picker": // the open profile picker, or null
                return ProfilePickerWindow.Current is null ? null : new JsonObject
                {
                    ["profiles"] = new JsonArray(App.Services.Profiles.ActiveProfiles.Select(p => (JsonNode)p.Id).ToArray()),
                    ["showOnStartup"] = App.Services.Settings.ShowProfilePickerOnStartup,
                    ["handle"] = new System.Windows.Interop.WindowInteropHelper(ProfilePickerWindow.Current).Handle.ToInt64(),
                };
            case "picker-show": // from a window's profile menu; modal, so not awaited
            {
                var from = Window(request);
                _ = Application.Current.Dispatcher.BeginInvoke(() =>
                {
                    if (ProfilePickerWindow.Choose(from) is { } chosen)
                    {
                        App.Services.SwitchToProfile(chosen);
                    }
                });
                return null;
            }

            case "picker-open":
                ProfilePickerWindow.Current!.Open(App.Services.Profiles.Get(request["profile"]!.GetValue<string>())!);
                return null;
            case "picker-delete":
                await ProfilePickerWindow.Current!.DeleteAsync(App.Services.Profiles.Get(request["profile"]!.GetValue<string>())!);
                return null;
            case "picker-startup":
                ProfilePickerWindow.Current!.SetShowOnStartup(request["show"]!.GetValue<bool>());
                return null;
            case "picker-menu-escape":
                ProfilePickerWindow.Current!.TestEscapeInCardMenu();
                return null;
            case "picker-close":
                ProfilePickerWindow.Current!.Close();
                return null;
            case "profile-picture":
            {
                var id = request["profile"]!.GetValue<string>();
                App.Services.Profiles.SetPicture(id, request["file"]?.GetValue<string>() is { } file ? ProfileAvatar.Import(file) : null);
                foreach (var window in App.Services.Windows)
                {
                    window.RefreshProfileUi();
                }

                return null;
            }

            case "ui-perf":
                return Infrastructure.UiPerf.Snapshot(request["reset"]?.GetValue<bool>() == true);
            case "state":
                return new JsonArray(App.Services.Windows.Select((w, i) => (JsonNode)w.TestDescribe(i)).ToArray());
            case "events":
            {
                lock (Gate)
                {
                    var list = new JsonArray(Events.Select(e => (JsonNode)e.DeepClone()).ToArray());
                    if (request["clear"]?.GetValue<bool>() == true)
                    {
                        Events.Clear();
                    }

                    return list;
                }
            }

            case "set-overrides":
                if (request["clockOffsetMinutes"] is { } offset)
                {
                    TestOverrides.ClockOffset = TimeSpan.FromMinutes(offset.GetValue<double>());
                }

                if (request.ContainsKey("memoryLoad"))
                {
                    TestOverrides.MemoryLoad = request["memoryLoad"]?.GetValue<int>();
                }

                if (request.ContainsKey("dialogAnswer"))
                {
                    DialogAnswer = request["dialogAnswer"]?.GetValue<bool>();
                }

                return true;
            case "open-window":
            {
                var profile = App.Services.Profiles.Get(request["profile"]!.GetValue<string>()) ?? throw new ArgumentException("unknown profile");
                var urls = request["urls"]?.AsArray().Select(u => u!.GetValue<string>()).ToList() ?? new List<string>();
                App.Services.OpenWindow(App.Services.GetContext(profile), request["private"]?.GetValue<bool>() == true, urls: urls);
                return App.Services.Windows.Count - 1;
            }

            case "close-window":
            {
                var window = Window(request);
                if (request["force"]?.GetValue<bool>() == true)
                {
                    window.ForceClose();
                }
                else
                {
                    window.Close();
                }

                return true;
            }

            case "topmost":
            {
                var window = Window(request);
                window.Topmost = request["value"]?.GetValue<bool>() ?? true;
                window.Activate();
                return true;
            }

            case "shutdown":
                foreach (var w in App.Services.Windows.ToList())
                {
                    w.Close();
                }

                return true;
            default:
                return await Window(request).TestCommandAsync(cmd, request);
        }
    }
}
#endif
