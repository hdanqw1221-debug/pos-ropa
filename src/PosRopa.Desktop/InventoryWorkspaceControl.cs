using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Desktop;

/// <summary>Compras y traslados multilínea, proveedores, condiciones y mínimos, mediante casos de uso autorizados.</summary>
/// <remarks>Las solicitudes se capturan en el hilo visual y se mantienen completas al desconocer su resultado.</remarks>
public sealed class InventoryWorkspaceControl : UserControl
{
    private readonly IOperationsUiAdapter _adapter;
    private readonly IInventoryWorkspaceAdapter _inventory;
    private readonly Func<Action, Action?, string?, Task<bool>> _run;
    private readonly TextBlock _result = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
    private readonly TabControl _tabs = new();
    private readonly TabItem _purchasePage, _ledgerPage;
    private readonly ObservableCollection<PurchaseDraftRow> _draft = [];
    private readonly ObservableCollection<TransferDraftRow> _transferDraft = [];
    private readonly ObservableCollection<PurchaseQuantityRow> _purchaseLines = [];
    private readonly ObservableCollection<TransferQuantityRow> _transferLines = [];
    private readonly DataGrid _stock = Grid(("SKU", "Sku"), ("Prenda", "Name"), ("Categoría", "Category"), ("Talla", "Size"), ("Color", "Color"),
        ("Ubicación", "Location"), ("Condición", "Condition"), ("Físico", "Quantity"), ("Reservado", "Reserved"), ("Disponible", "Available"), ("Mínimo", "MinimumStock"), ("Tránsito", "Transit"), ("Costo", "AverageUnitCost"));
    private readonly DataGrid _suppliers = Grid(("Proveedor", "Name"), ("Referencia", "Reference"), ("Teléfono", "Phone"), ("Correo", "Email"), ("Activo", "Active"));
    private readonly DataGrid _orders = Grid(("Pedido", "Number"), ("Proveedor", "Supplier"), ("Estado", "State"), ("Líneas", "Count"), ("Pendiente", "Pending"));
    private readonly DataGrid _orderDraftGrid = Grid(("SKU", "Sku"), ("Cantidad", "Quantity"), ("Costo unitario", "UnitCost"), ("Descuento %", "DiscountPercent"));
    private readonly DataGrid _orderLinesGrid = Grid(("SKU", "Sku"), ("Pedido", "Ordered"), ("Recibido", "Received"), ("Devuelto", "Returned"), ("Pendiente", "Pending"), ("Cantidad a operar", "Quantity"));
    private readonly DataGrid _transfers = Grid(("Traslado", "Number"), ("Origen", "Origin"), ("Destino", "Destination"), ("Estado", "State"), ("Líneas", "Count"));
    private readonly DataGrid _transferDraftGrid = Grid(("SKU", "Sku"), ("Cantidad", "Quantity"));
    private readonly DataGrid _transferLinesGrid = Grid(("SKU", "Sku"), ("Despachado", "Quantity"), ("Recibido histórico", "HistoricalReceived"), ("Recibir ahora", "Receive"));
    private readonly DataGrid _ledgerGrid = Grid(("Fecha UTC", "Occurred"), ("SKU", "Sku"), ("Ubicación", "Location"), ("Condición", "Condition"),
        ("Tipo", "Kind"), ("Cantidad", "Quantity"), ("Reserva", "Reserved"), ("Tránsito", "Transit"), ("Costo", "Cost"), ("Referencia", "Reference"), ("Motivo", "Reason"));
    private readonly ComboBox _filterLocation = Combo(), _conditionVariant = Combo(), _conditionLocation = Combo(), _conditionFrom = Combo(), _conditionTo = Combo(),
        _adjustVariant = Combo(), _adjustLocation = Combo(), _adjustCondition = Combo(), _ledgerVariant = Combo(), _ledgerLocation = Combo(),
        _purchaseSupplier = Combo(), _purchaseVariant = Combo(), _receiveLocation = Combo(), _transferVariant = Combo(), _origin = Combo(), _destination = Combo();
    private readonly TextBox _category = Input(), _size = Input(), _color = Input(), _conditionQuantity = Input("1"), _conditionReason = Input(),
        _adjustQuantity = Input("1"), _adjustCost = Input("0"), _adjustReason = Input(),
        _supplierName = Input(), _supplierReference = Input(), _supplierPhone = Input(), _supplierEmail = Input(),
        _purchaseQuantity = Input("1"), _purchaseCost = Input("0"), _purchaseDiscount = Input("0"), _purchaseReason = Input(),
        _transferQuantity = Input("1"), _transferReason = Input();
    private FrameworkElement? _adjustCostField;
    private readonly CheckBox _minimum = new() { Content = "Solo disponibilidad por debajo del mínimo", Margin = new Thickness(0, 8, 12, 8) },
        _supplierActive = new() { Content = "Proveedor activo", IsChecked = true, Margin = new Thickness(0, 8, 12, 8) };
    private readonly Button _retry;
    private UiOperationsSnapshot? _snapshot;
    private InventoryWorkspaceSnapshot? _data;
    private SupplierRecord? _selectedSupplier;
    private PurchaseOrderRecord? _selectedPurchase;
    private StockTransferRecord? _selectedTransfer;
    private string _sessionKey = "";
    private bool _busy;
    private PendingAction? _pending;

