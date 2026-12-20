using System.Diagnostics;
using System.IO.Pipes;
using System.Management;
using System.Text;
using System.Text.Json.Nodes;
using Armkro.Core.Privacy;
using Armkro.Core.Profiles;
using Armkro.Core.Sessions;
using Armkro.Core.Settings;

namespace Armkro.E2E.Infrastructure;

/// <summary>
/// One Armkro process with its own temporary data folder (ARMKRO_DATA_DIR), driven through the test
/// build's automation pipe. Two profiles exist: <see cref="ProfileA"/> and <see cref="ProfileB"/>.
/// </summary>
public sealed class ArmkroInstance : IAsyncDisposable
{
    public const string ProfileA = "e2eprofilea";
    public const string ProfileB = "e2eprofileb";

    private readonly string _pipeName = "Armkro.E2E." + Guid.NewGuid().ToString("N");
    private NamedPipeClientStream? _pipe;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private ArmkroInstance(string dataDir) => DataDir = dataDir;

    public string DataDir { get; }

    public string DownloadsDir => Path.Combine(DataDir, "..", Path.GetFileName(DataDir) + "-downloads");

    public Process? Process { get; private set; }

    /// <summary>The Armkro.exe to start (the update tests use their own copy).</summary>
    public string Program { get; set; } = ExecutablePath;

    public Dictionary<string, string> Environment { get; } = new();

