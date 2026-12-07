using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace PowerMonitor.Desktop;

public partial class App : Application
{
    private string? _smokeFile;
    private Mutex? _instanceMutex;
    private EventWaitHandle? _showEvent;
    private PowerMonitor.Desktop.MainWindow? _window;

    private void OnStartup(object sender, StartupEventArgs e)
    {
        // aberto só para testar um grupo de sensores (veja HardwareProbe): testa, sai e não abre nenhuma janela
        if (PowerMonitor.Sensors.HardwareProbe.IsWorkerCall(e.Args, out var probeKind))
        {
            Environment.Exit(PowerMonitor.Sensors.HardwareProbe.RunWorker(probeKind));
            return;
        }

        PowerMonitor.Tapo.TapoSupport.Register(); // leitura das tomadas Tapo pela biblioteca KasaTapoClient

        var a = e.Args;
        string? Arg(string name)
        {
            var i = Array.IndexOf(a, name);
            return i >= 0 && i + 1 < a.Length ? a[i + 1] : null;
        }

        _smokeFile = Arg("--smoke");

        WindowsTheme.ApplyMenuBrushes();

        // toda janela (painel e caixas de diálogo) ganha a barra de título na cor do tema
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) => { if (sender is Window w) TitleBarTheme.Apply(w); }));
        var background = a.Contains("--background");
        var save = double.TryParse(Arg("--save"), NumberStyles.Float, CultureInfo.InvariantCulture, out var s)
            ? Math.Clamp(s, 5, 600)
            : (_smokeFile is null ? 60 : 5);

        // Uma única cópia por vez. Abrir de novo só traz a janela da cópia que já está rodando.
        if (_smokeFile is null)
        {
            _instanceMutex = new Mutex(true, @"Local\PowerMonitor.Instance", out var isFirst);
            if (!isFirst)
            {
                try { EventWaitHandle.OpenExisting(@"Local\PowerMonitor.Show").Set(); } catch { }
                Shutdown();
                return;
            }

            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\PowerMonitor.Show");
            var waiter = new Thread(() =>
            {
                try
                {
                    while (_showEvent.WaitOne())
                        Dispatcher.BeginInvoke(new Action(() => _window?.ShowFromTray()));
                }
                catch { }
            }) { IsBackground = true };
            waiter.Start();
        }

        DispatcherUnhandledException += OnUnhandled;
        SessionEnding += (_, _) => _window?.PrepareExit();

        // nome completo: dentro de App, "MainWindow" sozinho aponta para a propriedade Application.MainWindow
        _window = new PowerMonitor.Desktop.MainWindow(Arg("--db"), _smokeFile, save, e.Args.Contains("--wind"));
        MainWindow = _window;
        if (!background) _window.Show();
        _ = _window.StartAsync();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _showEvent?.Dispose();
            _instanceMutex?.ReleaseMutex();
        }
        catch { }
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (_smokeFile is not null)
        {
            File.WriteAllLines(_smokeFile, new[] { "FAIL erro inesperado: " + e.Exception.Message });
            e.Handled = true;
            Shutdown(1);
            return;
        }
        MessageBox.Show(e.Exception.Message, "PowerMonitor", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
