using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Desktop;

/// <summary>Registro local de cajas y terminales del servidor, antes de conectar los clientes centrales.</summary>
public sealed class TerminalManagementControl : UserControl
{
    private readonly PosService _service;
    private readonly Func<Action, Action?, string?, Task<bool>> _run;
    private readonly ComboBox _branch = new() { MinWidth = 310, DisplayMemberPath = "Label", SelectedValuePath = "Id" };
    private readonly TextBox _branchName = Input(), _registerName = Input(), _terminalName = Input();
    private readonly TextBox _connection = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MinHeight = 65, MaxWidth = 850 };
    private readonly ListBox _users = new() { SelectionMode = SelectionMode.Multiple, DisplayMemberPath = "Label", MinHeight = 100, MaxHeight = 190 };
    private readonly TextBlock _result = Note("");
    private readonly DataGrid _terminals = new() { AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, IsReadOnly = true, MinHeight = 150, MaxHeight = 280 };
    private readonly Dictionary<Guid, string> _branchNames = [];
    private readonly Dictionary<Guid, string> _registerNames = [];
    private StoreProfile? _profile;
    private string _sessionKey = "";
    private bool _busy;
    private IReadOnlyList<TerminalRegistration> _rows = [];
    private TerminalRegistration? _lastCreated;
    private PendingRegistration? _pending;

    public TerminalManagementControl(PosService service, Func<Action, Action?, string?, Task<bool>> run)
    {
        _service = service; _run = run;
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(Note("Registra aquí las cajas del servidor antes de conectar los clientes por HTTPS. Cada registro crea una caja y una terminal con identificadores propios; no modifica la caja actualmente abierta."));
        panel.Children.Add(Button("Actualizar terminales y usuarios activos", ReloadAsync)); panel.Children.Add(_terminals);
        panel.Children.Add(Field("Sucursal existente o nueva", _branch)); panel.Children.Add(Field("Nombre de la sucursal", _branchName));
        panel.Children.Add(Field("Nombre de la nueva caja", _registerName)); panel.Children.Add(Field("Nombre de la nueva terminal", _terminalName));
        panel.Children.Add(Note("Usuarios activos autorizados: selección múltiple. Sin selección, las terminales nuevas permiten acceso únicamente a administradores. La gestión de usuarios requiere su permiso independiente."));
        panel.Children.Add(_users); panel.Children.Add(Button("Registrar caja y terminal", RegisterAsync));
        panel.Children.Add(Button("Consultar y reintentar el registro pendiente, mismo ID", RetryAsync));
        panel.Children.Add(_result); panel.Children.Add(Field("Identificador y ejemplo de conexión del cliente", _connection));
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        foreach (var column in new[] { ("Terminal", "Name"), ("ID terminal", "Id"), ("Sucursal", "Branch"), ("ID sucursal", "BranchId"), ("Caja", "Register"), ("ID caja", "RegisterId") })
            _terminals.Columns.Add(new DataGridTextColumn { Header = column.Item1, Binding = new Binding(column.Item2), Width = DataGridLength.Auto });
        _branch.SelectionChanged += (_, _) => LoadBranchName();
        Loaded += async (_, _) => { if (IsEnabled && _profile is null) await Guard(ReloadAsync); };
    }
    /// <summary>Comprueba acceso sin consultar listas desde el hilo visual.</summary>
    public void Refresh()
    {
        var session = _service.GetSession();
        if (session is null || session.IsLocked || !_service.HasPermission(Permissions.SettingsManage)) { Reset(); IsEnabled = false; return; }
        var key = session.UserId + "/" + session.Role;
        if (_sessionKey.Length > 0 && _sessionKey != key) Reset(); _sessionKey = key; IsEnabled = true;
    }
    public void Reset()
    {
        _profile = null; _sessionKey = ""; _rows = []; _pending = null; _lastCreated = null;
        _users.ItemsSource = _terminals.ItemsSource = _branch.ItemsSource = null;
        _branchNames.Clear(); _registerNames.Clear(); _branchName.Clear(); _registerName.Clear(); _terminalName.Clear(); _connection.Clear(); _result.Text = "";
    }
    public async Task ReloadAsync()
    {
        if (_busy || !IsEnabled) return; Snapshot? next = null; _busy = true;
        try { await _run(() => next = Read(), () => Apply(next!), "Cajas y terminales actualizadas."); }
        finally { _busy = false; }
    }
    private Snapshot Read()
    {
        if (!_service.HasPermission(Permissions.SettingsManage)) throw new PosException("forbidden", "No tienes permiso para registrar terminales.");
        return new(_service.GetPublicProfile()!, _service.ListTerminals(), _service.HasPermission(Permissions.UsersManage) ? _service.ListUsers().Where(item => item.Active).ToArray() : []);
    }
    private void Apply(Snapshot snapshot)
    {
        _profile = snapshot.Profile; _rows = snapshot.Terminals;
        _branchNames[_profile.BranchId] = _profile.BranchName; _registerNames[_profile.RegisterId] = _profile.RegisterName;
        _terminals.ItemsSource = _rows.Select(item => new { item.Id, item.Name, item.BranchId, item.RegisterId,
            Branch = _branchNames.GetValueOrDefault(item.BranchId, "Sucursal " + item.BranchId.ToString("N")[..8]),
            Register = _registerNames.GetValueOrDefault(item.RegisterId, "Caja " + item.RegisterId.ToString("N")[..8]) }).ToArray();
        var priorBranch = _branch.SelectedValue;
        _branch.ItemsSource = new[] { new Choice(Guid.Empty, "Crear una sucursal nueva") }.Concat(_rows.Select(item => item.BranchId).Distinct()
            .Select(id => new Choice(id, _branchNames.GetValueOrDefault(id, "Sucursal " + id.ToString("N")[..8])))).ToArray();
        _branch.SelectedValue = priorBranch ?? _profile.BranchId; if (_branch.SelectedIndex < 0) _branch.SelectedValue = _profile.BranchId;
        LoadBranchName();
        var selectedUsers = _users.SelectedItems.OfType<Choice>().Select(item => item.Id).ToHashSet();
        _users.ItemsSource = snapshot.Users.Select(item => new Choice(item.Id, item.DisplayName + " · " + item.Username)).ToArray();
        foreach (var user in _users.Items.OfType<Choice>().Where(item => selectedUsers.Contains(item.Id))) _users.SelectedItems.Add(user);
        _users.IsEnabled = _service.HasPermission(Permissions.UsersManage);
    }
    private void LoadBranchName()
    {
        if (_branch.SelectedValue is not Guid id) return;
        _branchName.IsReadOnly = id != Guid.Empty;
        _branchName.Text = id == Guid.Empty ? "" : _branchNames.GetValueOrDefault(id, "Sucursal " + id.ToString("N")[..8]);
    }
    private Task RegisterAsync()
    {
        if (_busy) return Task.CompletedTask;
        var branchId = _branch.SelectedValue is Guid id ? id : throw Invalid("Selecciona una sucursal.");
        var request = new Registration(branchId, Required(_branchName.Text, "nombre de sucursal"), Required(_registerName.Text, "nombre de caja"),
            Required(_terminalName.Text, "nombre de terminal"), _users.SelectedItems.OfType<Choice>().Select(item => item.Id).Order().ToArray());
        var fingerprint = JsonSerializer.Serialize(request);
        if (_pending is not null && _pending.Fingerprint != fingerprint) throw Invalid("Resuelve primero el registro pendiente. Se conserva el identificador y su contenido original.");
        _pending ??= new(Guid.NewGuid(), request, fingerprint); return RetryAsync();
    }
    private async Task RetryAsync()
    {
        if (_busy || _pending is not { } pending) return; Snapshot? next = null; TerminalRegistration? created = null; var rejected = false; _busy = true;
        try
        {
            var completed = await _run(() =>
            {
                try { var request = pending.Request; created = _service.RegisterTerminal(pending.Id, request.BranchId, request.BranchName, request.RegisterName, request.TerminalName, request.Users); }
                catch (PosException) { rejected = true; throw; }
                next = Read();
            }, () =>
            {
                _branchNames[created!.BranchId] = pending.Request.BranchName; _registerNames[created.RegisterId] = pending.Request.RegisterName;
                Apply(next!);
            }, "Caja y terminal registradas.");
            if (created is not null)
            {
                _lastCreated = created; _pending = null; _registerName.Clear(); _terminalName.Clear();
                _result.Text = "Terminal registrada: " + created.Id + (completed ? "" : ". Actualiza para recargar la lista; el registro ya quedó confirmado.");
                _connection.Text = "Terminal: " + created.Id + Environment.NewLine + "PosRopa.exe --server \"https://NOMBRE-DEL-SERVIDOR:7443\" --terminal \"" + created.Id + "\"";
            }
            else if (rejected) _pending = null;
            else _result.Text = "Conserva el registro pendiente " + pending.Id + " y reintenta el mismo contenido al recuperar el acceso a los datos.";
        }
        finally { _busy = false; }
    }
    /// <summary>Registra dos terminales ficticias usando los mismos formularios, en la sucursal actual y en una nueva.</summary>
    internal async Task<IReadOnlyList<string>> RunSmokeAsync()
    {
        Refresh(); await ReloadAsync(); var checks = new List<string>(); var before = _rows.Count;
        _branch.SelectedValue = _profile!.BranchId; _registerName.Text = "Caja adicional " + Guid.NewGuid().ToString("N")[..6]; _terminalName.Text = "Terminal adicional " + Guid.NewGuid().ToString("N")[..6];
        if (_users.Items.Count > 0) _users.SelectedItems.Add(_users.Items[0]);
        await RegisterAsync();
        if (_lastCreated is null || _lastCreated.BranchId != _profile.BranchId || _rows.Count != before + 1) throw new InvalidOperationException("No se registró la caja adicional de la sucursal actual.");
        checks.Add("Formulario registra caja adicional en la sucursal actual con usuarios autorizados");
        var first = _lastCreated.Id; _branch.SelectedValue = Guid.Empty; _branchName.Text = "Sucursal de ensayo " + Guid.NewGuid().ToString("N")[..6];
        _registerName.Text = "Caja nueva sucursal"; _terminalName.Text = "Terminal nueva " + Guid.NewGuid().ToString("N")[..6]; await RegisterAsync();
        if (_lastCreated is null || _lastCreated.Id == first || _lastCreated.BranchId == _profile.BranchId || _rows.Count != before + 2) throw new InvalidOperationException("No se registró la caja de otra sucursal.");
        checks.Add("Formulario crea otra sucursal con caja y terminal independientes");
        if (!_connection.Text.Contains(_lastCreated.Id.ToString(), StringComparison.Ordinal) || !_connection.Text.Contains("--terminal", StringComparison.Ordinal)) throw new InvalidOperationException("Falta el identificador de conexión del cliente.");
        checks.Add("Registro muestra GUID y comando HTTPS para conectar el cliente"); return checks;
    }
    private async Task Guard(Func<Task> action) { try { await action(); } catch (PosException exception) { _result.Text = exception.Message; } }
    private Button Button(string text, Func<Task> action) { var button = new Button { Content = text, Margin = new Thickness(0, 7, 8, 8) }; button.Click += async (_, _) => await Guard(action); return button; }
    private static TextBox Input() => new() { MinWidth = 290, MaxWidth = 500, MaxLength = 80 };
    private static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 8) };
    private static FrameworkElement Field(string label, FrameworkElement input) { var box = new StackPanel { Margin = new Thickness(0, 0, 0, 8) }; box.Children.Add(Note(label)); box.Children.Add(input); return box; }
    private static string Required(string value, string field) => value.Trim().Length > 0 ? value.Trim() : throw Invalid("Ingresa " + field + ".");
    private static PosException Invalid(string text) => new("form_validation", text);
    private sealed record Choice(Guid Id, string Label);
    private sealed record Registration(Guid BranchId, string BranchName, string RegisterName, string TerminalName, IReadOnlyList<Guid> Users);
    private sealed record PendingRegistration(Guid Id, Registration Request, string Fingerprint);
    private sealed record Snapshot(StoreProfile Profile, IReadOnlyList<TerminalRegistration> Terminals, IReadOnlyList<UserSummary> Users);
}
