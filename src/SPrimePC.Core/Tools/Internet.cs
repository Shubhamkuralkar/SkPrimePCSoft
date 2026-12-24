using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Networking.Connectivity;
using NetInfo = Windows.Networking.Connectivity.NetworkInformation;

namespace SPrimePC.Core.Tools;

public sealed record AppTraffic(string Name, string Program, long Received, long Sent)
{
    public long Total => Received + Sent;
}

public sealed record SpeedResult(double DownMbps, double UpMbps, double DelayMs);

public static class Internet
{
    /// <summary>What each app used on every network, as recorded by Windows. Needs no administrator rights.</summary>
    /// <param name="first">Gets the network in use early, because a PC can remember dozens of networks and each takes about a second.</param>
    public static async Task<List<AppTraffic>> Usage(DateTimeOffset since, Action<List<AppTraffic>>? first = null)
    {
        var drives = DriveNames();
        var until = DateTimeOffset.Now;
        var states = new NetworkUsageStates { Roaming = TriStates.DoNotCare, Shared = TriStates.DoNotCare };
        using var turn = new SemaphoreSlim(8);
        var current = NetInfo.GetInternetConnectionProfile()?.ProfileName;
        var profiles = NetInfo.GetConnectionProfiles().ToLookup(p => p.ProfileName == current);
        var rows = (await Task.WhenAll(profiles[true].Select(Read))).SelectMany(r => r).ToList();
        first?.Invoke(Merge(rows));
        rows.AddRange((await Task.WhenAll(profiles[false].Select(Read))).SelectMany(r => r));
        return Merge(rows);

        async Task<List<AppTraffic>> Read(ConnectionProfile profile)
        {
            await turn.WaitAsync();
            try
            {
                return [.. (await profile.GetAttributedNetworkUsageAsync(since, until, states))
                    .Select(u => Describe(u.AttributionId ?? "", u.AttributionName ?? "", (long)u.BytesReceived, (long)u.BytesSent, drives))];
            }
            catch (Exception e) when (e is COMException or UnauthorizedAccessException or ArgumentException) { return []; /* no records for this network */ }
            finally { turn.Release(); }
        }
    }

    public static List<AppTraffic> Merge(IEnumerable<AppTraffic> rows) =>
        [.. rows.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Select(g => new AppTraffic(g.Key, g.First().Program, g.Sum(r => r.Received), g.Sum(r => r.Sent)))
            .Where(r => r.Total > 0).OrderByDescending(r => r.Total)];

