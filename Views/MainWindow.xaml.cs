using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using XeneonMonitor.Models;
using XeneonMonitor.Services;

namespace XeneonMonitor.Views;

/// <summary>
/// La fenetre du tableau de bord. Elle se contente d'afficher le
/// <see cref="Snapshot"/> tenu par le moteur : aucun echange reseau, aucune
/// page a recharger, donc aucun decalage entre la mesure et l'affichage.
/// </summary>
public partial class MainWindow : Window
{
    private readonly MonitorEngine _moteur = new();

    private readonly string[] _palette =
    {
        "#FF5500", "#3FA9FF", "#C084FC", "#47D16C", "#FF2E88", "#E2B23E", "#8C8D92"
    };
    private string _couleurChoisie = "#FF5500";

    public MainWindow()
    {
        InitializeComponent();

        // La fenetre ne doit pas etre maximisee par Windows : une fenetre
        // maximisée s'etend sur l'ecran ou elle se trouvait, et repartait donc
        // sur l'ecran principal. On la place nous-memes, apres affichage.
        WindowStartupLocation = WindowStartupLocation.Manual;

        // La fenetre doit etre AFFICHEE avant qu'on puisse colorer ses cadres :
        // AppliquerCouleur parcourt l'arbre visuel, qui n'existe pas encore
        // dans le constructeur. La couleur etait donc bien lue dans le fichier
        // mais appliquee a des elements inexistants, d'ou l'impression qu'elle
        // n'etait pas memorisee.
        ContentRendered += (_, _) =>
        {
            PositionnerSurEcran();
            ChargerCouleur();
            MarquerPastilleActive();
        };

        ConstruirePastilles();

        _moteur.Updated += Rafraichir;
        _moteur.Start();

        var horloge = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        horloge.Tick += (_, _) => MajHorloge();
        horloge.Start();
        MajHorloge();
    }

    // ==================================================== placement ecran
    /// <summary>
    /// Place la fenetre sur l'ecran 2560x720 (Xeneon Edge) s'il est branche,
    /// sinon sur l'ecran principal. On passe par l'interop Windows : aucune
    /// reference supplementaire, aucun conflit avec les types de WPF.
    /// </summary>
    private void PositionnerSurEcran()
    {
        var ecrans = Ecrans();
        var cible = ecrans.FirstOrDefault(e => Math.Abs(e.Largeur - 2560) <= 40
                                             && Math.Abs(e.Hauteur - 720) <= 40)
                    ?? ecrans.FirstOrDefault(e => e.Principal)
                    ?? ecrans.FirstOrDefault();
        if (cible is null) return;

        WindowState = WindowState.Normal;
        Left = cible.X;
        Top = cible.Y;
        Width = cible.Largeur;
        Height = cible.Hauteur;
    }

