using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace DropShift.Core.Shell;

/// <summary>
/// Explorer starts ONE PROCESS PER SELECTED FILE for a registry verb. This lets those short-lived processes
/// agree on a single batch WITHOUT any resident service:
///   - the first process creates a named pipe server (max 1 instance) and becomes the "leader";
///   - the others fail to create it, push their file paths into the leader's pipe and exit;
///   - the leader waits until no sibling has connected for <c>quietMs</c>, then returns the merged list.
/// Everything lives only for the few hundred milliseconds of the click.
/// </summary>
public static class BatchCollector
{
    /// <returns>true = this process is the leader and must process <paramref name="files"/> (now the merged list);
    /// false = the files were handed to another process, so just exit.</returns>
    public static async Task<bool> JoinOrLeadAsync(string batchKey, List<string> files, int quietMs, int maxTotalMs = 6000, int initialQuietMs = 200)
    {
        var pipeName = "DropShift.Batch." + Hash(Environment.UserName + "|" + batchKey);
        var clock = Stopwatch.StartNew();

        while (clock.ElapsedMilliseconds < 5000)
        {
            var server = TryCreateServer(pipeName);
            if (server is not null)
            {
                using (server) await CollectAsync(server, files, quietMs, maxTotalMs, initialQuietMs);
                return true;
            }
            if (await TryForwardAsync(pipeName, files)) return false;
            await Task.Delay(50);
        }
        return true; // could not coordinate: just process our own files
    }

    private static NamedPipeServerStream? TryCreateServer(string name)
    {
        try
        {
            return new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static async Task CollectAsync(NamedPipeServerStream server, List<string> files, int quietMs, int maxTotalMs, int initialQuietMs)
    {
        var total = Stopwatch.StartNew();
        var gotSibling = false;
        while (total.ElapsedMilliseconds < maxTotalMs)
        {
            // Wait briefly for the first sibling (snappy single-file clicks); once a batch starts, use the full quietMs.
            var waitMs = gotSibling ? quietMs : Math.Min(initialQuietMs, quietMs);
            using var cts = new CancellationTokenSource(waitMs);
            try { await server.WaitForConnectionAsync(cts.Token); }
            catch (OperationCanceledException) { break; } // nobody else showed up within the quiet window

            gotSibling = true;
            using var reader = new StreamReader(server, Encoding.UTF8, false, 1024, leaveOpen: true);
            string? line;
            while ((line = await reader.ReadLineAsync()) is not null)
                if (line.Length > 0) files.Add(line);
            try { server.Disconnect(); } catch { }
        }
    }

    private static async Task<bool> TryForwardAsync(string name, List<string> files)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", name, PipeDirection.Out);
            await client.ConnectAsync(1500);
            using var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true };
            foreach (var f in files) await writer.WriteLineAsync(f);
            return true;
        }
        catch { return false; }
    }

    private static string Hash(string s) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s)))[..16];
}

/// <summary>Sorts like Explorer does (file2 before file10) so merged PDFs come out in the order you see.</summary>
public sealed class NaturalComparer : IComparer<string>
{
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string x, string y);
    public int Compare(string? x, string? y) => StrCmpLogicalW(x ?? "", y ?? "");
}