    public InventoryWorkspaceControl(IOperationsUiAdapter adapter, Func<Action, Action?, string?, Task<bool>> run)
    {
        _adapter = adapter;
        _inventory = adapter as IInventoryWorkspaceAdapter ?? throw new ArgumentException("El adaptador no ofrece el espacio de inventario.", nameof(adapter));
        _run = run;
        Foreground = new SolidColorBrush(Color.FromRgb(24, 48, 68));
        Background = new SolidColorBrush(Color.FromRgb(248, 250, 252));
        var dock = new DockPanel(); var header = new StackPanel();
        _retry = Button("Consultar y reintentar operación pendiente", RetryPendingAsync);
        _retry.Visibility = Visibility.Collapsed;
        header.Children.Add(Buttons(Button("Actualizar datos", ReloadAsync), _retry)); header.Children.Add(_result);
        DockPanel.SetDock(header, Dock.Top); dock.Children.Add(header); dock.Children.Add(_tabs); Content = dock;
        BuildStock(); BuildSuppliers(); _purchasePage = BuildPurchases(); BuildTransfers(); _ledgerPage = BuildLedger();
        _orderDraftGrid.ItemsSource = _draft; _transferDraftGrid.ItemsSource = _transferDraft;
        _orderLinesGrid.ItemsSource = _purchaseLines; _transferLinesGrid.ItemsSource = _transferLines;
        Editable(_orderLinesGrid, "Quantity"); Editable(_transferLinesGrid, "Receive");
        _conditionFrom.ItemsSource = Enum.GetValues<InventoryCondition>(); _conditionFrom.SelectedItem = InventoryCondition.Salable;
        _conditionTo.ItemsSource = Enum.GetValues<InventoryCondition>(); _conditionTo.SelectedItem = InventoryCondition.Damaged;
        _adjustCondition.ItemsSource = Enum.GetValues<InventoryCondition>(); _adjustCondition.SelectedItem = InventoryCondition.Salable;
        _suppliers.SelectionChanged += (_, _) => LoadSupplier();
        _orders.SelectionChanged += (_, _) => LoadPurchase();
        _transfers.SelectionChanged += (_, _) => LoadTransfer();
        Loaded += async (_, _) => { if (_snapshot?.Permissions.Inventory == true && _data is null) await Guard(ReloadAsync); };
    }

    /// <summary>Actualiza opciones y permisos sin ejecutar consultas desde el hilo visual.</summary>
    public void Refresh(UiOperationsSnapshot snapshot)
    {
        if (_sessionKey.Length > 0 && _sessionKey != snapshot.SessionKey) Reset();
        _sessionKey = snapshot.SessionKey; _snapshot = snapshot; IsEnabled = snapshot.Permissions.Inventory;
        _purchasePage.Visibility = snapshot.Permissions.Costs ? Visibility.Visible : Visibility.Collapsed;
        _ledgerPage.Visibility = snapshot.Permissions.Costs ? Visibility.Visible : Visibility.Collapsed;
        if (_adjustCostField is not null) _adjustCostField.Visibility = snapshot.Permissions.Costs ? Visibility.Visible : Visibility.Collapsed;
        _stock.Columns[^1].Visibility = snapshot.Permissions.Costs ? Visibility.Visible : Visibility.Collapsed;
        foreach (var combo in new[] { _conditionVariant, _adjustVariant, _purchaseVariant, _transferVariant }) SetItems(combo, snapshot.Variants, "Label", "Id");
        foreach (var combo in new[] { _conditionLocation, _adjustLocation, _receiveLocation, _origin, _destination }) SetItems(combo, snapshot.Locations, "Name", "Id");
        SetItems(_filterLocation, new[] { new UiLocation(Guid.Empty, "Todas las ubicaciones") }.Concat(snapshot.Locations).ToArray(), "Name", "Id");
        SetItems(_ledgerVariant, new[] { new UiVariant(Guid.Empty, "TODAS", "Todas las variantes", 0m, []) }.Concat(snapshot.Variants).ToArray(), "Label", "Id");
        SetItems(_ledgerLocation, new[] { new UiLocation(Guid.Empty, "Todas las ubicaciones") }.Concat(snapshot.Locations).ToArray(), "Name", "Id");
        if (_destination.Items.Count > 1 && Equals(_destination.SelectedValue, _origin.SelectedValue)) _destination.SelectedIndex = 1;
    }

    /// <summary>Elimina datos de la sesión anterior; los pendientes remotos también se conservan en el diario del cliente.</summary>
    public void Reset()
    {
        _snapshot = null; _data = null; _sessionKey = ""; _pending = null; _retry.Visibility = Visibility.Collapsed;
        _draft.Clear(); _transferDraft.Clear(); _purchaseLines.Clear(); _transferLines.Clear();
        _stock.ItemsSource = null; _suppliers.ItemsSource = null; _orders.ItemsSource = null; _transfers.ItemsSource = null; _ledgerGrid.ItemsSource = null;
        _purchaseSupplier.ItemsSource = null;
        _selectedSupplier = null; _selectedPurchase = null; _selectedTransfer = null; _result.Text = "";
        foreach (var input in new[] { _supplierName, _supplierReference, _supplierPhone, _supplierEmail, _conditionReason, _adjustReason, _purchaseReason, _transferReason }) input.Clear();
    }

    public async Task ReloadAsync()
    {
        if (_busy || _snapshot?.Permissions.Inventory != true) return;
        var filter = CaptureFilter(); InventoryWorkspaceSnapshot? data = null;
        _busy = true;
        try { await _run(() => data = _inventory.GetInventoryWorkspace(filter), () => Apply(data!), "Inventario actualizado."); }
        finally { _busy = false; }
    }

