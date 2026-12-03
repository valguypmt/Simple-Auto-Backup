using System.Windows;

using System.Threading;

namespace SimpleAutoBackup;

public partial class App : System.Windows.Application
{
    private const string InstanceMutexName = @"Local\SimpleAutoBackup.Instance";
    private const string OpenRequestEventName = @"Local\SimpleAutoBackup.OpenRequest";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _openRequestEvent;
    private Thread? _openRequestThread;
    private volatile bool _isShuttingDown;

    protected override void OnStartup(StartupEventArgs e)
    {
        _instanceMutex = new Mutex(
            initiallyOwned: true,
            InstanceMutexName,
            out var isFirstInstance);
        if (!isFirstInstance)
        {
            using var openRequest = new EventWaitHandle(
                initialState: false,
                EventResetMode.AutoReset,
                OpenRequestEventName);
            openRequest.Set();
            _instanceMutex.Dispose();
            _instanceMutex = null;
            Shutdown();
            return;
        }

        _openRequestEvent = new EventWaitHandle(
            initialState: false,
            EventResetMode.AutoReset,
            OpenRequestEventName);

        base.OnStartup(e);
        var mainWindow = new MainWindow();
        MainWindow = mainWindow;
        mainWindow.Loaded += (_, _) => StartOpenRequestListener();
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _isShuttingDown = true;
        _openRequestEvent?.Set();
        _openRequestThread?.Join();
        _openRequestEvent?.Dispose();

        if (_instanceMutex is not null)
        {
            _instanceMutex.ReleaseMutex();
            _instanceMutex.Dispose();
        }

        base.OnExit(e);
    }

    private void StartOpenRequestListener()
    {
        if (_openRequestThread is not null)
        {
            return;
        }

        _openRequestThread = new Thread(ListenForOpenRequests)
        {
            IsBackground = true,
            Name = "Simple Auto Backup activation listener",
        };
        _openRequestThread.Start();
    }

    private void ListenForOpenRequests()
    {
        var openRequest = _openRequestEvent;
        if (openRequest is null)
        {
            return;
        }

        while (!_isShuttingDown)
        {
            try
            {
                openRequest.WaitOne();
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            if (_isShuttingDown)
            {
                return;
            }

            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (MainWindow is MainWindow mainWindow)
                {
                    mainWindow.ActivateFromSecondInstance();
                }
            }));
        }
    }
}
