using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Desktop;

/// <summary>Perfiles e intentos de impresión y cajón de la terminal, sin confirmar cobros ni modificar documentos.</summary>
public sealed class PrinterWorkspaceControl : UserControl
{
    private readonly IOperationsUiAdapter _adapter;
    private readonly IPrinterWorkspaceAdapter _printer;
    private readonly Func<Action, Action?, string?, Task<bool>> _run;
    private readonly TextBlock _profileSummary = Note("Actualiza para consultar el perfil de esta terminal."), _result = Note("");
    private readonly TabControl _tabs = new();
    private readonly TabItem _configurationPage, _ticketPage, _closurePage, _drawerPage;
    private readonly TextBox _name = Input("Impresora simulada"), _encoding = Input("ibm850"), _codePage = Input("2"), _host = Input(),
        _port = Input("9100"), _timeout = Input("3000"), _feed = Input("3"), _ticketReason = Input(), _closureReason = Input(), _drawerReason = Input();
    private readonly ComboBox _transport = Combo(), _paper = Combo(), _sale = Combo(), _shift = Combo();
    private readonly CheckBox _cut = new() { Content = "Cortar al terminar", IsChecked = true, Margin = new Thickness(0, 8, 12, 8) };
    private readonly DataGrid _history = Grid(("Tipo", "Kind"), ("Documento", "Document"), ("UTC", "Utc"), ("Copia", "Copy"),
        ("Estado", "State"), ("Intentos", "Attempts"), ("Motivo", "Reason"), ("Detalle", "Detail"), ("ID del intento", "Id"));
    private readonly Button _retry;
    private UiOperationsSnapshot? _snapshot;
    private PrinterWorkspaceSnapshot? _data;
    private string _sessionKey = "";
    private bool _busy;
    private PendingAttempt? _pending;
    private AttemptResult? _lastResult;

