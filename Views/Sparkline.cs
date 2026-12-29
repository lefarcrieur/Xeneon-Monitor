using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace XeneonMonitor.Views;

/// <summary>
/// Courbe d'historique : une ligne fine avec un degrade sous elle, dessinee
/// directement. Elle se met a jour au rythme des mesures, sans animation ni
/// attente, ce qui la rend fluide meme quand un jeu tourne.
/// </summary>
public sealed class Sparkline : Control
{
    static Sparkline()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(Sparkline),
            new FrameworkPropertyMetadata(typeof(Sparkline)));
    }

    public static readonly DependencyProperty ValuesProperty =
        DependencyProperty.Register(nameof(Values), typeof(IEnumerable<double>), typeof(Sparkline),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Plafond de l'echelle verticale.</summary>
    public static readonly DependencyProperty MaxProperty =
        DependencyProperty.Register(nameof(Max), typeof(double), typeof(Sparkline),
            new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Trace une deuxieme courbe, plus fine, quand elle est fournie.</summary>
    public static readonly DependencyProperty SecondProperty =
        DependencyProperty.Register(nameof(Second), typeof(IEnumerable<double>), typeof(Sparkline),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LineColorProperty =
        DependencyProperty.Register(nameof(LineColor), typeof(Color), typeof(Sparkline),
            new FrameworkPropertyMetadata(Color.FromRgb(0x47, 0xD1, 0x6C),
                FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SecondColorProperty =
        DependencyProperty.Register(nameof(SecondColor), typeof(Color), typeof(Sparkline),
            new FrameworkPropertyMetadata(Color.FromRgb(0x3F, 0xA9, 0xFF),
                FrameworkPropertyMetadataOptions.AffectsRender));

    public IEnumerable<double>? Values
    {
        get => (IEnumerable<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }
    public IEnumerable<double>? Second
    {
        get => (IEnumerable<double>?)GetValue(SecondProperty);
        set => SetValue(SecondProperty, value);
    }
    public double Max { get => (double)GetValue(MaxProperty); set => SetValue(MaxProperty, value); }
    public Color LineColor { get => (Color)GetValue(LineColorProperty); set => SetValue(LineColorProperty, value); }
    public Color SecondColor { get => (Color)GetValue(SecondColorProperty); set => SetValue(SecondColorProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 4 || h <= 4) return;

        // grille discrete, trois lignes
        var pinceauGrille = new Pen(new SolidColorBrush(Color.FromArgb(24, 0x6E, 0x82, 0x9B)), 1);
        for (int i = 1; i <= 3; i++)
        {
            double y = h * i / 4;
            dc.DrawLine(pinceauGrille, new Point(0, y), new Point(w, y));
        }

        Dessiner(dc, Values, LineColor, w, h, remplir: true);
        if (Second is not null)
            Dessiner(dc, Second, SecondColor, w, h, remplir: false);
    }

    private void Dessiner(DrawingContext dc, IEnumerable<double>? serie, Color couleur,
                          double w, double h, bool remplir)
    {
        if (serie is null) return;
        var valeurs = serie.ToArray();
        if (valeurs.Length < 2) return;

        double max = Math.Max(1, Max);
        var points = new Point[valeurs.Length];
        for (int i = 0; i < valeurs.Length; i++)
        {
            double v = Math.Max(0, Math.Min(max, valeurs[i]));
            points[i] = new Point(
                w * i / (valeurs.Length - 1),
                h - (h - 2) * v / max - 1);
        }

        // remplissage doux sous la courbe
        if (remplir)
        {
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(new Point(points[0].X, h), true, true);
                foreach (var p in points) ctx.LineTo(p, true, false);
                ctx.LineTo(new Point(points[^1].X, h), true, false);
            }
            geo.Freeze();
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(28, couleur.R, couleur.G, couleur.B)),
                            null, geo);
        }

        var ligne = new StreamGeometry();
        using (var ctx = ligne.Open())
        {
            ctx.BeginFigure(points[0], false, false);
            for (int i = 1; i < points.Length; i++) ctx.LineTo(points[i], true, false);
        }
        ligne.Freeze();
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(couleur), 1.6), ligne);
    }
}
