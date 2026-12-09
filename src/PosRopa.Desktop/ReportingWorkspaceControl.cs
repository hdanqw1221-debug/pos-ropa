using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Desktop;

/// <summary>Filtros, agrupación y detalle autorizado; exporta la misma instantánea consultada en pantalla.</summary>
public sealed class ReportingWorkspaceControl : UserControl
{
    private readonly IReportingWorkspaceAdapter _adapter;
    private readonly Func<Action, Action?, string?, Task<bool>> _run;
    private readonly DatePicker _from = new() { SelectedDate = DateTime.Today.AddDays(-30) }, _to = new() { SelectedDate = DateTime.Today };
    private readonly ComboBox _variant = Combo(), _product = Combo(), _cashier = Combo(), _location = Combo(), _supplier = Combo(),
        _category = Combo(true), _size = Combo(true), _color = Combo(true), _grouping = Combo();
    private readonly CheckBox _minimum = new() { Content = "Solo inventario bajo mínimo" };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) },
        _detailTitle = new() { TextWrapping = TextWrapping.Wrap };
    private readonly DataGrid _groups = Grid(("Grupo", "Group"), ("Unidades netas", "Quantity"), ("Bruto sin impuesto", "Gross"),
        ("Descuento precio", "Discount"), ("Descuento sin impuesto", "NetDiscount"), ("Neto sin impuesto", "Net"), ("Impuesto", "Tax"), ("Total", "Total"), ("Costo", "Cost"), ("Utilidad bruta", "Profit"));
    private readonly DataGrid _lines = Grid(("Tipo", "Kind"), ("Documento", "Number"), ("Día operativo", "Date"), ("SKU", "Sku"),
        ("Categoría", "Category"), ("Talla", "Size"), ("Color", "Color"), ("Cajero", "Cashier"), ("Cantidad", "Quantity"), ("Neto", "Net"), ("Impuesto", "Tax"), ("Total", "Total"), ("Costo", "Cost"));
    private readonly DataGrid _inventory = Grid(("SKU", "Sku"), ("Ubicación", "Location"), ("Condición", "Condition"), ("Apertura", "OpeningQuantity"),
        ("Cierre", "ClosingQuantity"), ("Disponible", "Available"), ("Reservado", "Reserved"), ("Tránsito", "Transit"), ("Rotación", "Turnover"), ("Costo actual", "Cost"), ("Valor a costo actual", "Value"));
    private readonly DataGrid _purchases = Grid(("Orden", "Id"), ("Proveedor", "Supplier"), ("SKU", "Sku"), ("Pedido", "Ordered"), ("Recibido", "Received"),
        ("Devuelto", "Returned"), ("Pendiente", "Pending"), ("Costo unitario neto", "Cost"));
    private readonly DataGrid _shifts = Grid(("Turno", "Id"), ("Fecha", "Date"), ("Cajero", "Cashier"), ("Fondo", "Opening"),
        ("Esperado", "Expected"), ("Contado", "Counted"), ("Diferencia", "Difference"), ("Motivo", "Reason"));
    private readonly DataGrid _detailLines = Grid(("SKU", "Sku"), ("Cantidad", "Quantity"), ("Neto", "Net"), ("Impuesto", "Tax"), ("Total", "Total"), ("Costo", "Cost"));
    private readonly DataGrid _detailPayments = Grid(("Medio", "Kind"), ("Aplicado", "Amount"), ("Recibido", "Received"), ("Cambio", "Change"), ("Referencia", "Reference"));
    private readonly TabControl _tabs = new();
    private ReportingWorkspaceResult? _result;
    private ReportDocumentDetail? _document;
    private bool _optionsLoaded, _canCosts, _canReports;

    public ReportingWorkspaceControl(IOperationsUiAdapter adapter, Func<Action, Action?, string?, Task<bool>> run)
    {
        _adapter = adapter; _run = run;
        var body = new StackPanel { Margin = new Thickness(12) };
        body.Children.Add(new TextBlock { Text = "Reportes detallados", FontSize = 19 });
        body.Children.Add(Fields(("Desde", _from), ("Hasta", _to), ("Cajero", _cashier), ("Ubicación", _location)));
        body.Children.Add(Fields(("Producto", _product), ("SKU / variante", _variant), ("Categoría", _category)));
        body.Children.Add(Fields(("Talla", _size), ("Color", _color), ("Proveedor de compras e inventario", _supplier), ("Agrupar ventas por", _grouping)));
        _grouping.ItemsSource = new[] { new GroupChoice(ReportGrouping.Day, "Día"), new(ReportGrouping.Cashier, "Cajero"), new(ReportGrouping.Product, "Producto"),
            new(ReportGrouping.Category, "Categoría"), new(ReportGrouping.Size, "Talla"), new(ReportGrouping.Color, "Color"), new(ReportGrouping.Variant, "SKU") };
        _grouping.DisplayMemberPath = "Name"; _grouping.SelectedValuePath = "Value"; _grouping.SelectedIndex = 0;
        _grouping.SelectionChanged += (_, _) => ApplyGroups();
        body.Children.Add(_minimum);
        var buttons = new WrapPanel(); buttons.Children.Add(Button("Actualizar opciones", ReloadOptionsAsync)); buttons.Children.Add(Button("Consultar", QueryAsync));
        buttons.Children.Add(Button("Abrir documento seleccionado", OpenSelectedAsync)); buttons.Children.Add(Button("Exportar CSV / Excel / PDF", ExportAsync)); body.Children.Add(buttons);
        body.Children.Add(_summary);
        body.Children.Add(new TextBlock { Text = "Cobros, anticipos, regalos y cierres usan período y cajero; no se atribuyen a una prenda. Proveedor y mínimo filtran inventario/compras. La valoración usa el costo promedio actual.", TextWrapping = TextWrapping.Wrap });
        AddTab("Ventas agrupadas", _groups); AddTab("Líneas de documentos", _lines); AddTab("Inventario", _inventory); AddTab("Compras", _purchases); AddTab("Cierres", _shifts);
        var detail = new StackPanel(); detail.Children.Add(_detailTitle); detail.Children.Add(_detailLines); detail.Children.Add(_detailPayments); AddTab("Detalle", detail);
        body.Children.Add(_tabs); Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _lines.MouseDoubleClick += async (_, _) => await Guard(OpenSelectedAsync);
    }

    public void Refresh(UiOperationsSnapshot snapshot)
    {
        if ((_canCosts && !snapshot.Permissions.Costs) || !snapshot.Permissions.Reports) Reset();
        _canCosts = snapshot.Permissions.Costs; _canReports = snapshot.Permissions.Reports;
        foreach (var grid in new[] { _groups, _lines, _inventory, _purchases, _detailLines })
            foreach (var column in grid.Columns.Where(column => column.SortMemberPath is "Cost" or "Profit" or "Value")) column.Visibility = _canCosts ? Visibility.Visible : Visibility.Collapsed;
    }
    public void Reset()
    {
        _result = null; _document = null; _optionsLoaded = false; _summary.Text = _detailTitle.Text = "";
        foreach (var grid in new[] { _groups, _lines, _inventory, _purchases, _shifts, _detailLines, _detailPayments }) grid.ItemsSource = null;
        foreach (var combo in new[] { _variant, _product, _cashier, _location, _supplier, _category, _size, _color }) combo.ItemsSource = null;
    }
    public async Task ReloadOptionsAsync()
    {
        ReportingOptions? options = null;
        if (!_canReports) return;
        await _run(() => options = _adapter.GetReportingOptions(), () =>
        {
            Choices(_product, options!.Products); Choices(_variant, options.Variants); Choices(_cashier, options.Cashiers); Choices(_location, options.Locations); Choices(_supplier, options.Suppliers);
            TextChoices(_category, options.Categories); TextChoices(_size, options.Sizes); TextChoices(_color, options.Colors); _optionsLoaded = true;
        }, "Opciones de reportes actualizadas.");
    }
    private ReportingWorkspaceQuery Query()
    {
        var from = DateOnly.FromDateTime(_from.SelectedDate ?? throw Invalid("Selecciona fecha inicial."));
        var to = DateOnly.FromDateTime(_to.SelectedDate ?? throw Invalid("Selecciona fecha final."));
        if (to < from) throw Invalid("La fecha final debe ser igual o posterior a la inicial.");
        return new(new(from, to, Id(_cashier), Id(_variant), Id(_product), _category.Text.Trim(), _size.Text.Trim(), _color.Text.Trim(), Id(_location)),
            new(from, to, Id(_location), _category.Text.Trim(), _size.Text.Trim(), _color.Text.Trim(), Id(_supplier), _minimum.IsChecked == true, Id(_variant), Id(_product)));
    }
    private async Task QueryAsync()
    {
        if (!_optionsLoaded) await ReloadOptionsAsync();
        var query = Query(); ReportingWorkspaceResult? result = null;
        await _run(() => result = _adapter.GetReportingWorkspace(query), () => { _result = result; Apply(); }, "Reportes consultados.");
    }
    private decimal Money(decimal minor) => minor / CatalogRules.Factor(_result?.Operations.Scale ?? 2);
    private void Apply()
    {
        var report = _result!.Operations;
        string Format(decimal minor) => Money(minor).ToString($"F{report.Scale}", CultureInfo.InvariantCulture);
        _summary.Text = $"{report.Currency} · Venta {Format(report.SalesMinor)} · Devolución {Format(report.ReturnsMinor)} · Neto sin impuesto {Format(report.NetMinor)} · Impuesto {Format(report.TaxMinor)}" +
            (report.GrossProfitMinor is decimal profit ? $" · Utilidad bruta {Format(profit)}" : "");
        _lines.ItemsSource = report.Lines.Select(Line).ToArray(); ApplyGroups();
        _inventory.ItemsSource = _result.Inventory.Rows.Select(row => new { row.Sku, row.Location, row.Condition, row.OpeningQuantity, row.ClosingQuantity, row.Available, row.Reserved, row.Transit, row.Turnover,
            Cost = row.CurrentAverageCostMinor is decimal cost ? Money(cost) : (decimal?)null, Value = row.ClosingValueAtCurrentCostMinor is decimal value ? Money(value) : (decimal?)null }).ToArray();
        _purchases.ItemsSource = _result.Purchases.Select(row => new { row.Id, row.Supplier, row.Sku, row.Ordered, row.Received, row.Returned, row.Pending, Cost = row.NetUnitCostMinor is decimal value ? Money(value) : (decimal?)null }).ToArray();
        _shifts.ItemsSource = _result.Shifts.Select(row => new { row.Id, Date = row.BusinessDate.ToString("yyyy-MM-dd"), row.Cashier, Opening = Money(row.OpeningMinor), Expected = Money(row.ExpectedMinor), Counted = Money(row.CountedMinor), Difference = Money(row.DifferenceMinor), row.Reason }).ToArray();
    }
    private LineView Line(ReportLine line) => new(line.DocumentId, line.Kind, line.Number, line.BusinessDate.ToString("yyyy-MM-dd"), line.Sku, line.Category,
        line.Size, line.Color, line.Cashier, line.Quantity, Money(line.NetMinor), Money(line.TaxMinor), Money(line.TotalMinor), line.CostMinor is decimal cost ? Money(cost) : null);
    private void ApplyGroups()
    {
        if (_result is null) return;
        var kind = _grouping.SelectedValue is ReportGrouping selected ? selected : ReportGrouping.Day;
        _result = _result with { Query = _result.Query with { Grouping = kind } };
        _groups.ItemsSource = ReportGroups.Create(_result.Operations, kind).Select(row => new { row.Group, row.Quantity, Gross = Money(row.GrossNetMinor), Discount = Money(row.DiscountsMinor), NetDiscount = Money(row.GrossNetMinor - row.NetMinor), Net = Money(row.NetMinor),
            Tax = Money(row.TaxMinor), Total = Money(row.TotalMinor), Cost = row.CostMinor is decimal cost ? Money(cost) : (decimal?)null, Profit = row.GrossProfitMinor is decimal profit ? Money(profit) : (decimal?)null }).ToArray();
    }
    private Task OpenSelectedAsync() => _lines.SelectedItem is LineView line ? OpenDocumentAsync(line.Id) : throw Invalid("Selecciona una línea de documento.");
    private async Task OpenDocumentAsync(Guid id)
    {
        ReportDocumentDetail? document = null;
        await _run(() => document = _adapter.GetReportingDocument(id), () =>
        {
            _document = document; _detailTitle.Text = $"{document!.Kind} {document.Number} · {document.BusinessDate:yyyy-MM-dd} · {document.Currency}";
            _detailLines.ItemsSource = document.Lines.Select(Line).ToArray();
            _detailPayments.ItemsSource = document.Payments.Select(payment => new { payment.Kind, Amount = Money(payment.AmountMinor), Received = Money(payment.ReceivedMinor), Change = Money(payment.ChangeMinor), payment.Reference }).ToArray();
            _tabs.SelectedIndex = 5;
        }, "Documento autorizado abierto.");
    }
    private async Task ExportAsync()
    {
        var result = _result ?? throw Invalid("Consulta el reporte antes de exportar.");
        var dialog = new SaveFileDialog { Filter = "Excel|*.xlsx|CSV|*.csv|PDF|*.pdf", FileName = "reporte-detallado.xlsx" };
        if (dialog.ShowDialog() == true) { var path = dialog.FileName; await _run(() => _adapter.ExportReportingWorkspace(path, result), null, "Se exportó la instantánea consultada."); }
    }
    internal async Task<IReadOnlyList<string>> RunSmokeAsync(Guid variantId, Guid saleId, DateOnly date, string output)
    {
        await ReloadOptionsAsync(); _variant.SelectedValue = variantId; _from.SelectedDate = _to.SelectedDate = date.ToDateTime(TimeOnly.MinValue); await QueryAsync();
        if (_result is null || _result.Operations.Lines.Count == 0 || _result.Operations.Lines.Any(line => line.VariantId != variantId)) throw Invalid("El filtro de variante no se aplicó.");
        _grouping.SelectedValue = ReportGrouping.Size;
        if (ReportGroups.Create(_result.Operations, ReportGrouping.Size).Sum(row => row.NetMinor) != _result.Operations.NetMinor) throw Invalid("La agrupación no concilia.");
        await OpenDocumentAsync(saleId); if (_document?.Id != saleId) throw Invalid("No se abrió el documento histórico.");
        foreach (var extension in new[] { "csv", "xlsx", "pdf" })
        {
            var path = Path.Combine(output, "reporte-detallado-audit." + extension); var result = _result;
            if (!await _run(() => _adapter.ExportReportingWorkspace(path, result), null, "Exportación de prueba.")) throw Invalid("No se exportó el reporte detallado.");
            if (new FileInfo(path).Length == 0) throw Invalid("La exportación quedó vacía.");
        }
        return ["Reporte filtrado por variante", "Agrupación por talla concilia", "Documento histórico abierto", "CSV de instantánea", "Excel de instantánea", "PDF de instantánea"];
    }
    private void AddTab(string name, UIElement content) => _tabs.Items.Add(new TabItem { Header = name, Content = content });
    private Button Button(string label, Func<Task> action)
    {
        var button = new Button { Content = label, Margin = new Thickness(0, 6, 8, 6) }; button.Click += async (_, _) => await Guard(action); return button;
    }
    private async Task Guard(Func<Task> action) { try { await action(); } catch (Exception exception) { await _run(() => throw exception, null, null); } }
    private static Guid? Id(ComboBox combo) => combo.SelectedValue is Guid id && id != Guid.Empty ? id : null;
    private static PosException Invalid(string message) => new("form_validation", message);
    private static ComboBox Combo(bool editable = false) => new() { MinWidth = 140, MaxWidth = 330, IsEditable = editable, IsTextSearchEnabled = true };
    private static void Choices(ComboBox combo, IReadOnlyList<ReportChoice> rows)
    {
        var prior = combo.SelectedValue; combo.DisplayMemberPath = "Name"; combo.SelectedValuePath = "Id";
        combo.ItemsSource = new[] { new ReportChoice(Guid.Empty, "Todos") }.Concat(rows).ToArray(); combo.SelectedValue = prior is Guid id && rows.Any(row => row.Id == id) ? id : Guid.Empty;
    }
    private static void TextChoices(ComboBox combo, IReadOnlyList<string> rows) { var prior = combo.Text; combo.ItemsSource = new[] { "" }.Concat(rows).ToArray(); combo.Text = prior; }
    private static UIElement Fields(params (string Label, UIElement Input)[] fields)
    {
        var row = new WrapPanel(); foreach (var field in fields) { var cell = new StackPanel { Margin = new Thickness(0, 8, 12, 4) }; cell.Children.Add(new TextBlock { Text = field.Label }); cell.Children.Add(field.Input); row.Children.Add(cell); } return row;
    }
    private static DataGrid Grid(params (string Header, string Property)[] columns)
    {
        var grid = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, MinHeight = 150, MaxHeight = 390, Margin = new Thickness(0, 8, 0, 8) };
        foreach (var (header, property) in columns) grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(property), SortMemberPath = property }); return grid;
    }
    private sealed record GroupChoice(ReportGrouping Value, string Name);
    private sealed record LineView(Guid Id, string Kind, string Number, string Date, string Sku, string Category, string Size, string Color, string Cashier, int Quantity, decimal Net, decimal Tax, decimal Total, decimal? Cost);
}
