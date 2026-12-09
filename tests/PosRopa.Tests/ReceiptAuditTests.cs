using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;
using Xunit;

namespace PosRopa.Tests;

/// <summary>Reimpresiones contra SQLite real: identidad de la venta, operador de impresión y compatibilidad histórica.</summary>
public sealed class ReceiptAuditTests
{
    [Fact]
    public void MetadataIsFrozenAtSaleEvenWhenMasterNamesChangeBeforeFirstPrint()
    {
        using var fixture = new ReceiptFixture();
        var sale = fixture.Sell();
        Assert.Equal("Comercio original", sale.StoreName); Assert.Equal("Sucursal original", sale.BranchName);
        Assert.Equal("Caja original", sale.RegisterName); Assert.Equal("Cajero original", sale.CashierName);
        Assert.Equal("America/Bogota", sale.ReceiptTimeZoneId);
        fixture.RenameMasters("actual");
        var printerUser = fixture.Service.CreateUser(new("copias", "Responsable de copias", UserRole.Supervisor, fixture.Password));
        var second = new PosService(fixture.Store, fixture.Hasher, fixture.Clock, receiptPrinter: fixture.Printer);
        second.Login("copias", fixture.Password);
        var movementCount = fixture.Service.GetInventoryLedger().Count;
        var cashCount = fixture.Store.Read(data => data.ListState<CashEntry>("cash").Count);
        second.PrintTicket(Guid.NewGuid(), sale.Id, false, "Original desde otra sesión autorizada");
        var first = fixture.Printer.Contents.Single();
        Assert.Contains("Comercio original", first); Assert.Contains("Sucursal Sucursal original", first);
        Assert.Contains("Caja Caja original", first); Assert.Contains("Cajero Cajero original", first);
        Assert.Contains("Impreso por Responsable de copias", first); Assert.Contains($"Usuario impresion {printerUser.Id}", first);
        Assert.Contains("Fecha tienda 2026-12-07 10:00:00 -05:00 (America/Bogota)", first);
        Assert.Contains("Venta UTC 2026-12-07T15:00:00", first);
        Assert.DoesNotContain("Comercio actual", first); Assert.DoesNotContain("Sucursal actual", first); Assert.DoesNotContain("Caja actual", first);
        Assert.Equal(sale.Number, fixture.Printer.Profiles.Single().TicketCode128);
        fixture.RenameMasters("posterior");
        second.PrintTicket(Guid.NewGuid(), sale.Id, true, "Reposición revisada por operador");
        var copy = fixture.Printer.Contents[1];
        Assert.StartsWith("*** COPIA ***", copy); Assert.Contains("Reposición revisada por operador", copy);
        Assert.Equal(Body(first), Body(copy)); Assert.DoesNotContain("Comercio posterior", copy);
        Assert.Equal(sale.Number, fixture.Printer.Profiles[1].TicketCode128);
        Assert.Single(fixture.Service.ListSales()); Assert.Equal(movementCount, fixture.Service.GetInventoryLedger().Count);
        Assert.Equal(cashCount, fixture.Store.Read(data => data.ListState<CashEntry>("cash").Count));
    }

    [Fact]
    public void LegacySaleUsesExplicitMissingMetadataAndNeverSubstitutesCurrentIdentity()
    {
        using var fixture = new ReceiptFixture(schemaVersion: 7);
        var sale = fixture.Sell();
        // La versión 7 permitía actualizar documentos. Este JSON reproduce el contrato anterior,
        // sin inventar metadatos ni modificar una venta protegida por la migración 8.
        using (var connection = new SqliteConnection("Data Source=" + fixture.Store.DatabasePath))
        {
            connection.Open(); using var command = connection.CreateCommand();
            command.CommandText = "SELECT Payload FROM CommerceState WHERE Kind='sale' AND Id=$id"; command.Parameters.AddWithValue("$id", sale.Id.ToString());
            var json = JsonNode.Parse((string)command.ExecuteScalar()!)!.AsObject();
            foreach (var field in new[] { "StoreName", "BranchName", "RegisterName", "CashierName", "ReceiptTimeZoneId" }) json.Remove(field);
            command.CommandText = "UPDATE CommerceState SET Payload=$payload WHERE Kind='sale' AND Id=$id"; command.Parameters.AddWithValue("$payload", json.ToJsonString()); command.ExecuteNonQuery();
        }
        fixture.Store.ApplyMigrations();
        fixture.RenameMasters("actual"); fixture.Service.PrintTicket(Guid.NewGuid(), sale.Id, false, "Original legado");
        var first = fixture.Printer.Contents.Single();
        Assert.Contains("DOCUMENTO LEGADO", first); Assert.Contains("Comercio historico no registrado", first);
        Assert.Contains("Caja " + sale.RegisterId, first); Assert.Contains("Cajero " + sale.UserId, first);
        Assert.DoesNotContain("Comercio actual", first); Assert.DoesNotContain("Cajero original", Body(first));
        fixture.RenameMasters("posterior"); fixture.Service.PrintTicket(Guid.NewGuid(), sale.Id, true, "Copia de documento legado");
        Assert.Equal(Body(first), Body(fixture.Printer.Contents[1]));
        Assert.Contains("Copia de documento legado", fixture.Printer.Contents[1]);
    }

