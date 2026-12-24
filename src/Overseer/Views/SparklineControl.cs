using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Overseer.Monitor;

namespace Overseer.Views;

public sealed class SparklineControl : Control
{
    public static readonly StyledProperty<Sparkline?> SparkProperty =
        AvaloniaProperty.Register<SparklineControl, Sparkline?>(nameof(Spark));

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<SparklineControl, IBrush?>(nameof(Stroke), Brushes.SteelBlue);

    public static readonly StyledProperty<IBrush?> FillProperty =
        AvaloniaProperty.Register<SparklineControl, IBrush?>(nameof(Fill), new SolidColorBrush(Color.Parse("#332C6ECB")));

    static SparklineControl()
    {
        AffectsRender<SparklineControl>(SparkProperty, StrokeProperty, FillProperty);
    }

    public Sparkline? Spark
    {
        get => GetValue(SparkProperty);
        set => SetValue(SparkProperty, value);
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var spark = Spark;
        if (spark is null || spark.Points.Count < 2)
        {
            return;
        }

        var scaleX = Bounds.Width / 260.0;
        var scaleY = Bounds.Height / 44.0;
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            var started = false;
            for (var i = 0; i < spark.Points.Count; i++)
            {
                var p = spark.Points[i];
                var pt = new Point(p.X * scaleX, p.Y * scaleY);
                if (!started || (i < spark.Holes.Count && spark.Holes[i]))
                {
                    ctx.BeginFigure(pt, false);
                    started = true;
                }
                else
                {
                    ctx.LineTo(pt);
                }
            }
        }

        var pen = new Pen(Stroke ?? Brushes.SteelBlue, 1.6);
        context.DrawGeometry(null, pen, geo);

        if (Fill is not null)
        {
            var fill = new StreamGeometry();
            using (var ctx = fill.Open())
            {
                var runStart = 0;
                for (var i = 1; i <= spark.Points.Count; i++)
                {
                    var hole = i < spark.Points.Count && i < spark.Holes.Count && spark.Holes[i];
                    if (i == spark.Points.Count || hole)
                    {
                        if (i - runStart >= 2)
                        {
                            var first = spark.Points[runStart];
                            ctx.BeginFigure(new Point(first.X * scaleX, first.Y * scaleY), true);
                            for (var j = runStart + 1; j < i; j++)
                            {
                                ctx.LineTo(new Point(spark.Points[j].X * scaleX, spark.Points[j].Y * scaleY));
                            }

                            ctx.LineTo(new Point(spark.Points[i - 1].X * scaleX, Bounds.Height - 2));
                            ctx.LineTo(new Point(first.X * scaleX, Bounds.Height - 2));
                            ctx.EndFigure(true);
                        }

                        runStart = i;
                    }
                }
            }

            context.DrawGeometry(Fill, null, fill);
            context.DrawGeometry(null, pen, geo);
        }
    }
}