    public PrinterWorkspaceControl(IOperationsUiAdapter adapter, Func<Action, Action?, string?, Task<bool>> run)
    {
        _adapter = adapter; _printer = adapter; _run = run;
        Foreground = new SolidColorBrush(Color.FromRgb(24, 48, 68)); Background = new SolidColorBrush(Color.FromRgb(248, 250, 252));
        var dock = new DockPanel(); var header = new StackPanel();
        _retry = Button("Consultar / reintentar el mismo intento pendiente", RetryAsync); _retry.Visibility = Visibility.Collapsed;
        header.Children.Add(Buttons(Button("Actualizar perfil e intentos", ReloadAsync), _retry)); header.Children.Add(_profileSummary); header.Children.Add(_result);
        header.Children.Add(Note(adapter is RemoteOperationsUiAdapter
            ? "CENTRAL: la cola Windows o dirección TCP pertenecen al servidor. La impresora y el cajón deben ser accesibles desde ese servidor; esta pantalla no conecta directamente un USB del cliente."
            : "LOCAL: la cola Windows o dirección TCP deben ser accesibles desde este equipo."));
        header.Children.Add(Note("Simulación, aceptación por cola y resultado incierto son estados de transporte. Comprueba papel y equipo antes de pedir otra copia o una nueva apertura de cajón."));
        DockPanel.SetDock(header, Dock.Top); dock.Children.Add(header); dock.Children.Add(_tabs); Content = dock;
        var configuration = Page("Perfil y prueba", out _configurationPage);
        _transport.ItemsSource = Enum.GetValues<PrinterTransport>(); _transport.SelectedItem = PrinterTransport.Simulated;
        _paper.ItemsSource = new[] { 58, 80 }; _paper.SelectedItem = 80;
        if (adapter is PosOperationsUiAdapter) configuration.Children.Add(new UsbThermalSetupControl(profile =>
        {
            _name.Text = profile.Name; _transport.SelectedItem = profile.Transport; _paper.SelectedItem = profile.PaperWidthMm;
            _encoding.Text = profile.EncodingName; _codePage.Text = profile.EscPosCodePage.ToString(CultureInfo.InvariantCulture);
            _feed.Text = profile.FeedLines.ToString(CultureInfo.InvariantCulture); _cut.IsChecked = profile.Cut;
        }));
        configuration.Children.Add(Fields(("Transporte", _transport), ("Papel mm", _paper), ("Nombre / cola RAW Windows", _name), ("Codificación", _encoding), ("Tabla ESC/POS", _codePage),
            ("Host TCP del equipo", _host), ("Puerto TCP del equipo", _port), ("Tiempo de espera ms", _timeout), ("Líneas de avance", _feed)));
        configuration.Children.Add(_cut);
        configuration.Children.Add(Buttons(Button("Guardar perfil de esta terminal", SaveProfileAsync), Button("Prueba de acentos y código, sin cajón", TestAsync)));
        configuration.Children.Add(Note("WindowsRaw requiere una cola ESC/POS ya instalada. TCP utiliza la impresora configurada; no abre puertos de escucha en el cliente. La tabla y la codificación deben coincidir con el manual del modelo."));
        var tickets = Page("Tickets", out _ticketPage);
        tickets.Children.Add(Fields(("Venta histórica", _sale), ("Motivo del original / copia", _ticketReason)));
        tickets.Children.Add(Buttons(Button("Imprimir original", () => PrintTicketAsync(false)), Button("Imprimir copia explícita", () => PrintTicketAsync(true))));
        tickets.Children.Add(Note("Un original enviado o incierto exige una copia para producir otra salida. Ninguna de estas acciones vuelve a cobrar o abre el cajón."));
        var closures = Page("Comprobantes de cierre", out _closurePage);
        closures.Children.Add(Fields(("Turno cerrado", _shift), ("Motivo de copia", _closureReason)));
        closures.Children.Add(Buttons(Button("Imprimir cierre original", () => PrintClosureAsync(false)), Button("Imprimir copia del cierre", () => PrintClosureAsync(true))));
        closures.Children.Add(Note("El comprobante usa los datos históricos del cierre. Imprimir no vuelve a cerrar el turno ni mueve dinero."));
        var drawer = Page("Cajón manual", out _drawerPage);
        drawer.Children.Add(Fields(("Motivo obligatorio de apertura", _drawerReason)));
        drawer.Children.Add(Buttons(Button("Solicitar una apertura de cajón", OpenDrawerAsync)));
        drawer.Children.Add(Note("Cada solicitud manual autoriza un solo intento de pulso. Si su resultado es incierto, comprueba físicamente el cajón antes de solicitar otra apertura con un identificador nuevo."));
        var history = Page("Historial de intentos", out _); history.Children.Add(_history);
        history.Children.Add(Buttons(Button("Reintentar fallo conocido seleccionado, mismo ID", RetrySelectedAsync)));
        history.Children.Add(Note("Solo Ready o Failed permiten reintentar un trabajo de impresión. Sending, Uncertain y los envíos aceptados se revisan sin reenviar; solicita una copia explícita si hace falta otra salida."));
        Loaded += async (_, _) => { if (_snapshot?.Permissions.Peripherals == true && _data is null) await Guard(ReloadAsync); };
    }

