using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Desktop;

/// <summary>Aprobación explícita de un conteo del cajero sin reemplazar su identidad ni elevar sus permisos.</summary>
public sealed class ShiftApprovalControl : UserControl
{
    private readonly IOperationsUiAdapter _adapter;
    private readonly Func<Action, Action?, string?, Task<bool>> _run;
    private readonly DataGrid _pending = new() { AutoGenerateColumns = false, IsReadOnly = true, MinHeight = 150, MaxHeight = 400, SelectionMode = DataGridSelectionMode.Single };
    private readonly TextBox _reason = new() { MaxLength = 200, MinWidth = 350 };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap }, _result = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 8) };
    private readonly Dictionary<string, (string Fingerprint, Guid Id)> _operations = [];
    private UiOperationsSnapshot? _snapshot;
    private IReadOnlyList<ApprovalRow> _rows = [];
    private UiShiftApprovalRequest? _lastRequest;
    private ShiftRecord? _lastApproved;
    private string _sessionKey = "";

    public ShiftApprovalControl(IOperationsUiAdapter adapter, Func<Action, Action?, string?, Task<bool>> run)
    {
        _adapter = adapter; _run = run;
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock { Text = "Aprobar cierre de la caja actual", FontSize = 19, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(_summary);
        panel.Children.Add(new TextBlock { Text = "El cajero registra su conteo antes de solicitar autorización. Un supervisor revisa el importe, diferencia y motivo. Nuevos movimientos o un reconteo invalidan la selección anterior.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 8) });
        panel.Children.Add(Button("Consultar conteos pendientes", LoadAsync));
        foreach (var (header, property) in new[] { ("Turno", "Number"), ("Cajero que contó", "Operator"), ("Caja", "Register"), ("Fecha comercial", "Date"),
            ("Contado", "Counted"), ("Esperado", "Expected"), ("Diferencia", "Difference"), ("Revisión", "State") })
            _pending.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(property), MinWidth = 100, Width = DataGridLength.Auto });
        panel.Children.Add(_pending);
        panel.Children.Add(new TextBlock { Text = "Motivo de autorización", Margin = new Thickness(0, 12, 0, 5) }); panel.Children.Add(_reason);
        panel.Children.Add(Button("Autorizar y cerrar turno seleccionado", ApproveAsync)); panel.Children.Add(_result);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    public void Refresh(UiOperationsSnapshot snapshot)
    {
        if (_sessionKey != snapshot.SessionKey) { Reset(); _sessionKey = snapshot.SessionKey; }
        _snapshot = snapshot;
        Visibility = snapshot.Permissions.CashClose && snapshot.Permissions.CashMove ? Visibility.Visible : Visibility.Collapsed;
        _summary.Text = $"{snapshot.Currency} · Solo la caja y sucursal de esta sesión · Se conservan cajero y supervisor por separado.";
        if (Visibility == Visibility.Collapsed) Reset();
    }
    public void Reset()
    {
        _snapshot = null; _sessionKey = ""; _reason.Clear(); _result.Text = _summary.Text = "";
        _operations.Clear(); _rows = []; _pending.ItemsSource = null; _lastRequest = null; _lastApproved = null;
    }
    private async Task LoadAsync()
    {
        var session = _sessionKey; IReadOnlyList<PendingShiftClosure> rows = [];
        await _run(() => rows = _adapter.GetWorkspacePendingClosures(), () =>
        {
            if (_sessionKey != session) return;
            var selected = (_pending.SelectedItem as ApprovalRow)?.Pending.ShiftId;
            _rows = rows.Select(row => new ApprovalRow(row, Amount(row.CountedMinor), Amount(row.ExpectedMinor), Amount(row.DifferenceMinor))).ToArray();
            _pending.ItemsSource = _rows; _pending.SelectedItem = _rows.FirstOrDefault(row => row.Pending.ShiftId == selected) ?? _rows.FirstOrDefault();
            _result.Text = rows.Count == 0 ? "No hay conteos pendientes de esta caja." : "Revisa el último conteo y su diferencia antes de autorizar.";
        }, null);
    }
    private async Task ApproveAsync()
    {
        var row = (_pending.SelectedItem as ApprovalRow)?.Pending ?? throw Invalid("Selecciona un conteo pendiente.");
        if (row.RequiresRecount) throw Invalid("El cajero debe registrar un conteo nuevo antes de autorizar. No se aprueban importes anteriores a los últimos movimientos.");
        var reason = _reason.Text.Trim(); if (reason.Length == 0) throw Invalid("Introduce el motivo de autorización.");
        var request = new UiShiftApprovalRequest(Guid.Empty, row.ShiftId, row.CountId, row.LedgerVersion, reason);
        var fingerprint = JsonSerializer.Serialize(request); const string key = "shift-approval";
        if (_operations.TryGetValue(key, out var prior) && prior.Fingerprint != fingerprint && _adapter.HasUncertainOperation(prior.Id))
            throw Invalid($"Consulta primero el resultado de la autorización pendiente {prior.Id}; conserva su contenido.");
        if (!_operations.TryGetValue(key, out var operation) || operation.Fingerprint != fingerprint) _operations[key] = operation = (fingerprint, Guid.NewGuid());
        var command = request with { OperationId = operation.Id }; ShiftRecord? closed = null;
        if (await _run(() => closed = _adapter.ApproveWorkspaceShiftClose(command), () =>
        {
            _lastApproved = closed; _lastRequest = command; _operations.Remove(key); _reason.Clear();
            _result.Text = "Turno cerrado con autorización registrada. El cajero y el conteo originales permanecen en el comprobante.";
        }, null)) await LoadAsync();
    }
    internal async Task<IReadOnlyList<string>> RunSmokeAsync(Guid shiftId, Guid countId)
    {
        var checks = new List<string>(); await LoadAsync();
        var row = _rows.Single(item => item.Pending.ShiftId == shiftId); _pending.SelectedItem = row;
        Check(row.Pending.CountId == countId && !row.Pending.RequiresRecount, "Cierre supervisado: último conteo del cajero y revisión vigentes visibles");
        _reason.Text = "Autorización de diferencia en turno ficticio de auditoría"; await ApproveAsync();
        Check(_lastApproved is { ClosedUtc: not null, ApprovedByUserId: not null } && _lastApproved.ApprovalCountId == countId &&
            _lastApproved.ApprovedByUserId != _lastApproved.UserId && _lastApproved.ApprovalReason == "Autorización de diferencia en turno ficticio de auditoría",
            "Cierre supervisado: preserva cajero, conteo, autorizador y motivo separados");
        Check(_rows.All(item => item.Pending.ShiftId != shiftId), "Cierre supervisado: turno aprobado desaparece de pendientes");
        ShiftRecord? replay = null; await _run(() => replay = _adapter.ApproveWorkspaceShiftClose(_lastRequest!), null, null);
        Check(replay == _lastApproved, "Cierre supervisado: reintento exacto devuelve el mismo cierre sin duplicar efectos");
        return checks;
        void Check(bool condition, string label) { if (!condition) throw new InvalidOperationException(label); checks.Add(label); }
    }
    private decimal Amount(long minor) => minor / CatalogRules.Factor(_snapshot?.Scale ?? 2);
    private Button Button(string label, Func<Task> action)
    {
        var button = new Button { Content = label, Margin = new Thickness(0, 8, 0, 8), HorizontalAlignment = HorizontalAlignment.Left };
        button.Click += async (_, _) => { try { await action(); } catch (Exception error) { await _run(() => throw error, null, null); } }; return button;
    }
    private static PosException Invalid(string message) => new("form_validation", message);
    private sealed record ApprovalRow(PendingShiftClosure Pending, decimal Counted, decimal Expected, decimal Difference)
    {
        public string Number => Pending.ShiftId.ToString("N")[..8];
        public string Operator => Pending.OperatorName;
        public string Register => Pending.RegisterName;
        public string Date => Pending.BusinessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        public string State => Pending.RequiresRecount ? "Requiere nuevo conteo" : "Vigente";
    }
}
