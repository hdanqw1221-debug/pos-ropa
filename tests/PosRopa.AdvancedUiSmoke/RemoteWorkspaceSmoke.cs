using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using PosRopa.Application;
using PosRopa.Desktop;
using PosRopa.Domain;
using PosRopa.Infrastructure;

namespace PosRopa.AdvancedUiSmoke;

/// <summary>Recorre formularios WPF contra el servidor real y una tienda completamente aislada.</summary>
internal static class RemoteWorkspaceSmoke
{
    public static async Task Run(string output, string serverDll, Action<string, bool> check, Action<Window, string> capture)
    {
        if (!File.Exists(serverDll)) throw new FileNotFoundException("Compila el servidor antes del recorrido remoto.", serverDll);
        var root = Path.Combine(output, "datos-" + Guid.NewGuid().ToString("N"));
        var store = new SqlitePosStore(Path.Combine(root, "data", "posropa.db"));
        var service = new PosService(store, new Pbkdf2PasswordHasher());
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        IReadOnlyList<CatalogItem> variants = []; Guid origin = default, destination = default, customerId = default, saleId = default, layawayId = default;
        DateOnly date = default;
        await Task.Run(() =>
        {
            service.Initialize(); service.Setup(new("Tienda remota ficticia", "Principal", "Caja de ensayo", "Terminal de ensayo", "CO", "COP", 2,
                "America/Bogota", true, 120, "admin.ensayo", "Administrador ficticio", password));
            service.Login("admin.ensayo", password);
            variants = service.CreateMatrix(new(new("REMOTA", "Camiseta ficticia", "Ropa"), ["M", "L"], ["Negro"], 100m, 20m, 2));
            var locations = service.GetInventoryLocations(); origin = locations.Single(item => item.Kind == "Mostrador").Id; destination = locations.Single(item => item.Id != origin).Id;
            foreach (var variant in variants) service.AdjustStock(new(Guid.NewGuid(), variant.VariantId, origin, InventoryCondition.Salable, 100, 0, "Existencias de ensayo remoto", 20m));
            var shift = service.OpenShift(Guid.NewGuid(), 5000); date = shift.BusinessDate;
            customerId = service.SaveCustomer(Guid.NewGuid(), new(Guid.Empty, "Cliente ficticio remoto", "", "", "", "", "", true, DateTimeOffset.MinValue)).Id;
            saleId = service.ConfirmSale(new(Guid.NewGuid(), origin, [new(variants[0].VariantId, 1)], [new(TenderKind.Cash, 10000, 10000)], CustomerId: customerId)).Id;
            layawayId = service.CreateLayaway(Guid.NewGuid(), customerId, origin, [new(variants[0].VariantId, 1)], DateTimeOffset.UtcNow.AddDays(10), 2000).Id;
        });
        var terminalId = service.GetPublicProfile()!.TerminalId;
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        var address = new Uri($"http://127.0.0.1:{port}/"); var log = new StringBuilder();
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardError = true, RedirectStandardOutput = true };
        start.ArgumentList.Add(serverDll); start.Environment["PosServer__DatabasePath"] = store.DatabasePath;
        start.Environment["PosServer__AllowLoopbackHttp"] = "true"; start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        start.Environment["ASPNETCORE_URLS"] = address.AbsoluteUri;
        using var server = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar el servidor de ensayo.");
        server.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (log) log.AppendLine(e.Data); };
        server.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (log) log.AppendLine(e.Data); };
        server.BeginOutputReadLine(); server.BeginErrorReadLine();
        RemoteWindow? window = null;
        try
        {
            await Ready(address, server); check("Servidor remoto real iniciado sobre una base ficticia aislada", true);
            window = new RemoteWindow(address, terminalId, new DiagnosticLog(Path.Combine(root, "logs")));
            IsolateClient(window, address, Path.Combine(root, "pending.json"));
            foreach (var result in await window.RunSmokeAsync("admin.ensayo", password)) check("Remoto: " + result, true);
            var operations = (OperationsControl)(typeof(RemoteWindow).GetField("_operations", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)
                ?? throw new InvalidOperationException("No se abrió el panel remoto."));
            Action<string> capturePage = name => capture(window, "remote-" + name);
            foreach (var result in await InvokeChecks(operations, "RunDiscountsSmokeAsync", variants[0].VariantId, origin)) check("Remoto: " + result, true);
            capturePage("descuentos-y-devolucion.png");
            foreach (var result in await InvokeChecks(operations, "RunWorkspacesSmokeAsync", variants[0].VariantId, variants[1].VariantId, origin, destination,
                customerId, layawayId, saleId, date, output, capturePage)) check("Remoto: " + result, true);
            var report = await Task.Run(() => service.GetOperationsReport(new(date, date)));
            var expected = checked(5000 + report.TenderNet.GetValueOrDefault(TenderKind.Cash));
            using var client = new PosHttpClient(address, true, operationJournalPath: Path.Combine(root, "closure-pending.json"));
            await client.LoginAsync(new("admin.ensayo", password, terminalId));
            var count = await client.SubmitCashCountAsync(new(Guid.NewGuid(), expected, "Comprobación de ensayo", "Arqueo remoto"));
            var closed = await client.CloseShiftAsync(new(Guid.NewGuid(), count.Id, "Cierre remoto de ensayo"));
            check("Cierre HTTP concilia efectivo de ventas, anticipos y regalos del recorrido", closed.ExpectedMinor == expected && closed.CountedMinor == expected);
            foreach (var result in await InvokeChecks(operations, "RunPrinterSmokeAsync", saleId, (Guid?)closed.Id, capturePage)) check("Remoto: " + result, true);
            await Task.Run(() => service.CreateUser(new("cierre.remoto", "Cajero ficticio para aprobación", UserRole.Cashier, password)));
            using (var clerk = new PosHttpClient(address, true, operationJournalPath: Path.Combine(root, "approval-clerk-pending.json")))
            {
                await clerk.LoginAsync(new("cierre.remoto", password, terminalId));
                var clerkShift = await clerk.OpenShiftAsync(new(Guid.NewGuid(), 1000));
                var clerkCount = await clerk.SubmitCashCountAsync(new(Guid.NewGuid(), 0, "Conteo ficticio", "Diferencia para aprobación remota"));
                try { await clerk.CloseShiftAsync(new(Guid.NewGuid(), clerkCount.Id, "Solicitar supervisor")); throw new InvalidOperationException("El cajero cerró sin autorización la diferencia de ensayo."); }
                catch (PosException error) { check("Cajero remoto requiere aprobación para diferencia superior al límite", error.Code == "close_approval"); }
                foreach (var result in await InvokeChecks(operations, "RunShiftApprovalSmokeAsync", clerkShift.Id, clerkCount.Id, capturePage)) check("Remoto: " + result, true);
                var approvedShift = (await clerk.GetShiftsAsync()).Single(item => item.Shift.Id == clerkShift.Id).Shift;
                check("La aprobación desde el formulario remoto conserva cajero y supervisor", approvedShift.ClosedUtc is not null && approvedShift.UserId == clerk.Session!.UserId && approvedShift.ApprovedByUserId == client.Session!.UserId);
                await clerk.LogoutAsync();
            }
            await client.LogoutAsync();
            await InvokeTask(window, "EndSessionAsync"); capturePage("sesion-cerrada.png");
            check("Cerrar sesión reconstruye el formulario remoto sin reutilizar sus padres visuales", true);
            IsolateClient(window, address, Path.Combine(root, "pending-second-login.json"));
            foreach (var result in await window.RunSmokeAsync("admin.ensayo", password)) check("Segunda sesión remota: " + result, true);
            capturePage("segunda-sesion.png"); await InvokeTask(window, "EndSessionAsync");
            check("La segunda sesión remota se abre y se cierra sin reutilizar la anterior", true);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            File.WriteAllText(Path.Combine(output, "entorno-remoto.json"), JsonSerializer.Serialize(new
            {
                utc = DateTimeOffset.UtcNow, database = store.DatabasePath, serverDll, terminalId, credentialsSaved = false,
                transport = "HTTP loopback de desarrollo; impresora y cajón simulados; sin validación de LAN física ni certificado."
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally
        {
            window?.Close();
            if (!server.HasExited) { server.Kill(entireProcessTree: true); await server.WaitForExitAsync(); }
            File.WriteAllText(Path.Combine(output, "server.log"), log.ToString());
        }
    }

    private static void IsolateClient(RemoteWindow window, Uri address, string journal)
    {
        var field = typeof(RemoteWindow).GetField("_client", BindingFlags.Instance | BindingFlags.NonPublic)!;
        ((PosHttpClient)field.GetValue(window)!).Dispose(); field.SetValue(window, new PosHttpClient(address, true, operationJournalPath: journal));
    }
    private static Task<IReadOnlyList<string>> InvokeChecks(object target, string name, params object?[] args) =>
        (Task<IReadOnlyList<string>>)(target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(target, args) ?? throw new MissingMethodException(name));
    private static Task InvokeTask(object target, string name) =>
        (Task)(target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(target, null) ?? throw new MissingMethodException(name));
    private static async Task Ready(Uri address, Process server)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(1) };
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (server.HasExited) throw new InvalidOperationException("El servidor de ensayo terminó antes de responder; consulta server.log.");
            try { using var response = await http.GetAsync(new Uri(address, "health")); if (response.IsSuccessStatusCode) return; }
            catch (HttpRequestException) { } catch (TaskCanceledException) { }
            await Task.Delay(100);
        }
        throw new TimeoutException("El servidor de ensayo no respondió.");
    }
}
