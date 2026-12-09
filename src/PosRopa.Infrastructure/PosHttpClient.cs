using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Infrastructure;

public sealed record ServerLoginRequest(string Username, string Password, Guid TerminalId);
public sealed record ServerLoginResponse(string Token, DateTimeOffset ExpiresUtc, SessionInfo Session, StoreProfile Profile, IReadOnlyList<string>? Permissions = null);
public sealed record ServerError(string Code, string Message, Guid? IncidentId = null);
public sealed record ServerAck(bool Completed = true);
public sealed record OpenShiftCommand(Guid OperationId, long OpeningMinor);
public sealed record CashMoveCommand(Guid OperationId, long AmountMinor, string Reason);
public sealed record CashCountCommand(Guid OperationId, long CountedMinor, string Denominations, string Reason);
public sealed record CloseShiftCommand(Guid OperationId, Guid CountId, string Reason);
public sealed record LayawayCreateCommand(Guid OperationId, Guid CustomerId, Guid LocationId,
    IReadOnlyList<CartLine> Lines, DateTimeOffset DeadlineUtc, long DepositMinor);
public sealed record LayawayDepositCommand(Guid OperationId, long AmountMinor, TenderKind Kind = TenderKind.Cash, string Reference = "");
public sealed record LayawayCompleteCommand(Guid OperationId, IReadOnlyList<TenderInput> Payments);
public sealed record LayawayCancelCommand(Guid OperationId, string Reason, bool Expire = false, bool AsStoreCredit = false);
public sealed record CustomerSaveCommand(Guid OperationId, CustomerRecord Customer);
public sealed record GiftIssueCommand(Guid OperationId, long AmountMinor, string Reason, Guid? CustomerId = null);
public sealed record SupplierCreateCommand(Guid OperationId, SupplierDraft Supplier);
public sealed record ReportExportAuditCommand(string Kind, string Reference);
public sealed record SuspendCartCommand(Guid OperationId, SaleRequestSnapshot Cart);
public sealed record OperationCommand(Guid OperationId);
public sealed record VersionedCommand(Guid OperationId, long ExpectedVersion, string Reason = "");
public sealed record TerminalRegisterCommand(Guid OperationId, Guid BranchId, string BranchName, string RegisterName,
    string TerminalName, IReadOnlyList<Guid> AllowedUsers);

/// <summary>La conexión se perdió durante una escritura: consultar OperationId antes de repetir el mismo contenido.</summary>
public sealed class OperationUncertainException(Guid operationId, string action, Exception? inner = null)
    : Exception($"No se conoce todavía el resultado de {action}. Consulta la operación {operationId} al recuperar la conexión; conserva el mismo identificador y contenido.", inner)
{
    public Guid OperationId { get; } = operationId;
    public string Action { get; } = action;
}

