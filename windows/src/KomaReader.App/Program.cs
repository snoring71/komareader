using Microsoft.UI.Xaml;

namespace KomaReader.App;

public static class Program
{
    [STAThread]
    public static void Main()
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(
                Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
    }
}

public sealed class App : Application
{
    LibraryWindow? window;

    public App()
    {
        UnhandledException += (_, e) => Log.Error("Unhandled", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Unhandled (domain)", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error("Unobserved task", e.Exception); e.SetObserved(); };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            Log.Info("Launching");
            Resources.MergedDictionaries.Add(new Microsoft.UI.Xaml.Controls.XamlControlsResources());
            window = new LibraryWindow();
            window.Activate();
            Log.Info("Library window shown");
        }
        catch (Exception e)
        {
            Log.Error("Launch failed", e);
            throw;
        }
    }
}

/// <summary>A plain log in %LOCALAPPDATA%\KomaReader\log.txt, for finding out what went wrong.</summary>
public static class Log
{
    static readonly object Gate = new();
    static string FilePath => Path.Combine(AppSettings.Directory, "log.txt");

    public static void Info(string message) => Write($"{message}");

    public static void Error(string message, Exception? e) => Write($"ERROR {message}: {e}");

    static void Write(string text)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppSettings.Directory);
                File.AppendAllText(FilePath, $"{DateTimeOffset.Now:O} {text}{Environment.NewLine}");
            }
        }
        catch (IOException) { }
    }
}
