using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;
using PosRopa.Server;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = 262_144;
    options.Limits.MaxRequestHeadersTotalSize = 16_384;
    options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(15);
});
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = 429;
    options.OnRejected = async (rejected, cancellationToken) =>
    {
        rejected.HttpContext.Response.StatusCode = 429;
        await rejected.HttpContext.Response.WriteAsJsonAsync(new ServerError("rate_limited", "Demasiados intentos de acceso. Espera un minuto antes de volver a intentar."), cancellationToken);
    };
    options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
        { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true }));
});

var database = builder.Configuration["PosServer:DatabasePath"] ?? throw new InvalidOperationException("Configura PosServer:DatabasePath con una base existente y configurada.");
database = SqlitePosStore.ValidateLocalDatabasePath(database);
if (!File.Exists(database)) throw new InvalidOperationException("La base indicada no existe. Restaura primero un respaldo consistente configurado desde la aplicación local.");
var rootStore = new SqlitePosStore(database);
rootStore.Migrate();
if (rootStore.Read(data => data.GetProfile()) is null) throw new InvalidOperationException("Configura tienda y administrador localmente antes de iniciar el servidor.");
var allowLoopbackHttp = builder.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("PosServer:AllowLoopbackHttp");
var diagnosticLog = new DiagnosticLog(Path.Combine(Path.GetDirectoryName(database)!, "server-logs"));
var imagesDirectory = builder.Configuration["PosServer:ImagesDirectory"] ?? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(database)!, "..", "images"));
builder.Services.AddHostedService(_ => new CentralBackupWorker(new BackupCoordinator(rootStore, imagesDirectory), diagnosticLog));
var sessions = new ConcurrentDictionary<string, CentralSession>(StringComparer.Ordinal);
PosService CreateService(Guid terminalId)
{
    var printer = new ReceiptPrinter();
    return new PosService(new SqlitePosStore(database, terminalId), new Pbkdf2PasswordHasher(), receiptPrinter: printer, drawerController: printer);
}
var app = builder.Build();

