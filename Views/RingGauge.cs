using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace XeneonMonitor.Views;

/// <summary>
/// Anneau de pourcentage : sillon sombre, zones de seuil discretes,
/// arc de valeur colore et valeur au centre. Reprend le dessin de la
/// version HTML, mais dessine directement en WPF : plus de SVG, plus de
/// transition a attendre, la valeur suit la mesure sans decalage.
/// </summary>
public sealed class RingGauge : Control
{
    static RingGauge()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(RingGauge),
            new FrameworkPropertyMetadata(typeof(RingGauge)));
    }

    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(double), typeof(RingGauge),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Seuil au-dela duquel la zone passe a l'ambre.</summary>
    public static readonly DependencyProperty WarnProperty =
        DependencyProperty.Register(nameof(Warn), typeof(double), typeof(RingGauge),
            new FrameworkPropertyMetadata(60.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Seuil au-dela duquel la zone passe au rouge.</summary>
    public static readonly DependencyProperty CritProperty =
        DependencyProperty.Register(nameof(Crit), typeof(double), typeof(RingGauge),
            new FrameworkPropertyMetadata(85.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.Register(nameof(Label), typeof(string), typeof(RingGauge),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Warn { get => (double)GetValue(WarnProperty); set => SetValue(WarnProperty, value); }
    public double Crit { get => (double)GetValue(CritProperty); set => SetValue(CritProperty, value); }
    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 8) return;

        var centre = new Point(ActualWidth / 2, ActualHeight / 2);
        double rayon = (size / 2) - 8;
        double epaisseur = Math.Max(6, size * 0.10);

        // sillon
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromRgb(0x14, 0x15, 0x18)),
                                     epaisseur), centre, rayon, rayon);

        // zones de seuil : vert jusqu'a Warn, ambre jusqu'a Crit, rouge au-dela
        DessinerArc(dc, centre, rayon, epaisseur, 0, Warn, Color.FromRgb(0x18, 0x3A, 0x29));
        DessinerArc(dc, centre, rayon, epaisseur, Warn, Crit, Color.FromRgb(0x3A, 0x31, 0x16));
        DessinerArc(dc, centre, rayon, epaisseur, Crit, 100, Color.FromRgb(0x3A, 0x1C, 0x1D));

        // arc de valeur
        double v = Math.Max(0, Math.Min(100, Value));
        Color couleur = v >= Crit ? Color.FromRgb(0xE9, 0x5C, 0x5C)
                      : v >= Warn ? Color.FromRgb(0xE2, 0xB2, 0x3E)
                                  : Color.FromRgb(0x47, 0xD1, 0x6C);
        if (v > 0) DessinerArc(dc, centre, rayon, epaisseur, 0, v, couleur);

        // graduations aux quarts
        var pinceauGrad = new Pen(new SolidColorBrush(Color.FromRgb(0x3A, 0x3B, 0x40)), 1.5);
        for (int i = 0; i < 4; i++)
        {
            double angle = -90 + i * 90;
            double rad = angle * Math.PI / 180;
            var p1 = new Point(centre.X + (rayon + epaisseur / 2 + 2) * Math.Cos(rad),
                               centre.Y + (rayon + epaisseur / 2 + 2) * Math.Sin(rad));
            var p2 = new Point(centre.X + (rayon + epaisseur / 2 + 6) * Math.Cos(rad),
                               centre.Y + (rayon + epaisseur / 2 + 6) * Math.Sin(rad));
            dc.DrawLine(pinceauGrad, p1, p2);
        }

        // valeur au centre
        var texte = new FormattedText(
            v.ToString("0", CultureInfo.InvariantCulture),
            CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal,
                         FontWeights.Bold, FontStretches.Normal),
            size * 0.34, new SolidColorBrush(Colors.White), 96);

        dc.DrawText(texte, new Point(centre.X - texte.Width / 2,
                                     centre.Y - texte.Height / 2 - 2));

        var petit = new FormattedText(
            "%", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal,
                         FontWeights.Normal, FontStretches.Normal),
            size * 0.13, new SolidColorBrush(Color.FromRgb(0x8C, 0x8D, 0x92)), 96);
        dc.DrawText(petit, new Point(centre.X - petit.Width / 2,
                                     centre.Y + size * 0.10));
    }

    /// <summary>Trace un arc de 0 a 100 %, en partant du haut et dans le sens horaire.</summary>
    private static void DessinerArc(DrawingContext dc, Point centre, double rayon,
                                    double epaisseur, double depuis, double jusqua, Color couleur)
    {
        if (jusqua <= depuis) return;

        double a0 = (-90 + depuis * 3.6) * Math.PI / 180;
        double a1 = (-90 + jusqua * 3.6) * Math.PI / 180;

        var p0 = new Point(centre.X + rayon * Math.Cos(a0), centre.Y + rayon * Math.Sin(a0));
        var p1 = new Point(centre.X + rayon * Math.Cos(a1), centre.Y + rayon * Math.Sin(a1));

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(p0, false, false);
            ctx.ArcTo(p1, new Size(rayon, rayon), 0,
                      jusqua - depuis > 50, SweepDirection.Clockwise, true, false);
        }
        geo.Freeze();

        dc.DrawGeometry(null, new Pen(new SolidColorBrush(couleur), epaisseur) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, geo);
    }
}
