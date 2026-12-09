using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;
using Xunit;

namespace PosRopa.Tests;

public sealed class ShiftApprovalTests
{
    [Fact]
    public void SupervisorClosesCashiersLargeDifferenceAndPreservesBothActorsAndExactReplay()
    {
        using var fixture = new Fixture(); var count = fixture.Count();
        Error("close_approval", () => fixture.Cashier.CloseShift(Guid.NewGuid(), count.Id, "Faltante requiere autorización"));
        var pending = Assert.Single(fixture.Admin.GetPendingShiftClosures());
        Assert.Equal(count.Id, pending.CountId); Assert.False(pending.RequiresRecount); Assert.Equal(-5000, pending.DifferenceMinor);
        var operation = Guid.NewGuid();
        var closed = fixture.Admin.ApproveAndCloseShift(operation, fixture.Shift.Id, count.Id, pending.LedgerVersion, "Faltante revisado con el cajero");
        Assert.Equal(fixture.Shift.UserId, closed.UserId); Assert.Equal(fixture.Admin.GetSession()!.UserId, closed.ApprovedByUserId);
        Assert.Equal(count.Id, closed.ApprovalCountId); Assert.Equal(0, closed.CountedMinor); Assert.Equal(5000, closed.ExpectedMinor);
        Assert.Equal("Faltante revisado con el cajero", closed.ApprovalReason); Assert.NotNull(closed.ClosedUtc);
        Assert.Equal(closed, fixture.Admin.ApproveAndCloseShift(operation, fixture.Shift.Id, count.Id, pending.LedgerVersion, "Faltante revisado con el cajero"));
        Assert.Empty(fixture.Admin.GetPendingShiftClosures());
        Error("shift_closed", () => fixture.Admin.ApproveAndCloseShift(Guid.NewGuid(), fixture.Shift.Id, count.Id, pending.LedgerVersion, "Otro intento"));
        Error("operation_conflict", () => fixture.Admin.ApproveAndCloseShift(operation, fixture.Shift.Id, count.Id, pending.LedgerVersion, "Motivo cambiado"));
        Error("shift_required", () => fixture.Sale());
        Assert.Empty(fixture.Cashier.ListSales());
        Assert.Single(fixture.Store.Read(data => data.ListState<ShiftRecord>("shift")));
        Assert.Single(fixture.Admin.ListAudit(), entry => entry.Action == "caja.autorizacion_cierre");
    }

    [Fact]
    public void CashierCannotReadOrSelfAuthorizeSupervisorQueue()
    {
        using var fixture = new Fixture(); var count = fixture.Count();
        Error("forbidden", () => fixture.Cashier.GetPendingShiftClosures());
        Error("forbidden", () => fixture.Cashier.ApproveAndCloseShift(Guid.NewGuid(), fixture.Shift.Id, count.Id, 0, "Sin autorización"));
        Assert.Null(fixture.Cashier.ListShifts().Single().Shift.ClosedUtc);
    }