    public static AppTraffic Describe(string id, string name, long received, long sent, IReadOnlyDictionary<string, string> drives)
    {
        if (id.Length == 0 && name.Length == 0) return new("Not recorded by app", "", received, sent);
        if (id.Equals("System", StringComparison.OrdinalIgnoreCase)) return new("Windows (file sharing and system)", "", received, sent);
        if (!id.StartsWith(@"\device\", StringComparison.OrdinalIgnoreCase)) return new(name.Length > 0 ? name : id.Split('_')[0], "", received, sent);
        var path = id;
        foreach (var (device, letter) in drives)
            if (id.StartsWith(device + "\\", StringComparison.OrdinalIgnoreCase)) path = letter + id[device.Length..];
        var program = Path.GetFileNameWithoutExtension(path);
        string? title = null;
        try { if (File.Exists(path)) title = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the file name is used instead */ }
        return new(string.IsNullOrEmpty(title) ? program : title, program, received, sent);
    }

    static Dictionary<string, string> DriveNames()
    {
        var names = new Dictionary<string, string>();
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
        {
            var buffer = new StringBuilder(260);
            if (QueryDosDevice(drive.Name[..2], buffer, buffer.Capacity) > 0) names[buffer.ToString()] = drive.Name[..2];
        }
        return names;
    }

    /// <summary>The network in use now and its byte counters, or null when offline.</summary>
    public static (string Name, bool Metered, long Received, long Sent)? Now()
    {
        try
        {
            if (NetInfo.GetInternetConnectionProfile() is not { NetworkAdapter: { } adapter } profile) return null;
            var card = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => Guid.TryParse(n.Id, out var id) && id == adapter.NetworkAdapterId);
            if (card is null) return null;
            var count = card.GetIPStatistics();
            return (profile.ProfileName, profile.GetConnectionCost().NetworkCostType is NetworkCostType.Fixed or NetworkCostType.Variable, count.BytesReceived, count.BytesSent);
        }
        catch (Exception e) when (e is COMException or NetworkInformationException) { return null; }
    }

    /// <summary>Programs with an open connection to another computer right now.</summary>
    public static HashSet<string> Connected()
    {
        var programs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = Table(2, 24, 0, 20, r => new IPAddress(r.Slice(12, 4))).Concat(Table(23, 56, 48, 52, r => new IPAddress(r.Slice(24, 16)))).Distinct();
        foreach (var id in ids)
            try { using var process = Process.GetProcessById(id); programs.Add(process.ProcessName); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { /* it has just closed */ }
        return programs;
    }

    delegate IPAddress ReadAddress(ReadOnlySpan<byte> row);

    static List<int> Table(int family, int rowSize, int stateAt, int processAt, ReadAddress remote)
    {
        var size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, 5, 0);
        var ids = new List<int>();
        var buffer = new byte[size + 4096]; // room for connections opened in between
        size = buffer.Length;
        if (GetExtendedTcpTable(buffer, ref size, false, family, 5, 0) != 0) return ids;
        for (int i = 0, count = BitConverter.ToInt32(buffer); i < count; i++)
        {
            var row = buffer.AsSpan(4 + i * rowSize, rowSize);
            if (BitConverter.ToInt32(row[stateAt..]) == 5 && !IPAddress.IsLoopback(remote(row))) ids.Add(BitConverter.ToInt32(row[processAt..]));
        }
        return ids;
    }

    const string Server = "https://speed.cloudflare.com/";
    public const int MostMegabytes = 300;

    /// <summary>Downloads and uploads random data for a few seconds. Only runs when asked, because it uses data.</summary>
    public static async Task<SpeedResult> TestSpeed(Action<string>? status = null, CancellationToken ct = default, HttpMessageHandler? handler = null, double seconds = 5)
    {
        using var http = new HttpClient(handler ?? new SocketsHttpHandler()) { Timeout = TimeSpan.FromSeconds(20) };
        status?.Invoke("Measuring the delay");
        var delays = new List<double>();
        for (var i = 0; i < 6; i++)
        {
            var watch = Stopwatch.StartNew();
            using var reply = await http.GetAsync(Server + "__down?bytes=0", ct);
            reply.EnsureSuccessStatusCode();
            if (i > 0) delays.Add(watch.Elapsed.TotalMilliseconds); // the first one also sets up the connection
        }
        delays.Sort();

        status?.Invoke("Measuring download speed");
        var down = await Measure(200, async (count, stop) =>
        {
            using var reply = await http.GetAsync(Server + "__down?bytes=25000000", HttpCompletionOption.ResponseHeadersRead, stop);
            reply.EnsureSuccessStatusCode();
            await using var body = await reply.Content.ReadAsStreamAsync(stop);
            var buffer = new byte[65536];
            int n;
            while ((n = await body.ReadAsync(buffer, stop)) > 0) count(n);
        });
        status?.Invoke("Measuring upload speed");
        var block = new byte[1 << 20];
        Random.Shared.NextBytes(block);
        var up = await Measure(100, async (count, stop) =>
        {
            using var reply = await http.PostAsync(Server + "__up", new ByteArrayContent(block), stop);
            reply.EnsureSuccessStatusCode();
            count(block.Length);
        });
        return new(down, up, delays[delays.Count / 2]);

        async Task<double> Measure(int megabytes, Func<Action<int>, CancellationToken, Task> once)
        {
            using var end = CancellationTokenSource.CreateLinkedTokenSource(ct);
            end.CancelAfter(TimeSpan.FromSeconds(seconds));
            long total = 0;
            var watch = Stopwatch.StartNew();
            await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
            {
                try
                {
                    while (!end.IsCancellationRequested && Interlocked.Read(ref total) < megabytes * 1_000_000L)
                        await once(n => { if (Interlocked.Add(ref total, n) >= megabytes * 1_000_000L) end.Cancel(); }, end.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested && end.IsCancellationRequested) { /* time is up */ }
            }));
            return total * 8 / 1e6 / watch.Elapsed.TotalSeconds;
        }
    }

    [DllImport("iphlpapi")] static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int kind, int reserved);
    [DllImport("iphlpapi")] static extern uint GetExtendedTcpTable([Out] byte[] table, ref int size, bool order, int family, int kind, int reserved);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern int QueryDosDevice(string device, StringBuilder target, int size);
}
