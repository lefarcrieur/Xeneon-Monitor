using System.Threading;
using System.Windows.Threading;
using XeneonMonitor.Models;

namespace XeneonMonitor.Services;

/// <summary>
/// Le moteur : il interroge les lecteurs et met a jour un unique
/// <see cref="Snapshot"/> en continu, sur le fil de l'interface.
///
/// C'est ici que se joue la difference avec l'ancienne version web : il n'y
/// a plus de requete entre la mesure et l'affichage, donc plus de latence,
/// plus de valeurs qui basculent, et rien ne se fige quand un jeu passe au
/// premier plan.
/// </summary>
public sealed class MonitorEngine : IDisposable
{
    public Snapshot Data { get; } = new();

    private readonly SystemReader _sys = new();
    private readonly LhmReader _lhm = new();
    private readonly PresentMonReader _pm = new();

    private readonly DispatcherTimer _rapide;    // 1 s : les valeurs vivantes
    private readonly DispatcherTimer _lent;      // 30 s : le ping, les infos fixes

    private string _gpuName = "";

    public event Action? Updated;

    /// <summary>Message a afficher si PresentMon n'a pas pu demarrer.</summary>
    public string? ErreurPresent { get; private set; }

    public MonitorEngine()
    {
        _rapide = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _rapide.Tick += (_, _) => TickRapide();

        _lent = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _lent.Tick += (_, _) => TickLent();
    }

    public void Start()
    {
        // On affiche d'abord, on mesure ensuite : les lectures d'identite
        // passent par WMI et prennent plusieurs secondes. Les faire avant
        // l'affichage retardait l'ouverture de la fenetre.
        var t = new Thread(() =>
        {
            LireIdentite();
            System.Windows.Application.Current?.Dispatcher.Invoke(() => Updated?.Invoke());
        })
        { IsBackground = true, Name = "identite" };
        t.Start();

        var p = new Thread(() =>
        {
            Thread.Sleep(800);
            System.Windows.Application.Current?.Dispatcher.Invoke(TickLent);
        })
        { IsBackground = true, Name = "ping" };
        p.Start();

        // PresentMon mesure les images par seconde : c'est la seule source
        // fiable sur Windows en plein ecran. L'API de composition du bureau
        // ne voit rien des qu'un jeu passe devant.
        _ = Task.Run(() =>
        {
            if (!_pm.Demarrer())
                ErreurPresent = _pm.DerniereErreur;
        });

        TickRapide();
        _rapide.Start();
        _lent.Start();
    }

    public void Dispose()
    {
        _rapide.Stop();
        _lent.Stop();
        _pm.Dispose();
    }

    // ------------------------------------------------------- cycle rapide
    private void TickRapide()
    {
        try
        {
            Data.CpuPercent = Math.Round(_sys.CpuPercent(), 0);
            Data.Uptime = _sys.Uptime();

            var (ramPct, used, total, swap) = _sys.Memory();
            Data.RamPercent = Math.Round(ramPct, 0);
            Data.RamUsedGb = Math.Round(used, 1);
            Data.RamTotalGb = Math.Round(total, 0);
            Data.SwapPercent = Math.Round(swap, 0);

            var (iface, down, up) = _sys.Network();
            Data.NetInterface = iface;
            Data.NetDownMbps = Math.Round(down, 1);
            Data.NetUpMbps = Math.Round(up, 1);

            Data.TcpConnections = _sys.TcpConnections();

            var procs = _sys.Processes();
            Data.Processes.Clear();
            Data.Processes.AddRange(procs);

            TickCapteurs();
            TickJeu();

            Data.PushHistory();
            ConstruireEtatGeneral();
            Updated?.Invoke();
        }
        catch
        {
            // une lecture ratee ne doit pas arreter le moteur
        }
    }