    public static string ExecutablePath =>
        System.Environment.GetEnvironmentVariable("ARMKRO_E2E_EXE")
        ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".e2e-app", "Armkro.exe"));

    /// <summary>Creates a data folder with two profiles and only local filter lists (no internet downloads).</summary>
    public static ArmkroInstance Create(Action<Seed>? configure = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "armkro-e2e", DateTime.Now.ToString("HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        var instance = new ArmkroInstance(dir);
        var seed = new Seed(dir);
        Directory.CreateDirectory(instance.DownloadsDir);
        foreach (var profile in new[] { ProfileA, ProfileB })
        {
            seed.ProfileSettings[profile] = new BrowserSettings().Normalize();
            seed.ProfileSettings[profile].Downloads.Folder = Path.GetFullPath(instance.DownloadsDir);
            seed.ProfileSettings[profile].Downloads.AskWhereToSave = false;
            seed.ProfileSettings[profile].Security.ScanDownloadsWithDefender = false;
            seed.ProfileSettings[profile].General.StartupBehavior = StartupBehavior.RestoreSession;
        }

        // Remote lists are disabled so tests never download from the internet unless they add a list.
        foreach (var list in seed.App.FilterLists.Where(l => !l.IsBuiltIn))
        {
            list.Enabled = false;
        }

        configure?.Invoke(seed);
        seed.Write();
        return instance;
    }

    /// <summary>
    /// Wakes the screen (if Windows turned it off because nobody is at the PC) and restarts its idle timer. With the
    /// screen off the engine treats its own pop-ups as hidden and never draws them, so checks that read the screen fail.
    /// </summary>
    private static void WakeDisplay() => NativeCapture.SetThreadExecutionState(NativeCapture.SystemRequired | NativeCapture.DisplayRequired);

    public void Start(params string[] args)
    {
        WakeDisplay();
        var psi = new ProcessStartInfo(Program) { UseShellExecute = false };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        psi.Environment["ARMKRO_DATA_DIR"] = DataDir;
        psi.Environment["ARMCHRO_DATA_DIR"] = DataDir; // builds from before the rename (0.5.2 and older)
        psi.Environment["ARMKRO_TEST_PIPE"] = _pipeName;
        psi.Environment["ARMCHRO_TEST_PIPE"] = _pipeName; // builds from before the rename (0.5.2 and older)
        foreach (var (k, v) in Environment)
        {
            psi.Environment[k] = v;
        }

        Process = System.Diagnostics.Process.Start(psi) ?? throw new InvalidOperationException("Armkro did not start.");
    }

    public async Task ConnectAsync(TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(40));
        while (true)
        {
            try
            {
                var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.ConnectAsync(1000);
                _pipe = pipe;
                _reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);
                _writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                await CallAsync("ping");
                return;
            }
            catch when (DateTime.UtcNow < deadline && Process is { HasExited: false })
            {
                await Task.Delay(300);
            }
        }
    }

    /// <summary>Armkro restarted itself (an update): waits for the old process to end and connects to the new one.</summary>
    public async Task ReconnectAfterRestartAsync()
    {
        var old = Process!;
        if (!old.WaitForExit(30000)) // no Assert here: tests/Armkro.Perf compiles this file too
        {
            throw new TimeoutException("Armkro did not close for the restart.");
        }

        DisconnectPipe();
        await WaitAsync(async () =>
        {
            var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(500);
            _pipe = pipe;
            _reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);
            _writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            return (await StateAsync()).AsArray().Count > 0;
        }, "Armkro is back after the restart", TimeSpan.FromSeconds(90));
        Process = System.Diagnostics.Process.GetProcessById((await CallAsync("update-state", new { window = 0 }))!["pid"]!.GetValue<int>());
    }

    public async Task StartAndConnectAsync(params string[] args)
    {
        Start(args);
        await ConnectAsync();
        await WaitAsync(async () => (await StateAsync()).AsArray().Count > 0, "a window opens");
    }

    public async Task<JsonNode?> CallAsync(string cmd, object? args = null)
    {
        var request = args is null ? new JsonObject() : JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(args))!.AsObject();
        request["cmd"] = cmd;
        await _gate.WaitAsync();
        try
        {
            await _writer!.WriteLineAsync(request.ToJsonString());
            var line = await _reader!.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60)) ?? throw new IOException("Armkro closed the test pipe.");
            var reply = JsonNode.Parse(line)!.AsObject();
            if (reply["ok"]!.GetValue<bool>() != true)
            {
                throw new InvalidOperationException($"{cmd} failed: {reply["error"]}");
            }

            return reply["result"];
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<JsonNode> StateAsync() => (await CallAsync("state"))!;

    public async Task<JsonObject> TabAsync(int window, int tab) => (await StateAsync())[window]!["tabs"]![tab]!.AsObject();

    public async Task<JsonNode?> EvalAsync(int window, int tab, string script, bool userGesture = false)
        => await CallAsync("eval", new { window, tab, script, userGesture });

    /// <summary>Waits until the tab has a live page whose address starts with <paramref name="urlPrefix"/> and is not loading.</summary>
    public Task WaitForPageAsync(int window, int tab, string urlPrefix, TimeSpan? timeout = null) => WaitAsync(async () =>
    {
        var state = await StateAsync();
        if (state.AsArray().Count <= window || state[window]!["tabs"]!.AsArray().Count <= tab)
        {
            return false;
        }

        var t = state[window]!["tabs"]![tab]!;
        return t["hasWebView"]!.GetValue<bool>() && !t["loading"]!.GetValue<bool>()
               && t["url"]!.GetValue<string>().StartsWith(urlPrefix, StringComparison.OrdinalIgnoreCase);
    }, $"tab {window}/{tab} shows {urlPrefix}", timeout);

    public static async Task WaitAsync(Func<Task<bool>> condition, string what, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
        Exception? last = null;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                if (await condition())
                {
                    return;
                }
            }
            catch (Exception ex)
            {
                last = ex;
            }

            await Task.Delay(200);
        }

        throw new TimeoutException($"Timed out waiting until {what}." + (last is null ? string.Empty : " Last error: " + last.Message));
    }

    public async Task<JsonArray> EventsAsync(bool clear = false) => (await CallAsync("events", new { clear }))!.AsArray();

    /// <summary>Everything useful for understanding a failed wait: windows, tabs, downloads, prompts, events, log tail.</summary>
    public async Task<string> DiagnoseAsync()
    {
        var sb = new StringBuilder();
        try
        {
            var state = await StateAsync();
            sb.AppendLine("state: " + state.ToJsonString());
            for (var w = 0; w < state.AsArray().Count; w++)
            {
                sb.AppendLine($"downloads[{w}]: " + (await CallAsync("downloads", new { window = w }))!.ToJsonString());
                for (var t = 0; t < state[w]!["tabs"]!.AsArray().Count; t++)
                {
                    if (await CallAsync("pending-permission", new { window = w, tab = t }) is { } pending)
                    {
                        sb.AppendLine($"pending permission in {w}/{t}: {pending}");
                    }
                }
            }

            sb.AppendLine("events: " + (await EventsAsync()).ToJsonString());
        }
        catch (Exception ex)
        {
            sb.AppendLine("diagnostics failed: " + ex.Message);
        }

        var log = ReadLog();
        sb.AppendLine(log.Length > 6000 ? log[^6000..] : log);
        return sb.ToString();
    }

    public string ProfileDir(string profile) => Path.Combine(DataDir, "Profiles", profile);

    public string ReadLog() => string.Join("\n", Directory.Exists(Path.Combine(DataDir, "Logs"))
        ? Directory.GetFiles(Path.Combine(DataDir, "Logs"), "*.log").Select(f =>
        {
            using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return new StreamReader(s).ReadToEnd();
        })
        : []);

    /// <summary>Saves a picture of Armkro's main window (diagnostics; works while other windows cover it).</summary>
    public void Screenshot(string path, bool fromScreen = false, long window = 0)
    {
        Process!.Refresh();
        var handle = window != 0 ? (IntPtr)window : Process.MainWindowHandle;
        NativeCapture.GetWindowRect(handle, out var r);
        using var bitmap = new System.Drawing.Bitmap(Math.Max(1, r.R - r.L), Math.Max(1, r.B - r.T));
        using (var g = System.Drawing.Graphics.FromImage(bitmap))
        {
            if (fromScreen)
            {
                // Includes the engine's own pop-ups (separate windows), but only what is visible on screen.
                g.CopyFromScreen(r.L, r.T, 0, 0, bitmap.Size);
            }
            else
            {
                var hdc = g.GetHdc();
                NativeCapture.PrintWindow(handle, hdc, 2);
                g.ReleaseHdc(hdc);
            }
        }

        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    /// <summary>
    /// For checks that read the screen: puts Armkro's window in front. Windows can refuse that while the user's own
    /// program is in the foreground; then the window moves to a screen where nothing covers it.
    /// </summary>
    public async Task ShowInFrontAsync()
    {
        await CallAsync("topmost", new { window = 0, value = true });
        await Task.Delay(300);
        if (IsInFront())
        {
            return;
        }

        foreach (var screen in System.Windows.Forms.Screen.AllScreens)
        {
            NativeCapture.SetWindowPos(Process!.MainWindowHandle, 0, screen.WorkingArea.X + 20, screen.WorkingArea.Y + 20, 0, 0, NativeCapture.MoveOnly);
            await Task.Delay(500);
            if (IsInFront())
            {
                return;
            }
        }

        throw new InvalidOperationException("Another window covers Armkro on every screen, so what it draws cannot be checked.");
    }

    private bool IsInFront()
    {
        Process!.Refresh();
        NativeCapture.GetWindowRect(Process.MainWindowHandle, out var r);
        var upperRight = new NativeCapture.Point { X = r.L + (r.R - r.L) * 4 / 5, Y = r.T + (r.B - r.T) * 3 / 10 };
        NativeCapture.GetWindowThreadProcessId(NativeCapture.GetAncestor(NativeCapture.WindowFromPoint(upperRight), NativeCapture.Root), out var pid);
        return pid == Process.Id;
    }

    /// <summary>
    /// Bright pixels (text and light surfaces) on screen inside a part of Armkro's window, given as fractions of
    /// its size. Used to check that something the engine claims to show (its download panel) is really drawn.
    /// </summary>
    public int BrightPixelsOnScreen(double left, double top, double right, double bottom)
    {
        Process!.Refresh();
        NativeCapture.GetWindowRect(Process.MainWindowHandle, out var r);
        var x = r.L + (int)((r.R - r.L) * left);
        var y = r.T + (int)((r.B - r.T) * top);
        var w = Math.Max(1, (int)((r.R - r.L) * (right - left)));
        var h = Math.Max(1, (int)((r.B - r.T) * (bottom - top)));
        using var bitmap = new System.Drawing.Bitmap(w, h);
        using (var g = System.Drawing.Graphics.FromImage(bitmap))
        {
            g.CopyFromScreen(x, y, 0, 0, bitmap.Size);
        }

        var count = 0;
        for (var i = 0; i < w; i += 2)
        {
            for (var j = 0; j < h; j += 2)
            {
                var c = bitmap.GetPixel(i, j);
                if (c.R + c.G + c.B > 600)
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static class NativeCapture
    {
        public const uint SystemRequired = 1, DisplayRequired = 2, Root = 2, MoveOnly = 0x15; // no size, no z-order, no activate

        public struct Point
        {
            public int X, Y;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern IntPtr WindowFromPoint(Point p);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern IntPtr GetAncestor(IntPtr h, uint flags);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        public static extern uint SetThreadExecutionState(uint flags);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        public struct Rect
        {
            public int L, T, R, B;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr h, out Rect r);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    }

    /// <summary>Engine (msedgewebview2) processes started for this data folder.</summary>
    public List<(int Pid, string CommandLine)> EngineProcesses()
    {
        var result = new List<(int, string)>();
        using var searcher = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'msedgewebview2.exe'");
        foreach (ManagementObject p in searcher.Get())
        {
            var cmd = p["CommandLine"] as string ?? string.Empty;
            if (cmd.Contains(DataDir, StringComparison.OrdinalIgnoreCase))
            {
                result.Add((Convert.ToInt32(p["ProcessId"]), cmd));
            }
        }

        return result;
    }

    /// <summary>Closes all windows the normal way and waits for the process (and its engine) to exit.</summary>
    public async Task ShutdownAsync(TimeSpan? timeout = null)
    {
        if (Process is null || Process.HasExited)
        {
            return;
        }

        try
        {
            await CallAsync("set-overrides", new { dialogAnswer = true });
            await CallAsync("shutdown");
        }
        catch (IOException)
        {
        }

        DisconnectPipe();
        if (!Process.WaitForExit((int)(timeout ?? TimeSpan.FromSeconds(30)).TotalMilliseconds))
        {
            throw new TimeoutException("Armkro did not exit after its windows were closed.");
        }

        await WaitAsync(() => Task.FromResult(EngineProcesses().Count == 0), "the engine processes exit", TimeSpan.FromSeconds(20));
    }

    public void Kill()
    {
        DisconnectPipe();
        try
        {
            Process?.Kill();
            Process?.WaitForExit(10000);
        }
        catch
        {
        }
    }

    private void DisconnectPipe()
    {
        foreach (var disposable in new IDisposable?[] { _reader, _writer, _pipe })
        {
            try
            {
                disposable?.Dispose();
            }
            catch (IOException)
            {
                // the other end is gone (a broken pipe must not hide the test's own failure)
            }
        }

        _reader = null;
        _writer = null;
        _pipe = null;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (Process is { HasExited: false })
            {
                await ShutdownAsync(TimeSpan.FromSeconds(15));
            }
        }
        catch
        {
            Kill();
        }

        foreach (var (pid, _) in EngineProcesses())
        {
            try
            {
                System.Diagnostics.Process.GetProcessById(pid).Kill();
            }
            catch
            {
            }
        }

        if (System.Environment.GetEnvironmentVariable("ARMKRO_E2E_KEEP") != "1")
        {
            for (var i = 0; i < 10; i++)
            {
                try
                {
                    Directory.Delete(DataDir, true);
                    Directory.Delete(DownloadsDir, true);
                    break;
                }
                catch
                {
                    await Task.Delay(500);
                }
            }
        }
    }

    /// <summary>Files written into the data folder before Armkro starts.</summary>
    public sealed class Seed
    {
        private readonly string _dir;

        public Seed(string dir)
        {
            _dir = dir;
            App = new AppSettings().Normalize();
            App.LastProfileId = ProfileA;
        }

        public AppSettings App { get; }

        public Dictionary<string, BrowserSettings> ProfileSettings { get; } = new();

        public Dictionary<string, SessionState> Sessions { get; } = new();

        public Dictionary<string, string> FilterListFiles { get; } = new();

        /// <summary>Profiles besides <see cref="ProfileA"/> and <see cref="ProfileB"/> (id, name).</summary>
        public List<(string Id, string Name)> ExtraProfiles { get; } = new();

        /// <summary>Adds a downloadable list (cached copy <paramref name="cachedText"/>, if given, counts as up to date).</summary>
        public FilterListSubscription AddList(string id, string url, FilterCategory category, string? cachedText)
        {
            var list = new FilterListSubscription { Id = id, Name = id, Url = url, Category = category, Enabled = true, IsUserAdded = true };
            if (cachedText != null)
            {
                FilterListFiles[id] = cachedText;
                list.LastUpdated = DateTimeOffset.Now;
            }

            App.FilterLists.Add(list);
            return list;
        }

        internal void Write()
        {
            var store = new ProfileStore
            {
                Profiles =
                [
                    new ProfileInfo { Id = ProfileA, Name = "Work", Color = "#7AA2F7" },
                    new ProfileInfo { Id = ProfileB, Name = "School", Color = "#9ECE6A" },
                    .. ExtraProfiles.Select(p => new ProfileInfo { Id = p.Id, Name = p.Name, Color = "#E0AF68" }),
                ],
            };
            JsonStore.Save(Path.Combine(_dir, "profiles.json"), store);
            JsonStore.Save(Path.Combine(_dir, "app.json"), App);
            foreach (var (id, settings) in ProfileSettings)
            {
                var profileDir = Directory.CreateDirectory(Path.Combine(_dir, "Profiles", id)).FullName;
                JsonStore.Save(Path.Combine(profileDir, "settings.json"), settings);
                if (Sessions.TryGetValue(id, out var session))
                {
                    JsonStore.Save(Path.Combine(profileDir, "session.json"), session);
                }
            }

            var lists = Directory.CreateDirectory(Path.Combine(_dir, "FilterLists")).FullName;
            foreach (var (id, text) in FilterListFiles)
            {
                File.WriteAllText(Path.Combine(lists, id + ".txt"), text);
            }
        }
    }
}