    private sealed record Ecran(int X, int Y, int Largeur, int Hauteur, bool Principal);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip,
        MonitorEnumProc callback, IntPtr data);

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc,
        ref RECT rect, IntPtr data);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO info);

    private static List<Ecran> Ecrans()
    {
        var liste = new List<Ecran>();
        const uint MONITORINFOF_PRIMARY = 1;

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc,
            ref RECT r, IntPtr d) =>
        {
            var info = new MONITORINFO
            {
                cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>()
            };
            if (GetMonitorInfo(hMon, ref info))
            {
                bool principal = (info.dwFlags & MONITORINFOF_PRIMARY) != 0;
                liste.Add(new Ecran(info.rcMonitor.Left, info.rcMonitor.Top,
                                    info.rcMonitor.Right - info.rcMonitor.Left,
                                    info.rcMonitor.Bottom - info.rcMonitor.Top,
                                    principal));
            }
            return true;
        }, IntPtr.Zero);

        return liste;
    }

    // ==================================================== horloge
    private void MajHorloge()
    {
        var d = DateTime.Now;
        var fr = CultureInfo.GetCultureInfo("fr-FR");
        Heure.Text = d.ToString("HH:mm");
        Secondes.Text = ":" + d.ToString("ss");
        DateJour.Text = fr.DateTimeFormat.DayNames[(int)d.DayOfWeek] + " " + d.ToString("d MMMM yyyy", fr);
    }

    // ==================================================== lignes reutilisables
    /// <summary>Une ligne « libelle ..... valeur ».</summary>
    private static Grid Ligne(string libelle, string valeur, string niveau = "")
    {
        var g = new Grid { Margin = new Thickness(0, 1.5, 0, 1.5) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var k = new TextBlock
        {
            Text = libelle,
            Foreground = (Brush)Application.Current.Resources["BrosseMuet"],
            FontSize = 12
        };
        var v = new TextBlock
        {
            Text = valeur,
            FontFamily = (FontFamily)Application.Current.Resources["PoliceMono"],
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        v.Foreground = (Brush)(niveau switch
        {
            "good" => Application.Current.Resources["BrosseBon"],
            "hot" => Application.Current.Resources["BrosseChaud"],
            "crit" => Application.Current.Resources["BrosseCritique"],
            _ => Application.Current.Resources["BrosseTexte"]
        });

        Grid.SetColumn(k, 0);
        Grid.SetColumn(v, 1);
        g.Children.Add(k);
        g.Children.Add(v);
        return g;
    }

    /// <summary>Une ligne de temperature avec sa barre de seuil.</summary>
    private static StackPanel LigneTemp(TempRow t)
    {
        var p = new StackPanel { Margin = new Thickness(0, 1.5, 0, 1.5) };
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var k = new TextBlock
        {
            Text = t.Label,
            Foreground = (Brush)Application.Current.Resources["BrosseMuet"],
            FontSize = 12
        };

        string niveau = t.Value is null ? "" : t.Value >= t.Crit ? "crit" : t.Value >= t.Warn ? "hot" : "good";
        var v = new TextBlock
        {
            Text = t.Value is null ? "—" : $"{t.Value:0.#}°",
            FontFamily = (FontFamily)Application.Current.Resources["PoliceMono"],
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        v.Foreground = (Brush)(niveau switch
        {
            "crit" => Application.Current.Resources["BrosseCritique"],
            "hot" => Application.Current.Resources["BrosseChaud"],
            "good" => Application.Current.Resources["BrosseBon"],
            _ => Application.Current.Resources["BrosseTexte"]
        });

        Grid.SetColumn(k, 0);
        Grid.SetColumn(v, 1);
        g.Children.Add(k);
        g.Children.Add(v);
        p.Children.Add(g);

        var barre = new ProgressBar
        {
            Style = (Style)Application.Current.Resources["Jauge"],
            Height = 4,
            Margin = new Thickness(0, 2, 0, 0),
            Value = t.Value ?? 0
        };
        barre.Foreground = (Brush)(niveau switch
        {
            "crit" => Application.Current.Resources["BrosseCritique"],
            "hot" => Application.Current.Resources["BrosseChaud"],
            "good" => Application.Current.Resources["BrosseBon"],
            _ => Application.Current.Resources["BrosseMuet"]
        });
        p.Children.Add(barre);
        return p;
    }

    private static void Remplir(Panel cible, IEnumerable<(string libelle, string valeur)> items)
    {
        cible.Children.Clear();
        foreach (var (libelle, valeur) in items)
            cible.Children.Add(Ligne(libelle, valeur));
    }

    // ==================================================== rafraichissement
    private void Rafraichir()
    {
        var s = _moteur.Data;

        // ---- barre du haut ----
        NomMachine.Text = s.Hostname;
        NomSysteme.Text = s.Os;
        UptimeHaut.Text = MonitorEngine.FormaterDuree(s.Uptime);
        DerniereMaj.Text = "sync " + DateTime.Now.ToString("HH:mm:ss");
        EtatTexte.Text = "en direct";
        Voyant.Fill = (Brush)Application.Current.Resources["BrosseBon"];

        // ---- machine ----
        MachineOs.Text = s.Os;
        Remplir(LignesMachine, new[]
        {
            ("Processeur", s.CpuModel),
            ("Threads", s.CpuThreads.ToString()),
            ("Carte mère", s.Motherboard),
            ("Uptime", MonitorEngine.FormaterDuree(s.Uptime)),
            ("Démarré", s.BootTime.ToString("dd/MM/yyyy HH:mm")),
            ("Adresse IP", s.Ip),
        });

        // ---- etat general ----
        VerdictSante.Text = s.HealthLabel;
        VerdictSante.Foreground = (Brush)(s.HealthClass switch
        {
            "crit" => Application.Current.Resources["BrosseCritique"],
            "hot" => Application.Current.Resources["BrosseChaud"],
            "good" => Application.Current.Resources["BrosseBon"],
            _ => Application.Current.Resources["BrosseMuet"]
        });
        LignesSante.Children.Clear();
        foreach (var l in s.Health)
            LignesSante.Children.Add(Ligne(l.Label, l.Value, l.Level));

        // ---- processus (nom, cpu, ram) ----
        LignesProcessus.Children.Clear();
        foreach (var p in s.Processes)
        {
            var g = new Grid { Margin = new Thickness(0, 1.5, 0, 1.5) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });

            var nom = new TextBlock
            {
                Text = p.Name,
                Foreground = (Brush)Application.Current.Resources["BrosseMuet"],
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var cpu = new TextBlock
            {
                Text = $"{p.Cpu:0.#}%",
                FontFamily = (FontFamily)Application.Current.Resources["PoliceMono"],
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            var ram = new TextBlock
            {
                Text = $"{p.MemGb:0.#} G",
                FontFamily = (FontFamily)Application.Current.Resources["PoliceMono"],
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            Grid.SetColumn(nom, 0); Grid.SetColumn(cpu, 1); Grid.SetColumn(ram, 2);
            g.Children.Add(nom); g.Children.Add(cpu); g.Children.Add(ram);
            LignesProcessus.Children.Add(g);
        }

        // ---- jeu ----
        NomJeu.Text = s.Game ?? "aucun jeu";
        ValeurFps.Text = s.Fps?.ToString() ?? "—";
        TempsImage.Text = s.FrameTimeMs is null ? "— ms" : $"{s.FrameTimeMs:0.00} ms";
        BornesFps.Text = $"{s.FpsMin?.ToString() ?? "—"} – {s.FpsMax?.ToString() ?? "—"} FPS";
        Low1.Text = s.FpsLow1?.ToString() ?? "—";
        Low01.Text = s.FpsLow01?.ToString() ?? "—";
        FpsWatt.Text = s.FpsPerWatt is null ? "—" : $"{s.FpsPerWatt:0.00}";

        // ---- reseau ----
        QualiteReseau.Text = s.PacketLoss > 2 ? "Mauvais"
                           : s.PacketLoss > 0.5 ? "Moyen" : "Excellent";
        Remplir(LignesReseau, new[]
        {
            ("Interface", s.NetInterface),
            ("Adresse IP", s.Ip),
            ("Passerelle", s.Gateway),
            ("DNS", s.Dns),
            ("Connexions", s.TcpConnections.ToString()),
            ("Paquets perdus", $"{s.PacketLoss:0.#} %"),
            ("Débit", $"↑ {s.NetUpMbps:0.#} Mb/s   ↓ {s.NetDownMbps:0.#}"),
        });

        CourbeReseau.Values = s.NetDownHistory;
        CourbeReseau.Second = s.NetUpHistory;
        double pic = Math.Max(10, Math.Max(s.NetDownHistory.DefaultIfEmpty(0).Max(),
                                           s.NetUpHistory.DefaultIfEmpty(0).Max()));
        CourbeReseau.Max = Math.Ceiling(pic / 10) * 10;

        // ---- latence ----
        CiblePing.Text = "→ " + s.PingTarget;
        ValeurPing.Text = s.Ping?.ToString() ?? "—";
        var pinceauPing = (Brush)(s.Ping >= 60 ? Application.Current.Resources["BrosseCritique"]
                                : s.Ping >= 30 ? Application.Current.Resources["BrosseChaud"]
                                               : Application.Current.Resources["BrosseBon"]);
        ValeurPing.Foreground = pinceauPing;
        BarrePing.Value = Math.Min(100, s.Ping ?? 0);
        BarrePing.Foreground = pinceauPing;

        // Les serveurs sont affiches cote a cote, espaces : chaque entree
        // porte une marge a droite, sinon les noms se collent.
        LignesPing.Children.Clear();
        foreach (var p in s.PingServers)
        {
            string niveau = p.Ping is null ? ""
                          : p.Ping > 45 ? "crit"
                          : p.Ping > 30 ? "hot" : "good";

            var ligne = Ligne(p.Name, $"{p.Ping?.ToString() ?? "—"} ms", niveau);
            ligne.Margin = new Thickness(0, 0, 22, 0);
            ligne.MinWidth = 200;
            LignesPing.Children.Add(ligne);
        }

        // ---- processeur ----
        AnneauCpu.Value = s.CpuPercent;
        ModeleCpu.Text = s.CpuModel;
        TempsCpu.Children.Clear();
        TempsCpu.Children.Add(LigneTemp(new TempRow
        { Label = "Tctl/Tdie", Value = s.CpuTempC > 0 ? s.CpuTempC : null, Warn = 80, Crit = 90 }));
        if (s.CpuCcdTempC > 0)
            TempsCpu.Children.Add(LigneTemp(new TempRow
            { Label = "CCD1 Tdie", Value = s.CpuCcdTempC, Warn = 78, Crit = 88 }));
        Remplir(InfosCpu, new[]
        {
            ("Fréquence", s.CpuClockGhz > 0 ? $"{s.CpuClockGhz:0.00} GHz" : "—"),
            ("Consommation", s.CpuPptW > 0 ? $"{s.CpuPptW:0.#} W" : "—"),
        });

        // ---- carte graphique ----
        AnneauGpu.Value = s.GpuPercent;
        ModeleGpu.Text = s.GpuName;
        TempsGpu.Children.Clear();
        TempsGpu.Children.Add(LigneTemp(new TempRow
        { Label = "GPU core", Value = s.GpuTempC > 0 ? s.GpuTempC : null, Warn = 78, Crit = 85 }));
        if (s.GpuMemTempC > 0)
            TempsGpu.Children.Add(LigneTemp(new TempRow
            { Label = "Mémoire GDDR7", Value = s.GpuMemTempC, Warn = 90, Crit = 100 }));
        Remplir(InfosGpu, new[]
        {
            ("Puissance", s.GpuWatt > 0 ? $"{s.GpuWatt:0} / {s.GpuWattLimit:0} W" : "—"),
            ("Fréquence", s.GpuClockGhz > 0 ? $"{s.GpuClockGhz:0.00} GHz" : "—"),
            ("VRAM", s.VramTotalGb > 0 ? $"{s.VramUsedGb:0.#} / {s.VramTotalGb:0} Go" : "—"),
        });

        // ---- memoire ----
        AnneauRam.Value = s.RamPercent;
        EtiquetteRam.Text = s.RamClockMts > 0 ? $"{s.RamClockMts} MT/s" : "";
        TempsRam.Children.Clear();
        TempsRam.Children.Add(LigneTemp(new TempRow
        { Label = "DIMM #1", Value = s.RamTempC > 0 ? s.RamTempC : null, Warn = 55, Crit = 70 }));
        Remplir(InfosRam, new[]
        {
            ("Utilisée", $"{s.RamUsedGb:0.#} / {s.RamTotalGb:0} Go"),
            ("Swap", $"{s.SwapPercent:0} %"),
        });

        // ---- bandeau d'alerte ----
        var alertes = new List<string>();
        if (s.CpuTempC >= 90) alertes.Add($"CPU {s.CpuTempC:0.#} °C");
        else if (s.CpuTempC >= 80) alertes.Add($"CPU chaud {s.CpuTempC:0.#} °C");
        if (s.GpuTempC >= 85) alertes.Add($"GPU {s.GpuTempC:0.#} °C");
        if (s.GpuMemTempC >= 100) alertes.Add($"Mémoire GPU {s.GpuMemTempC:0.#} °C");
        if (s.PacketLoss > 2) alertes.Add($"Perte de paquets {s.PacketLoss:0.#} %");

        if (alertes.Count > 0)
        {
            bool grave = s.CpuTempC >= 90 || s.GpuTempC >= 85 || s.GpuMemTempC >= 100 || s.PacketLoss > 2;
            TexteAlerte.Text = string.Join("   |   ", alertes);
            BandeauAlerte.Background = new SolidColorBrush(
                grave ? Color.FromRgb(0x2A, 0x14, 0x14) : Color.FromRgb(0x2A, 0x22, 0x10));
            BandeauAlerte.BorderBrush = (Brush)(grave
                ? Application.Current.Resources["BrosseCritique"]
                : Application.Current.Resources["BrosseChaud"]);
            TexteAlerte.Foreground = new SolidColorBrush(
                grave ? Color.FromRgb(0xFF, 0xC0, 0xC0) : Color.FromRgb(0xF0, 0xD7, 0x9A));
            BandeauAlerte.Visibility = Visibility.Visible;
        }
        else
        {
            BandeauAlerte.Visibility = Visibility.Collapsed;
        }
    }

    // ==================================================== palette de couleurs
    /// <summary>
    /// Construit les pastilles une seule fois. Le bouton porte toujours sa
    /// propre teinte : on le retrouve par sa couleur, et non par un etat
    /// qu'on ecraserait en changeant de theme.
    /// </summary>
    private void ConstruirePastilles()
    {
        Pastilles.Children.Clear();
        foreach (var hex in _palette)
        {
            var b = new Button
            {
                Style = (Style)Application.Current.Resources["Pastille"],
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)),
                ToolTip = hex
            };
            string capture = hex;
            b.Click += (_, _) => AppliquerCouleur(capture);
            Pastilles.Children.Add(b);
        }
    }

    /// <summary>Marque la pastille active, sans reconstruire la liste.</summary>
    private void MarquerPastilleActive()
    {
        foreach (var enfant in Pastilles.Children)
        {
            if (enfant is not Button b) continue;
            if (b.Background is not SolidColorBrush sb) continue;
            bool active = sb.Color == (Color)ColorConverter.ConvertFromString(_couleurChoisie);
            b.Tag = active ? "choisi" : null;
            b.InvalidateVisual();
        }
    }

    /// <summary>
    /// Le fichier de reglages vit dans %APPDATA%\XeneonMonitor : un dossier
    /// stable, qui survit aux nettoyages de Visual Studio et aux mises a jour
    /// de l'application. Le placer a cote du binaire le faisait disparaitre a
    /// chaque regeneration.
    /// </summary>
    private static string CheminReglages()
    {
        string dossier = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "XeneonMonitor");
        System.IO.Directory.CreateDirectory(dossier);
        return System.IO.Path.Combine(dossier, "reglages.txt");
    }

    private void ChargerCouleur()
    {
        try
        {
            string chemin = CheminReglages();
            if (!System.IO.File.Exists(chemin)) return;
            string lu = System.IO.File.ReadAllText(chemin).Trim();
            if (lu.Length == 7 && lu.StartsWith('#')) AppliquerCouleur(lu, enregistrer: false);
        }
        catch { }
    }

    private void EnregistrerCouleur()
    {
        try
        {
            System.IO.File.WriteAllText(CheminReglages(), _couleurChoisie);
        }
        catch { }
    }

    /// <summary>
    /// Applique la teinte aux cadres, separateurs et boutons de la fenetre.
    /// Les seuils (vert, ambre, rouge) ne suivent pas : ils gardent leur sens.
    /// </summary>
    private void AppliquerCouleur(string hex, bool enregistrer = true)
    {
        try
        {
            var couleur = (Color)ColorConverter.ConvertFromString(hex);
            _couleurChoisie = hex;
            var brosse = new SolidColorBrush(couleur);
            Application.Current.Resources["BrosseBord"] = brosse;

            // On ne cherche plus les cadres par leur couleur : une fois
            // changees, ils ne correspondaient plus a l'orange d'origine et
            // restaient figes. On liste tous les cadres concernes, a chaque fois.
            foreach (var t in Trouver<Border>(this))
            {
                if (t.Style == Application.Current.Resources["Tuile"] as Style)
                {
                    t.BorderBrush = brosse;
                    continue;
                }
                // Toute bordure fine de la fenetre suit la teinte : les petites
                // tuiles de statistiques, le panneau de couleur, et les pastilles
                // de la barre du haut, qui n'ont pas le meme fond que les tuiles.
                if (t.BorderThickness == new Thickness(1)
                    && t.BorderBrush is SolidColorBrush
                    && t.Background is SolidColorBrush)
                {
                    t.BorderBrush = brosse;
                }
            }

            // les traits de separation et les rectangles decoratifs
            foreach (var r in Trouver<Rectangle>(this))
                if (r.Fill is SolidColorBrush rf && rf.Color == Color.FromRgb(0xFF, 0x55, 0x00))
                    r.Fill = brosse;

            ApercuCouleur.Color = couleur;
            ChampCouleur.Text = hex;

            MarquerPastilleActive();
            InvalidateVisual();
            if (enregistrer) EnregistrerCouleur();
        }
        catch { }
    }

    private static IEnumerable<T> Trouver<T>(DependencyObject racine) where T : DependencyObject
    {
        int n = VisualTreeHelper.GetChildrenCount(racine);
        for (int i = 0; i < n; i++)
        {
            var enfant = VisualTreeHelper.GetChild(racine, i);
            if (enfant is T t) yield return t;
            foreach (var sous in Trouver<T>(enfant)) yield return sous;
        }
    }

    private void BoutonPalette_Click(object sender, RoutedEventArgs e)
    {
        PanneauPalette.Visibility = PanneauPalette.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void ChampCouleur_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        string v = ChampCouleur.Text.Trim();
        if (!v.StartsWith('#')) v = "#" + v;
        if (v.Length == 7) AppliquerCouleur(v.ToUpperInvariant());
    }

    private void BoutonFermer_Click(object sender, RoutedEventArgs e)
    {
        _moteur.Dispose();
        Application.Current.Shutdown();
    }
}
