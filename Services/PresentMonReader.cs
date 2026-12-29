using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace XeneonMonitor.Services;

/// <summary>
/// Lit les images par seconde via PresentMon, embarque avec l'application.
///
/// PresentMon est sous licence MIT (Copyright Intel Corporation) et peut etre
/// redistribue a condition de conserver sa notice : voir LICENSE-PresentMon.txt
/// a la racine de la publication.
///
/// Il est lance en tache de fond, sans fenetre. Sa sortie est du CSV dont on
/// repere les colonnes PAR LEUR NOM dans l'en-tete : PresentMon 2.x publie
/// 28 colonnes, et compter depuis la fin renvoyait des « NA ».
/// </summary>
public sealed class PresentMonReader : IDisposable
{
    private Process? _proc;
    private Thread? _lecture;
    private volatile bool _actif;

    /// <summary>Nom du jeu actuellement mesure, ou null.</summary>
    public string? Jeu { get; private set; }

    /// <summary>Durees entre images, en millisecondes.</summary>
    private readonly Queue<double> _durees = new();
    private readonly object _verrou = new();
    private DateTime _derniereLigne = DateTime.MinValue;

    /// <summary>Au-dela de ce silence, le jeu est considere ferme.</summary>
    private static readonly TimeSpan DelaiFinJeu = TimeSpan.FromSeconds(6);

    /// <summary>Dernier message d'erreur de PresentMon, s'il y en a un.</summary>
    public string? DerniereErreur { get; private set; }