    public void Refresh(UiOperationsSnapshot snapshot)
    {
        if (_sessionKey.Length > 0 && _sessionKey != snapshot.SessionKey) Reset();
        _snapshot = snapshot; _sessionKey = snapshot.SessionKey; IsEnabled = snapshot.Permissions.Peripherals;
    }
    public void Reset()
    {
        _snapshot = null; _data = null; _pending = null; _lastResult = null; _sessionKey = ""; _retry.Visibility = Visibility.Collapsed;
        _sale.ItemsSource = _shift.ItemsSource = _history.ItemsSource = null; _ticketReason.Clear(); _closureReason.Clear(); _drawerReason.Clear();
        _result.Text = ""; _profileSummary.Text = "Actualiza para consultar el perfil de esta terminal.";
        _name.Text = "Impresora simulada"; _host.Clear(); _transport.SelectedItem = PrinterTransport.Simulated;
    }
    public async Task ReloadAsync()
    {
        if (_busy || _snapshot?.Permissions.Peripherals != true) return;
        PrinterWorkspaceSnapshot? next = null; _busy = true;
        try { await _run(() => next = _printer.GetPrinterWorkspace(), () => Apply(next!), "Perfil e intentos actualizados."); }
        finally { _busy = false; }
    }
    private void Apply(PrinterWorkspaceSnapshot data)
    {
        _data = data; var profile = data.Profile;
        _name.Text = profile.Name; _transport.SelectedItem = profile.Transport; _paper.SelectedItem = profile.PaperWidthMm;
        _encoding.Text = profile.EncodingName; _codePage.Text = profile.EscPosCodePage.ToString(CultureInfo.InvariantCulture); _host.Text = profile.Host;
        _port.Text = profile.Port.ToString(CultureInfo.InvariantCulture); _timeout.Text = profile.TimeoutMilliseconds.ToString(CultureInfo.InvariantCulture);
        _feed.Text = profile.FeedLines.ToString(CultureInfo.InvariantCulture); _cut.IsChecked = profile.Cut;
        _profileSummary.Text = $"Terminal: {profile.Transport} · Papel {profile.PaperWidthMm} mm · {profile.Name} · {profile.EncodingName}";
        _configurationPage.Visibility = data.CanConfigure ? Visibility.Visible : Visibility.Collapsed;
        _ticketPage.Visibility = data.CanPrint ? Visibility.Visible : Visibility.Collapsed;
        _closurePage.Visibility = data.CanClose ? Visibility.Visible : Visibility.Collapsed;
        _drawerPage.Visibility = data.CanOpenDrawer ? Visibility.Visible : Visibility.Collapsed;
        if (_tabs.SelectedItem is not TabItem tab || tab.Visibility != Visibility.Visible)
            _tabs.SelectedItem = _tabs.Items.OfType<TabItem>().First(item => item.Visibility == Visibility.Visible);
        SetItems(_sale, data.Sales.Select(item => new Choice(item.Id, item.Number + " · " + item.BusinessDate.ToString("yyyy-MM-dd"))).ToArray());
        SetItems(_shift, data.Shifts.Select(item => new Choice(item.Id, item.BusinessDate.ToString("yyyy-MM-dd") + " · " + item.Id.ToString("N")[..8])).ToArray());
        var saleNames = data.Sales.ToDictionary(item => item.Id, item => item.Number);
        _history.ItemsSource = data.Tickets.Select(item => new AttemptRow("Ticket", item.Id, saleNames.GetValueOrDefault(item.SaleId, item.SaleId.ToString()), item.CreatedUtc,
            item.Copy, item.State, item.Attempts, item.Reason, item.LastError)).Concat(data.Closures.Select(item => new AttemptRow("Cierre", item.Id,
                item.ShiftId.ToString("N")[..8], item.CreatedUtc, item.Copy, item.State, item.Attempts, item.Reason, item.LastError)))
            .Concat((data.PeripheralOperations ?? []).Select(item => new AttemptRow(item.Kind == "printer-test" ? "Prueba" : "Cajón", item.Id, item.Kind,
                item.UpdatedUtc, false, item.State.ToString(), item.Attempts, "", item.LastError))).OrderByDescending(item => item.Utc).ToArray();
    }
    private PrinterProfile CaptureProfile()
    {
        if (_data?.CanConfigure != true) throw Invalid("No tienes permiso para configurar periféricos.");
        return new(Required(_name.Text, "nombre o cola"), (PrinterTransport)_transport.SelectedItem, (int)_paper.SelectedItem,
            Required(_encoding.Text, "codificación"), Integer(_codePage.Text, "tabla ESC/POS"), _host.Text.Trim(), Integer(_port.Text, "puerto"),
            Integer(_timeout.Text, "tiempo de espera"), Integer(_feed.Text, "avance"), _cut.IsChecked == true);
    }
    private async Task SaveProfileAsync()
    {
        if (_busy) return; var profile = CaptureProfile(); PrinterWorkspaceSnapshot? next = null; var saved = false; _busy = true;
        try
        {
            var completed = await _run(() => { _printer.SaveWorkspacePrinterProfile(profile); saved = true; next = _printer.GetPrinterWorkspace(); },
                () => { Apply(next!); _result.Text = "Perfil guardado. Ejecuta una prueba antes de usar hardware real."; }, "Perfil guardado.");
            if (!completed && saved) _result.Text = "El perfil quedó guardado; actualiza para recargar sus datos.";
        }
        finally { _busy = false; }
    }
    private Task TestAsync() => Start("Prueba de impresora", new { action = "test" }, id => Result(_printer.TestWorkspacePrinter(id)));
    private Task PrintTicketAsync(bool copy)
    {
        if (_data?.CanPrint != true) throw Invalid("No tienes permiso para imprimir tickets.");
        var saleId = Selected(_sale, "venta"); var reason = Required(_ticketReason.Text, "motivo del original o copia");
        return Start(copy ? "Copia de ticket" : "Original de ticket", new { saleId, copy, reason }, id => Result(_printer.PrintWorkspaceTicket(new(id, saleId, copy, reason))));
    }
    private Task PrintClosureAsync(bool copy)
    {
        if (_data?.CanClose != true) throw Invalid("No tienes permiso para imprimir cierres.");
        var shiftId = Selected(_shift, "turno cerrado"); var reason = copy ? Required(_closureReason.Text, "motivo de copia") : "Original del comprobante de cierre";
        return Start(copy ? "Copia de cierre" : "Original de cierre", new { shiftId, copy, reason }, id => Result(_printer.PrintWorkspaceClosure(new(id, shiftId, copy, reason))));
    }
    private Task OpenDrawerAsync()
    {
        if (_data?.CanOpenDrawer != true) throw Invalid("No tienes permiso para abrir el cajón.");
        var reason = Required(_drawerReason.Text, "motivo de apertura");
        return Start("Apertura manual de cajón", new { reason }, id => Result(_printer.OpenWorkspaceDrawer(new(id, reason))));
    }
    private Task RetrySelectedAsync()
    {
        var selected = _history.SelectedItem as AttemptRow ?? throw Invalid("Selecciona un intento de impresión.");
        if (selected.Kind is not ("Ticket" or "Cierre")) throw Invalid("El cajón y las pruebas se consultan sin repetir su pulso o salida. Inicia una solicitud nueva solo después de revisar el equipo.");
        if (selected.State is not ("Ready" or "Failed")) throw Invalid("El trabajo ya inició un envío. Revisa su estado y solicita una copia si necesitas otra salida.");
        if (selected.Kind == "Ticket")
        {
            var job = _data!.Tickets.Single(item => item.Id == selected.Id);
            var reason = job.RequestReason ?? throw Invalid("Este intento legado no conserva el contenido exacto de la solicitud. Revisa su estado y solicita una salida nueva explícita si corresponde.");
            var request = new TicketPrintCommand(job.Id, job.SaleId, job.Copy, reason);
            return Start(job.Copy ? "Copia de ticket" : "Original de ticket", new { saleId = job.SaleId, copy = job.Copy, reason }, _ => Result(_printer.PrintWorkspaceTicket(request)), job.Id);
        }
        var closure = _data!.Closures.Single(item => item.Id == selected.Id);
        var requestReason = closure.RequestReason ?? throw Invalid("Este intento legado no conserva el contenido exacto de la solicitud. Revisa su estado y solicita una salida nueva explícita si corresponde.");
        var command = new ShiftClosurePrintCommand(closure.Id, closure.ShiftId, closure.Copy, requestReason);
        return Start(closure.Copy ? "Copia de cierre" : "Original de cierre", new { shiftId = closure.ShiftId, copy = closure.Copy, reason = requestReason }, _ => Result(_printer.PrintWorkspaceClosure(command)), closure.Id);
    }
    private async Task Start(string name, object payload, Func<Guid, AttemptResult> execute, Guid? existingId = null)
    {
        if (_busy) return; var fingerprint = name + "/" + JsonSerializer.Serialize(payload, payload.GetType());
        if (_pending is not null && (_pending.Fingerprint != fingerprint || existingId is Guid id && _pending.Id != id))
            throw Invalid("Resuelve primero el intento pendiente con el botón de consulta y reintento. Se conserva su solicitud original.");
        _pending ??= new(existingId ?? Guid.NewGuid(), fingerprint, name, execute); await RetryAsync();
    }
    private async Task RetryAsync()
    {
        if (_busy || _pending is not { } pending) return;
        AttemptResult? result = null; PrinterWorkspaceSnapshot? next = null; _busy = true;
        try
        {
            await _run(() => { result = pending.Execute(pending.Id); next = _printer.GetPrinterWorkspace(); }, () => Apply(next!), pending.Name + ": resultado registrado.");
            if (result is not null)
            {
                _lastResult = result;
                _result.Text = $"{pending.Name} · {result.State} · Intento {pending.Id}. {result.Detail}";
                if (result.State is "Failed" or "Ready") { _retry.Visibility = Visibility.Visible; _retry.Content = "Reintentar fallo anterior al envío, mismo ID"; }
                else { _pending = null; _retry.Visibility = Visibility.Collapsed; }
            }
            else if (_adapter.HasUncertainOperation(pending.Id))
            {
                _retry.Visibility = Visibility.Visible; _retry.Content = "Consultar / reintentar el mismo intento pendiente";
                _result.Text = $"Respuesta pendiente · {pending.Id}. Conserva este intento; no solicites otra salida o pulso hasta conocer su estado.";
            }
            else { _pending = null; _retry.Visibility = Visibility.Collapsed; }
        }
        finally { _busy = false; }
    }
    private static AttemptResult Result(PrintJob job) => new(job.Id, job.State, job.LastError);
    private static AttemptResult Result(ShiftPrintJob job) => new(job.Id, job.State, job.LastError);
    private static AttemptResult Result(ExternalOperation operation) => new(operation.Id, operation.State.ToString(), operation.LastError);

