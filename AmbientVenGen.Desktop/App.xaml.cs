using AmbientVenGen.Core.Projects;
using AmbientVenGen.Desktop.Services.Audio;
using AmbientVenGen.Desktop.DataAccess.Repositories;
using AmbientVenGen.Desktop.Services;
using AmbientVenGen.Desktop.ViewModels;
using AmbientVenGen.Desktop.Views;
using AmbientVenGen.Desktop.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace AmbientVenGen.Desktop;

public partial class App : Application
{
    private IHost? _host;

    public App()
    {
        UseDotAsDecimalSeparator();

        // Register before startup/DI so failures during application initialization are captured too.
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        CrashLog.Write("========== Application process started ==========");
        CrashLog.Write($"Version: {GetType().Assembly.GetName().Version}; OS: {Environment.OSVersion}; 64-bit: {Environment.Is64BitProcess}");
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        CrashLog.WriteException("UNHANDLED WPF DISPATCHER EXCEPTION (application will continue default shutdown behavior)", e.Exception);
    }

    private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
            CrashLog.WriteException($"UNHANDLED APPDOMAIN EXCEPTION (IsTerminating={e.IsTerminating})", exception);
        else
            CrashLog.Write($"UNHANDLED APPDOMAIN EXCEPTION (IsTerminating={e.IsTerminating}): {e.ExceptionObject}");
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        CrashLog.WriteException("UNOBSERVED TASK EXCEPTION", e.Exception);
    }

    // Numbers are always written with a dot (40.5 Hz, 0.00 s), whatever the system language is.
    // The rest of the culture (dates, language) stays the user's own.
    private static void UseDotAsDecimalSeparator()
    {
        var culture = (CultureInfo)CultureInfo.CurrentCulture.Clone();
        culture.NumberFormat = (NumberFormatInfo)CultureInfo.InvariantCulture.NumberFormat.Clone();

        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentCulture = culture;
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        CrashLog.Write($"OnStartup entered. Args count: {e.Args.Length}");
        try
        {
            base.OnStartup(e);

            _host = Host.CreateDefaultBuilder()
                .ConfigureServices((_, services) =>
                {
                    services.AddSingleton<TemplateService>();
                    services.AddSingleton<ProjectFileService>();
                    services.AddSingleton<MessageService>();

                    services.AddSingleton<AudioPlaybackService>();
                    services.AddSingleton<PresetPreviewService>();
                    services.AddSingleton<AppSettings>();
                    services.AddSingleton<SpectrogramService>();
                    services.AddSingleton<FileAssociationService>();
                    services.AddSingleton<SettingsWindowService>();
                    services.AddTransient<SettingsWindow>();
                    services.AddSingleton<AudioExportService>();
                    services.AddSingleton<FileDialogService>();
                    services.AddSingleton<ExportOptionsDialogService>();
                    services.AddSingleton<PresetLibraryWindowService>();

                    services.AddSingleton<FieldPresetRepository>();
                    services.AddSingleton<AudioFileAnalyzer>();

                    // A new library window is created on every open (a closed WPF window cannot be shown again).
                    services.AddTransient<PresetLibraryViewModel>();
                    services.AddTransient<PresetLibraryWindow>();

                    services.AddSingleton<MainViewModel>();
                    services.AddSingleton<MainWindow>();
                })
                .Build();

            CrashLog.Write("Host built; starting host.");
            await _host.StartAsync();
            CrashLog.Write("Host started; resolving MainWindow.");

            var mainWindow = _host.Services.GetRequiredService<MainWindow>();
            MainWindow = mainWindow;

            // Double click on a .afproj file starts the program with the path as the first argument.
            if (e.Args.Length > 0 && File.Exists(e.Args[0]))
                _host.Services.GetRequiredService<MainViewModel>().OpenProjectFile(e.Args[0]);

            CrashLog.Write("Showing MainWindow.");
            mainWindow.Show();
            _host.Services.GetRequiredService<FileAssociationService>().EnsureRegistered();
            CrashLog.Write("Startup completed; Home Page should be visible.");
        }
        catch (Exception ex)
        {
            CrashLog.WriteException("EXCEPTION IN OnStartup", ex);
            throw;
        }
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        CrashLog.Write("OnExit entered.");
        try
        {
            if (_host is not null)
                await _host.StopAsync();
        }
        catch (Exception ex)
        {
            CrashLog.WriteException("EXCEPTION WHILE STOPPING HOST", ex);
            throw;
        }
        finally
        {
            _host?.Dispose();
            base.OnExit(e);
        }
    }
}