    /// <summary>
    /// Cherche PresentMon a cote de l'executable, quelle que soit sa version :
    /// le nom du fichier change a chaque publication (PresentMon-2.6.1-x64.exe,
    /// PresentMon.exe...).
    /// </summary>
    public static string? Trouver()
    {
        try
        {
            string dossier = AppContext.BaseDirectory;
            var candidats = Directory.GetFiles(dossier, "PresentMon*.exe")
                                     .OrderByDescending(File.GetLastWriteTimeUtc)
                                     .ToList();
            return candidats.FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    public bool Demarrer()
    {
        string? exe = Trouver();
        if (exe is null)
        {
            DerniereErreur = "PresentMon introuvable dans le dossier de l'application.";
            return false;
        }

        try
        {
            var info = new ProcessStartInfo(exe)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            // Options valides de PresentMon 2.x : « --no_top » n'existe plus et
            // faisait echouer le demarrage.
            info.ArgumentList.Add("--output_stdout");
            info.ArgumentList.Add("--stop_existing_session");
            info.ArgumentList.Add("--no_console_stats");

            _proc = Process.Start(info);
            if (_proc is null) return false;

            _actif = true;
            _lecture = new Thread(Lire) { IsBackground = true, Name = "presentmon" };
            _lecture.Start();

            var erreurs = new Thread(LireErreurs) { IsBackground = true, Name = "presentmon-err" };
            erreurs.Start();
            return true;
        }
        catch (Exception e)
        {
            DerniereErreur = e.Message;
            return false;
        }
    }

    /// <summary>Lit la sortie ligne a ligne et alimente l'anneau de durees.</summary>
    private void Lire()
    {
        if (_proc is null) return;

        string? entete = null;
        int idxIntervalle = -1;

        try
        {
            string? ligne;
            while (_actif && (ligne = _proc.StandardOutput.ReadLine()) is not null)
            {
                ligne = ligne.Trim();
                if (ligne.Length == 0) continue;

                // en-tete : on releve la position de chaque colonne utile
                if (ligne.StartsWith("Application,", StringComparison.OrdinalIgnoreCase))
                {
                    entete = ligne;
                    var colonnes = ligne.Split(',');
                    for (int i = 0; i < colonnes.Length; i++)
                        if (colonnes[i].Trim().Equals("MsBetweenPresents", StringComparison.OrdinalIgnoreCase))
                            idxIntervalle = i;
                    continue;
                }

                if (ligne.StartsWith("warning", StringComparison.OrdinalIgnoreCase) ||
                    ligne.StartsWith("error", StringComparison.OrdinalIgnoreCase))
                {
                    DerniereErreur = ligne;
                    continue;
                }

                if (entete is null || idxIntervalle < 0) continue;

                var parts = ligne.Split(',');
                if (parts.Length <= idxIntervalle) continue;

                string app = parts[0].Trim();
                if (!EstUnJeu(app)) continue;

                if (!double.TryParse(parts[idxIntervalle], NumberStyles.Float,
                                     CultureInfo.InvariantCulture, out double duree)) continue;
                if (duree <= 0) continue;

                // changement de jeu : on repart de zero, sinon la tuile restait
                // sur les mesures du jeu precedent.
                if (!string.Equals(app, Jeu, StringComparison.OrdinalIgnoreCase))
                {
                    lock (_verrou) _durees.Clear();
                    Jeu = app;
                }

                lock (_verrou)
                {
                    _durees.Enqueue(duree);
                    while (_durees.Count > 600) _durees.Dequeue();
                }
                _derniereLigne = DateTime.UtcNow;
            }
        }
        catch
        {
            // sortie fermee : le processus s'est arrete
        }
    }

    private void LireErreurs()
    {
        if (_proc is null) return;
        try
        {
            string? l;
            while ((l = _proc.StandardError.ReadLine()) is not null)
            {
                if (l.Trim().Length > 0) DerniereErreur = l.Trim();
            }
        }
        catch { }
    }

    /// <summary>
    /// PresentMon mesure tout ce qui affiche des images : le compositeur de
    /// Windows, les navigateurs, les overlays. On ne retient qu'un vrai jeu.
    /// </summary>
    private static bool EstUnJeu(string nom)
    {
        if (string.IsNullOrWhiteSpace(nom) || nom.StartsWith('<')) return false;

        string b = nom.ToLowerInvariant();
        string[] exclus =
        {
            "dwm", "explorer", "steam", "steamwebhelper", "opera", "msedge",
            "chrome", "firefox", "obs", "nvidiabroadcast", "discord",
            "windowsterminal", "cmd", "powershell", "code", "devenv",
            "xeneonmonitor", "taskmgr", "searchhost", "shellexperience"
        };
        foreach (var e in exclus)
            if (b.Contains(e)) return false;
        return true;
    }

    /// <summary>
    /// Renvoie les mesures du jeu, ou null si aucun jeu n'est en cours. Une
    /// fois le jeu quitte, tout est oublie : la tuile ne garde pas de FPS
    /// fantomes.
    /// </summary>
    public (int fps, int min, int max, int low1, int low01, double frameTime)? Mesures()
    {
        if (Jeu is null) return null;

        // plus aucune ligne depuis le delai convenu : le jeu est ferme
        if (DateTime.UtcNow - _derniereLigne > DelaiFinJeu)
        {
            lock (_verrou) _durees.Clear();
            Jeu = null;
            return null;
        }

        double[] durees;
        lock (_verrou) durees = _durees.ToArray();
        if (durees.Length < 20) return null;

        var recent = durees.Length > 240 ? durees[^240..] : durees;
        var tri = recent.OrderBy(x => x).ToArray();
        double moyenne = recent.Average();
        if (moyenne <= 0) return null;

        int Centile(double p)
        {
            int k = Math.Max(1, Math.Min(tri.Length, (int)Math.Round(tri.Length * p)));
            double ms = tri[k - 1];
            return ms > 0 ? (int)Math.Round(1000.0 / ms) : 0;
        }

        return (
            (int)Math.Round(1000.0 / moyenne),
            (int)Math.Round(1000.0 / tri[^1]),
            (int)Math.Round(1000.0 / tri[0]),
            Centile(0.99),
            Centile(0.999),
            Math.Round(moyenne, 2));
    }

    public void Dispose()
    {
        _actif = false;
        try
        {
            if (_proc is { HasExited: false })
            {
                _proc.Kill(entireProcessTree: true);
            }
        }
        catch { }
        _proc?.Dispose();
    }
}