    /// <summary>Prueba los formularios con transporte simulado y documentos explícitos de una base de ensayo.</summary>
    internal async Task<IReadOnlyList<string>> RunSmokeAsync(Guid saleId, Guid? closedShiftId = null)
    {
        var checks = new List<string>();
        void Check(bool valid, string text) { if (!valid) throw new InvalidOperationException(text); checks.Add(text); }
        await ReloadAsync(); var salesBefore = _data!.Sales.Count;
        if (_data.CanConfigure)
        {
            _transport.SelectedItem = PrinterTransport.Simulated; _name.Text = "Impresora simulada de auditoría"; _paper.SelectedItem = 58;
            await SaveProfileAsync(); Check(_data!.Profile.Transport == PrinterTransport.Simulated && _data.Profile.PaperWidthMm == 58, "Perfil simulado de 58 mm guardado desde formulario");
            await TestAsync(); Check(_lastResult?.State == ExternalState.Approved.ToString(), "Prueba de acentos y código sin cobrar ni abrir cajón");
            _paper.SelectedItem = 80; await SaveProfileAsync(); Check(_data!.Profile.PaperWidthMm == 80, "Perfil cambia a 80 mm desde formulario");
        }
        _sale.SelectedValue = saleId; _ticketReason.Text = "Salida de ticket del ensayo de periféricos";
        var hasOriginal = _data!.Tickets.Any(item => item.SaleId == saleId && !item.Copy && item.Attempts > 0 && item.State != "Failed");
        if (!hasOriginal) await PrintTicketAsync(false);
        Check(_data!.Tickets.Any(item => item.SaleId == saleId && !item.Copy && item.State == "Simulated"), "Original histórico de ticket disponible sin nuevo cobro");
        _ticketReason.Text = "Copia auditada del ensayo de periféricos"; await PrintTicketAsync(true);
        Check(_data!.Tickets.Any(item => item.SaleId == saleId && item.Copy && item.Reason == "Copia auditada del ensayo de periféricos" && item.State == "Simulated"), "Copia de ticket conserva motivo e intento simulado");
        if (closedShiftId is Guid shiftId && _data.CanClose)
        {
            _shift.SelectedValue = shiftId;
            var prior = _data.Closures.Any(item => item.ShiftId == shiftId && !item.Copy && item.Attempts > 0 && item.State != "Failed");
            if (!prior) await PrintClosureAsync(false);
            Check(_data!.Closures.Any(item => item.ShiftId == shiftId && !item.Copy && item.State == "Simulated"), "Cierre original histórico impreso sin volver a cerrar");
            _closureReason.Text = "Copia auditada del cierre"; await PrintClosureAsync(true);
            Check(_data!.Closures.Any(item => item.ShiftId == shiftId && item.Copy && item.Reason == "Copia auditada del cierre" && item.State == "Simulated"), "Copia de cierre conserva motivo e intento simulado");
        }
        if (_data.CanOpenDrawer)
        {
            _drawerReason.Text = "Apertura manual simulada de auditoría"; await OpenDrawerAsync();
            Check(_lastResult?.State == ExternalState.Approved.ToString(), "Apertura manual simulada conserva un intento separado");
        }
        Check(_data!.Sales.Count == salesBefore, "Impresión, prueba y cajón no generan ventas nuevas");
        _tabs.SelectedIndex = _tabs.Items.Count - 1; return checks;
    }
    private async Task Guard(Func<Task> action) { try { await action(); } catch (PosException exception) { _result.Text = exception.Message; } }
    private Button Button(string label, Func<Task> action)
    {
        var button = new Button { Content = label, Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 5, 8, 8) };
        button.Click += async (_, _) => await Guard(action); return button;
    }
    private StackPanel Page(string label, out TabItem tab)
    {
        var panel = new StackPanel { Margin = new Thickness(12) }; tab = new() { Header = label, Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        _tabs.Items.Add(tab); return panel;
    }
    private static TextBox Input(string text = "") => new() { Text = text, MinWidth = 155, MaxWidth = 410, MaxLength = 200, Padding = new Thickness(6) };
    private static ComboBox Combo() => new() { MinWidth = 175, MaxWidth = 410, Padding = new Thickness(6) };
    private static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 7) };
    private static WrapPanel Fields(params (string Label, Control Input)[] fields)
    {
        var panel = new WrapPanel();
        foreach (var field in fields) { var box = new StackPanel { Margin = new Thickness(0, 0, 12, 8) }; box.Children.Add(Note(field.Label)); box.Children.Add(field.Input); panel.Children.Add(box); } return panel;
    }
    private static WrapPanel Buttons(params Button[] buttons) { var panel = new WrapPanel(); foreach (var button in buttons) panel.Children.Add(button); return panel; }
    private static DataGrid Grid(params (string Label, string Property)[] columns)
    {
        var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, IsReadOnly = true, MinHeight = 200, MaxHeight = 430, Margin = new Thickness(0, 5, 0, 8) };
        foreach (var column in columns) grid.Columns.Add(new DataGridTextColumn { Header = column.Label, Binding = new Binding(column.Property), Width = DataGridLength.Auto }); return grid;
    }
    private static void SetItems(ComboBox combo, IReadOnlyList<Choice> choices)
    {
        var selected = combo.SelectedValue; combo.DisplayMemberPath = nameof(Choice.Label); combo.SelectedValuePath = nameof(Choice.Id); combo.ItemsSource = choices;
        if (selected is not null) combo.SelectedValue = selected; if (combo.SelectedIndex < 0 && choices.Count > 0) combo.SelectedIndex = 0;
    }
    private static Guid Selected(ComboBox combo, string field) => combo.SelectedValue is Guid id ? id : throw Invalid("Selecciona " + field + ".");
    private static int Integer(string text, string field) => int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : throw Invalid("Ingresa " + field + " como entero.");
    private static string Required(string text, string field) => text.Trim().Length > 0 ? text.Trim() : throw Invalid("Ingresa " + field + ".");
    private static PosException Invalid(string text) => new("form_validation", text);
    private sealed record Choice(Guid Id, string Label);
    private sealed record AttemptRow(string Kind, Guid Id, string Document, DateTimeOffset Utc, bool Copy, string State, int Attempts, string Reason, string Detail);
    private sealed record AttemptResult(Guid Id, string State, string Detail);
    private sealed record PendingAttempt(Guid Id, string Fingerprint, string Name, Func<Guid, AttemptResult> Execute);
}