// La capa HTTP solo elige casos de uso finitos. Los permisos y las transacciones pertenecen a PosService.
app.Use(async (context, next) =>
{
    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    try
    {
        var remoteLoopback = context.Connection.RemoteIpAddress is { } remote && IPAddress.IsLoopback(remote);
        var hostLoopback = Uri.TryCreate($"http://{context.Request.Host}/", UriKind.Absolute, out var host) && host.IsLoopback;
        if (!context.Request.IsHttps && !(allowLoopbackHttp && remoteLoopback && hostLoopback))
        {
            context.Response.StatusCode = 426;
            await context.Response.WriteAsJsonAsync(new ServerError("https_required", "Esta API requiere una conexión HTTPS."));
            return;
        }
        await next(context);
    }
    catch (PosException exception)
    {
        if (!context.Response.HasStarted)
        {
            context.Response.StatusCode = ErrorStatus(exception.Code);
            if (context.Response.StatusCode == 401) context.Response.Headers.WWWAuthenticate = "Bearer";
            await context.Response.WriteAsJsonAsync(new ServerError(exception.Code, exception.Message));
        }
    }
    catch (Exception exception) when (exception is BadHttpRequestException or JsonException)
    {
        if (!context.Response.HasStarted)
        {
            context.Response.StatusCode = exception is BadHttpRequestException bad ? bad.StatusCode : 400;
            await context.Response.WriteAsJsonAsync(new ServerError("request_invalid", "La petición no tiene el formato esperado o excede el límite permitido."));
        }
    }
    catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
    catch (Exception exception)
    {
        var incident = diagnosticLog.Write(exception);
        if (!context.Response.HasStarted)
        {
            context.Response.StatusCode = 500;
            await context.Response.WriteAsJsonAsync(new ServerError("server_error", "No se pudo completar la petición. Consulta la operación antes de reintentar una escritura.", incident));
        }
    }
});
app.UseRateLimiter();
app.Use(async (context, next) =>
{
    if (context.Request.Path == "/api/login" || context.Request.Path == "/health" || context.Request.Path == "/openapi.json")
    { await next(context); return; }
    var authorization = context.Request.Headers.Authorization.ToString();
    if (authorization.Length is < 20 or > 180 || !authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        throw new PosException("session_required", "Inicia sesión en el servidor.");
    var tokenKey = TokenKey(authorization[7..]);
    if (!sessions.TryGetValue(tokenKey, out var session)) throw new PosException("session_expired", "La sesión remota venció. Vuelve a autenticarte.");
    await session.Gate.WaitAsync(context.RequestAborted);
    try
    {
        if (session.ExpiresUtc <= DateTimeOffset.UtcNow || !sessions.ContainsKey(tokenKey))
        { sessions.TryRemove(tokenKey, out _); throw new PosException("session_expired", "La sesión remota venció. Vuelve a autenticarte."); }
        // RegisterActivity primero verifica el tiempo transcurrido: una petición tardía no reactiva una sesión bloqueada.
        session.Service.RegisterActivity();
        session.Service.EnsureTerminalAccess();
        context.Items["pos.session"] = session; context.Items["pos.token"] = tokenKey;
        await next(context);
    }
    finally
    {
        if (session.Service.GetSession() is not { IsLocked: false }) sessions.TryRemove(tokenKey, out _);
        session.Gate.Release();
    }
});

app.MapGet("/health", () => Results.Json(new { status = "ready" }));
app.MapGet("/openapi.json", () => Results.File(Path.Combine(AppContext.BaseDirectory, "openapi.json"), "application/json"));
app.MapPost("/api/login", (ServerLoginRequest request) =>
{
    if (request.TerminalId == Guid.Empty || request.Username is null || request.Password is null || request.Username.Length > 40 || request.Password.Length > 128)
        throw new PosException("validation", "Introduce terminal, usuario y contraseña válidos.");
    foreach (var pair in sessions.Where(pair => pair.Value.ExpiresUtc <= DateTimeOffset.UtcNow)) sessions.TryRemove(pair.Key, out _);
    if (sessions.Count >= 2000) throw new PosException("session_capacity", "Hay demasiadas sesiones activas. Intenta más tarde.");
    var service = CreateService(request.TerminalId);
    var user = service.Login(request.Username, request.Password);
    service.EnsureTerminalAccess();
    var dashboard = service.GetDashboard();
    var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    var expiry = DateTimeOffset.UtcNow.AddHours(8);
    if (!sessions.TryAdd(TokenKey(token), new CentralSession(service, expiry))) throw new InvalidOperationException("Colisión de token.");
    return Results.Json(new ServerLoginResponse(token, expiry, user, dashboard.Profile, Permissions.All.Where(service.HasPermission).ToArray()));
}).RequireRateLimiting("login");
app.MapPost("/api/logout", (HttpContext context) =>
{
    Service(context).Logout(); sessions.TryRemove((string)context.Items["pos.token"]!, out _); return new ServerAck();
});
app.MapGet("/api/catalog", (HttpContext context, string? query, bool? includeArchived) => Service(context).SearchCatalog(query ?? "", includeArchived ?? false));
app.MapGet("/api/locations", (HttpContext context) => Service(context).GetInventoryLocations());
app.MapGet("/api/inventory", (HttpContext context) => Service(context).GetInventory());
app.MapPost("/api/inventory/query", (HttpContext context, InventoryFilter filter) => Service(context).GetInventory(filter));
app.MapPost("/api/inventory/adjust", (HttpContext context, StockAdjustmentRequest request) => Service(context).AdjustStock(request));
app.MapPost("/api/inventory/condition", (HttpContext context, StockConditionCommand request) => Service(context).ChangeStockCondition(request.OperationId, request.VariantId, request.LocationId, request.From, request.To, request.Quantity, request.ExpectedSourceVersion, request.ExpectedTargetVersion, request.Reason));
app.MapGet("/api/inventory/ledger", (HttpContext context, Guid? variantId, Guid? locationId) => Service(context).GetInventoryLedger(variantId, locationId));
app.MapGet("/api/suppliers", (HttpContext context) => Service(context).GetSuppliers());
app.MapPost("/api/suppliers", (HttpContext context, SupplierCreateCommand request) => Service(context).CreateSupplier(request.OperationId, request.Supplier));
app.MapPost("/api/suppliers/{id:guid}/update", (HttpContext context, Guid id, SupplierSaveCommand request) =>
{ if (request.Supplier is null || request.Supplier.Id != id) throw new PosException("validation", "El proveedor no coincide con la ruta."); return Service(context).UpdateSupplier(request.OperationId, request.Supplier); });
app.MapGet("/api/purchases", (HttpContext context) => Service(context).GetPurchaseOrders());
app.MapPost("/api/purchases", (HttpContext context, CreatePurchaseOrderRequest request) =>
{ RequireList(request.Lines, "líneas"); return Service(context).CreatePurchaseOrder(request); });
app.MapPost("/api/purchases/receive", (HttpContext context, ReceivePurchaseRequest request) =>
{ RequireList(request.Lines, "líneas"); return Service(context).ReceivePurchase(request); });
app.MapPost("/api/purchases/return", (HttpContext context, ReturnPurchaseRequest request) =>
{ RequireList(request.Lines, "líneas"); return Service(context).ReturnPurchase(request); });
app.MapPost("/api/purchases/{id:guid}/cancel", (HttpContext context, Guid id, VersionedCommand request) => Service(context).CancelPurchaseOrder(request.OperationId, id, request.ExpectedVersion, request.Reason));
app.MapGet("/api/transfers", (HttpContext context) => Service(context).GetStockTransfers());
app.MapPost("/api/transfers", (HttpContext context, TransferDraft request) =>
{ RequireList(request.Lines, "líneas"); return Service(context).CreateStockTransfer(request); });
app.MapPost("/api/transfers/{id:guid}/dispatch", (HttpContext context, Guid id, VersionedCommand request) => Service(context).DispatchStockTransfer(request.OperationId, id, request.ExpectedVersion));
app.MapPost("/api/transfers/receive", (HttpContext context, ReceiveTransferRequest request) =>
{ RequireList(request.Lines, "líneas"); return Service(context).ReceiveStockTransfer(request); });
app.MapPost("/api/transfers/{id:guid}/cancel", (HttpContext context, Guid id, VersionedCommand request) => Service(context).CancelStockTransfer(request.OperationId, id, request.ExpectedVersion, request.Reason));
app.MapGet("/api/shifts", (HttpContext context) => Service(context).ListShifts());
app.MapPost("/api/shifts/open", (HttpContext context, OpenShiftCommand request) => Service(context).OpenShift(request.OperationId, request.OpeningMinor));
app.MapGet("/api/shifts/{id:guid}/entries", (HttpContext context, Guid id) => Service(context).GetShiftCashEntries(id));
app.MapPost("/api/shifts/move", (HttpContext context, CashMoveCommand request) => Service(context).MoveCash(request.OperationId, request.AmountMinor, request.Reason));
app.MapPost("/api/shifts/count", (HttpContext context, CashCountCommand request) => Service(context).SubmitCashCount(request.OperationId, request.CountedMinor, request.Denominations, request.Reason));
app.MapPost("/api/shifts/close", (HttpContext context, CloseShiftCommand request) => Service(context).CloseShift(request.OperationId, request.CountId, request.Reason));
app.MapGet("/api/shifts/pending-approval", (HttpContext context) => Service(context).GetPendingShiftClosures());
app.MapPost("/api/shifts/{id:guid}/approve-close", (HttpContext context, Guid id, ShiftClosureApprovalCommand request) => Service(context).ApproveAndCloseShift(request.OperationId, id, request.CountId, request.ExpectedLedgerVersion, request.Reason));
app.MapGet("/api/sales", (HttpContext context) => Service(context).ListSales());
app.MapGet("/api/sales/{id:guid}", (HttpContext context, Guid id) => Service(context).GetSale(id));
app.MapPost("/api/sales/authorize-discount", (HttpContext context, DiscountAuthorizationCommand request) => Service(context).AuthorizeSupervisorDiscount(request));
app.MapPost("/api/sales/quote", (HttpContext context, SaleRequest request) =>
{ ValidateSale(request); return Service(context).QuoteSale(request); });
app.MapPost("/api/sales", (HttpContext context, SaleRequest request) =>
{ ValidateSale(request); return Service(context).ConfirmSale(request); });
app.MapGet("/api/returns", (HttpContext context) => Service(context).ListReturns());
app.MapPost("/api/returns", (HttpContext context, ReturnRequest request) =>
{ RequireList(request.Lines, "líneas"); return Service(context).ReturnSale(request); });
app.MapPost("/api/exchanges/quote", (HttpContext context, ExchangeQuoteCommand request) =>
{ RequireList(request.Returned, "devoluciones"); RequireList(request.Replacement, "reemplazos"); return Service(context).QuoteExchangeWithCredit(request.SaleId, request.Returned, request.LocationId, request.Replacement); });
app.MapPost("/api/exchanges", (HttpContext context, ExchangeWithCreditCommand request) =>
{ RequireList(request.Returned, "devoluciones"); RequireList(request.Replacement, "reemplazos"); RequireList(request.Difference, "diferencia"); return Service(context).ExchangeWithCredit(request.OperationId, request.SaleId, request.Returned, request.LocationId, request.Replacement, request.Difference, request.Reason); });
app.MapGet("/api/pos/runtime", (HttpContext context) => Service(context).GetPosRuntimeState());
app.MapGet("/api/terminal/dispatch-location", (HttpContext context) => Service(context).GetTerminalDispatchLocation());
app.MapPost("/api/terminal/dispatch-location", (HttpContext context, TerminalDispatchLocationCommand request) => Service(context).SaveTerminalDispatchLocation(request.LocationId));
app.MapGet("/api/carts/suspended", (HttpContext context) => Service(context).ListSuspendedCarts());
app.MapPost("/api/carts/suspended", (HttpContext context, SuspendCartCommand request) =>
{ if (request.Cart is null) throw new PosException("validation", "Falta el carrito."); RequireList(request.Cart.Lines, "líneas"); return Service(context).SuspendCart(request.OperationId, request.Cart); });
app.MapPost("/api/carts/suspended/{id:guid}/recover", (HttpContext context, Guid id, OperationCommand request) => Service(context).RecoverSuspendedCart(request.OperationId, id));
app.MapGet("/api/customers", (HttpContext context) => Service(context).ListCustomers());
app.MapGet("/api/customers/{id:guid}/workspace", (HttpContext context, Guid id) => Service(context).GetCustomerWorkspace(id));
app.MapPost("/api/customers/{id:guid}/loyalty/redeem", (HttpContext context, Guid id, LoyaltyRedeemCommand request) => Service(context).RedeemLoyalty(request.OperationId, id, request.Points));
app.MapPost("/api/customers/loyalty/policy", (HttpContext context, LoyaltyPolicySaveCommand request) => Service(context).SaveLoyaltyPolicy(request.OperationId, request.Policy));
app.MapPost("/api/customers", (HttpContext context, CustomerSaveCommand request) =>
{ if (request.Customer is null) throw new PosException("validation", "Falta el cliente."); return Service(context).SaveCustomer(request.OperationId, request.Customer); });
app.MapGet("/api/layaways", (HttpContext context) => Service(context).ListLayaways());
app.MapPost("/api/layaways/expire", (HttpContext context, OperationCommand request) => Service(context).ExpireDueLayaways(request.OperationId));
app.MapPost("/api/layaways", (HttpContext context, LayawayCreateCommand request) =>
{ RequireList(request.Lines, "líneas"); return Service(context).CreateLayaway(request.OperationId, request.CustomerId, request.LocationId, request.Lines, request.DeadlineUtc, request.DepositMinor); });
app.MapPost("/api/layaways/{id:guid}/deposit", (HttpContext context, Guid id, LayawayDepositCommand request) => Service(context).AddLayawayDeposit(request.OperationId, id, request.AmountMinor, request.Kind, request.Reference));
app.MapPost("/api/layaways/{id:guid}/complete", (HttpContext context, Guid id, LayawayCompleteCommand request) =>
{ RequireList(request.Payments, "pagos"); return Service(context).CompleteLayaway(request.OperationId, id, request.Payments); });
app.MapPost("/api/layaways/{id:guid}/cancel", (HttpContext context, Guid id, LayawayCancelCommand request) => Service(context).CancelLayaway(request.OperationId, id, request.Reason, request.Expire, request.AsStoreCredit));
app.MapPost("/api/balances/gift", (HttpContext context, GiftIssueCommand request) => Service(context).IssueGiftCard(request.OperationId, request.AmountMinor, request.Reason, request.CustomerId));
app.MapGet("/api/balances", (HttpContext context, string code) => Results.Json(Service(context).FindBalance(code)));
app.MapGet("/api/balances/{id:guid}/history", (HttpContext context, Guid id) => Service(context).ListBalanceHistory(id));
app.MapPost("/api/balances/{id:guid}/cancel", (HttpContext context, Guid id, ReasonCommand request) => Service(context).CancelBalance(request.OperationId, id, request.Reason));
app.MapGet("/api/printer", (HttpContext context) => Service(context).GetPrinterWorkspace());
app.MapPost("/api/printer/profile", (HttpContext context, PrinterProfile request) =>
{ EscPosEncoder.Validate(request); Service(context).SavePrinterProfile(request); return new ServerAck(); });
app.MapPost("/api/printer/ticket", (HttpContext context, TicketPrintCommand request) => Service(context).PrintTicket(request.OperationId, request.SaleId, request.Copy, request.Reason));
app.MapPost("/api/printer/closure", (HttpContext context, ShiftClosurePrintCommand request) => Service(context).PrintShiftClosure(request.OperationId, request.ShiftId, request.Copy, request.Reason));
app.MapPost("/api/printer/test", (HttpContext context, PrinterTestCommand request) => Service(context).PrintPrinterDiagnostic(request.OperationId));
app.MapPost("/api/printer/drawer", (HttpContext context, DrawerOpenCommand request) => Service(context).OpenDrawer(request.OperationId, request.Reason));
app.MapPost("/api/reports", (HttpContext context, ReportFilter request) => Service(context).GetOperationsReport(request));
app.MapGet("/api/reports/options", (HttpContext context) => Service(context).GetReportingOptions());
app.MapGet("/api/reports/documents/{id:guid}", (HttpContext context, Guid id) => Service(context).GetReportDocument(id));
app.MapPost("/api/reports/shifts", (HttpContext context, ReportFilter request) => Service(context).GetClosedShiftReport(request));
app.MapPost("/api/reports/inventory", (HttpContext context, InventoryReportFilter request) => Service(context).GetInventoryReport(request));
app.MapPost("/api/reports/purchases", (HttpContext context, InventoryReportFilter request) => Service(context).GetPurchaseReport(request));
app.MapPost("/api/reports/export-audit", (HttpContext context, ReportExportAuditCommand request) =>
{ Service(context).AuditExport(request.Kind, request.Reference); return new ServerAck(); });
app.MapPost("/api/reports/authorize-export", (HttpContext context, ReportExportAuthorization request) =>
{ Service(context).AuthorizeReportExport(request.IncludesCosts); return new ServerAck(); });
app.MapGet("/api/terminals", (HttpContext context) => Service(context).ListTerminals());
app.MapPost("/api/terminals", (HttpContext context, TerminalRegisterCommand request) =>
{ RequireList(request.AllowedUsers, "usuarios"); return Service(context).RegisterTerminal(request.OperationId, request.BranchId, request.BranchName, request.RegisterName, request.TerminalName, request.AllowedUsers); });
app.MapGet("/api/operations/{id:guid}", (HttpContext context, Guid id) => Results.Json(Service(context).GetOperationStatus(id)));
if (builder.Configuration["WriteOpenApi"] is { Length: > 0 } openApiPath)
{
    File.WriteAllText(Path.GetFullPath(openApiPath), OpenApiDocument.Create(app), new UTF8Encoding(false));
    return;
}
app.Run();

static PosService Service(HttpContext context) => ((CentralSession)context.Items["pos.session"]!).Service;
static string TokenKey(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
static void RequireList<T>(IReadOnlyList<T>? values, string name)
{
    if (values is null || values.Count > 1000 || values.Any(value => value is null))
        throw new PosException("validation", $"La lista de {name} falta o excede el límite permitido.");
}
static void ValidateSale(SaleRequest request) { RequireList(request.Lines, "líneas"); RequireList(request.Payments, "pagos"); }
static int ErrorStatus(string code) => code switch
{
    "session_required" or "session_locked" or "session_expired" or "invalid_credentials" or "account_locked" => 401,
    "forbidden" or "permission_denied" or "terminal_forbidden" => 403,
    "not_found" => 404,
    "validation" or "request_invalid" or "operation_required" or "cart" or "amount" => 400,
    "database_busy" or "session_capacity" => 503,
    _ => 409
};

internal sealed class CentralSession(PosService service, DateTimeOffset expiresUtc)
{
    public PosService Service { get; } = service;
    public DateTimeOffset ExpiresUtc { get; } = expiresUtc;
    public SemaphoreSlim Gate { get; } = new(1, 1);
}

/// <summary>Punto de entrada público para pruebas de alojamiento de la API.</summary>
public partial class Program { }
