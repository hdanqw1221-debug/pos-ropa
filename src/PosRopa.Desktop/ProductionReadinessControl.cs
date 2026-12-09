using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;

namespace PosRopa.Desktop;

/// <summary>Preparación explícita de una caja local, respaldo previo y consulta de condiciones verificables.</summary>
public sealed class ProductionReadinessControl : UserControl
{
    private readonly PosService _service;
    private readonly Func<Action, Action?, string?, Task<bool>> _run;
    private readonly DataGrid _checks = new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, MinHeight = 200, MaxHeight = 400 };
    private readonly TextBlock _identity = Note("Consulta la preparación de esta instalación."), _result = Note("");
    private readonly TextBox _backupDirectory = new() { MinWidth = 350, MaxWidth = 850 };
    private readonly CheckBox _transfers = new() { Content = "Permitir transferencias registradas manualmente con referencia", Margin = new Thickness(0, 8, 0, 8) };
    private readonly CheckBox _confirmed = new() { Content = "Revisé los datos reales de la tienda, moneda, inventario y ubicación de despacho", Margin = new Thickness(0, 8, 0, 8) };
    private LocalProductionReadiness? _state;
    private bool _busy;
    private string _session = "";

    public ProductionReadinessControl(PosService service, Func<Action, Action?, string?, Task<bool>> run)
    {
        _service = service; _run = run;
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock { Text = "Preparar caja local", FontSize = 21, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(Note("Una caja local, efectivo y ticket comercial, sin datáfono. Los regalos, anticipos y créditos existentes conservan sus saldos e historial."));
        panel.Children.Add(Button("Comprobar configuración", ReloadAsync)); panel.Children.Add(_identity);
        _checks.Columns.Add(new DataGridTextColumn { Header = "Área", Binding = new Binding("Area"), MinWidth = 130 });
        _checks.Columns.Add(new DataGridTextColumn { Header = "Estado", Binding = new Binding("Status"), MinWidth = 130 });
        _checks.Columns.Add(new DataGridTextColumn { Header = "Comprobación", Binding = new Binding("Detail"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 350 });
        panel.Children.Add(_checks);
        panel.Children.Add(Note("Las actualizaciones mantienen los usuarios, ventas y demás datos en la misma carpeta. No necesitas importar la base en cada actualización. Importar datos y respaldos sirve para recuperación o cambio de equipo."));
        panel.Children.Add(_transfers);
        panel.Children.Add(Note("Carpeta de copias automáticas (se crea una copia verificada antes de activar el perfil):")); panel.Children.Add(_backupDirectory);
        panel.Children.Add(Button("Elegir carpeta de respaldos…", ChooseBackupAsync)); panel.Children.Add(_confirmed);
        panel.Children.Add(Button("Respaldar y activar caja comercial sin datáfono", PrepareAsync)); panel.Children.Add(_result);
        panel.Children.Add(Note("No borra datos de demostración ni certifica una impresora o facturación electrónica. Verifica qué datos deben usarse en el negocio. El ticket comercial conserva su identificación; las pruebas físicas de lector, impresora y cajón se realizan en el equipo instalado."));
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Loaded += async (_, _) => { if (_state is null && IsEnabled) await Guard(ReloadAsync); };
    }

    public void Refresh()
    {
        var session = _service.GetSession();
        if (session is null || session.IsLocked || !_service.HasPermission(Permissions.SettingsManage) || !_service.HasPermission(Permissions.Backup))
        { Reset(); IsEnabled = false; return; }
        var key = session.UserId + "/" + session.Role;
        if (_session.Length > 0 && _session != key) Reset();
        _session = key; IsEnabled = true;
    }
    public void Reset()
    {
        _state = null; _session = ""; _checks.ItemsSource = null; _confirmed.IsChecked = false; _transfers.IsChecked = false;
        _identity.Text = _result.Text = ""; _backupDirectory.Clear();
    }
    public async Task ReloadAsync()
    {
        if (_busy || !IsEnabled) return;
        LocalProductionReadiness? state = null;
        await _run(() => state = _service.GetLocalProductionReadiness(), () => Apply(state!), null);
    }
    private void Apply(LocalProductionReadiness state)
    {
        _state = state; _checks.ItemsSource = state.Checks;
        _identity.Text = $"{state.Profile.StoreName} · {state.Profile.BranchName} · {state.Profile.RegisterName}\nBase que se conservará al actualizar: {state.DatabasePath}";
        _transfers.IsChecked = !state.Profile.IsDemo && state.Payments.TransferEnabled;
        if (_backupDirectory.Text.Length == 0)
            _backupDirectory.Text = state.Backup?.Directory ?? Path.Combine(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(state.DatabasePath)!, "..")), "backups");
    }
    private Task ChooseBackupAsync()
    {
        var dialog = new OpenFolderDialog { Title = "Carpeta de respaldos del POS", Multiselect = false };
        if (dialog.ShowDialog() == true) _backupDirectory.Text = dialog.FolderName;
        return Task.CompletedTask;
    }
    private async Task PrepareAsync()
    {
        if (_busy) return;
        if (_confirmed.IsChecked != true) throw new PosException("validation", "Revisa y confirma los datos de la tienda antes de activar el perfil.");
        if (!UiDialogs.Confirm(Window.GetWindow(this), "Activar caja comercial",
            "Se creará una copia de seguridad, se activarán respaldos automáticos cada 24 horas y se deshabilitarán tarjeta y cobro bancario integrado. Se mantendrán todos los datos actuales. No se borran ventas de prueba. ¿Confirmas la configuración de esta caja?", "Respaldar y activar")) return;
        await PrepareCoreAsync();
    }
    private async Task PrepareCoreAsync()
    {
        var directory = Path.GetFullPath(_backupDirectory.Text.Trim());
        if (string.IsNullOrWhiteSpace(_backupDirectory.Text)) throw new PosException("validation", "Elige la carpeta de respaldos.");
        var payments = new OperatingPolicy(false, _transfers.IsChecked == true, false);
        var operation = Guid.NewGuid(); string? safety = null; LocalProductionReadiness? state = null;
        _busy = true;
        try
        {
            await _run(() =>
            {
                _service.AuthorizeBackup();
                var database = _service.DatabasePath; var images = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(database)!, "..", "images"));
                Directory.CreateDirectory(directory);
                safety = Path.Combine(directory, "antes-de-produccion-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + operation.ToString("N") + ".zip");
                _ = new DatabaseBackup().Create(database, images, safety);
                _service.ConfigureLocalCommercialOperation(operation, payments, directory);
                state = _service.GetLocalProductionReadiness();
            }, () => { Apply(state!); _result.Text = "Caja comercial configurada. Copia previa: " + safety + ". Reinicia la vista de Ventas para cargar los medios habilitados."; }, "Perfil comercial local guardado.");
        }
        finally { _busy = false; }
    }
    internal async Task<IReadOnlyList<string>> RunSmokeAsync(string backups)
    {
        Refresh(); await ReloadAsync(); _backupDirectory.Text = backups; _transfers.IsChecked = false; _confirmed.IsChecked = true;
        await PrepareCoreAsync();
        if (_state is null || _state.Profile.IsDemo || _state.Payments != new OperatingPolicy(false, false, false) || _state.Backup?.Enabled != true)
            throw new InvalidOperationException("El perfil de caja local no se guardó.");
        if (!Directory.EnumerateFiles(backups, "antes-de-produccion-*.zip").Any()) throw new InvalidOperationException("No se creó la copia previa.");
        return ["Producción local: perfil sin datáfono conservado", "Producción local: respaldo previo verificado y programación activada"];
    }
    private Button Button(string title, Func<Task> action)
    {
        var button = new Button { Content = title, Margin = new Thickness(0, 8, 8, 8), HorizontalAlignment = HorizontalAlignment.Left };
        button.Click += async (_, _) => await Guard(action); return button;
    }
    private async Task Guard(Func<Task> action) { try { await action(); } catch (Exception error) { await _run(() => throw error, null, null); } }
    private static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
}