    [Theory]
    [InlineData(0, "100")]
    [InlineData(2, "100.00")]
    [InlineData(4, "100.0000")]
    public void ReceiptPreservesCurrencyScaleAndSeparatesAppliedReceivedAndChange(int scale, string total)
    {
        using var fixture = new ReceiptFixture(scale: scale); var sale = fixture.Sell();
        fixture.Service.PrintTicket(Guid.NewGuid(), sale.Id, false, "Original"); var content = fixture.Printer.Contents.Single();
        Assert.Contains("TOTAL COP " + total, content); Assert.Contains("Aplicado " + total, content);
        Assert.Contains("Recibido " + total, content); Assert.Contains("Cambio ", content);
    }

    [Fact]
    public void CopyNeedsReasonBeforeAnyOutputIsAttempted()
    {
        using var fixture = new ReceiptFixture(); var sale = fixture.Sell();
        Assert.Equal("validation", Assert.Throws<PosException>(() => fixture.Service.PrintTicket(Guid.NewGuid(), sale.Id, true, "")).Code);
        Assert.Empty(fixture.Printer.Contents); Assert.Single(fixture.Service.ListSales());
    }

    [Fact]
    public void FailedCopyRetainsExactRequestReasonForReplayIncludingOuterSpaces()
    {
        using var fixture = new ReceiptFixture(); var sale = fixture.Sell(); var operation = Guid.NewGuid();
        fixture.Printer.FailBeforeSendOnce = true;
        var first = fixture.Service.PrintTicket(operation, sale.Id, true, "  Copia revisada  ");
        Assert.Equal("Failed", first.State); Assert.Equal("Copia revisada", first.Reason); Assert.Equal("  Copia revisada  ", first.RequestReason);
        var replay = fixture.Service.PrintTicket(operation, sale.Id, true, first.RequestReason!);
        Assert.Equal("Simulated", replay.State); Assert.Single(fixture.Printer.Contents);
        Assert.Equal(replay, fixture.Service.PrintTicket(operation, sale.Id, true, replay.RequestReason!));
        Assert.Single(fixture.Printer.Contents);
    }

    [Fact]
    public void FailedOriginalClosureRetainsEmptyRequestReasonInsteadOfCanonicalDisplayReason()
    {
        using var fixture = new ReceiptFixture(); fixture.Sell();
        var count = fixture.Service.SubmitCashCount(Guid.NewGuid(), 10000, "Conteo de ensayo", "Cierre");
        var shift = fixture.Service.CloseShift(Guid.NewGuid(), count.Id, "Cierre"); var operation = Guid.NewGuid();
        fixture.Printer.FailBeforeSendOnce = true;
        var first = fixture.Service.PrintShiftClosure(operation, shift.Id);
        Assert.Equal("Failed", first.State); Assert.Equal("", first.RequestReason); Assert.NotEmpty(first.Reason);
        var replay = fixture.Service.PrintShiftClosure(operation, shift.Id, first.Copy, first.RequestReason!);
        Assert.Equal("Simulated", replay.State); Assert.Single(fixture.Printer.Contents);
    }