    private void BuildStock()
    {
        var page = Page("Existencias y condiciones");
        page.Children.Add(Fields(("Ubicación", _filterLocation), ("Categoría exacta", _category), ("Talla", _size), ("Color", _color)));
        page.Children.Add(_minimum); page.Children.Add(Buttons(Button("Aplicar filtros", ReloadAsync))); page.Children.Add(_stock);
        page.Children.Add(Note("Cambiar condición mueve prendas existentes entre vendible, dañada y revisión. La cantidad física total se conserva."));
        page.Children.Add(Fields(("Variante", _conditionVariant), ("Ubicación", _conditionLocation), ("Desde", _conditionFrom), ("Hacia", _conditionTo),
            ("Cantidad", _conditionQuantity), ("Motivo obligatorio", _conditionReason)));
        page.Children.Add(Buttons(Button("Cambiar condición", ChangeConditionAsync)));
        page.Children.Add(Note("Ajuste directo o saldo inicial: usa cantidad positiva para ingresar y negativa para descontar, protegiendo la versión actual del saldo."));
        var adjustPanel = new WrapPanel();
        foreach (var field in new (string Label, Control Input)[] { ("Variante", _adjustVariant), ("Ubicación", _adjustLocation), ("Condición", _adjustCondition),
            ("Cantidad con signo", _adjustQuantity), ("Costo unitario de ingreso", _adjustCost), ("Motivo obligatorio", _adjustReason) })
        {
            var box = new StackPanel { Margin = new Thickness(0, 0, 12, 8) };
            box.Children.Add(new TextBlock { Text = field.Label, Margin = new Thickness(0, 0, 0, 4) });
            box.Children.Add(field.Input);
            if (ReferenceEquals(field.Input, _adjustCost)) _adjustCostField = box;
            adjustPanel.Children.Add(box);
        }
        page.Children.Add(adjustPanel);
        page.Children.Add(Buttons(Button("Confirmar ajuste de stock", AdjustStockAsync)));
    }

    private void BuildSuppliers()
    {
        var page = Page("Proveedores"); page.Children.Add(_suppliers);
        page.Children.Add(Fields(("Nombre", _supplierName), ("Referencia", _supplierReference), ("Teléfono", _supplierPhone), ("Correo", _supplierEmail)));
        page.Children.Add(_supplierActive);
        page.Children.Add(Buttons(Button("Nuevo proveedor", () => { NewSupplier(); return Task.CompletedTask; }), Button("Guardar proveedor", SaveSupplierAsync)));
        page.Children.Add(Note("Desactivar un proveedor impide pedidos nuevos. Sus documentos y recepciones previas conservan la historia."));
    }

    private TabItem BuildPurchases()
    {
        var page = Page("Compras multilínea"); var tab = (TabItem)_tabs.Items[^1];
        page.Children.Add(Fields(("Proveedor", _purchaseSupplier), ("Variante", _purchaseVariant), ("Cantidad", _purchaseQuantity), ("Costo unitario", _purchaseCost), ("Descuento proveedor %", _purchaseDiscount)));
        page.Children.Add(Buttons(Button("Agregar línea", () => { AddPurchaseLine(); return Task.CompletedTask; }),
            Button("Quitar línea seleccionada", () => { if (_orderDraftGrid.SelectedItem is PurchaseDraftRow row) _draft.Remove(row); return Task.CompletedTask; }),
            Button("Crear pedido", CreatePurchaseAsync)));
        page.Children.Add(_orderDraftGrid); page.Children.Add(_orders);
        page.Children.Add(Note("Selecciona el pedido y edita Cantidad a operar en cada línea. Cero omite una línea; recibir o devolver confirma juntas todas las cantidades positivas."));
        page.Children.Add(_orderLinesGrid);
        page.Children.Add(Fields(("Ubicación de recepción/devolución", _receiveLocation), ("Referencia de recepción o motivo", _purchaseReason)));
        page.Children.Add(Buttons(Button("Recibir cantidades", ReceivePurchaseAsync), Button("Devolver cantidades a proveedor", ReturnPurchaseAsync), Button("Cancelar pendiente del pedido", CancelPurchaseAsync)));
        return tab;
    }

    private void BuildTransfers()
    {
        var page = Page("Traslados multilínea");
        page.Children.Add(Fields(("Origen", _origin), ("Destino", _destination), ("Variante", _transferVariant), ("Cantidad", _transferQuantity)));
        page.Children.Add(Buttons(Button("Agregar línea", () => { AddTransferLine(); return Task.CompletedTask; }),
            Button("Quitar línea seleccionada", () => { if (_transferDraftGrid.SelectedItem is TransferDraftRow row) _transferDraft.Remove(row); return Task.CompletedTask; }),
            Button("Crear traslado sin despachar", CreateTransferAsync)));
        page.Children.Add(_transferDraftGrid); page.Children.Add(_transfers);
        page.Children.Add(Note("Crear no mueve existencias. Despachar las deja en tránsito. Para recibir, indica la cantidad final de todas las líneas: cualquier faltante es una diferencia definitiva. Cancelar antes de recibir devuelve todo el tránsito al origen."));
        page.Children.Add(_transferLinesGrid); page.Children.Add(Fields(("Motivo de recepción, diferencia o cancelación", _transferReason)));
        page.Children.Add(Buttons(Button("Despachar seleccionado", DispatchTransferAsync), Button("Recibir cantidades finales", ReceiveTransferAsync), Button("Cancelar traslado", CancelTransferAsync)));
    }

    private TabItem BuildLedger()
    {
        var page = Page("Movimientos (Kardex)"); var tab = (TabItem)_tabs.Items[^1];
        page.Children.Add(Note("Libro inmutable de entradas, salidas, reservas, tránsitos, conteos y devoluciones de esta sucursal."));
        page.Children.Add(Fields(("Variante", _ledgerVariant), ("Ubicación", _ledgerLocation)));
        page.Children.Add(Buttons(Button("Filtrar movimientos", () => { ApplyLedger(); return Task.CompletedTask; })));
        page.Children.Add(_ledgerGrid);
        return tab;
    }

