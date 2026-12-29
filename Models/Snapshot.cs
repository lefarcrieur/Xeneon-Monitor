namespace XeneonMonitor.Models;

/// <summary>
/// Toutes les mesures affichées par le tableau de bord, à un instant donné.
/// Une seule instance est mise à jour en continu et liée à l'interface :
/// il n'y a aucun échange réseau, donc aucun décalage d'affichage.
/// </summary>
public sealed class Snapshot
{
    // ---- machine ----
    public string Hostname { get; set; } = "—";
    public string Os { get; set; } = "—";
    public string CpuModel { get; set; } = "—";
    public int CpuThreads { get; set; }
    public string Motherboard { get; set; } = "—";
    public string Ip { get; set; } = "—";
    public string Gateway { get; set; } = "—";
    public string Dns { get; set; } = "—";
    public TimeSpan Uptime { get; set; }
    public DateTime BootTime { get; set; }

    // ---- processeur ----
    public double CpuPercent { get; set; }
    public double CpuClockGhz { get; set; }
    public double CpuTempC { get; set; }
    public double CpuCcdTempC { get; set; }
    public double CpuPptW { get; set; }
    public double CpuLoad { get; set; }
    public double RamPercent { get; set; }
    public double RamUsedGb { get; set; }
    public double RamTotalGb { get; set; }
    public double SwapPercent { get; set; }
    public double RamTempC { get; set; }
    public int RamClockMts { get; set; }

    // ---- carte graphique ----
    public string GpuName { get; set; } = "—";
    public double GpuPercent { get; set; }
    public double GpuTempC { get; set; }
    public double GpuMemTempC { get; set; }
    public double GpuWatt { get; set; }
    public double GpuWattLimit { get; set; }
    public double GpuClockGhz { get; set; }
    public double VramUsedGb { get; set; }
    public double VramTotalGb { get; set; }

    // ---- jeu ----
    public string? Game { get; set; }
    public int? Fps { get; set; }
    public int? FpsMin { get; set; }
    public int? FpsMax { get; set; }
    public int? FpsLow1 { get; set; }
    public int? FpsLow01 { get; set; }
    public double? FrameTimeMs { get; set; }
    public double? FpsPerWatt { get; set; }

    // ---- réseau ----
    public string NetInterface { get; set; } = "—";
    public int TcpConnections { get; set; }
    public double NetDownMbps { get; set; }
    public double NetUpMbps { get; set; }
    public double PacketLoss { get; set; }

    // ---- latence ----
    public int? Ping { get; set; }
    public int? PingMin { get; set; }
    public int? PingMax { get; set; }
    public double? PingJitter { get; set; }
    public string PingTarget { get; set; } = "—";
    public List<PingServer> PingServers { get; } = new();

    // ---- état général ----
    public string HealthLabel { get; set; } = "—";
    public string HealthClass { get; set; } = "";
    public List<HealthRow> Health { get; } = new();

    // ---- processus ----
    public List<ProcessRow> Processes { get; } = new();

    // ---- historique des courbes (120 points) ----
    public Queue<double> CpuHistory { get; } = new();
    public Queue<double> GpuHistory { get; } = new();
    public Queue<double> RamHistory { get; } = new();
    public Queue<double> NetDownHistory { get; } = new();
    public Queue<double> NetUpHistory { get; } = new();
    public Queue<double> PingHistory { get; } = new();

    public const int HistoryLength = 120;

    /// <summary>Ajoute une valeur à une courbe en gardant la longueur fixe.</summary>
    public static void Push(Queue<double> q, double value)
    {
        q.Enqueue(value);
        while (q.Count > HistoryLength) q.Dequeue();
    }

    /// <summary>
    /// L'anneau de charge doit être à jour même quand la valeur est nulle :
    /// on pousse une valeur par cycle, jamais deux fois la même ligne.
    /// </summary>
    public void PushHistory()
    {
        Push(CpuHistory, CpuPercent);
        Push(GpuHistory, GpuPercent);
        Push(RamHistory, RamPercent);
        Push(NetDownHistory, NetDownMbps);
        Push(NetUpHistory, NetUpMbps);
        Push(PingHistory, Ping ?? 0);
    }
}

/// <summary>Une cible de ping et son résultat.</summary>
public sealed class PingServer
{
    public string Name { get; set; } = "—";
    public int? Ping { get; set; }
    public double? Jitter { get; set; }
    public double Loss { get; set; }
}

/// <summary>Une ligne de l'état général.</summary>
public sealed class HealthRow
{
    public string Label { get; set; } = "";
    public string Value { get; set; } = "";
    public string Level { get; set; } = "";   // "", "hot", "crit"
}

/// <summary>Une ligne du tableau des processus.</summary>
public sealed class ProcessRow
{
    public string Name { get; set; } = "";
    public double Cpu { get; set; }
    public double MemGb { get; set; }
}

/// <summary>Une température affichée avec sa barre et son seuil.</summary>
public sealed class TempRow
{
    public string Label { get; set; } = "";
    public double? Value { get; set; }
    public double Warn { get; set; } = 80;
    public double Crit { get; set; } = 90;
}
