using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;

namespace PosRopa.Desktop;

/// <summary>Recupera una copia del mismo POS en una carpeta nueva, sin cambiar la instalación abierta.</summary>
public sealed class DatabaseImportControl : UserControl, IDisposable
{
    private readonly PosService _service;
    private readonly DatabaseImportService _imports = new();
    private readonly Func<Action, Action?, string?, Task<bool>> _run;
    private readonly Action? _showBackups;
    private readonly Action<string> _launch;
    private readonly DataDirectoryPreferences _startup;
    private readonly TextBox _source = Input(), _images = Input(), _destination = Input(), _username = Input();
    private readonly PasswordBox _password = new() { MaxLength = 128 };
    private readonly TextBlock _status = Text("Elige un respaldo ZIP o la base posropa.db del mismo POS."),
        _previewText = Text("Todavía no se ha inspeccionado un archivo."), _warnings = Text(""), _result = Text("");
    private readonly DataGrid _rows = new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, RowHeight = 28, Height = 300 };
    private readonly Button _inspect, _import, _open, _useAtStartup;
    private DatabaseImportPreview? _preview;
    private DatabaseImportResult? _imported;
    private string? _safetyBackup;
    private bool _busy;
    public bool IsBusy => _busy;

    public DatabaseImportControl(PosService service, Func<Action, Action?, string?, Task<bool>> run,
        Action? showBackups = null, Action<string>? launch = null, DataDirectoryPreferences? startup = null)
    {
        _service = service; _run = run; _showBackups = showBackups;
        _launch = launch ?? DataDirectoryLauncher.Open;
        _startup = startup ?? new DataDirectoryPreferences();
        var content = new StackPanel { Margin = new Thickness(0, 0, 12, 20) };
        content.Children.Add(Notice("Las actualizaciones conservan tus datos automáticamente.",
            "Usa esta opción solo para recuperar un respaldo o cambiar de equipo. Se conservan los usuarios, las ventas, el inventario y la configuración del archivo elegido."));
        var sourceCard = Card(content, "1. Elige e inspecciona el origen");
        sourceCard.Children.Add(Text("Compatible con respaldos ZIP y bases SQLite de POS Ropa. El archivo de origen permanece intacto; no se mezclan registros con la tienda abierta."));
        sourceCard.Children.Add(Label("Archivo de origen"));
        sourceCard.Children.Add(PathRow(_source, "Buscar archivo…", ChooseSource));
        sourceCard.Children.Add(Label("Carpeta de imágenes del origen (opcional para SQLite; el ZIP ya las incluye)"));
        sourceCard.Children.Add(PathRow(_images, "Buscar carpeta…", () => ChooseFolder(_images, "Carpeta de imágenes del origen")));
        _inspect = Button("Inspeccionar archivo", InspectAsync);
        sourceCard.Children.Add(Buttons(_inspect));
        sourceCard.Children.Add(_previewText); sourceCard.Children.Add(_warnings);
        _rows.Columns.Add(new DataGridTextColumn { Header = "Contenido", Binding = new Binding(nameof(SummaryRow.Name)), Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 350 });
        _rows.Columns.Add(new DataGridTextColumn { Header = "Registros", Binding = new Binding(nameof(SummaryRow.Count)), Width = 130, MinWidth = 120 });
        sourceCard.Children.Add(_rows);
        var destinationCard = Card(content, "2. Recupera en una carpeta nueva");
        destinationCard.Children.Add(Text("Se requiere una cuenta administradora de la base elegida. La contraseña se comprueba en una copia privada y nunca se guarda en el formulario ni en registros."));
        destinationCard.Children.Add(Label("Carpeta de destino nueva o completamente vacía"));
        destinationCard.Children.Add(PathRow(_destination, "Elegir destino…", () => ChooseFolder(_destination, "Selecciona una carpeta completamente vacía")));
        destinationCard.Children.Add(Label("Usuario administrador de la base de origen"));
        _username.MaxLength = 40; destinationCard.Children.Add(_username);
        destinationCard.Children.Add(Label("Contraseña de ese administrador")); destinationCard.Children.Add(_password);
        destinationCard.Children.Add(Text("Si ya tienes una tienda abierta, se crea primero una copia de seguridad de sus datos. La recuperación no reemplaza su base ni cambia la carpeta activa."));
        _import = Button("Recuperar copia en el destino", () => ImportAsync(true));
        _import.IsEnabled = false; destinationCard.Children.Add(Buttons(_import));
        destinationCard.Children.Add(_result);
        _open = Button("Abrir la copia recuperada", OpenImportedAsync, true); _open.IsEnabled = false;
        _useAtStartup = Button("Usar esta carpeta al iniciar", () => SaveStartupAsync(true), true); _useAtStartup.IsEnabled = false;
        destinationCard.Children.Add(Buttons(_open, _useAtStartup));
        destinationCard.Children.Add(Text("Abrir la copia solo abre otra ventana. Elige Usar esta carpeta al iniciar si deseas que los siguientes inicios y actualizaciones utilicen la base recuperada."));
        if (_showBackups is not null)
            content.Children.Add(Buttons(Button("Crear o programar respaldos", () => { _showBackups(); return Task.CompletedTask; }, true)));
        content.Children.Add(_status);
        Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _source.TextChanged += (_, _) => InvalidatePreview();
        _images.TextChanged += (_, _) => InvalidatePreview();
        _destination.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "POS Ropa recuperado " + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
    }

    public void Refresh()
    {
        if (_service.IsConfigured && !CanUseCurrentInstallation()) Reset();
        _status.Text = _service.IsConfigured
            ? "La tienda actual sigue abierta. Solo se publica una copia nueva y se conserva el respaldo previo."
            : "Primera ejecución: usa la cuenta administradora que ya existe en la base que vas a recuperar.";
    }

    public void Reset()
    {
        _password.Clear(); _username.Clear(); _preview = null; _imported = null;
        _rows.ItemsSource = null; _previewText.Text = "Todavía no se ha inspeccionado un archivo.";
        _warnings.Text = _result.Text = ""; _import.IsEnabled = _open.IsEnabled = _useAtStartup.IsEnabled = false;
    }

    private void InvalidatePreview()
    {
        if (_busy) return;
        _preview = null; _imported = null; _import.IsEnabled = _open.IsEnabled = _useAtStartup.IsEnabled = false; _rows.ItemsSource = null;
        _previewText.Text = "Inspecciona el archivo para revisar su contenido antes de recuperar.";
        _warnings.Text = _result.Text = "";
    }

    private void ChooseSource()
    {
        var picker = new OpenFileDialog { Title = "Respaldo o base existente de POS Ropa", CheckFileExists = true,
            Filter = "Archivos de POS Ropa (*.zip;*.db;*.sqlite)|*.zip;*.db;*.sqlite|Todos los archivos (*.*)|*.*" };
        if (picker.ShowDialog(Window.GetWindow(this)) == true) _source.Text = picker.FileName;
    }

    private void ChooseFolder(TextBox target, string title)
    {
        var picker = new OpenFolderDialog { Title = title, Multiselect = false };
        if (picker.ShowDialog(Window.GetWindow(this)) == true) target.Text = picker.FolderName;
    }

    private async Task<bool> InspectAsync()
    {
        var source = _source.Text.Trim(); var images = _images.Text.Trim();
        DatabaseImportPreview? preview = null;
        _password.Clear(); _import.IsEnabled = false;
        return await RunAsync(() =>
        {
            AuthorizeCurrentInstallation();
            if (_service.IsConfigured && string.Equals(Path.GetFullPath(source), Path.GetFullPath(_service.DatabasePath), StringComparison.OrdinalIgnoreCase))
                throw new PosException("import_active_source", "La base elegida es la tienda abierta. Crea primero un respaldo ZIP y recupera ese respaldo para obtener una copia estable.");
            preview = _imports.Inspect(source, images.Length == 0 ? null : images);
        }, () =>
        {
            _preview = preview!;
            _previewText.Text = $"{preview!.StoreName} · {preview.BranchName} · {preview.CurrencyCode}\n" +
                $"Origen: {(preview.SourceKind == DatabaseImportSourceKind.BackupZip ? "respaldo ZIP" : "base SQLite")} · Esquema {preview.SourceSchemaVersion} → {preview.TargetSchemaVersion} · {preview.ImageCount} imágenes\n" +
                (preview.RequiresMigration ? "La copia se actualizará al esquema compatible; el origen conserva su versión." : "El esquema es compatible con esta versión del POS.");
            _warnings.Text = string.Join(Environment.NewLine, preview.Warnings);
            _rows.ItemsSource = Describe(preview);
            _import.IsEnabled = true;
        }, "Archivo verificado. Revisa el contenido y el destino antes de continuar.");
    }

    private async Task<bool> ImportAsync(bool confirm)
    {
        var preview = _preview;
        if (preview is null) { _status.Text = "Primero inspecciona el archivo de origen."; return false; }
        var destination = _destination.Text.Trim(); var username = _username.Text.Trim(); var password = _password.Password;
        if (destination.Length == 0) { _status.Text = "Elige una carpeta nueva o completamente vacía como destino."; return false; }
        if (username.Length == 0 || password.Length == 0)
        { _status.Text = "Introduce las credenciales de un administrador de la base elegida."; return false; }
        if (confirm && !UiDialogs.Confirm(Window.GetWindow(this), "Recuperar una copia de POS Ropa",
            $"Origen: {preview.SourcePath}\nTienda: {preview.StoreName}\nDestino: {destination}\n\n" +
            "Se publicará una copia nueva con los usuarios y documentos del origen. La tienda abierta seguirá usando sus datos actuales. ¿Continuar?",
            "Recuperar copia")) return false;
        _password.Clear(); DatabaseImportResult? restored = null; _safetyBackup = null;
        var success = await RunAsync(() =>
        {
            AuthorizeCurrentInstallation();
            if (_service.IsConfigured)
            {
                _service.AuthorizeBackup();
                var dataRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_service.DatabasePath)!, ".."));
                _safetyBackup = Path.Combine(dataRoot, "safety-backups", "antes-de-importar-" + DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N") + ".zip");
                new DatabaseBackup().Create(_service.DatabasePath, Path.Combine(dataRoot, "images"), _safetyBackup);
                AuthorizeCurrentInstallation();
            }
            restored = _imports.Import(preview.Id, destination, username, password);
        }, () =>
        {
            _imported = restored!; _preview = null; _import.IsEnabled = false; _open.IsEnabled = _useAtStartup.IsEnabled = true;
            _result.Text = "Copia recuperada en: " + restored!.Directory +
                (_safetyBackup is null ? "" : "\nRespaldo previo de la tienda actual: " + _safetyBackup) +
                "\nPara entrar, utiliza las cuentas que ya existían en la base recuperada.";
        }, "Recuperación terminada. Puedes revisar la copia en otra instancia.");
        password = "";
        if (!success && _safetyBackup is not null)
            _result.Text = "La recuperación no se completó. Se conserva el respaldo previo: " + _safetyBackup;
        return success;
    }

    private async Task OpenImportedAsync()
    {
        if (_imported is null) return;
        var directory = _imported.Directory;
        if (UiDialogs.Confirm(Window.GetWindow(this), "Abrir la copia recuperada",
            "Se abrirá otra instancia del POS con esta carpeta:\n" + directory +
            "\n\nInicia sesión con una cuenta de la base recuperada. Esta ventana continuará usando su carpeta actual.", "Abrir copia"))
            await RunAsync(() => _launch(directory), () => { }, "Copia abierta en otra instancia. Inicia sesión allí con su cuenta existente.");
    }

    private async Task<bool> SaveStartupAsync(bool confirm)
    {
        if (_imported is null) return false;
        var directory = _imported.Directory;
        if (confirm && !UiDialogs.Confirm(Window.GetWindow(this), "Usar la base recuperada al iniciar",
            "Los próximos inicios normales y actualizaciones del POS usarán esta carpeta:\n" + directory +
            "\n\nLa instancia que está abierta conservará su carpeta actual. Este cambio no combina ni elimina datos. ¿Guardar esta preferencia?", "Usar esta carpeta")) return false;
        return await RunAsync(() => { AuthorizeCurrentInstallation(); _startup.Save(directory); },
            () => _result.Text += "\nCarpeta guardada para los próximos inicios: " + directory,
            "Preferencia guardada. Los próximos inicios normales abrirán la base recuperada.");
    }

    private bool CanUseCurrentInstallation() => _service.GetSession() is { IsLocked: false, Role: UserRole.Administrator } &&
        _service.HasPermission(Permissions.Backup) && _service.HasPermission(Permissions.Restore);

    private void AuthorizeCurrentInstallation()
    {
        if (!_service.IsConfigured) return;
        if (!CanUseCurrentInstallation())
            throw new PosException("forbidden", "Inicia sesión como administrador con permisos de crear y restaurar respaldos.");
        _service.AuthorizeBackup(restore: true);
    }

    private async Task<bool> RunAsync(Action action, Action success, string message)
    {
        if (_busy) return false;
        _busy = true; IsEnabled = false; string? failure = null; _status.Text = "Procesando la copia; espera a que termine…";
        try
        {
            var completed = await _run(() =>
            {
                try { action(); }
                catch (PosException exception) { failure = exception.Message; throw; }
            }, success, message);
            _status.Text = completed ? message : failure ?? "No se completó la operación. Consulta el mensaje de la aplicación y conserva el origen.";
            return completed;
        }
        finally { IsEnabled = true; _busy = false; }
    }

    private static IReadOnlyList<SummaryRow> Describe(DatabaseImportPreview preview)
    {
        var labels = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Users"] = "Usuarios", ["Products"] = "Prendas", ["Variants"] = "Variantes (talla y color)",
            ["Sales"] = "Ventas", ["Customers"] = "Clientes", ["StockBalances"] = "Saldos de inventario",
            ["StockMovements"] = "Movimientos de inventario", ["Balances"] = "Bonos y saldos", ["Layaways"] = "Apartados"
        };
        var order = new[] { "Users", "Sales", "Customers", "Products", "Variants", "StockBalances", "StockMovements", "Balances", "Layaways" };
        return order.Where(preview.Summary.ContainsKey).Select(key => new SummaryRow(labels[key], preview.Summary[key])).ToArray();
    }

    private static TextBox Input() => new() { MaxLength = 1000 };
    private static TextBlock Text(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 10), Foreground = new SolidColorBrush(Color.FromRgb(70, 91, 112)) };
    private static TextBlock Label(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 9, 0, 5) };
    private static Border Notice(string title, string value)
    {
        var panel = new StackPanel(); panel.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, FontSize = 18, FontWeight = FontWeights.SemiBold }); panel.Children.Add(Text(value));
        return new Border { Child = panel, Padding = new Thickness(20), Background = new SolidColorBrush(Color.FromRgb(230, 242, 242)), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 14) };
    }
    private static StackPanel Card(Panel parent, string title)
    {
        var panel = new StackPanel(); panel.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        parent.Children.Add(new Border { Child = panel, Background = Brushes.White, Padding = new Thickness(20), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 14) }); return panel;
    }
    private static Button Button(string label, Func<Task> action, bool secondary = false)
    {
        var button = new Button { Content = label, Margin = new Thickness(0, 8, 10, 8) };
        if (secondary && System.Windows.Application.Current?.TryFindResource("Secondary") is Style style) button.Style = style;
        button.Click += async (_, _) => await action(); return button;
    }
    private static WrapPanel Buttons(params Button[] buttons)
    { var panel = new WrapPanel(); foreach (var button in buttons) panel.Children.Add(button); return panel; }
    private static Grid PathRow(TextBox input, string label, Action browse)
    {
        var panel = new Grid(); panel.ColumnDefinitions.Add(new ColumnDefinition()); panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); panel.Children.Add(input);
        var button = Button(label, () => { browse(); return Task.CompletedTask; }, true); button.Margin = new Thickness(10, 0, 0, 0); Grid.SetColumn(button, 1); panel.Children.Add(button); return panel;
    }
    public void Dispose() { _password.Clear(); _imports.Dispose(); }
    private sealed record SummaryRow(string Name, long Count);
}
