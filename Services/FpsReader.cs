using System.Diagnostics;
using System.Runtime.InteropServices;

namespace XeneonMonitor.Services;

/// <summary>
/// Mesure les images par seconde SANS PresentMon.
///
/// Windows publie le rythme de composition de l'affichage par
/// DwmGetCompositionTimingInfo : on echantillonne son compteur d'images et
/// on calcule le nombre d'images par seconde, avec un suivi du temps par
/// image pour deduire les 1 % low.
///
/// Limite assumee : ce compteur mesure la composition du bureau entier, pas
/// un jeu en particulier. On l'associe donc au processus plein ecran
/// detecte. C'est moins fin que PresentMon, mais cela ne demande aucune
/// installation.
/// </summary>
public sealed class FpsReader
{
    [StructLayout(LayoutKind.Sequential)]
    private struct UNSIGNED_RATIO
    {
        public uint uiNumerator;
        public uint uiDenominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DWM_TIMING_INFO
    {
        public uint cbSize;
        public UNSIGNED_RATIO rateRefresh;
        public ulong qpcRefreshPeriod;
        public UNSIGNED_RATIO rateCompose;
        public ulong qpcVBlank;
        public ulong cRefresh;
        public uint cDXRefresh;
        public ulong qpcCompose;
        public ulong cFrame;
        public uint cDXPresent;
        public ulong cRefreshFrame;
        public ulong cFrameSubmitted;
        public uint cDXPresentSubmitted;
        public ulong cFrameConfirmed;
        public uint cDXPresentConfirmed;
        public ulong cRefreshConfirmed;
        public uint cDXRefreshConfirmed;
        public ulong cFramesLate;
        public uint cFramesOutstanding;
        public ulong cFrameDisplayed;
        public ulong cRefreshFrameDisplayed;
        public ulong cFrameComplete;
        public ulong cFramePending;
        public ulong cRefreshComplete;
        public ulong cFramePendingSubmitted;
        public ulong cFrameConfirmedComplete;
        public ulong cFrameDisplayedLate;
        public ulong cFrameDropped;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetCompositionTimingInfo(IntPtr hwnd, ref DWM_TIMING_INFO info);

    private ulong _prevFrame;
    private ulong _prevQpc;
    private readonly Queue<double> _frameTimes = new();
    private const int Fenetre = 300;

    /// <summary>Rafraichissement de l'ecran, en hertz (60, 144, 240...).</summary>
    public double RefreshHz { get; private set; }

    /// <summary>
    /// Renvoie (fps, temps par image en ms) depuis le dernier appel, ou null
    /// si aucun changement n'a ete detecte. A appeler environ une fois par
    /// seconde : l'intervalle entre deux appels sert au calcul.
    /// </summary>
    public (int fps, double frameTimeMs)? Echantillonner()
    {
        try
        {
            var info = new DWM_TIMING_INFO { cbSize = (uint)Marshal.SizeOf<DWM_TIMING_INFO>() };
            int hr = DwmGetCompositionTimingInfo(IntPtr.Zero, ref info);
            if (hr != 0) return null;

            RefreshHz = info.rateRefresh.uiDenominator > 0
                ? (double)info.rateRefresh.uiNumerator / info.rateRefresh.uiDenominator
                : 0;

            ulong frame = info.cFrame;
            ulong qpc = info.qpcCompose;

            if (_prevFrame == 0 || qpc <= _prevQpc)
            {
                _prevFrame = frame;
                _prevQpc = qpc;
                return null;
            }

            ulong deltaFrames = frame - _prevFrame;
            double minutes = (qpc - _prevQpc) / 10_000_000.0;   // QPC en 100 ns
            _prevFrame = frame;
            _prevQpc = qpc;

            if (deltaFrames == 0 || minutes <= 0) return null;

            double fps = deltaFrames / minutes;
            double frameTime = 1000.0 / fps;

            _frameTimes.Enqueue(frameTime);
            while (_frameTimes.Count > Fenetre) _frameTimes.Dequeue();

            return ((int)Math.Round(fps), Math.Round(frameTime, 2));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 1 % et 0,1 % low : le 99e et le 99,9e centile des temps par image.
    /// Plus le temps est long, plus l'image a saccade.
    /// </summary>
    public (int? low1, int? low01) Percentiles()
    {
        if (_frameTimes.Count < 30) return (null, null);

        var tri = _frameTimes.OrderBy(x => x).ToArray();

        int? Centile(double p)
        {
            int k = Math.Max(1, Math.Min(tri.Length, (int)Math.Round(tri.Length * p)));
            double ms = tri[k - 1];
            return ms > 0 ? (int)Math.Round(1000.0 / ms) : null;
        }

        return (Centile(0.99), Centile(0.999));
    }

    public (int? min, int? max) Bornes()
    {
        if (_frameTimes.Count == 0) return (null, null);
        double pireMs = _frameTimes.Max();
        double meilleurMs = _frameTimes.Min();
        return (meilleurMs > 0 ? (int)Math.Round(1000.0 / pireMs) : null,
                pireMs > 0 ? (int)Math.Round(1000.0 / meilleurMs) : null);
    }

    public void Reinitialiser()
    {
        _frameTimes.Clear();
        _prevFrame = 0;
        _prevQpc = 0;
    }

    // ---------------------------------------------------- detection du jeu
    /// <summary>
    /// Cherche un jeu : un processus en plein ecran, ni systeme ni outil.
    /// Renvoie son nom, ou null. Sert a n'afficher les FPS que lorsqu'un jeu
    /// tourne vraiment.
    /// </summary>
    public static string? JeuEnCours()
    {
        string[] exclus =
        {
            "explorer", "dwm", "steam", "steamwebhelper", "opera", "msedge",
            "chrome", "firefox", "obs64", "nvidiabroadcast", "discord",
            "windowsterminal", "cmd", "powershell", "code", "python",
            "pythonw", "xeneonmonitor", "devenv", "rider", "taskmgr"
        };

        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    string nom = p.ProcessName;
                    string bas = nom.ToLowerInvariant();

                    if (exclus.Any(e => bas.Contains(e))) continue;

                    // une fenetre principale visible et au premier plan
                    if (p.MainWindowHandle == IntPtr.Zero) continue;

                    var hwnd = GetForegroundWindow();
                    if (hwnd != p.MainWindowHandle) continue;

                    return nom + ".exe";
                }
                catch { }
            }
        }
        catch { }
        return null;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
}
