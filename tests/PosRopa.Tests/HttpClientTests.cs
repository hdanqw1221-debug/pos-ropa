using System.Net;
using System.Net.Http.Json;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;
using Xunit;

namespace PosRopa.Tests;

public sealed class HttpClientTests
{
    [Theory]
    [InlineData("http://tienda.example/")]
    [InlineData("https://usuario:clave@tienda.example/")]
    [InlineData("file:///C:/datos")]
    [InlineData("https://tienda.example/?clave=valor")]
    public void RejectsUnsafeServerAddresses(string address) =>
        Assert.Throws<ArgumentException>(() => new PosHttpClient(new Uri(address), allowLoopbackHttp: true));

    [Fact]
    public async Task LostWriteResponsePreservesOperationIdentifier()
    {
        using var client = Client(new Handler((request, _) => request.RequestUri!.AbsolutePath == "/api/login"
            ? Task.FromResult(Login()) : throw new HttpRequestException("Respuesta perdida")));
        await client.LoginAsync(new("operador", "contraseña elegida", Guid.NewGuid()));
        var operation = Guid.NewGuid();
        var exception = await Assert.ThrowsAsync<OperationUncertainException>(() => client.OpenShiftAsync(new(operation, 5000)));
        Assert.Equal(operation, exception.OperationId);
        Assert.NotNull(client.Session);
    }

    [Fact]
    public async Task DeadlineAlsoBoundsReadingTheResponseBody()
    {
        using var client = new PosHttpClient(new Uri("https://tienda.example/"), timeout: TimeSpan.FromMilliseconds(80), handler:
            new Handler((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath == "/api/login" ? Login() :
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new WaitingStream()) })));
        await client.LoginAsync(new("operador", "contraseña elegida", Guid.NewGuid()));
        var operation = Guid.NewGuid();
        var exception = await Assert.ThrowsAsync<OperationUncertainException>(() => client.OpenShiftAsync(new(operation, 5000)));
        Assert.Equal(operation, exception.OperationId);
    }

    [Fact]
    public async Task UnauthorizedResponseErasesTheBearerSession()
    {
        using var client = Client(new Handler((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath == "/api/login" ? Login() :
            new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = JsonContent.Create(new ServerError("session_expired", "Vuelve a iniciar sesión.")) })));
        await client.LoginAsync(new("operador", "contraseña elegida", Guid.NewGuid()));
        var error = await Assert.ThrowsAsync<PosException>(() => client.GetSalesAsync());
        Assert.Equal("session_expired", error.Code); Assert.Null(client.Session); Assert.Null(client.Profile);
    }

    [Fact]
    public async Task LostReadOnlyReportAuthorizationDoesNotCreateAnUncertainFinancialOperation()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PosRopaHttpAudit", Guid.NewGuid().ToString("N"));
        var journal = Path.Combine(directory, "pending.json");
        try
        {
            using var client = new PosHttpClient(new Uri("https://tienda.example/"), operationJournalPath: journal,
                handler: new Handler((request, _) => request.RequestUri!.AbsolutePath == "/api/login"
                    ? Task.FromResult(Login()) : throw new HttpRequestException("Respuesta de autorización perdida")));
            await client.LoginAsync(new("operador", "contraseña elegida", Guid.NewGuid()));
            var error = await Assert.ThrowsAsync<PosException>(() => client.AuthorizeReportExportAsync(true));
            Assert.Equal("server_unavailable", error.Code); Assert.Empty(client.PendingOperations); Assert.False(File.Exists(journal));
        }
        finally
        {
            var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "PosRopaHttpAudit")) + Path.DirectorySeparatorChar;
            if (Path.GetFullPath(directory).StartsWith(root, StringComparison.OrdinalIgnoreCase) && Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task BusinessConflictIsKnownAndDoesNotBecomeAnUncertainCharge()
    {
        using var client = Client(new Handler((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath == "/api/login" ? Login() :
            new HttpResponseMessage(HttpStatusCode.Conflict) { Content = JsonContent.Create(new ServerError("stock_insufficient", "No quedan prendas.")) })));
        await client.LoginAsync(new("operador", "contraseña elegida", Guid.NewGuid()));
        var error = await Assert.ThrowsAsync<PosException>(() => client.OpenShiftAsync(new(Guid.NewGuid(), 5000)));
        Assert.Equal("stock_insufficient", error.Code); Assert.NotNull(client.Session);
    }

    private static PosHttpClient Client(HttpMessageHandler handler) => new(new Uri("https://tienda.example/"), handler: handler);
    private static HttpResponseMessage Login() => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new ServerLoginResponse("token-de-ensayo-solo-en-memoria", DateTimeOffset.UtcNow.AddHours(8),
            new(Guid.NewGuid(), "operador", "Operador", UserRole.Cashier, false),
            new(Guid.NewGuid(), "Tienda", Guid.NewGuid(), "Principal", Guid.NewGuid(), "Caja", Guid.NewGuid(), "Terminal", "CO", "COP", 2, "America/Bogota", true, 5)))
    };
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
    private sealed class WaitingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        { await Task.Delay(Timeout.Infinite, cancellationToken); return 0; }
    }
}