/// <summary>Cliente de la API central. Nunca escribe una copia local cuando el servidor está ausente.</summary>
/// <remarks>La autorización se conserva solo en memoria. No desactiva la validación del certificado ni sigue redirecciones.
/// Cada método de escritura exige un OperationId persistido por el llamador antes del envío.</remarks>
public sealed partial class PosHttpClient : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _http;
    private readonly Uri _baseUri;
    private readonly TimeSpan _timeout;
    private readonly RemoteOperationJournal? _journal;
    private string? _bearer;
    public SessionInfo? Session { get; private set; }
    public StoreProfile? Profile { get; private set; }
    public Uri ServerAddress => _baseUri;
    public IReadOnlyList<PendingRemoteOperation> PendingOperations => _journal?.Read().Where(item => item.Server == _baseUri.AbsoluteUri && item.UserId == Session?.UserId && item.TerminalId == Profile?.TerminalId).ToArray() ?? [];

    public PosHttpClient(Uri baseUri, bool allowLoopbackHttp = false, TimeSpan? timeout = null, HttpMessageHandler? handler = null, string? operationJournalPath = null)
    {
        if (!baseUri.IsAbsoluteUri || baseUri.UserInfo.Length > 0 || baseUri.Query.Length > 0 || baseUri.Fragment.Length > 0 ||
            (baseUri.Scheme != Uri.UriSchemeHttps && !(allowLoopbackHttp && baseUri.Scheme == Uri.UriSchemeHttp && baseUri.IsLoopback)))
            throw new ArgumentException("El servidor requiere HTTPS; HTTP solo se permite con opción explícita y dirección de bucle local.", nameof(baseUri));
        _baseUri = new Uri(baseUri.AbsoluteUri.TrimEnd('/') + "/");
        _journal = operationJournalPath is null ? null : new RemoteOperationJournal(operationJournalPath);
        _timeout = timeout ?? TimeSpan.FromSeconds(20);
        if (_timeout <= TimeSpan.Zero || _timeout > TimeSpan.FromMinutes(5)) throw new ArgumentOutOfRangeException(nameof(timeout));
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false }, disposeHandler: true)
        { Timeout = Timeout.InfiniteTimeSpan };
    }

    public async Task<ServerLoginResponse> LoginAsync(ServerLoginRequest request, CancellationToken cancellationToken = default)
    {
        if (_bearer is not null) throw new PosException("session_exists", "Cierra la sesión remota antes de iniciar otra.");
        var login = await SendAsync<ServerLoginResponse>(HttpMethod.Post, "api/login", request, Guid.Empty, cancellationToken, authenticated: false).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(login.Token)) throw new PosException("server_protocol", "El servidor no entregó una sesión válida.");
        _bearer = login.Token; Session = login.Session; Profile = login.Profile; return login;
    }

    public async Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (_bearer is not null) await SendAsync<ServerAck>(HttpMethod.Post, "api/logout", new { }, Guid.Empty, cancellationToken).ConfigureAwait(false);
        }
        finally { _bearer = null; Session = null; Profile = null; }
    }

    public Task<IReadOnlyList<CatalogItem>> GetCatalogAsync(string query = "", bool includeArchived = false, CancellationToken cancellationToken = default) =>
        Get<IReadOnlyList<CatalogItem>>($"api/catalog?query={Escape(query)}&includeArchived={includeArchived.ToString().ToLowerInvariant()}", cancellationToken);
    public Task<IReadOnlyList<InventoryLocation>> GetLocationsAsync(CancellationToken cancellationToken = default) => Get<IReadOnlyList<InventoryLocation>>("api/locations", cancellationToken);
    public Task<IReadOnlyList<InventoryStockItem>> GetInventoryAsync(InventoryFilter? filter = null, CancellationToken cancellationToken = default) =>
        Post<IReadOnlyList<InventoryStockItem>>("api/inventory/query", filter ?? new InventoryFilter(), Guid.Empty, cancellationToken);
    public Task<StockBalance> AdjustStockAsync(StockAdjustmentRequest request, CancellationToken cancellationToken = default) => Post<StockBalance>("api/inventory/adjust", request, request.OperationId, cancellationToken);
    public Task<IReadOnlyList<SupplierRecord>> GetSuppliersAsync(CancellationToken cancellationToken = default) => Get<IReadOnlyList<SupplierRecord>>("api/suppliers", cancellationToken);
    public Task<SupplierRecord> CreateSupplierAsync(SupplierCreateCommand request, CancellationToken cancellationToken = default) => Post<SupplierRecord>("api/suppliers", request, request.OperationId, cancellationToken);
    public Task<IReadOnlyList<PurchaseOrderRecord>> GetPurchaseOrdersAsync(CancellationToken cancellationToken = default) => Get<IReadOnlyList<PurchaseOrderRecord>>("api/purchases", cancellationToken);
    public Task<PurchaseOrderRecord> CreatePurchaseOrderAsync(CreatePurchaseOrderRequest request, CancellationToken cancellationToken = default) => Post<PurchaseOrderRecord>("api/purchases", request, request.OperationId, cancellationToken);
    public Task<PurchaseOrderRecord> ReceivePurchaseAsync(ReceivePurchaseRequest request, CancellationToken cancellationToken = default) => Post<PurchaseOrderRecord>("api/purchases/receive", request, request.OperationId, cancellationToken);
    public Task<PurchaseOrderRecord> ReturnPurchaseAsync(ReturnPurchaseRequest request, CancellationToken cancellationToken = default) => Post<PurchaseOrderRecord>("api/purchases/return", request, request.OperationId, cancellationToken);
    public Task<IReadOnlyList<StockTransferRecord>> GetTransfersAsync(CancellationToken cancellationToken = default) => Get<IReadOnlyList<StockTransferRecord>>("api/transfers", cancellationToken);
    public Task<StockTransferRecord> CreateTransferAsync(TransferDraft request, CancellationToken cancellationToken = default) => Post<StockTransferRecord>("api/transfers", request, request.OperationId, cancellationToken);
    public Task<StockTransferRecord> DispatchTransferAsync(Guid transferId, VersionedCommand request, CancellationToken cancellationToken = default) => Post<StockTransferRecord>($"api/transfers/{transferId:D}/dispatch", request, request.OperationId, cancellationToken);
    public Task<StockTransferRecord> ReceiveTransferAsync(ReceiveTransferRequest request, CancellationToken cancellationToken = default) => Post<StockTransferRecord>("api/transfers/receive", request, request.OperationId, cancellationToken);
    public Task<IReadOnlyList<ShiftView>> GetShiftsAsync(CancellationToken cancellationToken = default) => Get<IReadOnlyList<ShiftView>>("api/shifts", cancellationToken);
    public Task<ShiftRecord> OpenShiftAsync(OpenShiftCommand request, CancellationToken cancellationToken = default) => Post<ShiftRecord>("api/shifts/open", request, request.OperationId, cancellationToken);
    public Task<CashEntry> MoveCashAsync(CashMoveCommand request, CancellationToken cancellationToken = default) => Post<CashEntry>("api/shifts/move", request, request.OperationId, cancellationToken);
    public Task<CashCount> SubmitCashCountAsync(CashCountCommand request, CancellationToken cancellationToken = default) => Post<CashCount>("api/shifts/count", request, request.OperationId, cancellationToken);
    public Task<ShiftRecord> CloseShiftAsync(CloseShiftCommand request, CancellationToken cancellationToken = default) => Post<ShiftRecord>("api/shifts/close", request, request.OperationId, cancellationToken);
    public Task<IReadOnlyList<SaleRecord>> GetSalesAsync(CancellationToken cancellationToken = default) => Get<IReadOnlyList<SaleRecord>>("api/sales", cancellationToken);
    public Task<SaleRecord> GetSaleAsync(Guid saleId, CancellationToken cancellationToken = default) => Get<SaleRecord>($"api/sales/{saleId:D}", cancellationToken);
    public Task<SaleQuote> QuoteSaleAsync(SaleRequest request, CancellationToken cancellationToken = default) => Post<SaleQuote>("api/sales/quote", request, Guid.Empty, cancellationToken);
    public Task<SaleRecord> ConfirmSaleAsync(SaleRequest request, CancellationToken cancellationToken = default) => Post<SaleRecord>("api/sales", request, request.OperationId, cancellationToken);
    public Task<ReturnRecord> ReturnSaleAsync(ReturnRequest request, CancellationToken cancellationToken = default) => Post<ReturnRecord>("api/returns", request, request.OperationId, cancellationToken);
    public Task<IReadOnlyList<SuspendedCart>> GetSuspendedCartsAsync(CancellationToken cancellationToken = default) => Get<IReadOnlyList<SuspendedCart>>("api/carts/suspended", cancellationToken);
    public Task<SuspendedCart> SuspendCartAsync(SuspendCartCommand request, CancellationToken cancellationToken = default) => Post<SuspendedCart>("api/carts/suspended", request, request.OperationId, cancellationToken);
    public Task<SuspendedCart> RecoverCartAsync(Guid cartId, OperationCommand request, CancellationToken cancellationToken = default) => Post<SuspendedCart>($"api/carts/suspended/{cartId:D}/recover", request, request.OperationId, cancellationToken);
    public Task<IReadOnlyList<CustomerRecord>> GetCustomersAsync(CancellationToken cancellationToken = default) => Get<IReadOnlyList<CustomerRecord>>("api/customers", cancellationToken);
    public Task<CustomerRecord> SaveCustomerAsync(CustomerSaveCommand request, CancellationToken cancellationToken = default) => Post<CustomerRecord>("api/customers", request, request.OperationId, cancellationToken);
    public Task<IReadOnlyList<LayawayRecord>> GetLayawaysAsync(CancellationToken cancellationToken = default) => Get<IReadOnlyList<LayawayRecord>>("api/layaways", cancellationToken);
    public Task<LayawayRecord> CreateLayawayAsync(LayawayCreateCommand request, CancellationToken cancellationToken = default) => Post<LayawayRecord>("api/layaways", request, request.OperationId, cancellationToken);
    public Task<LayawayRecord> AddLayawayDepositAsync(Guid id, LayawayDepositCommand request, CancellationToken cancellationToken = default) => Post<LayawayRecord>($"api/layaways/{id:D}/deposit", request, request.OperationId, cancellationToken);
    public Task<SaleRecord> CompleteLayawayAsync(Guid id, LayawayCompleteCommand request, CancellationToken cancellationToken = default) => Post<SaleRecord>($"api/layaways/{id:D}/complete", request, request.OperationId, cancellationToken);
    public Task<LayawayRecord> CancelLayawayAsync(Guid id, LayawayCancelCommand request, CancellationToken cancellationToken = default) => Post<LayawayRecord>($"api/layaways/{id:D}/cancel", request, request.OperationId, cancellationToken);
    public Task<BalanceRecord> IssueGiftAsync(GiftIssueCommand request, CancellationToken cancellationToken = default) => Post<BalanceRecord>("api/balances/gift", request, request.OperationId, cancellationToken);
    public Task<BalanceRecord?> FindBalanceAsync(string code, CancellationToken cancellationToken = default) => Get<BalanceRecord?>($"api/balances?code={Escape(code)}", cancellationToken, nullable: true);
    public Task<OperationsReport> GetReportAsync(ReportFilter request, CancellationToken cancellationToken = default) => Post<OperationsReport>("api/reports", request, Guid.Empty, cancellationToken);
    public Task<InventoryReport> GetInventoryReportAsync(InventoryReportFilter request, CancellationToken cancellationToken = default) => Post<InventoryReport>("api/reports/inventory", request, Guid.Empty, cancellationToken);
    public Task<IReadOnlyList<PurchaseReportRow>> GetPurchaseReportAsync(InventoryReportFilter request, CancellationToken cancellationToken = default) => Post<IReadOnlyList<PurchaseReportRow>>("api/reports/purchases", request, Guid.Empty, cancellationToken);
    public Task<ServerAck> AuditReportExportAsync(ReportExportAuditCommand request, CancellationToken cancellationToken = default) => Post<ServerAck>("api/reports/export-audit", request, Guid.Empty, cancellationToken);
    public Task<IReadOnlyList<TerminalRegistration>> GetTerminalsAsync(CancellationToken cancellationToken = default) => Get<IReadOnlyList<TerminalRegistration>>("api/terminals", cancellationToken);
    public Task<TerminalRegistration> RegisterTerminalAsync(TerminalRegisterCommand request, CancellationToken cancellationToken = default) => Post<TerminalRegistration>("api/terminals", request, request.OperationId, cancellationToken);
    public Task<OperationStatus?> GetOperationStatusAsync(Guid operationId, CancellationToken cancellationToken = default) => Get<OperationStatus?>($"api/operations/{operationId:D}", cancellationToken, nullable: true);

    /// <summary>Reconoce únicamente resultados confirmados. Un ID todavía desconocido permanece pendiente, sin reenviar una venta reconstruida.</summary>
    public async Task<OperationStatus?> ResolvePendingOperationAsync(Guid operationId, CancellationToken cancellationToken = default)
    {
        var pending = PendingOperations.SingleOrDefault(item => item.OperationId == operationId);
        var status = await GetOperationStatusAsync(operationId, cancellationToken).ConfigureAwait(false);
        if (status is not null && pending is not null) _journal!.Complete(pending);
        return status;
    }

    private Task<T> Get<T>(string path, CancellationToken cancellationToken, bool nullable = false) => SendAsync<T>(HttpMethod.Get, path, null, Guid.Empty, cancellationToken, nullable: nullable);
    private Task<T> Post<T>(string path, object payload, Guid operationId, CancellationToken cancellationToken) => SendAsync<T>(HttpMethod.Post, path, payload, operationId, cancellationToken);
    private static string Escape(string value) => Uri.EscapeDataString(value);

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? payload, Guid operationId, CancellationToken cancellationToken,
        bool authenticated = true, bool nullable = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_timeout);
        var requestToken = deadline.Token;
        using var request = new HttpRequestMessage(method, new Uri(_baseUri, path));
        if (authenticated)
        {
            if (_bearer is null) throw new PosException("session_required", "Inicia sesión en el servidor.");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _bearer);
        }
        if (payload is not null) request.Content = JsonContent.Create(payload, payload.GetType(), options: Json);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        PendingRemoteOperation? pending = null;
        var wasPending = false;
        if (operationId != Guid.Empty && _journal is not null)
        {
            if (Session is null || Profile is null) throw new PosException("session_required", "Inicia sesión antes de registrar una operación.");
            var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(method + "\n" + path + "\n" + JsonSerializer.Serialize(payload, payload!.GetType(), Json))));
            pending = new(_baseUri.AbsoluteUri, Session.UserId, Profile.TerminalId, operationId, path, fingerprint, DateTimeOffset.UtcNow);
            wasPending = _journal.BeforeSend(pending);
        }
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestToken).ConfigureAwait(false);
            if ((int)response.StatusCode >= 500 && operationId != Guid.Empty)
                throw new OperationUncertainException(operationId, path);
            if (!response.IsSuccessStatusCode)
            {
                ServerError? error = null;
                try { error = await response.Content.ReadFromJsonAsync<ServerError>(Json, requestToken).ConfigureAwait(false); }
                catch (JsonException) { }
                if (response.StatusCode == HttpStatusCode.Unauthorized) { _bearer = null; Session = null; Profile = null; }
                if (pending is not null && !wasPending) _journal!.Complete(pending);
                throw new PosException(error?.Code ?? "server_http", error?.Message ?? $"El servidor respondió {(int)response.StatusCode}. Consulta los registros del servidor.");
            }
            var result = await response.Content.ReadFromJsonAsync<T>(Json, requestToken).ConfigureAwait(false);
            if (result is null && !nullable) throw new JsonException("Respuesta vacía inesperada.");
            if (pending is not null) _journal!.Complete(pending);
            return result!;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or IOException or JsonException)
        {
            if (operationId != Guid.Empty) throw new OperationUncertainException(operationId, path, exception);
            if (exception is OperationCanceledException && cancellationToken.IsCancellationRequested) throw;
            throw new PosException("server_unavailable", "No se pudo consultar el servidor. Revisa la conexión y vuelve a intentarlo.");
        }
    }

    public void Dispose() { _bearer = null; Session = null; Profile = null; _http.Dispose(); }
}
