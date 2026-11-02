using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using StutterScope.Bridge;

namespace StutterScope.App.Views;

/// <summary>
/// Lane timeline drawn with plain shapes (no renderer dependency):
/// lane 0 hitches/crashes/markers, lane 1 per-process CPU, lane 2 DPC, lane 3 cursor activity.
/// </summary>
public sealed partial class TimelineControl : UserControl
{
    private LaneDto _data = new();
    private long _rangeMs = 600_000;

    public event Action<long>? HitchSelected;

    public TimelineControl()
    {
        InitializeComponent();
    }

    public bool HasData => _data.Buckets.Length > 0 || _data.Cpu.Length > 0;

    public void Render(LaneDto data)
    {
        _data = data;
        Draw();
    }

    private void OnRangeChanged(object sender, SelectionChangedEventArgs e)
    {
        // SelectedIndex in XAML fires this during InitializeComponent,
        // before the named fields are assigned — bail out.
        if (Canvas is null)
        {
            return;
        }
        _rangeMs = RangeBox.SelectedIndex switch
        {
            0 => 60_000,
            1 => 600_000,
            _ => 3_600_000,
        };
        Draw();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => Draw();

    private static SolidColorBrush Brush(byte a, byte r, byte g, byte b) =>
        new(Microsoft.UI.ColorHelper.FromArgb(a, r, g, b));

    private static readonly Dictionary<string, SolidColorBrush> ProcessColors = new();

    private static SolidColorBrush ColorFor(string process)
    {
        if (ProcessColors.TryGetValue(process, out var cached))
        {
            return cached;
        }

        var hash = 17;
        foreach (var ch in process)
        {
            hash = (hash * 31 + ch) & 0xFFFFFF;
        }
        var hue = hash % 360;
        // convert HSV-ish to RGB (full saturation, medium value)
        var c = new byte[3];
        var sector = hue / 60;
        var rem = (byte)((hash % 60) * 255 / 60);
        switch (sector)
        {
            case 0: c = new byte[] { (byte)(120 + rem / 2), (byte)(80 + rem), 140 }; break;
            case 1: c = new byte[] { (byte)(120 + rem / 2), 140, (byte)(140 - rem / 3) }; break;
            case 2: c = new byte[] { 140, (byte)(120 + rem / 2), (byte)(80 + rem / 2) }; break;
            case 3: c = new byte[] { 140, (byte)(140 - rem / 3), (byte)(120 + rem / 2) }; break;
            case 4: c = new byte[] { (byte)(80 + rem / 2), 140, (byte)(120 + rem / 2) }; break;
            default: c = new byte[] { (byte)(80 + rem / 2), (byte)(120 + rem / 2), 140 }; break;
        }
        var brush = Brush(230, c[0], c[1], c[2]);
        ProcessColors[process] = brush;
        return brush;
    }

    private double X(long t, long t0, double w) => (t - t0) / (double)_rangeMs * w;

    private void Draw()
    {
        Canvas.Children.Clear();
        var w = Canvas.ActualWidth;
        var h = Canvas.ActualHeight;
        if (w < 10 || h < 10)
        {
            return;
        }

        var now = _data.NowMs;
        var t0 = now - _rangeMs;
        var children = Canvas.Children;
        var laneH = h / 4.0;

        // lane separators
        for (var i = 1; i < 4; i++)
        {
            var line = new Rectangle
            {
                Width = w,
                Height = 1,
                Fill = Brush(70, 128, 128, 128),
            };
            Canvas.SetTop(line, i * laneH);
            children.Add(line);
        }

        // lane 0: hitches (red), crash loops (red dot), crashes (small red dot), markers (orange)
        foreach (var hitch in _data.Hitches)
        {
            var r = new Rectangle
            {
                Width = 2,
                Height = laneH,
                Fill = Brush(220, 232, 64, 64),
            };
            Canvas.SetLeft(r, Math.Max(0, X(hitch.TickMs, t0, w) - 1));
            Canvas.SetTop(r, 0);
            children.Add(r);
        }

        foreach (var loop in _data.CrashLoops)
        {
            var e = new Ellipse
            {
                Width = 10,
                Height = 10,
                Fill = Brush(220, 220, 32, 32),
            };
            Canvas.SetLeft(e, Math.Max(0, X(loop.TickMs, t0, w) - 5));
            Canvas.SetTop(e, laneH * 0.5 - 5);
            children.Add(e);
        }

        foreach (var crash in _data.Crashes)
        {
            var e = new Ellipse
            {
                Width = 5,
                Height = 5,
                Fill = Brush(200, 232, 96, 96),
            };
            Canvas.SetLeft(e, Math.Max(0, X(crash.TickMs, t0, w) - 2.5));
            Canvas.SetTop(e, laneH * 0.5 - 2.5);
            children.Add(e);
        }

        foreach (var marker in _data.Markers)
        {
            var e = new Ellipse
            {
                Width = 9,
                Height = 9,
                Fill = Brush(230, 255, 160, 40),
            };
            Canvas.SetLeft(e, Math.Max(0, X(marker.TickMs, t0, w) - 4.5));
            Canvas.SetTop(e, laneH * 0.5 - 4.5);
            children.Add(e);
        }

        // lane 1: per-process CPU bars; 25% of total CPU fills the lane
        foreach (var pt in _data.Cpu)
        {
            if (pt.TickMs < t0)
            {
                continue;
            }
            var bh = Math.Min(laneH, pt.PctOfTotal / 25.0 * laneH);
            var r = new Rectangle
            {
                Width = 3,
                Height = Math.Max(1, bh),
                Fill = ColorFor(pt.Process),
            };
            Canvas.SetLeft(r, X(pt.TickMs, t0, w) - 1.5);
            Canvas.SetTop(r, laneH - bh);
            children.Add(r);
        }

        // lane 2: DPC polyline; 20% fills the lane
        var pc = new PointCollection();
        var anyDpc = false;
        foreach (var d in _data.Dpc)
        {
            if (d.TickMs < t0)
            {
                continue;
            }
            anyDpc = true;
            var y = 2 * laneH + laneH - Math.Min(laneH, d.Value / 20.0 * laneH);
            pc.Add(new Windows.Foundation.Point(X(d.TickMs, t0, w), y));
        }
        if (anyDpc && pc.Count >= 2)
        {
            children.Add(new Polyline
            {
                Stroke = Brush(255, 240, 200, 60),
                StrokeThickness = 1.5,
                Points = pc,
            });
        }

        // lane 3: cursor activity heat (log-scaled sample counts)
        var bucketW = Math.Max(1.0, w / Math.Max(1, _rangeMs / 100));
        foreach (var b in _data.Buckets)
        {
            if (b.TickMs < t0 || b.Count <= 0)
            {
                continue;
            }
            var bh = Math.Min(laneH, Math.Log10(b.Count + 1) / 4.5 * laneH);
            var r = new Rectangle
            {
                Width = bucketW,
                Height = Math.Max(1, bh),
                Fill = Brush(160, 96, 170, 220),
            };
            Canvas.SetLeft(r, X(b.TickMs, t0, w));
            Canvas.SetTop(r, h - bh);
            children.Add(r);
        }
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var w = Canvas.ActualWidth;
        if (w < 10 || _data.Hitches.Length == 0)
        {
            return;
        }
        var x = e.GetCurrentPoint(Canvas).Position.X;
        var t0 = _data.NowMs - _rangeMs;
        var timeAtCursor = t0 + (long)(x / w * _rangeMs);
        long best = 0;
        long bestDist = long.MaxValue;
        foreach (var hitch in _data.Hitches)
        {
            var dist = Math.Abs(hitch.TickMs - timeAtCursor);
            if (dist < bestDist)
            {
                bestDist = dist;
                best = hitch.TickMs;
            }
        }
        if (bestDist <= 5000)
        {
            HitchSelected?.Invoke(best);
        }
    }
}
