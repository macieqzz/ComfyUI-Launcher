using System.Threading;
using ComfyLauncher.Services;
using Microsoft.UI.Xaml;

namespace ComfyLauncher;

public partial class App : Application
{
    private Mutex? _instanceMutex;

    public static MainWindow? MainWindow { get; private set; }

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _instanceMutex = new Mutex(true, @"Local\ComfyUILauncher.SingleInstance", out var createdNew);
        if (!createdNew)
        {
            SingleInstance.SignalShow();
            Exit();
            return;
        }

        AppServices.Current.Initialize();
        MainWindow = new MainWindow();
        MainWindow.Activate();
        SingleInstance.Listen(() => MainWindow?.ShowFromTray());
    }
}

internal static class SingleInstance
{
    private const string EventName = @"Local\ComfyUILauncher.Show";

    public static void Listen(Action show)
    {
        var handle = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
        var thread = new Thread(() =>
        {
            while (true)
            {
                handle.WaitOne();
                show();
            }
        })
        {
            IsBackground = true,
            Name = "Single instance listener"
        };
        thread.Start();
    }

    public static void SignalShow()
    {
        if (!EventWaitHandle.TryOpenExisting(EventName, out var handle))
            return;
        handle.Set();
        handle.Dispose();
    }
}
