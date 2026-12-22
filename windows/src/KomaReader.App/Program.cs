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
        // The last window closed: give iCloud's folder a moment to take the last changes.
        Task.Run(() => Library.FinishSavesAsync(TimeSpan.FromSeconds(3))).Wait();
    }
}

/// <summary>
/// The app object. Written without App.xaml, so it hands out the WinUI controls' XAML type
/// information itself; without it, loading the controls' styles fails.
/// </summary>
public sealed class App : Application, Microsoft.UI.Xaml.Markup.IXamlMetadataProvider
{
    LibraryWindow? window;
    readonly Microsoft.UI.Xaml.XamlTypeInfo.XamlControlsXamlMetaDataProvider controlsMetadata = new();

    public Microsoft.UI.Xaml.Markup.IXamlType GetXamlType(Type type) => controlsMetadata.GetXamlType(type);
    public Microsoft.UI.Xaml.Markup.IXamlType GetXamlType(string fullName) => controlsMetadata.GetXamlType(fullName);
    public Microsoft.UI.Xaml.Markup.XmlnsDefinition[] GetXmlnsDefinitions() => controlsMetadata.GetXmlnsDefinitions();

    public App()
    {
        UnhandledException += (_, e) =>
        {
            Log.Error("Unhandled", e.Exception);
            // A file iCloud held for too long (a save that failed) isn't worth closing the app over.
            if (e.Exception is IOException or UnauthorizedAccessException) e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Unhandled (domain)", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error("Unobserved task", e.Exception); e.SetObserved(); };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            Log.Info("Launching");
            Resources.MergedDictionaries.Add(new Microsoft.UI.Xaml.Controls.XamlControlsResources());
            Fade.AddMenuStyle(Resources);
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