    private InventoryFilter CaptureFilter() => new(_filterLocation.SelectedValue is Guid id && id != Guid.Empty ? id : null,
        _category.Text.Trim(), _size.Text.Trim(), _color.Text.Trim(), _minimum.IsChecked == true);

    private void Apply(InventoryWorkspaceSnapshot data)
    {
        _data = data; _stock.ItemsSource = data.Stock;
        var supplierId = _selectedSupplier?.Id; var orderId = _selectedPurchase?.Id; var transferId = _selectedTransfer?.Id;
        _suppliers.ItemsSource = data.Suppliers; _suppliers.SelectedItem = data.Suppliers.FirstOrDefault(item => item.Id == supplierId); LoadSupplier();
        SetItems(_purchaseSupplier, data.Suppliers.Where(item => item.Active).ToArray(), "Name", "Id");
        _orders.ItemsSource = data.Purchases.Select(order => new PurchaseHeader(order.Id, Number("OC", order.Id),
            data.Suppliers.FirstOrDefault(item => item.Id == order.SupplierId)?.Name ?? "Proveedor", PurchaseState(order.Status), order.Lines.Count,
            order.Status == PurchaseOrderStatus.Cancelled ? 0 : order.Lines.Sum(line => line.Pending))).ToArray();
        _orders.SelectedItem = _orders.Items.OfType<PurchaseHeader>().FirstOrDefault(item => item.Id == orderId); LoadPurchase();
        string Location(Guid id) => _snapshot?.Locations.FirstOrDefault(item => item.Id == id)?.Name ?? id.ToString();
        _transfers.ItemsSource = data.Transfers.Select(transfer => new TransferHeader(transfer.Id, Number("TR", transfer.Id),
            Location(transfer.OriginLocationId), Location(transfer.DestinationLocationId), TransferState(transfer.Status), transfer.Lines.Count)).ToArray();
        _transfers.SelectedItem = _transfers.Items.OfType<TransferHeader>().FirstOrDefault(item => item.Id == transferId); LoadTransfer();
        ApplyLedger();
    }
    private void ApplyLedger()
    {
        if (_data?.Ledger is null) { _ledgerGrid.ItemsSource = null; return; }
        var variantId = _ledgerVariant.SelectedValue is Guid v && v != Guid.Empty ? v : (Guid?)null;
        var locationId = _ledgerLocation.SelectedValue is Guid l && l != Guid.Empty ? l : (Guid?)null;
        string Location(Guid id) => _snapshot?.Locations.FirstOrDefault(item => item.Id == id)?.Name ?? id.ToString();
        var scale = _snapshot?.Scale ?? 2;
        _ledgerGrid.ItemsSource = _data.Ledger
            .Where(move => (variantId is null || move.VariantId == variantId) && (locationId is null || move.LocationId == locationId))
            .OrderByDescending(move => move.OccurredUtc)
            .Select(move => new LedgerRow(move.OccurredUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), Sku(move.VariantId),
                Location(move.LocationId), move.Condition.ToString(), move.Kind, move.QuantityDelta, move.ReservedDelta, move.TransitDelta,
                InventoryCost.ToAmount(move.UnitCostMicros, scale).ToString($"F{scale}", CultureInfo.InvariantCulture), move.Reference, move.Reason))
            .ToArray();
    }

    private void NewSupplier()
    {
        _suppliers.SelectedItem = null; _selectedSupplier = null;
        foreach (var input in new[] { _supplierName, _supplierReference, _supplierPhone, _supplierEmail }) input.Clear();
        _supplierActive.IsChecked = true; _supplierActive.IsEnabled = false;
    }
    private void LoadSupplier()
    {
        _selectedSupplier = _suppliers.SelectedItem as SupplierRecord;
        if (_selectedSupplier is not { } supplier) return;
        _supplierName.Text = supplier.Name; _supplierReference.Text = supplier.Reference; _supplierPhone.Text = supplier.Phone; _supplierEmail.Text = supplier.Email; _supplierActive.IsChecked = supplier.Active; _supplierActive.IsEnabled = true;
    }
    private Task SaveSupplierAsync()
    {
        var draft = new SupplierDraft(_supplierName.Text.Trim(), _supplierReference.Text.Trim(), _supplierPhone.Text.Trim(), _supplierEmail.Text.Trim());
        var supplier = _selectedSupplier is null ? null : new SupplierRecord(_selectedSupplier.Id, draft.Name, draft.Reference, draft.Phone, draft.Email, _supplierActive.IsChecked == true);
        return Mutate(supplier is null ? "Crear proveedor" : "Actualizar proveedor", supplier is null ? draft : supplier,
            id => { if (supplier is null) _inventory.CreateWorkspaceSupplier(id, draft); else _inventory.UpdateWorkspaceSupplier(id, supplier); });
    }
    private void AddPurchaseLine()
    {
        var variant = Variant(_purchaseVariant); var quantity = Integer(_purchaseQuantity.Text, "Cantidad", positive: true);
        var cost = Decimal(_purchaseCost.Text, "Costo"); var discount = Decimal(_purchaseDiscount.Text, "Descuento");
        if (cost < 0 || discount < 0 || discount > 100) throw new PosException("validation", "Costo no negativo y descuento entre 0 y 100.");
        if (_draft.Any(row => row.VariantId == variant.Id)) throw new PosException("validation", "La variante ya está en el pedido. Quita su línea para cambiarla.");
        _draft.Add(new(variant.Id, variant.Sku, quantity, cost, discount));
    }
    private Task CreatePurchaseAsync()
    {
        if (_draft.Count == 0) throw new PosException("validation", "Agrega al menos una línea al pedido.");
        var supplier = Selected(_purchaseSupplier, "Proveedor"); var lines = _draft.Select(row => new PurchaseLineDraft(row.VariantId, row.Quantity, row.UnitCost, row.DiscountPercent)).ToArray();
        return Mutate("Crear pedido", new { supplier, lines }, id => _inventory.CreateWorkspacePurchase(new(id, supplier, lines)), () => _draft.Clear());
    }
    private void LoadPurchase()
    {
        _selectedPurchase = _orders.SelectedItem is PurchaseHeader header ? _data?.Purchases.FirstOrDefault(item => item.Id == header.Id) : null;
        _purchaseLines.Clear();
        if (_selectedPurchase is not { } order) return;
        foreach (var line in order.Lines) _purchaseLines.Add(new(line.Id, Sku(line.VariantId), line.Ordered, line.Received, line.Returned, line.Pending, "0"));
    }
    private ReceivePurchaseLine[] CapturePurchaseQuantities()
    {
        _orderLinesGrid.CommitEdit(DataGridEditingUnit.Cell, true); _orderLinesGrid.CommitEdit(DataGridEditingUnit.Row, true);
        var lines = _purchaseLines.Select(row => new ReceivePurchaseLine(row.Id, Integer(row.Quantity, "Cantidad a operar"))).ToArray();
        if (lines.Any(line => line.Quantity < 0)) throw new PosException("validation", "Las cantidades no pueden ser negativas.");
        lines = lines.Where(line => line.Quantity > 0).ToArray();
        if (lines.Length == 0) throw new PosException("validation", "Ingresa alguna cantidad positiva en las líneas del pedido.");
        return lines;
    }
    private Task ReceivePurchaseAsync()
    {
        var order = Purchase(); var lines = CapturePurchaseQuantities(); var location = Selected(_receiveLocation, "Ubicación"); var reason = _purchaseReason.Text.Trim();
        return Mutate("Recibir compra", new { order.Id, order.Version, location, lines, reason }, id => _inventory.ReceiveWorkspacePurchase(new(id, order.Id, order.Version, location, lines, reason)));
    }
    private Task ReturnPurchaseAsync()
    {
        var order = Purchase(); var lines = CapturePurchaseQuantities(); var location = Selected(_receiveLocation, "Ubicación"); var reason = _purchaseReason.Text.Trim();
        return Mutate("Devolver a proveedor", new { order.Id, order.Version, location, lines, reason }, id => _inventory.ReturnWorkspacePurchase(new(id, order.Id, order.Version, location, lines, reason)));
    }
    private Task CancelPurchaseAsync()
    {
        var order = Purchase(); var reason = _purchaseReason.Text.Trim();
        return Mutate("Cancelar pendiente", new { order.Id, order.Version, reason }, id => _inventory.CancelWorkspacePurchase(id, order.Id, order.Version, reason));
    }
    private PurchaseOrderRecord Purchase() => _selectedPurchase ?? throw new PosException("validation", "Selecciona un pedido.");
    private void AddTransferLine()
    {
        var variant = Variant(_transferVariant); var quantity = Integer(_transferQuantity.Text, "Cantidad", positive: true);
        if (_transferDraft.Any(row => row.VariantId == variant.Id)) throw new PosException("validation", "La variante ya está en el traslado.");
        _transferDraft.Add(new(variant.Id, variant.Sku, quantity));
    }
    private Task CreateTransferAsync()
    {
        var origin = Selected(_origin, "Origen"); var destination = Selected(_destination, "Destino");
        if (_transferDraft.Count == 0) throw new PosException("validation", "Agrega alguna línea al traslado.");
        var lines = _transferDraft.Select(row => new TransferLineDraft(row.VariantId, row.Quantity)).ToArray();
        return Mutate("Crear traslado", new { origin, destination, lines }, id => _inventory.CreateWorkspaceTransfer(new(id, origin, destination, lines)), () => _transferDraft.Clear());
    }
    private void LoadTransfer()
    {
        _selectedTransfer = _transfers.SelectedItem is TransferHeader header ? _data?.Transfers.FirstOrDefault(item => item.Id == header.Id) : null;
        _transferLines.Clear();
        if (_selectedTransfer is not { } transfer) return;
        foreach (var line in transfer.Lines) _transferLines.Add(new(line.Id, Sku(line.VariantId), line.Quantity, line.ReceivedQuantity, line.Quantity.ToString(CultureInfo.InvariantCulture)));
    }
    private Task DispatchTransferAsync()
    {
        var transfer = Transfer();
        return Mutate("Despachar traslado", new { transfer.Id, transfer.Version }, id => _inventory.DispatchWorkspaceTransfer(id, transfer.Id, transfer.Version));
    }
    private Task ReceiveTransferAsync()
    {
        var transfer = Transfer(); var reason = _transferReason.Text.Trim();
        _transferLinesGrid.CommitEdit(DataGridEditingUnit.Cell, true); _transferLinesGrid.CommitEdit(DataGridEditingUnit.Row, true);
        var lines = _transferLines.Select(row => new ReceiveTransferLine(row.Id, Integer(row.Receive, "Recibir ahora"))).ToArray();
        return Mutate("Recibir traslado", new { transfer.Id, transfer.Version, lines, reason }, id => _inventory.ReceiveWorkspaceTransfer(new(id, transfer.Id, transfer.Version, lines, reason)));
    }
    private Task CancelTransferAsync()
    {
        var transfer = Transfer(); var reason = _transferReason.Text.Trim();
        return Mutate("Cancelar traslado", new { transfer.Id, transfer.Version, reason }, id => _inventory.CancelWorkspaceTransfer(id, transfer.Id, transfer.Version, reason));
    }
    private StockTransferRecord Transfer() => _selectedTransfer ?? throw new PosException("validation", "Selecciona un traslado.");
    private Task ChangeConditionAsync()
    {
        var variant = Selected(_conditionVariant, "Variante"); var location = Selected(_conditionLocation, "Ubicación");
        var from = (InventoryCondition)_conditionFrom.SelectedItem; var to = (InventoryCondition)_conditionTo.SelectedItem;
        var quantity = Integer(_conditionQuantity.Text, "Cantidad", positive: true); var reason = _conditionReason.Text.Trim();
        if (_data is null) throw new PosException("validation", "Actualiza el inventario antes de cambiar una condición.");
        long Version(InventoryCondition condition) => _data.AllStock.FirstOrDefault(item => item.VariantId == variant && item.LocationId == location && item.Condition == condition)?.Version ?? 0;
        var sourceVersion = Version(from); var targetVersion = Version(to);
        return Mutate("Cambiar condición", new { variant, location, from, to, quantity, sourceVersion, targetVersion, reason },
            id => _inventory.ChangeWorkspaceCondition(new(id, variant, location, from, to, quantity, sourceVersion, targetVersion, reason)));
    }
    private Task AdjustStockAsync()
    {
        var variant = Selected(_adjustVariant, "Variante"); var location = Selected(_adjustLocation, "Ubicación");
        var condition = (InventoryCondition)_adjustCondition.SelectedItem;
        var quantity = Integer(_adjustQuantity.Text, "Cantidad con signo");
        if (quantity == 0) throw new PosException("validation", "La cantidad debe ser distinta de cero.");
        var reason = _adjustReason.Text.Trim();
        var cost = _snapshot?.Permissions.Costs == true && quantity > 0 ? Decimal(_adjustCost.Text, "Costo unitario") : (decimal?)null;
        if (_data is null) throw new PosException("validation", "Actualiza el inventario antes de ajustar existencias.");
        var expectedVersion = _data.AllStock.FirstOrDefault(item => item.VariantId == variant && item.LocationId == location && item.Condition == condition)?.Version ?? 0;
        return Mutate("Ajustar existencias", new { variant, location, condition, quantity, expectedVersion, cost, reason },
            id => _inventory.AdjustWorkspaceStock(new(id, variant, location, condition, quantity, expectedVersion, cost, reason)),
            () => _adjustReason.Clear());
    }

    private async Task Mutate(string name, object payload, Action<Guid> execute, Action? confirmed = null)
    {
        if (_busy) return;
        var fingerprint = name + "/" + JsonSerializer.Serialize(payload, payload.GetType());
        if (_pending is not null)
        {
            if (_pending.Fingerprint != fingerprint) throw new PosException("operation_pending", "Resuelve primero la operación pendiente con su botón de consulta y reintento; conserva su contenido original.");
        }
        else _pending = new(Guid.NewGuid(), fingerprint, name, execute, confirmed);
        await ExecutePendingAsync();
    }
    private Task RetryPendingAsync() => _pending is null ? Task.CompletedTask : ExecutePendingAsync();
    private async Task ExecutePendingAsync()
    {
        if (_busy || _pending is null) return;
        var pending = _pending; var filter = CaptureFilter(); InventoryWorkspaceSnapshot? data = null; var committed = false;
        _busy = true;
        try
        {
            var completed = await _run(() => { pending.Execute(pending.Id); committed = true; data = _inventory.GetInventoryWorkspace(filter); },
                () => { pending.Confirmed?.Invoke(); Apply(data!); _result.Text = pending.Name + " confirmada."; }, pending.Name + " confirmada.");
            if (completed || committed || !_adapter.HasUncertainOperation(pending.Id))
            {
                _pending = null; _retry.Visibility = Visibility.Collapsed;
                if (!completed && committed)
                {
                    pending.Confirmed?.Invoke();
                    _result.Text = "La operación quedó confirmada. Actualiza para cargar sus saldos; no vuelvas a registrarla.";
                }
            }
            else { _retry.Visibility = Visibility.Visible; _result.Text = $"Resultado pendiente: {pending.Name} · {pending.Id}. Consulta y reintenta conservando la solicitud."; }
        }
        finally { _busy = false; }
    }

    /// <summary>Recorrido real con formularios y adaptador, destinado a bases de ensayo aisladas.</summary>
    internal async Task<IReadOnlyList<string>> RunSmokeAsync(Guid firstVariant, Guid secondVariant, Guid origin, Guid destination)
    {
        var checks = new List<string>();
        void Check(bool valid, string description) { if (!valid) throw new InvalidOperationException(description); checks.Add(description); }
        await ReloadAsync();
        NewSupplier(); _supplierName.Text = "Proveedor auditoría " + Guid.NewGuid().ToString("N")[..8]; _supplierReference.Text = "AUDIT";
        var name = _supplierName.Text; await SaveSupplierAsync();
        var supplier = _data!.Suppliers.Single(item => item.Name == name);
        _suppliers.SelectedItem = supplier; _supplierPhone.Text = "555-0100"; await SaveSupplierAsync();
        Check(_data!.Suppliers.Single(item => item.Id == supplier.Id).Phone == "555-0100", "Proveedor creado y editado desde formulario");
        _purchaseSupplier.SelectedValue = supplier.Id;
        _purchaseVariant.SelectedValue = firstVariant; _purchaseQuantity.Text = "6"; _purchaseCost.Text = "10,50"; _purchaseDiscount.Text = "5"; AddPurchaseLine();
        _purchaseVariant.SelectedValue = secondVariant; _purchaseQuantity.Text = "4"; _purchaseCost.Text = "20"; _purchaseDiscount.Text = "0"; AddPurchaseLine();
        await CreatePurchaseAsync();
        var purchase = _data!.Purchases.Single(item => item.SupplierId == supplier.Id);
        Check(purchase.Lines.Single(line => line.VariantId == firstVariant).NetUnitCostMicros == InventoryCost.FromAmount(9.975m, _snapshot!.Scale), "Costo con coma decimal conserva 10,50 y descuento del proveedor");
        SelectPurchase(purchase.Id); _receiveLocation.SelectedValue = origin; _purchaseReason.Text = "Recepción de ensayo multilínea";
        _purchaseLines[0].Quantity = "3"; _purchaseLines[1].Quantity = "2"; await ReceivePurchaseAsync();
        purchase = _data!.Purchases.Single(item => item.Id == purchase.Id);
        Check(purchase.Status == PurchaseOrderStatus.PartiallyReceived && purchase.Lines.Select(line => line.Received).Order().SequenceEqual(new[] { 2, 3 }), "Recepción parcial multilínea conserva pendientes");
        SelectPurchase(purchase.Id); foreach (var line in _purchaseLines) line.Quantity = "1"; _purchaseReason.Text = "Devolución de proveedor de ensayo"; await ReturnPurchaseAsync();
        purchase = _data!.Purchases.Single(item => item.Id == purchase.Id);
        Check(purchase.Lines.All(line => line.Returned == 1), "Devolución a proveedor por línea desde formulario");
        SelectPurchase(purchase.Id); _purchaseReason.Text = "Cancelar pendiente no recibido"; await CancelPurchaseAsync();
        Check(_data!.Purchases.Single(item => item.Id == purchase.Id).Status == PurchaseOrderStatus.Cancelled, "Cancelación conserva recepción previa y cierra pendiente");
        async Task<Guid> NewTransfer()
        {
            _origin.SelectedValue = origin; _destination.SelectedValue = destination;
            _transferVariant.SelectedValue = firstVariant; _transferQuantity.Text = "1"; AddTransferLine();
            _transferVariant.SelectedValue = secondVariant; AddTransferLine();
            var prior = _data!.Transfers.Select(item => item.Id).ToHashSet(); await CreateTransferAsync();
            var transfer = _data!.Transfers.Single(item => !prior.Contains(item.Id)); SelectTransfer(transfer.Id); return transfer.Id;
        }
        var cancelledTransfer = await NewTransfer(); await DispatchTransferAsync(); _transferReason.Text = "Cancelar tránsito de ensayo"; await CancelTransferAsync();
        Check(_data!.Transfers.Single(item => item.Id == cancelledTransfer).Status == TransferStatus.Cancelled, "Traslado multilínea despachado y cancelado devuelve tránsito");
        var receivedTransfer = await NewTransfer(); await DispatchTransferAsync(); _transferReason.Text = "Recepción completa de ensayo"; await ReceiveTransferAsync();
        Check(_data!.Transfers.Single(item => item.Id == receivedTransfer).Lines.All(line => line.ReceivedQuantity == 1), "Traslado multilínea recibido en destino");
        _conditionVariant.SelectedValue = firstVariant; _conditionLocation.SelectedValue = origin; _conditionFrom.SelectedItem = InventoryCondition.Salable;
        _conditionTo.SelectedItem = InventoryCondition.Damaged; _conditionQuantity.Text = "1"; _conditionReason.Text = "Prenda dañada de ensayo";
        var damagedBefore = _data!.AllStock.SingleOrDefault(item => item.VariantId == firstVariant && item.LocationId == origin && item.Condition == InventoryCondition.Damaged)?.Quantity ?? 0;
        await ChangeConditionAsync();
        Check(_data!.AllStock.Single(item => item.VariantId == firstVariant && item.LocationId == origin && item.Condition == InventoryCondition.Damaged).Quantity == damagedBefore + 1, "Cambio de condición conserva físico y retira disponibilidad");
        _minimum.IsChecked = true; await ReloadAsync();
        Check(_data!.Stock.All(item => item.Condition == InventoryCondition.Salable && item.Available < item.MinimumStock), "Filtro de alertas por mínimo aplicado desde formulario");
        _minimum.IsChecked = false;
        _adjustVariant.SelectedValue = firstVariant; _adjustLocation.SelectedValue = origin; _adjustCondition.SelectedItem = InventoryCondition.Salable;
        _adjustQuantity.Text = "2"; _adjustCost.Text = "15"; _adjustReason.Text = "Ingreso de auditoría desde formulario";
        var qtyBeforeAdjust = _data!.AllStock.Single(item => item.VariantId == firstVariant && item.LocationId == origin && item.Condition == InventoryCondition.Salable).Quantity;
        await AdjustStockAsync();
        Check(_data!.AllStock.Single(item => item.VariantId == firstVariant && item.LocationId == origin && item.Condition == InventoryCondition.Salable).Quantity == qtyBeforeAdjust + 2,
            "Ajuste directo de existencias conserva versión y actualiza saldo");
        _ledgerVariant.SelectedValue = firstVariant; _ledgerLocation.SelectedValue = origin; ApplyLedger();
        var ledgerRows = _ledgerGrid.ItemsSource as IReadOnlyList<LedgerRow>;
        Check(ledgerRows is { Count: > 0 } && ledgerRows.Any(row => row.Reason == "Ingreso de auditoría desde formulario"),
            "Libro de movimientos (Kardex) muestra ajustes e ingresos filtrados");
        _ledgerVariant.SelectedValue = Guid.Empty; _ledgerLocation.SelectedValue = Guid.Empty; ApplyLedger();
        return checks;
    }
    private void SelectPurchase(Guid id) => _orders.SelectedItem = _orders.Items.OfType<PurchaseHeader>().Single(item => item.Id == id);
    private void SelectTransfer(Guid id) => _transfers.SelectedItem = _transfers.Items.OfType<TransferHeader>().Single(item => item.Id == id);
    private string Sku(Guid id) => _snapshot?.Variants.FirstOrDefault(item => item.Id == id)?.Sku ?? id.ToString();
    private static string Number(string prefix, Guid id) => prefix + "-" + id.ToString("N")[..8];
    private static string PurchaseState(PurchaseOrderStatus state) => state switch { PurchaseOrderStatus.Open => "Abierto", PurchaseOrderStatus.PartiallyReceived => "Parcial", PurchaseOrderStatus.Received => "Recibido", _ => "Cancelado" };
    private static string TransferState(TransferStatus state) => state switch { TransferStatus.Created => "Creado", TransferStatus.Dispatched => "En tránsito", TransferStatus.Received => "Recibido", _ => "Cancelado" };
    private static Guid Selected(ComboBox combo, string name) => combo.SelectedValue is Guid id && id != Guid.Empty ? id : throw new PosException("validation", "Selecciona " + name.ToLowerInvariant() + ".");
    private static UiVariant Variant(ComboBox combo) => combo.SelectedItem as UiVariant ?? throw new PosException("validation", "Selecciona una variante.");
    private static decimal Decimal(string text, string name)
    {
        if (decimal.TryParse(text.Trim().Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)) return value;
        throw new PosException("validation", name + " debe ser un número sin separadores de miles.");
    }
    private static int Integer(string text, string name, bool positive = false)
    {
        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var value) || (positive && value <= 0))
            throw new PosException("validation", name + (positive ? " debe ser un entero positivo." : " debe ser un entero."));
        return value;
    }
    private async Task Guard(Func<Task> action) { try { await action(); } catch (PosException exception) { _result.Text = exception.Message; } }
    private Button Button(string label, Func<Task> action)
    {
        var button = new Button { Content = label, Margin = new Thickness(0, 4, 8, 8), Padding = new Thickness(12, 7, 12, 7) };
        button.Click += async (_, _) => await Guard(action); return button;
    }
    private StackPanel Page(string header)
    {
        var panel = new StackPanel { Margin = new Thickness(12) };
        _tabs.Items.Add(new TabItem { Header = header, Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel } }); return panel;
    }
    private static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
    private static WrapPanel Buttons(params Button[] buttons) { var panel = new WrapPanel(); foreach (var button in buttons) panel.Children.Add(button); return panel; }
    private static WrapPanel Fields(params (string Label, Control Input)[] fields)
    {
        var panel = new WrapPanel();
        foreach (var field in fields) { var box = new StackPanel { Margin = new Thickness(0, 0, 12, 8) }; box.Children.Add(new TextBlock { Text = field.Label, Margin = new Thickness(0, 0, 0, 4) }); box.Children.Add(field.Input); panel.Children.Add(box); }
        return panel;
    }
    private static ComboBox Combo() => new() { MinWidth = 185, MaxWidth = 390, Padding = new Thickness(5), Margin = new Thickness(0, 0, 0, 3) };
    private static TextBox Input(string text = "") => new() { Text = text, MinWidth = 150, MaxWidth = 350, Padding = new Thickness(6), MaxLength = 500 };
    private static DataGrid Grid(params (string Header, string Path)[] columns)
    {
        var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, IsReadOnly = true,
            SelectionMode = DataGridSelectionMode.Single, SelectionUnit = DataGridSelectionUnit.FullRow, MinHeight = 100, MaxHeight = 230, Margin = new Thickness(0, 4, 0, 10) };
        foreach (var column in columns) grid.Columns.Add(new DataGridTextColumn { Header = column.Header, Binding = new Binding(column.Path), Width = new DataGridLength(1, DataGridLengthUnitType.Auto) }); return grid;
    }
    private static void Editable(DataGrid grid, string property)
    {
        grid.IsReadOnly = false;
        foreach (var column in grid.Columns.OfType<DataGridTextColumn>())
        {
            var editable = ((Binding)column.Binding).Path.Path == property; column.IsReadOnly = !editable;
            if (editable) column.Binding = new Binding(property) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus };
        }
    }
    private static void SetItems(ComboBox combo, object items, string display, string value)
    {
        var selected = combo.SelectedValue; combo.DisplayMemberPath = display; combo.SelectedValuePath = value; combo.ItemsSource = (System.Collections.IEnumerable)items;
        if (selected is not null) combo.SelectedValue = selected;
        if (combo.SelectedIndex < 0 && combo.Items.Count > 0) combo.SelectedIndex = 0;
    }
    private sealed record PendingAction(Guid Id, string Fingerprint, string Name, Action<Guid> Execute, Action? Confirmed);
    private sealed record PurchaseDraftRow(Guid VariantId, string Sku, int Quantity, decimal UnitCost, decimal DiscountPercent);
    private sealed record TransferDraftRow(Guid VariantId, string Sku, int Quantity);
    private sealed record PurchaseHeader(Guid Id, string Number, string Supplier, string State, int Count, int Pending);
    private sealed record TransferHeader(Guid Id, string Number, string Origin, string Destination, string State, int Count);
    private sealed class PurchaseQuantityRow(Guid id, string sku, int ordered, int received, int returned, int pending, string quantity)
    {
        public Guid Id { get; } = id; public string Sku { get; } = sku; public int Ordered { get; } = ordered;
        public int Received { get; } = received; public int Returned { get; } = returned; public int Pending { get; } = pending;
        public string Quantity { get; set; } = quantity;
    }
    private sealed class TransferQuantityRow(Guid id, string sku, int quantity, int? historicalReceived, string receive)
    {
        public Guid Id { get; } = id; public string Sku { get; } = sku; public int Quantity { get; } = quantity;
        public int? HistoricalReceived { get; } = historicalReceived; public string Receive { get; set; } = receive;
    }
    private sealed record LedgerRow(string Occurred, string Sku, string Location, string Condition, string Kind,
        int Quantity, int Reserved, int Transit, string Cost, string Reference, string Reason);
}