    [Fact]
    public void ApprovalReplayRevalidatesCashClosePermissionInsideTheTransaction()
    {
        using var fixture = new Fixture();
        fixture.Admin.CreateUser(new("supervisor", "Supervisor de ensayo", UserRole.Supervisor, fixture.Password));
        var supervisor = fixture.Other("supervisor"); var count = fixture.Count();
        var pending = Assert.Single(supervisor.GetPendingShiftClosures()); var operation = Guid.NewGuid();
        const string reason = "Diferencia revisada con permiso vigente";
        var closed = supervisor.ApproveAndCloseShift(operation, fixture.Shift.Id, count.Id, pending.LedgerVersion, reason);

        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = fixture.Store.DatabasePath }.ToString()))
        {
            connection.Open(); using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM RolePermissions WHERE Role=$role AND Permission=$permission";
            command.Parameters.AddWithValue("$role", UserRole.Supervisor.ToString()); command.Parameters.AddWithValue("$permission", Permissions.CashClose);
            Assert.Equal(1, command.ExecuteNonQuery());
        }
        Assert.True(supervisor.HasPermission(Permissions.CashMove)); Assert.False(supervisor.HasPermission(Permissions.CashClose));
        Error("forbidden", () => supervisor.ApproveAndCloseShift(operation, fixture.Shift.Id, count.Id, pending.LedgerVersion, reason));
        Assert.Equal(closed, fixture.Store.Read(data => data.GetState<ShiftRecord>("shift", fixture.Shift.Id)));
        Assert.Single(fixture.Admin.ListAudit(), entry => entry.Action == "caja.autorizacion_cierre");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SupervisorCannotApproveAnotherRegisterOrBranch(bool otherBranch)
    {
        using var fixture = new Fixture(); var count = fixture.Count(); var profile = fixture.Admin.GetPublicProfile()!;
        var terminal = fixture.Admin.RegisterTerminal(Guid.NewGuid(), otherBranch ? Guid.Empty : profile.BranchId, otherBranch ? "Otra sucursal" : profile.BranchName,
            "Otra caja", "Otra terminal", []);
        var supervisor = fixture.Other("admin", terminal.Id);
        Assert.Empty(supervisor.GetPendingShiftClosures());
        Error("forbidden", () => supervisor.ApproveAndCloseShift(Guid.NewGuid(), fixture.Shift.Id, count.Id, 0, "Fuera de ámbito"));
        Assert.Null(fixture.Cashier.ListShifts().Single().Shift.ClosedUtc);
    }

    [Fact]
    public void SaleAfterCountRequiresRecountAndThePresentedLedgerVersionMustStillMatch()
    {
        using var fixture = new Fixture(); var first = fixture.Count(); var original = Assert.Single(fixture.Admin.GetPendingShiftClosures());
        fixture.Sale(); var stale = Assert.Single(fixture.Admin.GetPendingShiftClosures());
        Assert.True(stale.RequiresRecount); Assert.Equal(15000, stale.ExpectedMinor); Assert.True(stale.LedgerVersion > original.LedgerVersion);
        Error("count_stale", () => fixture.Admin.ApproveAndCloseShift(Guid.NewGuid(), fixture.Shift.Id, first.Id, original.LedgerVersion, "Conteo anterior"));
        var second = fixture.Count(); var current = Assert.Single(fixture.Admin.GetPendingShiftClosures());
        Assert.False(current.RequiresRecount); Assert.Equal(second.Id, current.CountId);
        Error("count_superseded", () => fixture.Admin.ApproveAndCloseShift(Guid.NewGuid(), fixture.Shift.Id, first.Id, current.LedgerVersion, "Conteo sustituido"));
        Error("count_stale", () => fixture.Admin.ApproveAndCloseShift(Guid.NewGuid(), fixture.Shift.Id, second.Id, original.LedgerVersion, "Versión anterior"));
        var closed = fixture.Admin.ApproveAndCloseShift(Guid.NewGuid(), fixture.Shift.Id, second.Id, current.LedgerVersion, "Reconteo revisado");
        Assert.Equal(15000, closed.ExpectedMinor); Assert.Equal(second.Id, closed.ApprovalCountId);
    }

    [Fact]
    public void RecountHasMonotonicRevisionEvenWhenBothCountsShareTheSameUtc()
    {
        using var fixture = new Fixture(); var first = fixture.Count(); var second = fixture.Count(100);
        Assert.Equal(first.OccurredUtc, second.OccurredUtc); Assert.True(second.Revision > first.Revision);
        var pending = Assert.Single(fixture.Admin.GetPendingShiftClosures()); Assert.Equal(second.Id, pending.CountId);
        Error("count_superseded", () => fixture.Admin.ApproveAndCloseShift(Guid.NewGuid(), fixture.Shift.Id, first.Id, pending.LedgerVersion, "Primero"));
        var closed = fixture.Admin.ApproveAndCloseShift(Guid.NewGuid(), fixture.Shift.Id, second.Id, pending.LedgerVersion, "Último conteo");
        Assert.Equal(100, closed.CountedMinor);
    }

    [Fact]
    public void LegacyCountWithoutRecordedLedgerVersionRequiresNewEvidence()
    {
        using var fixture = new Fixture();
        var legacy = new CashCount(Guid.NewGuid(), fixture.Shift.Id, fixture.Shift.UserId, fixture.Clock.GetUtcNow(), 0, "Conteo legado", "Sin versión");
        fixture.Store.Write(data => { data.SaveState("count", legacy.Id, legacy, true); return true; });
        var pending = Assert.Single(fixture.Admin.GetPendingShiftClosures()); Assert.True(pending.RequiresRecount);
        Error("count_stale", () => fixture.Admin.ApproveAndCloseShift(Guid.NewGuid(), fixture.Shift.Id, legacy.Id, pending.LedgerVersion, "No adivinar revisión"));
        var fresh = fixture.Count(); Assert.False(Assert.Single(fixture.Admin.GetPendingShiftClosures()).RequiresRecount);
        Assert.NotNull(fixture.Admin.ApproveAndCloseShift(Guid.NewGuid(), fixture.Shift.Id, fresh.Id, 0, "Nuevo conteo").ClosedUtc);
    }

    [Fact]
    public async Task SaleRacingWithApprovalEitherInvalidatesTheCountOrIsRejectedByTheClosedShift()
    {
        using var fixture = new Fixture(); var count = fixture.Count(); var version = Assert.Single(fixture.Admin.GetPendingShiftClosures()).LedgerVersion;
        Exception? approvalFailure = null, saleFailure = null;
        var approval = Task.Run(() => { try { fixture.Admin.ApproveAndCloseShift(Guid.NewGuid(), fixture.Shift.Id, count.Id, version, "Cierre concurrente"); } catch (Exception error) { approvalFailure = error; } });
        var sale = Task.Run(() => { try { fixture.Sale(); } catch (Exception error) { saleFailure = error; } });
        await Task.WhenAll(approval, sale);
        if (approvalFailure is null) { Assert.Equal("shift_required", Assert.IsType<PosException>(saleFailure).Code); Assert.Empty(fixture.Cashier.ListSales()); }
        else { Assert.Equal("count_stale", Assert.IsType<PosException>(approvalFailure).Code); Assert.Null(saleFailure); Assert.Single(fixture.Cashier.ListSales()); }
    }

    [Fact]
    public void ApprovedClosureFreezesAuthorizerAndCashierBeforeFirstPrint()
    {
        using var fixture = new Fixture(); var count = fixture.Count();
        var pending = Assert.Single(fixture.Admin.GetPendingShiftClosures());
        var closed = fixture.Admin.ApproveAndCloseShift(Guid.NewGuid(), fixture.Shift.Id, count.Id, pending.LedgerVersion, "Diferencia autorizada y revisada");
        fixture.Admin.UpdateSettings(new("Nombre actual", "Sucursal actual", "Caja actual", "Terminal actual", "CO", "COP", 2, "UTC", true, 120));
        var printed = fixture.Admin.PrintShiftClosure(Guid.NewGuid(), closed.Id);
        Assert.Contains("Tienda ficticia", printed.Content); Assert.DoesNotContain("Nombre actual", printed.Content);
        Assert.Contains("Operador Cajero original", printed.Content); Assert.Contains("Autorizado por Supervisor", printed.Content);
        Assert.Contains("Usuario autorizador " + fixture.Admin.GetSession()!.UserId, printed.Content);
        Assert.Contains("Conteo aprobado " + count.Id, printed.Content); Assert.Contains("Diferencia autorizada y revisada", printed.Content);
    }

    private static void Error(string code, Action action) => Assert.Equal(code, Assert.Throws<PosException>(action).Code);
    private sealed class Fixture : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "PosRopaShiftApproval", Guid.NewGuid().ToString("N"));
        private readonly Guid _variant, _location;
        private TestHasher Hasher { get; } = new();
        public string Password { get; } = "Prueba-" + Guid.NewGuid().ToString("N");
        public FixedClock Clock { get; } = new();
        public CapturePrinter Printer { get; } = new();
        public SqlitePosStore Store { get; }
        public PosService Admin { get; }
        public PosService Cashier { get; }
        public ShiftRecord Shift { get; }
        public Fixture()
        {
            Store = new(Path.Combine(_directory, "data", "posropa.db")); Admin = new(Store, Hasher, Clock, receiptPrinter: Printer); Admin.Initialize();
            Admin.Setup(new("Tienda ficticia", "Principal", "Caja A", "Terminal A", "CO", "COP", 2, "America/Bogota", true, 120, "admin", "Supervisor", Password)); Admin.Login("admin", Password);
            Admin.CreateUser(new("cajero", "Cajero original", UserRole.Cashier, Password));
            _variant = Admin.CreateMatrix(new(new("TEST", "Prenda", "Ropa"), ["M"], ["Azul"], 100m, 20m))[0].VariantId;
            _location = Admin.GetInventoryLocations()[0].Id;
            Admin.AdjustStock(new(Guid.NewGuid(), _variant, _location, InventoryCondition.Salable, 10, 0, "Apertura ficticia", 20m));
            Cashier = Other("cajero"); Shift = Cashier.OpenShift(Guid.NewGuid(), 5000);
        }
        public PosService Other(string username, Guid? terminal = null)
        { var service = new PosService(new SqlitePosStore(Store.DatabasePath, terminal), Hasher, Clock, receiptPrinter: Printer); service.Login(username, Password); return service; }
        public CashCount Count(long minor = 0) => Cashier.SubmitCashCount(Guid.NewGuid(), minor, "Conteo físico ficticio", "Diferencia revisable");
        public void Sale() => Cashier.ConfirmSale(new(Guid.NewGuid(), _location, [new(_variant, 1)], [new(TenderKind.Cash, 10000, 10000)]));
        public void Dispose()
        {
            SqliteConnection.ClearAllPools(); var actual = Path.GetFullPath(_directory);
            if (!actual.StartsWith(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "PosRopaShiftApproval")) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Carpeta de ensayo fuera de su raíz");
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
        public PrinterResult Print(string content, PrinterProfile profile)
        { _ = EscPosEncoder.Receipt(content, profile); return new(PrinterDeliveryState.Simulated, Guid.NewGuid().ToString("N"), "Ensayo sin hardware"); }
    }
}
