using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PosRopa.Application;
using PosRopa.Desktop;
using PosRopa.Domain;
using PosRopa.Infrastructure;

namespace PosRopa.AdvancedUiSmoke;

internal static class QuickInventoryUiSmoke
{
    public static async Task Run(string output, Action<string, bool> check, Action<Window, string> capture)
    {
        var root = Path.Combine(output, "inventario-usb-" + Guid.NewGuid().ToString("N"));
        var service = new PosService(new SqlitePosStore(Path.Combine(root, "data", "posropa.db"), pooling: false), new Pbkdf2PasswordHasher());
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        service.Initialize(); service.Setup(new("Prendas ficticias", "Principal", "Caja", "Terminal", "CO", "COP", 2, "America/Bogota", true, 120, "admin", "Admin", password)); service.Login("admin", password);
        var preferences = new ScannerPreferencesStore(Path.Combine(root, "scanner.json"));
        async Task<bool> Execute(Action action, Action? success, string? message) { try { await Task.Run(action); success?.Invoke(); return true; } catch (PosException) { return false; } }
        var control = new QuickInventoryControl(service, Execute, scanner: preferences); control.Initialize();
        var location = (Guid)Field<ComboBox>(control, "_location").SelectedValue;
        check("Alta rápida: usa por defecto la misma ubicación de despacho que Ventas", location == service.GetTerminalDispatchLocation().LocationId);
        var window = new Window { Width = 870, Height = 780, Content = control };
        Text(control, "_name", "Camiseta de ensayo"); Text(control, "_code", "001234500001"); Text(control, "_price", "125,50"); Text(control, "_cost", "75,25"); Text(control, "_quantity", "4");
        capture(window, "producto-alta-rapida.png");
        await Invoke(control, "SaveAsync"); var product = service.ResolveBarcode("001234500001");
        check("Alta rápida: nombre, código con ceros, precio y cuatro existencias en una confirmación", product is { Price: 125.50m } && service.GetInventoryLedger().Single().QuantityDelta == 4);
        Field<TabControl>(control, "_tabs").SelectedIndex = 1;
        Text(control, "_stockCode", "001234500001");
        var enter = KeyEvent(Key.Enter); Field<TextBox>(control, "_stockCode").RaiseEvent(enter); await Until(() => !control.IsBusy);
        check("S37 USB HID: Enter resuelve el producto exacto sin guardar ni cambiar existencias", enter.Handled && Field<CatalogItem>(control, "_stockItem").VariantId == product!.VariantId && service.GetInventoryLedger().Count == 1);
        Text(control, "_stockQuantity", "3"); Text(control, "_stockCost", "80,00"); capture(window, "inventario-entrada-por-escaner.png"); await Invoke(control, "ReceiveAsync");
        check("Entrada rápida: suma tres unidades, conserva movimientos y reinicia la cantidad para el siguiente producto", service.GetInventory().First(item => item.VariantId == product!.VariantId && item.LocationId == location).Available == 7 && service.GetInventoryLedger().Count == 2 && Field<TextBox>(control, "_stockQuantity").Text == "1");
        preferences.Save(new(ScannerSuffix.Tab, "##", "XPOS S37 de ensayo")); Text(control, "_stockCode", "##001234500001");
        var tab = KeyEvent(Key.Tab); Field<TextBox>(control, "_stockCode").RaiseEvent(tab); await Until(() => !control.IsBusy);
        check("S37 USB HID: Tab y prefijo configurado conservan el código original", tab.Handled && Field<CatalogItem>(control, "_stockItem").VariantId == product!.VariantId);
        var balance = service.GetInventory().First(item => item.VariantId == product!.VariantId && item.LocationId == location);
        var stock = new StockAdjustmentRequest(Guid.NewGuid(), product!.VariantId, balance.LocationId, InventoryCondition.Salable, 2, balance.Version, "Respuesta perdida ficticia", 80m);
        var profile = service.GetPublicProfile()!; var actor = service.GetSession()!;
        var journal = new QuickInventoryJournal(Path.Combine(Path.GetDirectoryName(service.DatabasePath)!, $"quick-inventory-{profile.BranchId:N}-{actor.UserId:N}.pending.json"));
        journal.Begin(new(null, stock)); service.AdjustStock(stock); window.Close();
        var resumed = new QuickInventoryControl(service, Execute, scanner: preferences); resumed.Initialize();
        check("Entrada pendiente: un formulario nuevo recupera la solicitud persistida", resumed.HasUnresolvedOperation);
        await Invoke(resumed, "RetryAsync");
        check("Entrada pendiente: consultar el mismo ID recupera el resultado sin sumar dos veces", !resumed.HasUnresolvedOperation && journal.Read() is null && service.GetInventory().First(item => item.VariantId == product.VariantId && item.LocationId == location).Available == 9 && service.GetInventoryLedger().Count == 3);
        Text(resumed, "_name", "Código que empieza igual al prefijo"); Text(resumed, "_code", "####TEST-01"); Text(resumed, "_price", "1"); Text(resumed, "_cost", "1");
        var createTab = KeyEvent(Key.Tab); Field<TextBox>(resumed, "_code").RaiseEvent(createTab); await Invoke(resumed, "SaveAsync");
        check("Alta por escáner: elimina el prefijo una sola vez y conserva los caracteres reales del código", createTab.Handled && service.ResolveBarcode("##TEST-01") is not null && service.ResolveBarcode("TEST-01") is null);
        PrinterProfile? prepared = null;
        var printer = new UsbThermalSetupControl(value => prepared = value, () => new[] { "T150 USB ensayo", "PDF ensayo" });
        var setup = typeof(UsbThermalSetupControl).GetMethod("RunSmokeAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        await (Task)setup.Invoke(printer, null)!;
        check("T150 USB: cola seleccionada, papel 58 mm y corte desactivado sin enviar impresión", prepared is { Name: "T150 USB ensayo", PaperWidthMm: 58, Cut: false, Transport: PrinterTransport.WindowsRaw });
        var printerWindow = new Window { Width = 870, Height = 780, Content = printer }; capture(printerWindow, "t150-usb-configuracion.png"); printerWindow.Close();
    }
    private static void Text(object target, string name, string text) => Field<TextBox>(target, name).Text = text;
    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target)!;
    private static async Task Invoke(object target, string name) => await (Task)target.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(target, null)!;
    private static KeyEventArgs KeyEvent(Key key) => new(Keyboard.PrimaryDevice, new FakeSource(), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
    private static async Task Until(Func<bool> condition) { var until = DateTime.UtcNow.AddSeconds(10); while (!condition()) { if (DateTime.UtcNow > until) throw new TimeoutException(); await Task.Delay(20); } }
    private sealed class FakeSource : PresentationSource
    {
        public override System.Windows.Media.Visual RootVisual { get; set; } = null!;
        public override bool IsDisposed => false;
        protected override System.Windows.Media.CompositionTarget GetCompositionTargetCore() => null!;
    }
}
