// What is drawn by hand: steel plates, the tape with the sound of each recording, and the small levels.
// The plates come from Ram-Ming and Sys-Torming (MIT, ATLAS-XV), so that the three look like a family.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace RecKoning
{
    /// <summary>A text in the window: {a:S 'English|Greek'}</summary>
    [MarkupExtensionReturnType(typeof(string))]
    public sealed class S : MarkupExtension
    {
        readonly string both;
        public S(string both) { this.both = both; }
        public override object ProvideValue(IServiceProvider p) { return L.T(both); }
    }

    static class Paint
    {
        public static readonly Brush Ink = B("#F2F5F7"), Dim = B("#9AA8B5"), Rec = B("#FF4053"), Playing = B("#4FA3DA"), Plate = B("#151B21"), Steel = B("#222B34"), Line = B("#2C3742"), Calm = B("#39434D"), Warn = B("#FFC15A");
        public static readonly Typeface Semi = new Typeface(new FontFamily("Bahnschrift, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.SemiCondensed);
        public static readonly Typeface Plain = new Typeface(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        static readonly Typeface Glyphs = new Typeface(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        public static Brush B(string s) { SolidColorBrush b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(s)); b.Freeze(); return b; }

        public static FormattedText T(Visual v, string s, Typeface f, double size, Brush b, double width)
        {
            FormattedText t = new FormattedText(s, L.Culture, FlowDirection.LeftToRight, f, size, b, VisualTreeHelper.GetDpi(v).PixelsPerDip);
            t.MaxLineCount = 1;
            t.Trimming = TextTrimming.CharacterEllipsis;
            t.MaxTextWidth = Math.Max(1, width);
            return t;
        }

        /// <summary>A plate with two corners cut off, like armour.</summary>
        public static Geometry Cut(Rect r, double cut)
        {
            cut = Math.Max(0, Math.Min(cut, Math.Min(r.Width, r.Height) * 0.45));
            StreamGeometry g = new StreamGeometry();
            using (StreamGeometryContext c = g.Open())
            {
                c.BeginFigure(new Point(r.Left, r.Top), true, true);
                c.PolyLineTo(new[] { new Point(r.Right - cut, r.Top), new Point(r.Right, r.Top + cut), r.BottomRight, new Point(r.Left + cut, r.Bottom), new Point(r.Left, r.Bottom - cut) }, true, true);
            }
            g.Freeze();
            return g;
        }

        /// <summary>A sign on a small plate, for what has no icon of its own.</summary>
        public static ImageSource Glyph(string sign)
        {
            FormattedText t = new FormattedText(sign, L.Culture, FlowDirection.LeftToRight, Glyphs, 15, Ink, 1.0);
            DrawingGroup g = new DrawingGroup();
            g.Children.Add(new GeometryDrawing(B("#33404C"), null, Cut(new Rect(0, 0, 28, 28), 7)));
            g.Children.Add(new GeometryDrawing(Ink, null, t.BuildGeometry(new Point((28 - t.Width) / 2, (28 - t.Height) / 2))));
            DrawingImage image = new DrawingImage(g);
            image.Freeze();
            return image;
        }

        /// <summary>Turns a linear level into 0..1 the way ears judge it: -50 dB is empty, 0 dB is full.</summary>
        public static double Loudness(double level)
        {
            return level <= 0.0032 ? 0 : Math.Min(1, 1 + 20 * Math.Log10(level) / 50);
        }
    }

    public sealed class Plate : Decorator
    {
        public static readonly DependencyProperty FillProperty = DependencyProperty.Register("Fill", typeof(Brush), typeof(Plate), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty CutProperty = DependencyProperty.Register("Cut", typeof(double), typeof(Plate), new FrameworkPropertyMetadata(10.0, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty EdgeProperty = DependencyProperty.Register("Edge", typeof(Brush), typeof(Plate), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public Brush Fill { get { return (Brush)GetValue(FillProperty); } set { SetValue(FillProperty, value); } }
        public double Cut { get { return (double)GetValue(CutProperty); } set { SetValue(CutProperty, value); } }
        public Brush Edge { get { return (Brush)GetValue(EdgeProperty); } set { SetValue(EdgeProperty, value); } }
        protected override void OnRender(DrawingContext d)
        {
            Rect r = new Rect(RenderSize);
            if (Edge != null && r.Width > 4 && r.Height > 4) r.Inflate(-1, -1);
            d.DrawGeometry(Fill, Edge == null ? null : new Pen(Edge, 2), Paint.Cut(r, Cut));
        }
    }

    /// <summary>How loud an application is now.</summary>
    public sealed class Meter : FrameworkElement
    {
        public static readonly DependencyProperty LevelProperty = DependencyProperty.Register("Level", typeof(double), typeof(Meter), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty FillProperty = DependencyProperty.Register("Fill", typeof(Brush), typeof(Meter), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public double Level { get { return (double)GetValue(LevelProperty); } set { SetValue(LevelProperty, value); } }
        public Brush Fill { get { return (Brush)GetValue(FillProperty); } set { SetValue(FillProperty, value); } }
        protected override void OnRender(DrawingContext d)
        {
            d.DrawRectangle(Paint.Line, null, new Rect(RenderSize));
            if (Level > 0) d.DrawRectangle(Fill, null, new Rect(0, 0, ActualWidth * Math.Min(1, Level), ActualHeight));
        }
    }

    /// <summary>One lane for each file, with the last seconds of its sound: grey while waiting, red while it is recorded.</summary>
    public sealed class Tape : FrameworkElement
    {
        const double Bar = 3, Gap = 2;
        const int Kept = 800, MostLanes = 5;

        sealed class Lane { public string Key, Name; public readonly List<double> Levels = new List<double>(); public readonly List<bool> Red = new List<bool>(); }
        List<Lane> lanes = new List<Lane>();
        string empty = "";

        public string Empty { set { empty = value; InvalidateVisual(); } }

        /// <summary>The lanes to show, by key and name. Those that stay keep their sound.</summary>
        internal void Show(IList<KeyValuePair<string, string>> wanted)
        {
            if (wanted.Select(w => w.Key).SequenceEqual(lanes.Select(l => l.Key))) return;
            lanes = wanted.Select(w => lanes.FirstOrDefault(l => l.Key == w.Key) ?? new Lane { Key = w.Key, Name = w.Value }).ToList();
            InvalidateVisual();
        }

        /// <summary>The next moment: one level (0..1) for each lane.</summary>
        internal void Push(IList<double> levels, bool recording)
        {
            for (int i = 0; i < lanes.Count && i < levels.Count; i++)
            {
                lanes[i].Levels.Add(levels[i]);
                lanes[i].Red.Add(recording);
                if (lanes[i].Levels.Count > Kept) { lanes[i].Levels.RemoveAt(0); lanes[i].Red.RemoveAt(0); }
            }
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext d)
        {
            if (lanes.Count == 0)
            {
                d.DrawGeometry(Paint.Plate, null, Paint.Cut(new Rect(RenderSize), 14));
                FormattedText t = Paint.T(this, empty, Paint.Plain, 14, Paint.Dim, ActualWidth - 40);
                d.DrawText(t, new Point((ActualWidth - t.Width) / 2, (ActualHeight - t.Height) / 2));
                return;
            }

            int shown = Math.Min(lanes.Count, MostLanes);
            double space = shown > 1 ? 4 : 0, height = (ActualHeight - space * (shown - 1)) / shown;
            for (int i = 0; i < shown; i++)
            {
                Lane lane = lanes[i];
                Rect r = new Rect(0, i * (height + space), ActualWidth, height);
                d.DrawGeometry(Paint.Plate, null, Paint.Cut(r, 12));

                double nameWidth = Math.Min(170, r.Width * 0.3), left = nameWidth + 22, right = r.Right - 16, middle = r.Top + r.Height / 2;
                string name = i == MostLanes - 1 && lanes.Count > MostLanes ? L.F("and {0} more|και άλλα {0}", lanes.Count - MostLanes + 1) : lane.Name;
                FormattedText t = Paint.T(this, name, Paint.Semi, 15, Paint.Ink, nameWidth);
                d.DrawText(t, new Point(14, middle - t.Height / 2));

                double tallest = r.Height - 16;
                for (int n = lane.Levels.Count - 1; n >= 0; n--)
                {
                    double x = right - (lane.Levels.Count - n) * (Bar + Gap);
                    if (x < left) break;
                    double h = Math.Max(2, tallest * lane.Levels[n]);
                    d.DrawRectangle(lane.Red[n] ? Paint.Rec : B(lane.Levels[n]), null, new Rect(x, middle - h / 2, Bar, h));
                }
            }
        }

        static Brush B(double level) { return level > 0 ? Paint.Dim : Paint.Calm; }
    }
}
