using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using XeneonMonitor.Models;

namespace XeneonMonitor.Services;

/// <summary>
/// Lit ce que Windows expose directement : charge processeur, memoire,
/// reseau, disques, processus, adresse IP. Aucune dependance externe.
/// Toutes les mesures sont prises en memoire, sans requete : c'est ce qui
/// supprime la latence d'affichage de l'ancienne version web.
/// </summary>
public sealed class SystemReader
{
    private readonly PerformanceCounter? _cpuCounter;
    private NetworkInterface? _iface;
    private long _prevBytesRecv;
    private long _prevBytesSent;
    private DateTime _prevNetTime = DateTime.UtcNow;

    private readonly Dictionary<int, TimeSpan> _prevProcTime = new();
    private DateTime _prevProcSample = DateTime.UtcNow;

    public SystemReader()
    {
        try
        {
            _cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total", true);
            _cpuCounter.NextValue();   // premiere lecture : amorce le compteur
        }
        catch
        {
            _cpuCounter = null;
        }
    }

    // ------------------------------------------------------------------ CPU
    public double CpuPercent()
    {
        try { return _cpuCounter?.NextValue() ?? 0; }
        catch { return 0; }
    }

    public double CpuClockGhz()
    {
        try
        {
            // Le compteur le plus fiable n'existe pas sur toutes les machines ;
            // on se rabat sur la frequence nominale du processeur.
            using var searcher = new System.Management.ManagementObjectSearcher(
                "SELECT MaxClockSpeed FROM Win32_Processor");
            foreach (var mo in searcher.Get())
            {
                if (mo["MaxClockSpeed"] is uint mhz)
                    return mhz / 1000.0;
            }
        }
        catch { }
        return 0;
    }

