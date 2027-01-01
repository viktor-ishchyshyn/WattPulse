using System.Windows;
using System.Windows.Threading;

namespace WattPulse.Tests;

/// <summary>
/// Provides an isolated WPF Application + STA Dispatcher for UI tests without ever
/// instantiating <see cref="App"/> or executing <see cref="App.OnStartup"/>.
/// </summary>
internal static class WpfTestHost
{
    private sealed class TestWpfApplication : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            // Intentionally empty: never touch production mutex, config, tray, or sensors.
        }
    }

    private static readonly object Sync = new();
    private static Dispatcher? _dispatcher;

    private static Dispatcher EnsureStarted()
    {
        lock (Sync)
        {
            if (_dispatcher is { HasShutdownStarted: false, HasShutdownFinished: false })
            {
                return _dispatcher;
            }

            var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    if (Application.Current is null)
                    {
                        var app = new TestWpfApplication
                        {
                            ShutdownMode = ShutdownMode.OnExplicitShutdown
                        };
                        app.Resources.MergedDictionaries.Add(new ResourceDictionary
                        {
                            Source = new Uri(
                                "pack://application:,,,/WattPulse;component/Resources/AppStyles.xaml",
                                UriKind.Absolute)
                        });
                    }

                    var dispatcher = Dispatcher.CurrentDispatcher;
                    dispatcher.BeginInvoke(() => ready.TrySetResult(dispatcher), DispatcherPriority.Loaded);
                    Dispatcher.Run();
                }
                catch (Exception ex)
                {
                    ready.TrySetException(ex);
                }
            })
            {
                IsBackground = true,
                Name = "WattPulse.WpfTestHost"
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();

            _dispatcher = ready.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
            return _dispatcher;
        }
    }

    public static async Task RunAsync(Action action, int timeoutSeconds = 15)
    {
        await RunAsync(() =>
        {
            action();
            return Task.FromResult(true);
        }, timeoutSeconds);
    }

    public static async Task<T> RunAsync<T>(Func<Task<T>> action, int timeoutSeconds = 15)
    {
        var dispatcher = EnsureStarted();
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs args)
        {
            args.Handled = true;
            tcs.TrySetException(args.Exception);
        }

        dispatcher.UnhandledException += OnUnhandled;
        try
        {
            _ = dispatcher.BeginInvoke(new Func<Task>(async () =>
            {
                try
                {
                    var result = await action();
                    tcs.TrySetResult(result);
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            }));

            return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(timeoutSeconds));
        }
        finally
        {
            dispatcher.UnhandledException -= OnUnhandled;
        }
    }
}
