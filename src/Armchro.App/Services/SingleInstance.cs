using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Armchro.Core.Logging;

namespace Armchro.App.Services;

/// <summary>
/// Keeps one Armchro process per Windows user. A second launch forwards its command line
/// (URLs, --private, --profile) to the running instance over a user-only named pipe.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();

    public SingleInstance()
    {
        // One instance per Windows user *and data folder*: a portable copy (ARMCHRO_DATA_DIR) must not hand its
        // command line to an instance that uses different profiles, and vice versa.
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        var root = Path.GetFullPath(Armchro.Core.AppPaths.Root).TrimEnd('\\').ToUpperInvariant();
        var id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(sid + "|" + root)))[..16];
        _pipeName = "Armchro.Pipe." + id;
        _mutex = new Mutex(true, @"Local\Armchro.Instance." + id, out var created);
        IsFirstInstance = created;
    }

    public bool IsFirstInstance { get; }

    public bool SendToFirstInstance(string[] args)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(3000);
            var payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(args) + "\n");
            client.Write(payload, 0, payload.Length);
            client.Flush();
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Could not reach the running Armchro instance.", ex);
            return false;
        }
    }

    public void StartListening(Action<string[]> onArguments)
    {
        if (!IsFirstInstance)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(_pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    var line = await reader.ReadLineAsync(_cts.Token).ConfigureAwait(false);
                    if (line is { Length: < 65536 })
                    {
                        var args = JsonSerializer.Deserialize<string[]>(line) ?? Array.Empty<string>();
                        onArguments(args);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Log.Warn("Instance pipe error.", ex);
                    await Task.Delay(500).ConfigureAwait(false);
                }
            }
        });
    }

    public void Dispose()
    {
        _cts.Cancel();
        try
        {
            if (IsFirstInstance)
            {
                _mutex.ReleaseMutex();
            }
        }
        catch
        {
            // ignore
        }

        _mutex.Dispose();
    }
}

/// <summary>Command-line options: [urls...] [--private] [--profile=&lt;id&gt;] [--new-window] [--startup].</summary>
public sealed record StartupArguments(IReadOnlyList<string> Urls, bool Private, string? ProfileId, bool NewWindow, bool FromStartup)
{
    /// <summary>Started again after an update: open the windows and tabs that were open, whatever the startup setting says.</summary>
    public bool RestoreSession { get; init; }

    public static StartupArguments Parse(IEnumerable<string> args)
    {
        var urls = new List<string>();
        var isPrivate = false;
        var newWindow = false;
        var startup = false;
        var restore = false;
        string? profile = null;
        foreach (var raw in args)
        {
            var arg = raw.Trim();
            if (arg.Length == 0)
            {
                continue;
            }

            if (arg.Equals("--private", StringComparison.OrdinalIgnoreCase) || arg.Equals("--inprivate", StringComparison.OrdinalIgnoreCase))
            {
                isPrivate = true;
            }
            else if (arg.Equals("--new-window", StringComparison.OrdinalIgnoreCase))
            {
                newWindow = true;
            }
            else if (arg.Equals("--startup", StringComparison.OrdinalIgnoreCase))
            {
                startup = true;
            }
            else if (arg.Equals(Armchro.Core.Updates.UpdateInstaller.RestoreSessionArgument, StringComparison.OrdinalIgnoreCase))
            {
                restore = true;
            }
            else if (arg.StartsWith("--profile=", StringComparison.OrdinalIgnoreCase))
            {
                profile = arg["--profile=".Length..];
            }
            else if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                urls.Add(arg);
            }
        }

        return new StartupArguments(urls, isPrivate, profile, newWindow, startup) { RestoreSession = restore };
    }
}