    // ---------------------------------------------------- capteurs (LHM/GPU)
    private void TickCapteurs()
    {
        // La carte graphique par nvidia-smi : plus precise pour la puissance
        // et la VRAM. Sur une carte AMD ou Intel, elle reste absente et
        // LibreHardwareMonitor prend le relais.
        var nv = _lhm.NvidiaSmi();
        if (_gpuName.Length == 0)
            _gpuName = _lhm.NvidiaName();

        if (nv.Count > 0)
        {
            Data.GpuName = _gpuName.Length > 0 ? _gpuName : Data.GpuName;
            if (nv.TryGetValue("gpu_load", out var gl)) Data.GpuPercent = Math.Round(gl, 0);
            if (nv.TryGetValue("gpu_temp", out var gt)) Data.GpuTempC = gt;
            if (nv.TryGetValue("gpu_mem_temp", out var gm)) Data.GpuMemTempC = gm;
            if (nv.TryGetValue("gpu_watt", out var gw)) Data.GpuWatt = gw;
            if (nv.TryGetValue("gpu_watt_limit", out var gwl)) Data.GpuWattLimit = gwl;
            if (nv.TryGetValue("gpu_clock_mhz", out var gc)) Data.GpuClockGhz = Math.Round(gc / 1000.0, 2);
            if (nv.TryGetValue("vram_used_mb", out var vu)) Data.VramUsedGb = Math.Round(vu / 1024.0, 1);
            if (nv.TryGetValue("vram_total_mb", out var vt)) Data.VramTotalGb = Math.Round(vt / 1024.0, 0);
        }

        // Les temperatures et puissances du processeur viennent de LHM : aucune
        // API Windows ne les expose sans pilote.
        var lhm = _lhm.Read();
        if (lhm.Count > 0)
        {
            if (lhm.TryGetValue("cpu_temp", out var ct)) Data.CpuTempC = ct;
            if (lhm.TryGetValue("cpu_ccd_temp", out var cc)) Data.CpuCcdTempC = cc;
            if (lhm.TryGetValue("cpu_ppt", out var cp)) Data.CpuPptW = cp;
            if (lhm.TryGetValue("ram_temp", out var rt)) Data.RamTempC = rt;

            if (Data.GpuPercent == 0 && lhm.TryGetValue("gpu_load", out var lgl))
                Data.GpuPercent = Math.Round(lgl, 0);
            if (Data.GpuTempC == 0 && lhm.TryGetValue("gpu_temp", out var lgt))
                Data.GpuTempC = lgt;
            if (Data.GpuMemTempC == 0 && lhm.TryGetValue("gpu_mem_temp", out var lgm))
                Data.GpuMemTempC = lgm;
            if (Data.GpuWatt == 0 && lhm.TryGetValue("gpu_power", out var lgp))
                Data.GpuWatt = lgp;
            if (Data.GpuClockGhz == 0 && lhm.TryGetValue("gpu_clock", out var lgc))
                Data.GpuClockGhz = Math.Round(lgc / 1000.0, 2);
        }
    }

    // ------------------------------------------------------ performance jeu
    private void TickJeu()
    {
        // PresentMon ne mesure que les jeux : la tuile se vide d'elle-meme
        // des que le jeu est ferme, et se remplit des qu'un nouveau demarre.
        var m = _pm.Mesures();
        if (m is null)
        {
            Data.Game = null;
            Data.Fps = null;
            Data.FpsMin = null;
            Data.FpsMax = null;
            Data.FpsLow1 = null;
            Data.FpsLow01 = null;
            Data.FrameTimeMs = null;
            Data.FpsPerWatt = null;
            return;
        }

        Data.Game = _pm.Jeu;
        Data.Fps = m.Value.fps;
        Data.FpsMin = m.Value.min;
        Data.FpsMax = m.Value.max;
        Data.FpsLow1 = m.Value.low1;
        Data.FpsLow01 = m.Value.low01;
        Data.FrameTimeMs = m.Value.frameTime;
        Data.FpsPerWatt = Data.GpuWatt > 0
            ? Math.Round(m.Value.fps / Data.GpuWatt, 2)
            : null;
    }

