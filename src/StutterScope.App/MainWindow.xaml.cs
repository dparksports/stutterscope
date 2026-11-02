using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using StutterScope.Bridge;
using Windows.ApplicationModel.DataTransfer;
// Alias the UI window type; the Bridge has no Window type but this keeps the
// partial class resilient against future namespace additions.
using XamlWindow = Microsoft.UI.Xaml.Window;

namespace StutterScope.App;

public sealed partial class MainWindow : XamlWindow
{
    private readonly HostBridge _host;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<long, string> _verdictTexts = new();
    private long _lastProcessedHitchTick;
    private int _refreshCount;

    public MainWindow(HostBridge host)
    {
        InitializeComponent();
        _host = host;
        Title = "StutterScope — pointer stutter diagnostics";
        Timeline.HitchSelected += OnHitchSelected;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Refresh();
    }

    private void Refresh()
    {
        try
        {
            var snapshot = _host.Snapshot(600_000);
            Timeline.Render(snapshot);
            StatusText.Text = snapshot.Hitches.Length > 0
                ? $"live · {snapshot.Hitches.Length} hitches in view"
                : "live · no hitches detected yet";

            OverheadText.Text = snapshot.Overhead is { Length: > 0 } overhead
                ? $"self {overhead[^1].Value:F2}% CPU"
                : "self measuring…";

            ProcessNewHitches();
            _refreshCount++;
            if (_refreshCount % 6 == 1)
            {
                UpdateSessionVerdict();
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = "refresh error: " + ex.Message;
        }
    }

    private void ProcessNewHitches()
    {
        foreach (var hitch in _host.NewHitchesSince(_lastProcessedHitchTick))
        {
            _lastProcessedHitchTick = Math.Max(_lastProcessedHitchTick, hitch.TickMs);
            if (_verdictTexts.ContainsKey(hitch.TickMs))
            {
                continue;
            }
            var text = HostBridge.FormatVerdict(_host.VerdictFor(hitch.TickMs));
            _verdictTexts[hitch.TickMs] = text;
            HitchDetailText.Text = text;
        }
    }

    private void UpdateSessionVerdict()
    {
        var sv = _host.SessionVerdict();
        ClassificationText.Text = sv.ClassificationSummary;

        FillPanel(SuspectsPanel, sv.StandingSuspects, a => a.Evidence, a => a.Weight >= 0.6);
        FillPanel(RuledOutPanel, sv.RuledOutLines, r => r, _ => true);
        FillPanel(FindingsPanel, sv.FindingLines, f => f, _ => true);

        CopyFixButton.IsEnabled = sv.CopyFixEnabled;
    }

    private void FillPanel<T>(StackPanel panel, T[] items, Func<T, string> format, Func<T, bool> filter)
    {
        panel.Children.Clear();
        var shown = 0;
        foreach (var item in items)
        {
            if (!filter(item))
            {
                continue;
            }
            shown++;
            panel.Children.Add(new TextBlock
            {
                Text = format(item),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
            });
        }
        if (shown == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "nothing yet",
                FontSize = 12,
                Opacity = 0.6,
                TextWrapping = TextWrapping.Wrap,
            });
        }
    }

    private void OnHitchSelected(long tickMs)
    {
        if (_verdictTexts.TryGetValue(tickMs, out var text))
        {
            HitchDetailText.Text = text;
        }
    }

    private void OnMarkStutter(object sender, RoutedEventArgs e)
    {
        _host.MarkStutter("manual: it just stuttered");
        UpdateSessionVerdict();
    }

    private void OnCopyFix(object sender, RoutedEventArgs e)
    {
        var fix = """
            # Disable USB selective suspend (run in an ELEVATED PowerShell)
            powercfg /setacvalueindex SCHEME_CURRENT 2a737441-1930-4402-8d77-b2bebba308a3 48e6b7a6-50f5-4782-a5d4-53bb8f07e226 0
            powercfg /setactive SCHEME_CURRENT
            # Then apply per-device: Device Manager > the Logitech receiver's USB hub >
            # Power Management > uncheck "Allow the computer to turn off this device"
            """;
        var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        package.SetText(fix);
        Clipboard.SetContent(package);
    }
}
