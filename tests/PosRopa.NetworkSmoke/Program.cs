using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;

var serverDll = Argument("--server-dll") ?? throw new ArgumentException("Indica --server-dll con PosRopa.Server.dll compilado.");
serverDll = Path.GetFullPath(serverDll);
var output = Path.GetFullPath(Argument("--output") ?? Path.Combine("artifacts", "network-smoke", Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(output);
var database = Path.Combine(output, "data", "posropa.db");
var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
var local = new PosService(new SqlitePosStore(database), new Pbkdf2PasswordHasher());
local.Initialize();
local.Setup(new("Red de ensayo", "Principal", "Caja 01", "Terminal 01", "CO", "COP", 2, "America/Bogota", true, 30, "admin.red", "Administrador de ensayo", password));
var user = local.Login("admin.red", password); var profile = local.GetPublicProfile()!;
var terminal2 = local.RegisterTerminal(Guid.NewGuid(), profile.BranchId, profile.BranchName, "Caja 02", "Terminal 02", [user.UserId]);
var terminal3 = local.RegisterTerminal(Guid.NewGuid(), Guid.NewGuid(), "Otra sucursal", "Caja 03", "Terminal 03", [user.UserId]);
local.CreateUser(new("sin.acceso", "Inventario sin asignación", UserRole.Inventory, password));
var location = local.GetInventoryLocations().First(item => item.Kind == "Mostrador");
Guid Variant(string reference, int quantity)
{
    var variant = local.CreateMatrix(new(new(reference, reference), ["M"], ["Negro"], 100m, 20m)).Single();
    local.AdjustStock(new(Guid.NewGuid(), variant.VariantId, location.Id, InventoryCondition.Salable, quantity, 0, "Apertura de ensayo", 20m));
    return variant.VariantId;
}
var last = Variant("ULTIMA", 1); var lost = Variant("RESPUESTA", 3); var apart = Variant("APARTADO", 2);
var checks = new List<string>();
void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); checks.Add(message); }
var port = FreePort(); var address = new Uri($"http://127.0.0.1:{port}/");
var serverLog = new StringBuilder();
Process StartServer(bool development, int bindPort, string? openApi = null)
{
    var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
        RedirectStandardOutput = true, RedirectStandardError = true };
    start.ArgumentList.Add(serverDll);
    start.Environment["PosServer__DatabasePath"] = database;
    start.Environment["PosServer__AllowLoopbackHttp"] = "true";
    start.Environment["ASPNETCORE_ENVIRONMENT"] = development ? "Development" : "Production";
    start.Environment["ASPNETCORE_URLS"] = $"http://127.0.0.1:{bindPort}";
    if (openApi is not null) { start.ArgumentList.Add("--WriteOpenApi"); start.ArgumentList.Add(openApi); }
    var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar el proceso de ensayo.");
    process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (serverLog) serverLog.AppendLine(e.Data); };
    process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (serverLog) serverLog.AppendLine(e.Data); };
    process.BeginOutputReadLine(); process.BeginErrorReadLine(); return process;
}
var openApiPath = Path.GetFullPath(Argument("--openapi") ?? Path.Combine(output, "openapi.json"));
using (var generate = StartServer(true, port, openApiPath))
{
    await generate.WaitForExitAsync();
    Check(generate.ExitCode == 0, "OpenAPI generado desde las rutas y DTO reales");
}
using (var schema = JsonDocument.Parse(File.ReadAllText(openApiPath)))
{
    Check(schema.RootElement.GetProperty("paths").GetProperty("/api/sales").TryGetProperty("get", out _) &&
        schema.RootElement.GetProperty("paths").GetProperty("/api/sales").TryGetProperty("post", out _), "OpenAPI conserva GET y POST del mismo recurso");
    Check(schema.RootElement.GetProperty("components").GetProperty("schemas").TryGetProperty("SaleRequest", out _), "OpenAPI describe el contrato de venta");
}
Process? server = null;
try
{
    server = StartServer(true, port); await Ready(address, server);
    using var anonymous = new HttpClient();
    using (var denied = await anonymous.GetAsync(new Uri(address, "api/sales")))
    { Check(denied.StatusCode == HttpStatusCode.Unauthorized, "Sin token la API responde 401"); Check(!(await denied.Content.ReadAsStringAsync()).Contains("StackTrace", StringComparison.OrdinalIgnoreCase), "La respuesta de error no expone pila técnica"); }
    using var first = new PosHttpClient(address, true); using var second = new PosHttpClient(address, true);
    var login1 = await first.LoginAsync(new("admin.red", password, profile.TerminalId));
    var login2 = await second.LoginAsync(new("admin.red", password, terminal2.Id));
    Check(login1.Profile.RegisterId != login2.Profile.RegisterId && login1.Profile.BranchId == login2.Profile.BranchId, "Dos terminales usan cajas distintas de una misma sucursal");
    using (var deniedClient = new PosHttpClient(address, true))
    {
        try { await deniedClient.LoginAsync(new("sin.acceso", password, terminal2.Id)); throw new InvalidOperationException("Acceso no asignado aceptado."); }
        catch (PosException error) { Check(error.Code is "forbidden" or "terminal_forbidden", "Un operador sin asignación no entra a otra terminal"); }
    }
    await first.OpenShiftAsync(new(Guid.NewGuid(), 5000)); await second.OpenShiftAsync(new(Guid.NewGuid(), 5000));
    Check((await first.GetShiftsAsync()).All(item => item.ExpectedMinor is null), "El conteo de caja permanece ciego antes de confirmarse");
    SaleRequest Sale(Guid id, Guid variant, IReadOnlyList<TenderInput>? payments = null) => new(id, location.Id, [new(variant, 1)], payments ?? [new(TenderKind.Cash, 10000, 10000)]);
    var quote = await first.QuoteSaleAsync(Sale(Guid.NewGuid(), lost));
    Check(quote.TotalMinor == 10000 && quote.TaxMinor == 0 && quote.DiscountMinor == 0, "La cotización HTTP devuelve total, impuesto y descuento del motor comercial");
    var suspended = await first.SuspendCartAsync(new(Guid.NewGuid(), new(location.Id, [new(lost, 1)], null)));
    Check((await first.GetSuspendedCartsAsync()).Any(item => item.Id == suspended.Id), "El carrito suspendido se consulta por HTTP");
    Check((await first.GetInventoryAsync()).Single(item => item.VariantId == lost && item.LocationId == location.Id && item.Condition == InventoryCondition.Salable).Available == 3, "Suspender un carrito no reserva ni descuenta existencias");
    var recover = new OperationCommand(Guid.NewGuid());
    Check((await first.RecoverCartAsync(suspended.Id, recover)).Id == suspended.Id && !(await first.GetSuspendedCartsAsync()).Any(item => item.Id == suspended.Id), "Recuperar retira el carrito de la lista pendiente");
    Check((await first.RecoverCartAsync(suspended.Id, recover)).Id == suspended.Id, "Repetir la recuperación con el mismo ID devuelve el carrito original");
    try { await first.RecoverCartAsync(suspended.Id, new(Guid.NewGuid())); throw new InvalidOperationException("Carrito recuperado dos veces."); }
    catch (PosException error) { Check(error.Code == "cart_recovered", "Otra recuperación del mismo carrito se bloquea"); }
    var branchCart = await first.SuspendCartAsync(new(Guid.NewGuid(), new(location.Id, [new(lost, 1)], null)));
    var request1 = Sale(Guid.NewGuid(), last); var request2 = Sale(Guid.NewGuid(), last);
    async Task<SaleRecord?> Attempt(PosHttpClient client, SaleRequest request)
    { try { return await client.ConfirmSaleAsync(request); } catch (PosException) { return null; } }
    var attempts = await Task.WhenAll(Attempt(first, request1), Attempt(second, request2));
    Check(attempts.Count(item => item is not null) == 1, "Dos cajas compiten por la última unidad: una sola venta se confirma");
    Check((await first.GetInventoryAsync()).Single(item => item.VariantId == last && item.LocationId == location.Id && item.Condition == InventoryCondition.Salable).Available == 0, "La última unidad deja disponibilidad cero");
    var winner = attempts[0] is not null ? first : second; var winningRequest = attempts[0] is not null ? request1 : request2;
    var winningSale = attempts.Single(item => item is not null)!;
    Check((await winner.ConfirmSaleAsync(winningRequest)).Id == winningSale.Id, "Repetir OperationId devuelve el mismo ticket");
    Check((await winner.GetOperationStatusAsync(winningRequest.OperationId))?.Kind == "venta.confirmada", "El resultado confirmado se consulta por OperationId");
    using (var third = new PosHttpClient(address, true))
    {
        await third.LoginAsync(new("admin.red", password, terminal3.Id));
        Check((await third.GetSalesAsync()).Count == 0, "Una terminal de otra sucursal no lista las ventas ajenas");
        try { await third.GetSaleAsync(winningSale.Id); throw new InvalidOperationException("Ticket de otra sucursal expuesto."); }
        catch (PosException) { Check(true, "Una terminal de otra sucursal no abre un ticket ajeno"); }
        try { await third.GetOperationStatusAsync(winningRequest.OperationId); throw new InvalidOperationException("Resultado de otra sucursal expuesto."); }
        catch (PosException error) { Check(error.Code == "forbidden", "Consultar OperationId no expone documentos de otra sucursal"); }
        try { await third.ConfirmSaleAsync(winningRequest); throw new InvalidOperationException("Reintento de otra sucursal aceptado."); }
        catch (PosException error) { Check(error.Code == "forbidden", "Repetir un OperationId desde otra sucursal se bloquea"); }
        Check(!(await third.GetSuspendedCartsAsync()).Any(item => item.Id == branchCart.Id), "La lista de carritos suspendidos respeta la sucursal");
    }
    var journalPath = Path.Combine(output, "network-pending.json");
    using (var dropping = new PosHttpClient(address, true, handler: new DropResponseHandler(), operationJournalPath: journalPath))
    {
        await dropping.LoginAsync(new("admin.red", password, profile.TerminalId));
        var request = Sale(Guid.NewGuid(), lost);
        try { await dropping.ConfirmSaleAsync(request); throw new InvalidOperationException("No se perdió la respuesta esperada."); }
        catch (OperationUncertainException error) { Check(error.OperationId == request.OperationId, "Una respuesta perdida conserva el identificador incierto"); }
        Check(dropping.PendingOperations.Single().OperationId == request.OperationId, "El diario conserva el ID antes de conocer la respuesta");
        using (var recoveredClient = new PosHttpClient(address, true, operationJournalPath: journalPath))
        {
            await recoveredClient.LoginAsync(new("admin.red", password, profile.TerminalId));
            Check(recoveredClient.PendingOperations.Single().OperationId == request.OperationId, "Un cliente nuevo encuentra el ID pendiente del anterior");
            Check(await recoveredClient.ResolvePendingOperationAsync(request.OperationId) is not null && recoveredClient.PendingOperations.Count == 0, "La consulta HTTP confirma y reconoce el pendiente durable");
        }
        Check((await dropping.GetOperationStatusAsync(request.OperationId)) is not null, "Consultar tras perder respuesta encuentra la venta confirmada");
        await dropping.ConfirmSaleAsync(request);
        Check((await first.GetInventoryAsync()).Single(item => item.VariantId == lost && item.LocationId == location.Id && item.Condition == InventoryCondition.Salable).Available == 2, "Recuperar y reintentar la respuesta perdida descuenta stock una sola vez");
        Check(!File.ReadAllText(journalPath).Contains(password, StringComparison.Ordinal), "El diario no guarda la contraseña ni el contenido del cobro");
    }
    var customer = await first.SaveCustomerAsync(new(Guid.NewGuid(), new(Guid.Empty, "Cliente de ensayo", "", "", "", "", "", true, DateTimeOffset.MinValue)));
    var layaway = await first.CreateLayawayAsync(new(Guid.NewGuid(), customer.Id, location.Id, [new(apart, 1)], DateTimeOffset.UtcNow.AddDays(30), 2000));
    var finishOperation = Guid.NewGuid(); var finish = new LayawayCompleteCommand(finishOperation, [new(TenderKind.Cash, 8000, 8000)]);
    var completed = await first.CompleteLayawayAsync(layaway.Id, finish);
    Check(completed.TotalMinor == 10000 && completed.Payments.Sum(item => item.AppliedMinor) == 10000, "Apartado 100: anticipo 20 y entrega 80 forman una venta de 100");
    await first.CompleteLayawayAsync(layaway.Id, finish);
    Check((await first.GetInventoryAsync()).Single(item => item.VariantId == apart && item.LocationId == location.Id && item.Condition == InventoryCondition.Salable).Available == 1, "La entrega repetida del apartado consume una sola unidad");
    var gift = await first.IssueGiftAsync(new(Guid.NewGuid(), 10000, "Regalo de ensayo"));
    var giftPayment = new[] { new TenderInput(TenderKind.GiftCard, 10000, 10000, gift.Code, gift.Id) };
    var giftAttempts = await Task.WhenAll(Attempt(first, Sale(Guid.NewGuid(), lost, giftPayment)), Attempt(second, Sale(Guid.NewGuid(), lost, giftPayment)));
    Check(giftAttempts.Count(item => item is not null) == 1 && (await first.FindBalanceAsync(gift.Code))?.BalanceMinor == 0, "Dos cajas no pueden consumir dos veces el mismo saldo de regalo");
    var refund = new ReturnRequest(Guid.NewGuid(), winningSale.Id, [new(winningSale.Lines.Single().Id, 1, StockDisposition.Damaged)], TenderKind.Cash, "Prenda dañada de ensayo");
    await winner.ReturnSaleAsync(refund);
    Check((await first.GetInventoryAsync()).Single(item => item.VariantId == last && item.LocationId == location.Id && item.Condition == InventoryCondition.Damaged).Quantity == 1, "La devolución dañada entra a inventario no vendible");
    try { await winner.ReturnSaleAsync(refund with { OperationId = Guid.NewGuid() }); throw new InvalidOperationException("Devolución duplicada aceptada."); }
    catch (PosException) { Check(true, "Otra devolución de la misma unidad se bloquea"); }
    var count = await first.SubmitCashCountAsync(new(Guid.NewGuid(), 35000, "Total contado", "Ensayo"));
    var closed = await first.CloseShiftAsync(new(Guid.NewGuid(), count.Id, "Fin del ensayo"));
    Check(closed.ExpectedMinor == 35000 && closed.CountedMinor == 35000, "Caja central concilia fondo, efectivo, anticipos y emisión de regalo");
    try { await first.ConfirmSaleAsync(Sale(Guid.NewGuid(), lost)); throw new InvalidOperationException("Venta posterior al cierre aceptada."); }
    catch (PosException error) { Check(error.Code == "shift_required", "No se puede cobrar después del cierre"); }
    var salesBeforeRestart = (await first.GetSalesAsync()).Count;
    server.Kill(entireProcessTree: true); await server.WaitForExitAsync(); server.Dispose();
    server = StartServer(true, port); await Ready(address, server);
    try { await first.GetSalesAsync(); throw new InvalidOperationException("Token sobrevivió al reinicio del proceso."); }
    catch (PosException error) { Check(error.Code == "session_expired", "Reiniciar el servidor invalida tokens en memoria"); }
    await first.LoginAsync(new("admin.red", password, profile.TerminalId));
    Check((await first.GetSalesAsync()).Count == salesBeforeRestart && salesBeforeRestart == 4, "Reiniciar preserva los cuatro tickets y sus operaciones persistentes");
    Check((await first.GetOperationStatusAsync(winningRequest.OperationId)) is not null, "El resultado idempotente sigue disponible después de reiniciar");
    var supplier = await first.CreateSupplierAsync(new(Guid.NewGuid(), new("Proveedor reporte red")));
    var purchase = await first.CreatePurchaseOrderAsync(new(Guid.NewGuid(), supplier.Id, [new(apart, 2, 32m)]));
    await first.ReceivePurchaseAsync(new(Guid.NewGuid(), purchase.Id, purchase.Version, location.Id, [new(purchase.Lines[0].Id, 1)], "Recepción para reporte"));
    var reportFilter = new InventoryReportFilter(DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)), DateOnly.FromDateTime(DateTime.UtcNow.AddDays(1)));
    var inventoryReport = await first.GetInventoryReportAsync(reportFilter);
    Check(inventoryReport.BranchId == profile.BranchId && inventoryReport.Rows.Any(item => item.VariantId == apart && item.ClosingQuantity == 2), "El reporte HTTP de inventario reconstruye cantidades de la sucursal");
    var purchaseReport = await first.GetPurchaseReportAsync(reportFilter);
    Check(purchaseReport.Count == 1 && purchaseReport[0].Received == 1 && purchaseReport[0].Pending == 1, "El reporte HTTP de compras conserva recepción parcial y pendiente");
    var financialReport = await first.GetReportAsync(new(reportFilter.From, reportFilter.To));
    foreach (var extension in new[] { "csv", "xlsx", "pdf" })
    {
        var destination = Path.Combine(output, "reporte-central." + extension);
        new OperationsReportExporter().Write(destination, financialReport, inventoryReport, purchaseReport);
        await first.AuditReportExportAsync(new("Paquete central exportado", extension));
    }
    var csv = File.ReadAllText(Path.Combine(output, "reporte-central.csv"));
    Check(csv.Contains(winningSale.Number, StringComparison.Ordinal) && csv.Contains("INVENTARIO", StringComparison.Ordinal) && csv.Contains(supplier.Name, StringComparison.Ordinal), "CSV con datos HTTP incluye operaciones, inventario y compras");
    using (var book = new ClosedXML.Excel.XLWorkbook(Path.Combine(output, "reporte-central.xlsx")))
        Check(book.Worksheets.Count == 3 && book.Worksheet("Compras").Cell(2, 2).GetString() == "Proveedor reporte red", "Excel con datos HTTP contiene tres hojas y el proveedor recibido");
    var pdf = File.ReadAllText(Path.Combine(output, "reporte-central.pdf"), Encoding.Latin1);
    Check(pdf.StartsWith("%PDF-1.4", StringComparison.Ordinal) && pdf.Contains("INVENTARIO", StringComparison.Ordinal) && pdf.Contains("COMPRAS", StringComparison.Ordinal), "PDF con datos HTTP incluye las tres secciones del paquete");
    using (var limiter = new HttpClient())
    {
        var limited = false;
        for (var attempt = 0; attempt < 12; attempt++)
        {
            using var rejection = await limiter.PostAsJsonAsync(new Uri(address, "api/login"), new ServerLoginRequest("", "", Guid.Empty));
            if ((int)rejection.StatusCode != 429) continue;
            var error = await rejection.Content.ReadFromJsonAsync<ServerError>();
            Check(error?.Code == "rate_limited", "El límite de acceso devuelve 429 con código y mensaje del contrato"); limited = true; break;
        }
        Check(limited, "El límite por dirección se aplica a los intentos de acceso");
    }
    server.Kill(entireProcessTree: true); await server.WaitForExitAsync(); server.Dispose(); server = null;
    var productionPort = FreePort(); server = StartServer(false, productionPort);
    using var production = new HttpClient();
    HttpResponseMessage? response = null;
    for (var attempt = 0; attempt < 50 && response is null; attempt++)
    { try { response = await production.GetAsync($"http://127.0.0.1:{productionPort}/health"); } catch (HttpRequestException) { await Task.Delay(100); } }
    using (response) Check(response?.StatusCode == HttpStatusCode.UpgradeRequired, "Producción rechaza HTTP incluso si se configuró la excepción de desarrollo");
    File.WriteAllText(Path.Combine(output, "resultado-red.json"), JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow, checks, passed = checks.Count, database, credentialsSaved = false, transport = "HTTP loopback de desarrollo; HTTPS de despliegue pendiente de certificado" }, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Red: {checks.Count} comprobaciones correctas. Evidencia: {output}");
}
finally
{
    if (server is not null) { if (!server.HasExited) { server.Kill(entireProcessTree: true); await server.WaitForExitAsync(); } server.Dispose(); }
    File.WriteAllText(Path.Combine(output, "server.log"), serverLog.ToString());
}

string? Argument(string name) { var index = Array.IndexOf(args, name); return index >= 0 && index + 1 < args.Length ? args[index + 1] : null; }
static int FreePort() { var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop(); return port; }
static async Task Ready(Uri uri, Process process)
{
    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(1) };
    for (var attempt = 0; attempt < 80; attempt++)
    {
        if (process.HasExited) throw new InvalidOperationException("El servidor terminó antes de responder; consulta server.log.");
        try { using var response = await client.GetAsync(new Uri(uri, "health")); if (response.IsSuccessStatusCode) return; }
        catch (HttpRequestException) { } catch (TaskCanceledException) { }
        await Task.Delay(100);
    }
    throw new TimeoutException("El servidor de ensayo no respondió.");
}
internal sealed class DropResponseHandler() : DelegatingHandler(new SocketsHttpHandler { AllowAutoRedirect = false })
{
    private bool _drop = true;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        if (_drop && request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/api/sales" && response.IsSuccessStatusCode)
        {
            _drop = false; await response.Content.LoadIntoBufferAsync(cancellationToken); response.Dispose();
            throw new HttpRequestException("Respuesta aprobada descartada por el adaptador de ensayo.");
        }
        return response;
    }
}