    // ------------------------------------------------------- cycle lent
    private void TickLent()
    {
        _ = Task.Run(async () =>
        {
            var resultats = await new PingReader().MesurerToutAsync().ConfigureAwait(false);
            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                Data.PingServers.Clear();
                foreach (var r in resultats)
                    Data.PingServers.Add(new PingServer
                    {
                        Name = r.Nom,
                        Ping = r.Ping,
                        Jitter = r.Jitter,
                        Loss = r.Loss
                    });

                var principal = resultats.FirstOrDefault(r => r.Ping.HasValue);
                if (principal is not null)
                {
                    Data.Ping = principal.Ping;
                    Data.PingJitter = principal.Jitter;
                    Data.PingTarget = PingReader.Cibles[0].Hote;
                }

                var tous = resultats.Where(r => r.Ping.HasValue).Select(r => r.Ping!.Value).ToList();
                if (tous.Count > 0)
                {
                    Data.PingMin = tous.Min();
                    Data.PingMax = tous.Max();
                }
                Data.PacketLoss = resultats.Average(r => r.Loss);

                var (ip, gw, dns) = _sys.NetworkConfig();
                Data.Ip = ip;
                Data.Gateway = gw;
                Data.Dns = dns;
            });
        });
    }

    private void LireIdentite()
    {
        Data.Hostname = _sys.Hostname();
        Data.Os = _sys.Os();
        Data.CpuModel = _sys.CpuModel();
        Data.CpuThreads = _sys.ThreadCount();
        Data.Motherboard = _sys.Motherboard();
        Data.BootTime = _sys.BootTime();
        Data.CpuClockGhz = _sys.CpuClockGhz();
    }

    // ------------------------------------------------------ etat general
    private void ConstruireEtatGeneral()
    {
        var lignes = new List<HealthRow>();

        void Ajouter(string libelle, string valeur, string niveau) =>
            lignes.Add(new HealthRow { Label = libelle, Value = valeur, Level = niveau });

        string Niveau(double v, double chaud, double critique) =>
            v >= critique ? "crit" : v >= chaud ? "hot" : "good";

        Ajouter("Température CPU", $"{Data.CpuTempC:0.#} °C", Niveau(Data.CpuTempC, 80, 90));
        Ajouter("Température GPU", $"{Data.GpuTempC:0.#} °C", Niveau(Data.GpuTempC, 78, 85));
        Ajouter("Mémoire GDDR7", $"{Data.GpuMemTempC:0.#} °C", Niveau(Data.GpuMemTempC, 90, 100));
        if (Data.RamTempC > 0)
            Ajouter("Température RAM", $"{Data.RamTempC:0.#} °C", Niveau(Data.RamTempC, 55, 70));
        Ajouter("Charge CPU", $"{Data.CpuPercent:0} %", Data.CpuPercent >= 95 ? "hot" : "");
        Ajouter("Charge GPU", $"{Data.GpuPercent:0} %", Data.GpuPercent >= 95 ? "hot" : "");
        Ajouter("Usage mémoire", $"{Data.RamPercent:0} %", Data.RamPercent >= 90 ? "hot" : "");
        Ajouter("Perte de paquets", $"{Data.PacketLoss:0.#} %", Data.PacketLoss > 2 ? "crit" : "");
        Ajouter("Latence", Data.Ping.HasValue ? $"{Data.Ping} ms" : "—",
                Data.Ping >= 80 ? "crit" : Data.Ping >= 45 ? "hot" : "");
        Ajouter("Uptime", FormaterDuree(Data.Uptime), "");

        Data.Health.Clear();
        Data.Health.AddRange(lignes);

        bool critique = lignes.Any(l => l.Level == "crit");
        bool chaud = lignes.Any(l => l.Level == "hot");
        Data.HealthLabel = critique ? "Anomalie" : chaud ? "à surveiller" : "Nominal";
        Data.HealthClass = critique ? "crit" : chaud ? "hot" : "good";
    }

    public static string FormaterDuree(TimeSpan t)
    {
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays}j {t.Hours}h";
        return $"{t.Hours}h {t.Minutes:00}m";
    }
}
