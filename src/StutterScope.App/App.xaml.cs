using System;
using System.IO;
using Microsoft.UI.Xaml;
using StutterScope.Bridge;

namespace StutterScope.App;

/// <summary>
/// App entry point. Probe failures must never prevent the UI from showing.
/// </summary>
public partial class App : Application
{
    public static HostBridge? Host { get; private set; }

    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
        this.UnhandledException += (_, args) =>
        {
            Log("UnhandledException: " + args.Message + Environment.NewLine + args.Exception);
            args.Handled = true;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            Host = new HostBridge();
            Host.Start();
        }
        catch (Exception ex)
        {
            Log("HostStart failed: " + ex);
        }

        try
        {
            _window = new MainWindow(Host!);
            _window.Closed += (_, _) =>
            {
                try
                {
                    Host?.Dispose();
                }
                catch
                {
                    // best-effort shutdown
                }
            };
            _window.Activate();
        }
        catch (Exception ex)
        {
            Log("MainWindow construction failed: " + ex);
        }
    }

    private static void Log(string message)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "StutterScope");
            Directory.CreateDirectory(dir);
            File.AppendAllText(
                Path.Combine(dir, "startup-errors.log"),
                DateTime.UtcNow.ToString("O") + " " + message + Environment.NewLine);
        }
        catch
        {
            // nothing left to do
        }
    }
}
