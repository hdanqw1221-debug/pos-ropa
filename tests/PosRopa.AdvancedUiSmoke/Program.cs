using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Markup;
using System.Xml.Linq;
using PosRopa.Application;
using PosRopa.Desktop;
using PosRopa.Domain;
using PosRopa.Infrastructure;

namespace PosRopa.AdvancedUiSmoke;

internal static class Program
{
    private static readonly List<string> Checks = [];
    private static readonly List<string> Captures = [];
    private static int _exitCode = 1;

    [STAThread]
    private static int Main(string[] args)
    {
        var remote = false; string? serverDll = null; var positional = new List<string>();
        for (var index = 0; index < args.Length; index++)
            if (args[index] == "--remote") remote = true;
            else if (args[index] == "--server-dll" && index + 1 < args.Length) serverDll = args[++index];
            else positional.Add(args[index]);
        var output = Path.GetFullPath(positional.Count >= 1 ? positional[0] : remote ? "artifacts/remote-workspace-final" : "artifacts/advanced-final");
        Directory.CreateDirectory(output);
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        // Se cargan únicamente estilos: el App de producción también programa su arranque desde el constructor WPF.
        var workspace = positional.Count >= 2 ? positional[1] : Directory.GetCurrentDirectory();
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var document = XDocument.Load(Path.Combine(workspace, "src", "PosRopa.Desktop", "App.xaml"));
        var resources = new XElement(presentation + "ResourceDictionary",
            new XAttribute(XNamespace.Xmlns + "x", "http://schemas.microsoft.com/winfx/2006/xaml"),
            document.Root!.Element(presentation + "Application.Resources")!.Elements().Select(item => new XElement(item)));
        app.Resources = (ResourceDictionary)XamlReader.Parse(resources.ToString());
        using var bindings = new TextWriterTraceListener(Path.Combine(output, "bindings.log"));
        PresentationTraceSources.DataBindingSource.Listeners.Add(bindings);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
        var dispatcher = Dispatcher.CurrentDispatcher;
        dispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                if (remote) await RemoteWorkspaceSmoke.Run(output, Path.GetFullPath(serverDll ?? throw new ArgumentException("El modo --remote requiere --server-dll.")), Check,
                    (window, name) => Capture(window, output, name));
                else await Run(output);
                File.WriteAllText(Path.Combine(output, "resultado.json"), JsonSerializer.Serialize(new
                {
                    success = true, utc = DateTimeOffset.UtcNow, checks = Checks, captures = Captures,
                    note = "WPF sin ventana visible; hardware y proveedores simulados. No certifica periféricos físicos."
                }, new JsonSerializerOptions { WriteIndented = true }));
                _exitCode = 0;
            }
            catch (Exception exception)
            {
                File.WriteAllText(Path.Combine(output, "error.txt"), exception.ToString());
                File.WriteAllText(Path.Combine(output, "resultado.json"), JsonSerializer.Serialize(new { success = false, checks = Checks, captures = Captures }));
            }
            finally { bindings.Flush(); app.Shutdown(_exitCode); dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
        }));
        Dispatcher.Run();
        Console.WriteLine($"Advanced UI: {(_exitCode == 0 ? "PASS" : "FAIL")} · {Checks.Count} comprobaciones · {Captures.Count} capturas · {output}");
        return _exitCode;
    }

    private static async Task Run(string output)
    {
        var root = Path.Combine(output, "datos-" + Guid.NewGuid().ToString("N"));
        var store = new SqlitePosStore(Path.Combine(root, "data", "posropa.db"));
        var printer = new SimulatedReceiptPrinter();
        var journal = Path.Combine(root, "integrations", "provider.db");
        var payments = new SimulatedIntegratedPaymentProvider(journal); var fiscal = new SimulatedFiscalProvider(journal);
        var clock = new SmokeClock();
        var service = new PosService(store, new Pbkdf2PasswordHasher(), timeProvider: clock, receiptPrinter: printer, drawerController: printer,
            integratedPayments: payments, fiscalProvider: fiscal);
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        await Task.Run(() =>
        {
            service.Initialize();
            service.Setup(new("Tienda de prueba avanzada", "Principal", "Caja 01", "Terminal 01", "CO", "COP", 2, "America/Bogota", true, 120, "admin", "Administrador", password));
            service.Login("admin", password);
        });
        var variants = service.CreateMatrix(new(new("CAM", "Camiseta de prueba", "Ropa"), ["M", "L"], ["Negro"], 100m, 20m));
        var location = service.GetInventoryLocations()[0].Id;
        foreach (var variant in variants)
            service.AdjustStock(new(Guid.NewGuid(), variant.VariantId, location, InventoryCondition.Salable, 20, 0, "Apertura de ensayo", 20m));
        service.OpenShift(Guid.NewGuid(), 20000);
        async Task<bool> Execute(Action operation, Action? success, string? message)
        {
            await Task.Run(operation); success?.Invoke(); return true;
        }
        var control = new AdvancedOperationsControl(service, Execute);
        var window = new Window { Width = 1280, Height = 1000, Content = control, Background = Brushes.White };
        control.Refresh();
        foreach (var page in new[] { "policy", "prices", "counts", "denominations", "printer", "backup", "integrations", "exchanges", "terminals" })
        {
            control.SelectPage(page); Capture(window, output, "advanced-" + page + ".png");
        }
        Check("Nueve pestañas autorizadas se renderizan sin ventana visible", Captures.Count == 9);
        control.SelectPage("terminals"); Checks.AddRange(await control.RunTerminalSmokeAsync()); Capture(window, output, "advanced-terminals-registered.png");

        Text(control, "_returnDays", "25"); Text(control, "_discountLimit", "20");
        Field<CheckBox>(control, "_autoOpenDrawer").IsChecked = true; Field<CheckBox>(control, "_autoPrintTickets").IsChecked = true;
        await Invoke(control, "SavePolicyAsync");
        var policy = service.GetCommerceConfiguration().Policy;
        Check("Formulario conserva impresión y apertura automáticas", policy.ReturnDays == 25 && policy.AutoOpenDrawerOnCash && policy.AutoPrintTickets);

        Field<ComboBox>(control, "_priceVariant").SelectedValue = variants[0].VariantId;
        Text(control, "_priceAmount", "120"); Field<DatePicker>(control, "_priceFrom").SelectedDate = DateTime.Today.AddDays(-1);
        Field<DatePicker>(control, "_priceUntil").SelectedDate = DateTime.Today.AddDays(30);
        await Invoke(control, "SavePriceAsync");
        Check("Formulario guarda precio vigente de 120,00", service.GetPricePeriods().Single().PriceMinor == 12000);
        Text(control, "_promotionName", "Dos prendas: diez por ciento"); Text(control, "_promotionCategory", "Ropa");
        Field<DatePicker>(control, "_promotionFrom").SelectedDate = DateTime.Today.AddDays(-1);
        await Invoke(control, "SavePromotionAsync");
        Check("Formulario guarda promoción con cantidad mínima", service.GetPromotions().Single().MinimumQuantity == 2);
        Text(control, "_promotionPercent", "0"); Text(control, "_promotionFixed", "10"); Text(control, "_promotionCap", "15"); Text(control, "_promotionApplications", "2");
        Text(control, "_promotionCombo", variants[0].Sku + "=1" + Environment.NewLine + variants[1].Sku + "=1");
        Field<CheckBox>(control, "_promotionStackable").IsChecked = true;
        await Invoke(control, "SavePromotionAsync");
        Text(control, "_promotionName", "Combo editado sin perder condiciones"); await Invoke(control, "SavePromotionAsync");
        Check("Editar promoción conserva combo, importe fijo, tope y acumulación", service.GetPromotions().Single() is
            { Combo.Count: 2, FixedDiscountMinor: 1000, MaximumDiscountMinor: 1500, MaximumApplications: 2, Stackable: true });
        control.SelectPage("prices"); Capture(window, output, "advanced-prices-configured.png");

        Field<ComboBox>(control, "_countLocation").SelectedValue = location;
        await Invoke(control, "CreateCountAsync");
        var rows = Field<IList>(control, "_countRows");
        for (var index = 0; index < rows.Count; index++) rows[index]!.GetType().GetProperty("Counted")!.SetValue(rows[index], index == 0 ? "19" : "20");
        Text(control, "_countReason", "Una unidad faltante comprobada en el ensayo");
        await Invoke(control, "ApplyCountAsync");
        Check("Formulario aplica conteo completo con versiones", service.GetPhysicalCounts().Single().Status == PhysicalCountStatus.Applied);

        var denominations = Field<IList>(control, "_denominationRows");
        foreach (var row in denominations.Cast<object>())
        {
            var value = (string)row.GetType().GetProperty("Value")!.GetValue(row)!;
            row.GetType().GetProperty("Quantity")!.SetValue(row, value == "100" ? "2" : "0");
        }
        await Invoke(control, "SubmitDenominationsAsync");
        await Invoke(control, "SubmitDenominationsAsync");
        var counted = service.ListShifts().Single();
        Check("Dos conteos iguales conservan dos registros y total 200,00", counted.Counts.Count == 2 && counted.Counts.All(item => item.CountedMinor == 20000));
        control.SelectPage("denominations"); Capture(window, output, "advanced-denominations-counted.png");

        Text(control, "_printerName", "Perfil de ensayo por terminal");
        Field<ComboBox>(control, "_printerPaper").SelectedValue = 58;
        await Invoke(control, "TestPrinterAsync");
        Check("Prueba de impresora no abre cajón ni confirma venta", printer.PrintCount == 1 && printer.DrawerCount == 0 && service.ListSales().Count == 0);
        Check("Perfil de impresora guardado por terminal", service.GetPrinterProfile().PaperWidthMm == 58 &&
            store.Read(data => data.GetSetting("hardware.printer." + service.GetPublicProfile()!.TerminalId)) is not null);

        Text(control, "_backupDirectory", Path.Combine(output, "backups")); Text(control, "_backupInterval", "6"); Text(control, "_backupKeep", "3");
        Field<CheckBox>(control, "_backupEnabled").IsChecked = true; await Invoke(control, "SaveBackupPlanAsync");
        Check("Formulario guarda intervalo y retención", service.GetBackupPlan() is { Enabled: true, IntervalHours: 6, KeepCount: 3 });
        var archive = Path.Combine(root, "restore-source.zip");
        new DatabaseBackup().Create(service.DatabasePath, Path.Combine(root, "images"), archive);
        var destination = Path.Combine(root, "recuperado"); Text(control, "_restoreArchive", archive); Text(control, "_restoreDirectory", destination);
        await Invoke(control, "RestoreAsync");
        Check("Restauración guiada publica otra carpeta y conserva copia previa", File.Exists(Path.Combine(destination, "data", "posropa.db")) && Directory.EnumerateFiles(Path.Combine(root, "safety-backups"), "*.zip").Count() == 1);

        Field<ComboBox>(control, "_integrationVariant").SelectedValue = variants[0].VariantId;
        Field<ComboBox>(control, "_integrationLocation").SelectedValue = location;
        await Invoke(control, "AuthorizeIntegratedAsync");
        Check("Autorización en formulario no registra venta antes de aplicar", payments.AuthorizationCount == 1 && service.ListSales().Count == 0);
        await Invoke(control, "ApplyPaymentAsync");
        var sale = service.ListSales().Single();
        Check("Aplicar pago produce una venta y una impresión automática sin cajón", sale.TotalMinor == 12000 && printer.PrintCount == 2 && printer.DrawerCount == 0);
        fiscal.RejectNextSubmission = true; await Invoke(control, "ProcessFiscalAsync");
        Check("Rechazo fiscal visible conserva venta", service.ListFiscalOperations().Single().State == ExternalState.Rejected && service.ListSales().Count == 1);
        Text(control, "_integrationReason", "Corregir referencia de facturación de demostración"); Text(control, "_billingReference", "DEMO-CORREGIDO");
        await Invoke(control, "CorrectFiscalAsync");
        Check("Formulario corrige salida fiscal con nueva revisión", fiscal.SubmissionCount == 2 && service.ListFiscalOperations().Single().State == ExternalState.Approved);
        control.SelectPage("integrations"); Capture(window, output, "advanced-integrations-applied.png");

        Field<ComboBox>(control, "_exchangeSale").SelectedValue = sale.Id;
        Field<ComboBox>(control, "_exchangeVariant").SelectedValue = variants[1].VariantId;
        Field<ComboBox>(control, "_exchangeLocation").SelectedValue = location;
        await Invoke(control, "QuoteExchangeAsync");
        Check("Formulario cotiza cambio menor sin diferencia a cobrar", Field<TextBox>(control, "_exchangeApplied").Text == "0.00");
        Text(control, "_exchangeReason", "Cambio de talla con crédito sobrante"); await Invoke(control, "ConfirmExchangeAsync");
        var credit = store.Read(data => data.ListState<BalanceRecord>("balance")).Single();
        Check("Cambio enlaza devolución y reemplazo conservando crédito de 20,00", service.ListSales().Count == 2 && credit.BalanceMinor == 2000 &&
            store.Read(data => data.ListState<ReturnRecord>("return")).Single().ExchangeId is not null);
        Text(control, "_balanceCode", credit.Code); Text(control, "_balanceReason", "Reembolsar crédito del cambio en el ensayo");
        await Invoke(control, "FindBalanceAsync"); await Invoke(control, "CancelBalanceAsync");
        Check("Formulario cancela saldo y registra reembolso de efectivo", service.FindBalance(credit.Code) is { Active: false, BalanceMinor: 0 });
        var customer = service.SaveCustomer(Guid.NewGuid(), new(Guid.NewGuid(), "Cliente de ensayo", "", "", "", "", "", true, clock.GetUtcNow()));
        var layaway = service.CreateLayaway(Guid.NewGuid(), customer.Id, location, [new(variants[1].VariantId, 1)], clock.GetUtcNow().AddHours(1), 2000);
        clock.Advance(TimeSpan.FromHours(2)); control.Refresh(); await Invoke(control, "ExpireLayawaysAsync");
        Check("Formulario vence apartado, libera reserva y conserva anticipo como crédito", service.ListLayaways().Single(item => item.Id == layaway.Id).Status == LayawayStatus.Expired &&
            store.Read(data => data.GetStockBalance(variants[1].VariantId, location, InventoryCondition.Salable)).Reserved == 0 &&
            store.Read(data => data.ListState<BalanceRecord>("balance")).Any(item => item.Active && item.CustomerId == customer.Id && item.BalanceMinor == 2000));
        var cancellable = service.CreateLayaway(Guid.NewGuid(), customer.Id, location, [new(variants[1].VariantId, 1)], clock.GetUtcNow().AddHours(1), 0);
        control.Refresh(); Field<ComboBox>(control, "_advancedLayaway").SelectedValue = cancellable.Id;
        await Invoke(control, "CancelAdvancedLayawayAsync");
        Check("Formulario cancela apartado seleccionado sin duplicar movimientos", service.ListLayaways().Single(item => item.Id == cancellable.Id).Status == LayawayStatus.Cancelled);
        control.SelectPage("exchanges"); Capture(window, output, "advanced-exchanges-completed.png");
        await Invoke(control, "SubmitDenominationsAsync");
        await Invoke(control, "CloseCountedShiftAsync");
        Check("Cierre desde denominaciones conserva efectivo esperado", service.ListShifts().Single().Shift is { ClosedUtc: not null, ExpectedMinor: 20000, CountedMinor: 20000 });
        var previousPrints = printer.PrintCount; var previousDrawer = printer.DrawerCount;
        await InvokeClosure(control, false); await InvokeClosure(control, false);
        Check("Formulario imprime cierre una sola vez al repetir la misma operación", printer.PrintCount == previousPrints + 1);
        Text(control, "_closureCopyReason", "Copia para el archivo de cierre del ensayo"); await InvokeClosure(control, true);
        Check("Copia de cierre queda marcada y no abre cajón", printer.PrintCount == previousPrints + 2 && printer.DrawerCount == previousDrawer &&
            store.Read(data => data.ListState<ShiftPrintJob>("shift-print")).Any(item => item.Copy && item.Content.Contains("*** COPIA DE CIERRE ***", StringComparison.Ordinal)));
        control.SelectPage("denominations"); Capture(window, output, "advanced-closure-printed.png");

        service.CreateUser(new("cajero", "Cajero del ensayo", UserRole.Cashier, password)); service.Logout(); service.Login("cajero", password); control.Refresh();
        var pages = Field<Dictionary<string, TabItem>>(control, "_pages");
        Check("Cajero no ve política, precios, conteos, impresora, respaldos, cambios ni registro de terminales", new[] { "policy", "prices", "counts", "printer", "backup", "exchanges", "terminals" }.All(key => pages[key].Visibility == Visibility.Collapsed));
        control.SelectPage("integrations"); Capture(window, output, "advanced-cashier.png");
        Check("Cajero no ve registros de pagos del administrador", Field<DataGrid>(control, "_paymentsGrid").Items.Count == 0);
        window.Close();
        await ProductionUiSmoke.Run(output, Check, (prepared, name) => Capture(prepared, output, name));
        await QuickInventoryUiSmoke.Run(output, Check, (prepared, name) => Capture(prepared, output, name));
        await DatabaseImportUiSmoke.Run(output, Check, (imported, name) => Capture(imported, output, name));
    }

    private static T Field<T>(AdvancedOperationsControl control, string name) =>
        (T)(typeof(AdvancedOperationsControl).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(control) ?? throw new MissingFieldException(name));
    private static void Text(AdvancedOperationsControl control, string field, string value) => Field<TextBox>(control, field).Text = value;
    private static Task Invoke(AdvancedOperationsControl control, string name)
    {
        try { return (Task)(typeof(AdvancedOperationsControl).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(control, null) ?? throw new MissingMethodException(name)); }
        catch (TargetInvocationException exception) when (exception.InnerException is not null) { throw exception.InnerException; }
    }
    private static Task InvokeClosure(AdvancedOperationsControl control, bool copy) =>
        (Task)typeof(AdvancedOperationsControl).GetMethod("PrintClosureAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(control, [copy])!;
    private static void Check(string label, bool pass)
    {
        if (!pass) throw new InvalidOperationException(label); Checks.Add(label);
    }
    private static void Capture(Window window, string output, string name)
    {
        var content = window.Content as FrameworkElement ?? throw new InvalidOperationException("Falta el contenido visual.");
        content.Measure(new Size(1280, 1000)); content.Arrange(new Rect(0, 0, 1280, 1000)); content.UpdateLayout();
        var bitmap = new RenderTargetBitmap(1280, 1000, 96, 96, PixelFormats.Pbgra32);
        // El contenido aislado no hereda el fondo de Window; compón una base opaca antes de renderizarlo.
        var background = new DrawingVisual();
        using (var drawing = background.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, 1280, 1000));
            if (window.Background is not null) drawing.DrawRectangle(window.Background, null, new Rect(0, 0, 1280, 1000));
        }
        bitmap.Render(background); bitmap.Render(content);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(output, name)); encoder.Save(stream); Captures.Add(name);
    }
    private sealed class SmokeClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan duration) => _now = _now.Add(duration);
    }
}