    // -------------------------------------------------------------- memoire
    public (double percent, double usedGb, double totalGb, double swapPercent) Memory()
    {
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(
                "SELECT TotalVisibleMemorySize, FreePhysicalMemory FROM Win32_OperatingSystem");
            foreach (var mo in searcher.Get())
            {
                double totalKb = Convert.ToDouble(mo["TotalVisibleMemorySize"]);
                double freeKb = Convert.ToDouble(mo["FreePhysicalMemory"]);
                double total = totalKb / 1024.0 / 1024.0;
                double used = (totalKb - freeKb) / 1024.0 / 1024.0;
                double pct = total > 0 ? 100.0 * used / total : 0;
                return (pct, used, total, 0);
            }
        }
        catch { }
        return (0, 0, 0, 0);
    }

    // -------------------------------------------------------------- reseau
    public (string name, double downMbps, double upMbps) Network()
    {
        try
        {
            _iface ??= NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up
                                     && n.NetworkInterfaceType != NetworkInterfaceType.Loopback);

            if (_iface is null) return ("—", 0, 0);

            var stats = _iface.GetIPv4Statistics();
            var now = DateTime.UtcNow;
            double seconds = Math.Max(0.2, (now - _prevNetTime).TotalSeconds);

            double down = 0, up = 0;
            if (_prevBytesRecv > 0)
            {
                down = (stats.BytesReceived - _prevBytesRecv) * 8.0 / 1_000_000.0 / seconds;
                up = (stats.BytesSent - _prevBytesSent) * 8.0 / 1_000_000.0 / seconds;
            }
            _prevBytesRecv = stats.BytesReceived;
            _prevBytesSent = stats.BytesSent;
            _prevNetTime = now;

            return (_iface.Name, Math.Max(0, down), Math.Max(0, up));
        }
        catch { return ("—", 0, 0); }
    }

    public (string ip, string gateway, string dns) NetworkConfig()
    {
        string ip = "—", gateway = "—", dns = "—";
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                var props = ni.GetIPProperties();
                foreach (var addr in props.UnicastAddresses)
                {
                    if (addr.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                    {
                        ip = addr.Address.ToString();
                        break;
                    }
                }
                foreach (var gw in props.GatewayAddresses)
                {
                    if (gw.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                    {
                        gateway = gw.Address.ToString();
                        break;
                    }
                }
                var servers = props.DnsAddresses
                    .Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                    .Select(a => a.ToString())
                    .ToList();
                if (servers.Count > 0) dns = string.Join(" · ", servers.Take(2));

                if (ip != "—") break;
            }
        }
        catch { }
        return (ip, gateway, dns);
    }

    // -------------------------------------------------------------- disques
    public List<(string name, double percent, double usedGb, double totalGb)> Disks()
    {
        var list = new List<(string, double, double, double)>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                double total = d.TotalSize / 1024.0 / 1024.0 / 1024.0;
                double free = d.AvailableFreeSpace / 1024.0 / 1024.0 / 1024.0;
                if (total < 8) continue;
                double used = total - free;
                list.Add((d.Name.TrimEnd('\\'), 100.0 * used / total, used, total));
            }
        }
        catch { }
        return list.OrderByDescending(x => x.Item2).Take(3).ToList();
    }

    // ----------------------------------------------------------- processus
    /// <summary>
    /// Charge CPU par processus, calculee entre deux appels. Le premier
    /// appel renvoie une liste vide, c'est normal : il ne sert qu'a amorcer.
    /// </summary>
    public List<ProcessRow> Processes(int count = 6)
    {
        var rows = new List<ProcessRow>();
        try
        {
            var now = DateTime.UtcNow;
            double elapsed = Math.Max(0.2, (now - _prevProcSample).TotalSeconds);
            int logical = Environment.ProcessorCount;

            var current = new Dictionary<int, TimeSpan>();
            var infos = new List<(string name, int pid, TimeSpan cpu, double memGb)>();

            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    var cpu = p.TotalProcessorTime;
                    current[p.Id] = cpu;
                    double mem = p.WorkingSet64 / 1024.0 / 1024.0 / 1024.0;

                    double percent = 0;
                    if (_prevProcTime.TryGetValue(p.Id, out var prev))
                    {
                        percent = (cpu - prev).TotalSeconds / elapsed / logical * 100.0;
                    }
                    infos.Add((p.ProcessName, p.Id, cpu, mem));
                    _lastPercent[p.Id] = Math.Max(0, percent);
                }
                catch { /* processus protege : on l'ignore */ }
            }

            rows = infos
                .Select(i => new ProcessRow
                {
                    Name = i.name + ".exe",
                    Cpu = Math.Round(_lastPercent.TryGetValue(i.pid, out var v) ? v : 0, 1),
                    MemGb = Math.Round(i.memGb, 1)
                })
                .Where(r => !r.Name.StartsWith("System Idle", StringComparison.OrdinalIgnoreCase))
                .Where(r => r.Cpu > 0.05)
                .OrderByDescending(r => r.Cpu)
                .Take(count)
                .ToList();

            _prevProcTime.Clear();
            foreach (var kv in current) _prevProcTime[kv.Key] = kv.Value;
            _prevProcSample = now;
        }
        catch { }
        return rows;
    }

    private readonly Dictionary<int, double> _lastPercent = new();

    // ---------------------------------------------------------- identite
    public string Hostname() => Environment.MachineName;

    public string Os()
    {
        try
        {
            using var s = new System.Management.ManagementObjectSearcher(
                "SELECT Caption FROM Win32_OperatingSystem");
            foreach (var mo in s.Get()) return mo["Caption"]?.ToString() ?? "Windows";
        }
        catch { }
        return "Windows";
    }

    public string CpuModel()
    {
        try
        {
            using var s = new System.Management.ManagementObjectSearcher(
                "SELECT Name FROM Win32_Processor");
            foreach (var mo in s.Get())
            {
                var n = mo["Name"]?.ToString() ?? "—";
                return Regex.Replace(n, @"\s+", " ").Replace("AMD ", "").Trim();
            }
        }
        catch { }
        return "—";
    }

    public string Motherboard()
    {
        try
        {
            using var s = new System.Management.ManagementObjectSearcher(
                "SELECT Manufacturer, Product FROM Win32_BaseBoard");
            foreach (var mo in s.Get())
                return $"{mo["Manufacturer"]} {mo["Product"]}".Trim();
        }
        catch { }
        return "—";
    }

    public TimeSpan Uptime() => TimeSpan.FromMilliseconds(Environment.TickCount64);

    public DateTime BootTime() => DateTime.Now - Uptime();

    public int TcpConnections()
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties()
                .GetActiveTcpConnections()
                .Count(c => c.State == TcpState.Established);
        }
        catch { return 0; }
    }

    public int ThreadCount() => Environment.ProcessorCount;
}
