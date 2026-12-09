using System.IO;
using System.Windows;
using PosRopa.Application;
using PosRopa.Infrastructure;

namespace PosRopa.Desktop;

public partial class App : System.Windows.Application
{
    private readonly CancellationTokenSource _shutdown = new();
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PosRopa");
        DiagnosticLog? log = null;
        try
        {
            string? smokeDirectory = null;
            string? benchmarkDirectory = null;
            Uri? server = null;
            Guid terminal = Guid.Empty;
            var explicitDataDirectory = false;
            for (var index = 0; index < e.Args.Length; index++)
            {
                if (e.Args[index] == "--data-dir" && index + 1 < e.Args.Length) { root = Path.GetFullPath(e.Args[++index]); explicitDataDirectory = true; }
                else if (e.Args[index] == "--smoke-test" && index + 1 < e.Args.Length) smokeDirectory = Path.GetFullPath(e.Args[++index]);
                else if (e.Args[index] == "--benchmark" && index + 1 < e.Args.Length) benchmarkDirectory = Path.GetFullPath(e.Args[++index]);
                else if (e.Args[index] == "--server" && index + 1 < e.Args.Length) server = new Uri(e.Args[++index], UriKind.Absolute);
                else if (e.Args[index] == "--terminal" && index + 1 < e.Args.Length) terminal = Guid.Parse(e.Args[++index]);
                else throw new ArgumentException("Argumentos: --data-dir <directorio>, --smoke-test <evidencia>, --benchmark <evidencia>, o --server <URL HTTPS> --terminal <GUID>.");
            }
            if (benchmarkDirectory is not null)
            {
                root = Path.Combine(benchmarkDirectory, "diagnostico");
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                await Task.Run(() => PerformanceProbe.Run(benchmarkDirectory)); Shutdown(0); return;
            }
            if (server is not null)
            {
                if (smokeDirectory is not null || terminal == Guid.Empty) throw new ArgumentException("Modo central: indica la terminal registrada y ejecuta los ensayos por separado.");
                log = new DiagnosticLog(Path.Combine(root, "logs"));
                var remote = new RemoteWindow(server, terminal, log); MainWindow = remote; remote.Show(); return;
            }
            if (terminal != Guid.Empty) throw new ArgumentException("La terminal de red requiere --server.");
            if (!explicitDataDirectory && smokeDirectory is null)
                root = new DataDirectoryPreferences().Load() ?? root;
            if (smokeDirectory is not null)
            {
                // El ensayo nunca utiliza la instalación del operador.
                root = Path.Combine(smokeDirectory, "datos-" + Guid.NewGuid().ToString("N"));
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
            }
            log = new DiagnosticLog(Path.Combine(root, "logs"));
            var imageStore = new CatalogImageStore(Path.Combine(root, "images"));
            var printer = new ReceiptPrinter();
            var store = new SqlitePosStore(Path.Combine(root, "data", "posropa.db"));
            var providerJournal = Path.Combine(root, "integrations", "simulated-provider.db");
            var service = new PosService(store, new Pbkdf2PasswordHasher(), images: imageStore,
                receiptPrinter: printer, drawerController: printer, integratedPayments: new SimulatedIntegratedPaymentProvider(providerJournal), fiscalProvider: new SimulatedFiscalProvider(providerJournal));
            var window = new MainWindow(service, log, autoInitialize: smokeDirectory is null, imageStore: imageStore);
            MainWindow = window;
            if (smokeDirectory is not null)
            {
                await window.RunSmokeAsync(smokeDirectory);
                Shutdown(0);
            }
            else
            {
                window.Show();
                var coordinator = new BackupCoordinator(store, Path.Combine(root, "images"));
                _ = Task.Run(async () =>
                {
                    using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
                    try
                    {
                        while (await timer.WaitForNextTickAsync(_shutdown.Token))
                            try { coordinator.RunIfDue(); }
                            catch (Exception exception) { log.Write(exception); }
                    }
                    catch (OperationCanceledException) { }
                });
            }
        }
        catch (Exception exception)
        {
            var operation = (log ?? new DiagnosticLog(Path.Combine(root, "logs"))).Write(exception);
            if (e.Args.Contains("--smoke-test") || e.Args.Contains("--benchmark"))
            {
                var errorPath = Path.Combine(root, "smoke-error.txt");
                Directory.CreateDirectory(root);
                File.WriteAllText(errorPath, $"{exception.GetType().Name}: {exception.Message}\n{exception.StackTrace}\nOperación {operation}");
            }
            else MessageBox.Show($"No se pudo abrir la aplicación. " +
                (exception is PosRopa.Domain.PosException expected ? expected.Message : "Revisa el acceso a la carpeta de datos y consulta los registros.") +
                $"\nOperación: {operation}", "POS Ropa", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }
    protected override void OnExit(ExitEventArgs e) { _shutdown.Cancel(); base.OnExit(e); }
}
