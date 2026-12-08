using System.Net;
using System.Net.Http.Json;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;
using Xunit;

namespace PosRopa.Tests;

public sealed class RemoteJournalTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "PosRopaJournalTests", Guid.NewGuid().ToString("N"));
    private readonly Guid _user = Guid.NewGuid(), _terminal = Guid.NewGuid();
    private string JournalPath => Path.Combine(_directory, "pending.json");
    private PendingRemoteOperation Pending(Guid operation) => new("https://servidor.example/", _user, _terminal, operation, "api/sales", "HASH", DateTimeOffset.UtcNow);

    [Fact]
    public async Task ConcurrentJournalObjectsPreserveEveryPendingOperation()
    {
        var operations = Enumerable.Range(0, 30).Select(_ => Guid.NewGuid()).ToArray();
        await Task.WhenAll(operations.Select(operation => Task.Run(() => new RemoteOperationJournal(JournalPath).BeforeSend(Pending(operation)))));
        var rows = new RemoteOperationJournal(JournalPath).Read();
        Assert.Equal(operations.Order(), rows.Select(row => row.OperationId).Order());
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public void ChangingTheContentOfAPendingOperationIsRejected()
    {
        var journal = new RemoteOperationJournal(JournalPath); var operation = Pending(Guid.NewGuid());
        journal.BeforeSend(operation); journal.BeforeSend(operation);
        var error = Assert.Throws<PosException>(() => journal.BeforeSend(operation with { Fingerprint = "OTRO" }));
        Assert.Equal("operation_conflict", error.Code); Assert.Single(journal.Read());
    }

    [Fact]
    public async Task RestartingClientRecoversOnlyItsOwnConfirmedOperations()
    {
        var operation = Guid.NewGuid();
        using (var first = Client(new Handler((request, _) => request.RequestUri!.AbsolutePath == "/api/login" ? Task.FromResult(Login()) : throw new HttpRequestException())))
        {
            await first.LoginAsync(new("operador", "contraseña elegida", _terminal));
            await Assert.ThrowsAsync<OperationUncertainException>(() => first.OpenShiftAsync(new(operation, 5000)));
            Assert.Single(first.PendingOperations);
        }
        var foreign = Pending(Guid.NewGuid()) with { UserId = Guid.NewGuid() };
        var otherServer = Pending(Guid.NewGuid()) with { Server = "https://otro.example/" };
        var otherTerminal = Pending(Guid.NewGuid()) with { TerminalId = Guid.NewGuid() };
        var journal = new RemoteOperationJournal(JournalPath);
        journal.BeforeSend(foreign); journal.BeforeSend(otherServer); journal.BeforeSend(otherTerminal);
        using var second = Client(new Handler((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath == "/api/login" ? Login() :
            new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new OperationStatus(operation, "caja.abierta", "{}", DateTimeOffset.UtcNow)) })));
        await second.LoginAsync(new("operador", "contraseña elegida", _terminal));
        Assert.Single(second.PendingOperations);
        Assert.NotNull(await second.ResolvePendingOperationAsync(operation)); Assert.Empty(second.PendingOperations);
        Assert.Equal(new[] { foreign.OperationId, otherServer.OperationId, otherTerminal.OperationId }.Order(), journal.Read().Select(item => item.OperationId).Order());
        var saved = File.ReadAllText(JournalPath); Assert.DoesNotContain("contraseña", saved); Assert.DoesNotContain("5000", saved);
    }

    [Fact]
    public async Task UnknownServerResultRemainsPendingAfterConsultation()
    {
        var operation = Pending(Guid.NewGuid()); new RemoteOperationJournal(JournalPath).BeforeSend(operation);
        using var client = Client(new Handler((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath == "/api/login" ? Login() :
            new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create<OperationStatus?>(null) })));
        await client.LoginAsync(new("operador", "contraseña elegida", _terminal));
        Assert.Null(await client.ResolvePendingOperationAsync(operation.OperationId)); Assert.Single(client.PendingOperations);
    }
    [Fact]
    public async Task UnauthorizedRetryCannotEraseTheEarlierUncertainWrite()
    {
        var operation = Guid.NewGuid();
        using (var first = Client(new Handler((request, _) => request.RequestUri!.AbsolutePath == "/api/login" ? Task.FromResult(Login()) : throw new HttpRequestException())))
        {
            await first.LoginAsync(new("operador", "contraseña elegida", _terminal));
            await Assert.ThrowsAsync<OperationUncertainException>(() => first.OpenShiftAsync(new(operation, 5000)));
        }
        using var retry = Client(new Handler((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath == "/api/login" ? Login() :
            new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = JsonContent.Create(new ServerError("session_expired", "Sesión vencida")) })));
        await retry.LoginAsync(new("operador", "contraseña elegida", _terminal));
        await Assert.ThrowsAsync<PosException>(() => retry.OpenShiftAsync(new(operation, 5000)));
        Assert.Equal(operation, Assert.Single(new RemoteOperationJournal(JournalPath).Read()).OperationId);
    }
    private PosHttpClient Client(HttpMessageHandler handler) => new(new Uri("https://servidor.example/"), handler: handler, operationJournalPath: JournalPath);
    private HttpResponseMessage Login() => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new ServerLoginResponse("token-de-ensayo-en-memoria", DateTimeOffset.UtcNow.AddHours(8), new(_user, "operador", "Operador", UserRole.Cashier, false),
            new(Guid.NewGuid(), "Tienda", Guid.NewGuid(), "Principal", Guid.NewGuid(), "Caja", _terminal, "Terminal", "CO", "COP", 2, "America/Bogota", true, 5)))
    };
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken); }
    public void Dispose()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "PosRopaJournalTests"));
        if (_directory.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