    [Fact]
    public void ClosingFreezesReceiptBeforeFirstPrintEvenIfTheCommerceAndRegisterAreRenamed()
    {
        using var fixture = new ReceiptFixture(); fixture.Sell();
        var count = fixture.Service.SubmitCashCount(Guid.NewGuid(), 10000, "Conteo", "Cierre");
        var closed = fixture.Service.CloseShift(Guid.NewGuid(), count.Id, "Cierre");
        fixture.RenameMasters("actual");
        var printed = fixture.Service.PrintShiftClosure(Guid.NewGuid(), closed.Id);
        Assert.Contains("Comercio original", printed.Content); Assert.Contains("Sucursal original", printed.Content);
        Assert.Contains("Caja Caja original", printed.Content); Assert.DoesNotContain("Comercio actual", printed.Content);
        Assert.DoesNotContain("CIERRE LEGADO", printed.Content);
    }

    private static string Body(string content) => content.Replace("*** COPIA ***" + Environment.NewLine, "", StringComparison.Ordinal).Split("Impresion UTC", StringSplitOptions.None)[0];

    private sealed class ReceiptFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "PosRopaReceiptAudit", Guid.NewGuid().ToString("N"));
        private readonly int _scale;
        private readonly Guid _variant, _location;
        public string Password { get; } = "Ensayo-" + Guid.NewGuid().ToString("N");
        public SqlitePosStore Store { get; }
        public PosService Service { get; }
        public TestHasher Hasher { get; } = new();
        public FixedClock Clock { get; } = new();
        public CapturePrinter Printer { get; } = new();
        public ReceiptFixture(int schemaVersion = 8, int scale = 2)
        {
            _scale = scale; Store = new(Path.Combine(_directory, "data", "posropa.db")); Store.ApplyMigrations(schemaVersion);
            Service = new(Store, Hasher, Clock, receiptPrinter: Printer);
            Service.Setup(new("Comercio original", "Sucursal original", "Caja original", "Terminal original", "CO", "COP", scale, "America/Bogota", true, 120, "admin", "Cajero original", Password));
            Service.Login("admin", Password);
            _variant = Service.CreateMatrix(new(new("PRENDA", "Camiseta histórica", "Ropa"), ["M"], ["Negro"], 100m, 20m))[0].VariantId;
            _location = Service.GetInventoryLocations()[0].Id;
            Service.AdjustStock(new(Guid.NewGuid(), _variant, _location, InventoryCondition.Salable, 5, 0, "Apertura ficticia", 20m));
            Service.OpenShift(Guid.NewGuid(), 0);
        }
        public SaleRecord Sell()
        {
            var amount = checked((long)(100m * CatalogRules.Factor(_scale)));
            return Service.ConfirmSale(new(Guid.NewGuid(), _location, [new(_variant, 1)], [new(TenderKind.Cash, amount, amount)]));
        }
        public void RenameMasters(string suffix) => Service.UpdateSettings(new("Comercio " + suffix, "Sucursal " + suffix, "Caja " + suffix, "Terminal " + suffix, "CO", "COP", _scale, "UTC", true, 120));
        public void Dispose()
        {
            SqliteConnection.ClearAllPools(); var actual = Path.GetFullPath(_directory);
            if (!actual.StartsWith(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "PosRopaReceiptAudit")) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Carpeta de ensayo fuera de su raíz");
            if (Directory.Exists(actual)) Directory.Delete(actual, recursive: true);
        }
    }
    private sealed class TestHasher : IPasswordHasher
    {
        public string Hash(string password) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(password)));
        public bool Verify(string password, string encodedHash) => Hash(password) == encodedHash;
        public void SimulateVerification(string password) { }
    }
    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);
        public override long GetTimestamp() => 0;
    }
    private sealed class CapturePrinter : IReceiptPrinter
    {
        public bool FailBeforeSendOnce { get; set; }
        public List<string> Contents { get; } = [];
        public List<PrinterProfile> Profiles { get; } = [];
        public PrinterResult Print(string content, PrinterProfile profile)
        {
            if (FailBeforeSendOnce) { FailBeforeSendOnce = false; throw new IOException("Fallo conocido anterior al envío, solo en fixture"); }
            _ = EscPosEncoder.Receipt(content, profile); Contents.Add(content); Profiles.Add(profile);
            return new(PrinterDeliveryState.Simulated, Guid.NewGuid().ToString("N"), "Simulación de auditoría");
        }
    }
}
