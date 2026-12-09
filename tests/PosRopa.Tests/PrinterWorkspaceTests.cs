using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;
using Xunit;

namespace PosRopa.Tests;

public sealed class PrinterWorkspaceTests
{
    [Fact]
    public void DiagnosticAndLegacyAliasShareOneDurableAttemptWithoutSaleOrDrawer()
    {
        using var fixture = new Fixture(); var id = Guid.NewGuid();
        var first = fixture.Admin.PrintPrinterDiagnostic(id);
        Assert.Equal(ExternalState.Approved, first.State); Assert.Equal(1, first.Attempts);
        Assert.Equal(first, fixture.Admin.PrintPrinterDiagnostic(id)); Assert.Equal(first, fixture.Admin.PrintPrinterTest(id));
        Assert.Equal(1, fixture.Printer.PrintCount); Assert.Equal(0, fixture.Printer.DrawerCount);
        Assert.Empty(fixture.Admin.ListSales()); Assert.Empty(fixture.Admin.ListShifts());
        Assert.Single(fixture.Store.Read(data => data.ListState<ExternalOperation>("external")));
    }

    [Fact]
    public void UncertainDiagnosticIsReturnedOnReplayAndNeverAutomaticallySentTwice()
    {
        using var fixture = new Fixture(); fixture.Printer.FailNext = true; var id = Guid.NewGuid();
        var first = fixture.Admin.PrintPrinterDiagnostic(id);
        Assert.Equal(ExternalState.Reconcile, first.State);
        Assert.Equal(first, fixture.Admin.PrintPrinterDiagnostic(id)); Assert.Equal(1, fixture.Printer.PrintCount);
        Assert.Equal(0, fixture.Printer.DrawerCount);
    }

    [Fact]
    public void CashierCanReadWorkspaceButCannotConfigureDiagnoseOrOpenDrawer()
    {
        using var fixture = new Fixture(); fixture.Admin.CreateUser(new("cajero", "Cajero ficticio", UserRole.Cashier, fixture.Password));
        var cashier = fixture.Other("cajero"); var snapshot = cashier.GetPrinterWorkspace();
        Assert.True(snapshot.CanPrint); Assert.True(snapshot.CanClose); Assert.False(snapshot.CanConfigure); Assert.False(snapshot.CanOpenDrawer);
        Error("forbidden", () => cashier.SavePrinterProfile(new(Name: "No autorizada")));
        Error("forbidden", () => cashier.PrintPrinterDiagnostic(Guid.NewGuid()));
        Error("forbidden", () => cashier.OpenDrawer(Guid.NewGuid(), "No autorizado"));
        Assert.Equal(0, fixture.Printer.PrintCount); Assert.Equal(0, fixture.Printer.DrawerCount);
    }

    [Fact]
    public void DrawerPermissionWorksIndependentlyOfSalePermissionAndReplayDoesNotPulseAgain()
    {
        using var fixture = new Fixture(); fixture.Admin.CreateUser(new("cajon", "Control de cajón", UserRole.Inventory, fixture.Password));
        fixture.SetInventoryRolePermissions(Permissions.DrawerOpen);
        var user = fixture.Other("cajon"); var workspace = user.GetPrinterWorkspace();
        Assert.True(workspace.CanOpenDrawer); Assert.False(workspace.CanPrint); Assert.False(workspace.CanConfigure);
        var id = Guid.NewGuid(); var first = user.OpenDrawer(id, "Apertura autorizada independiente del cobro");
        Assert.Equal(ExternalState.Approved, first.State); Assert.Equal(first, user.OpenDrawer(id, "Apertura autorizada independiente del cobro"));
        Assert.Equal(1, fixture.Printer.DrawerCount); Assert.Equal(0, fixture.Printer.PrintCount);
        Assert.Empty(user.GetPrinterWorkspace().Sales);
        Error("forbidden", () => user.PrintTicket(Guid.NewGuid(), Guid.NewGuid(), false, "No autorizado"));
    }

    [Fact]
    public void PrinterProfileIsIndependentForEveryRegisteredTerminal()
    {
        using var fixture = new Fixture(); fixture.Admin.SavePrinterProfile(new(Name: "Impresora A", PaperWidthMm: 58));
        var profile = fixture.Admin.GetPublicProfile()!;
        var terminal = fixture.Admin.RegisterTerminal(Guid.NewGuid(), profile.BranchId, profile.BranchName, "Caja B", "Terminal B", []);
        var second = fixture.Other("admin", terminal.Id); second.SavePrinterProfile(new(Name: "Impresora B", PaperWidthMm: 80));
        Assert.Equal("Impresora A", fixture.Admin.GetPrinterWorkspace().Profile.Name); Assert.Equal(58, fixture.Admin.GetPrinterWorkspace().Profile.PaperWidthMm);
        Assert.Equal("Impresora B", second.GetPrinterWorkspace().Profile.Name); Assert.Equal(80, second.GetPrinterWorkspace().Profile.PaperWidthMm);
    }

    [Fact]
    public void AnotherOperatorsJobsRequireCashMoveAndOtherBranchesAreAlwaysExcluded()
    {
        using var fixture = new Fixture(); var sale = fixture.Sale(fixture.Admin);
        fixture.Admin.PrintTicket(Guid.NewGuid(), sale.Id, false, "Original de administrador");
        fixture.Admin.CreateUser(new("cajero", "Cajero", UserRole.Cashier, fixture.Password));
        fixture.Admin.CreateUser(new("supervisor", "Supervisor", UserRole.Supervisor, fixture.Password));
        var cashier = fixture.Other("cajero"); var supervisor = fixture.Other("supervisor");
        Assert.Contains(cashier.GetPrinterWorkspace().Sales, item => item.Id == sale.Id); Assert.Empty(cashier.GetPrinterWorkspace().Tickets);
        Assert.Single(supervisor.GetPrinterWorkspace().Tickets, job => job.Attempts > 0);
        cashier.PrintTicket(Guid.NewGuid(), sale.Id, true, "Copia solicitada por cajero");
        Assert.Single(cashier.GetPrinterWorkspace().Tickets); Assert.Equal(2, supervisor.GetPrinterWorkspace().Tickets.Count(job => job.Attempts > 0));
        var otherTerminal = fixture.Admin.RegisterTerminal(Guid.NewGuid(), Guid.Empty, "Otra sucursal", "Caja remota", "Terminal remota", []);
        var otherBranch = fixture.Other("admin", otherTerminal.Id); var otherSale = fixture.Sale(otherBranch);
        otherBranch.PrintTicket(Guid.NewGuid(), otherSale.Id, false, "Original en otra sucursal");
        Assert.Single(otherBranch.GetPrinterWorkspace().Sales); Assert.Single(otherBranch.GetPrinterWorkspace().Tickets, job => job.Attempts > 0);
        Assert.DoesNotContain(fixture.Admin.GetPrinterWorkspace().Sales, item => item.Id == otherSale.Id);
        Assert.DoesNotContain(fixture.Admin.GetPrinterWorkspace().Tickets, item => item.SaleId == otherSale.Id);
        Error("forbidden", () => fixture.Admin.PrintTicket(Guid.NewGuid(), otherSale.Id, true, "Sucursal no autorizada"));
    }

    [Fact]
    public void WorkspaceLimitsTicketHistoryToTheNewestTwoHundredAuthorizedJobs()
    {
        using var fixture = new Fixture(); var sale = fixture.Sale(fixture.Admin); var user = fixture.Admin.GetSession()!.UserId;
        var start = DateTimeOffset.UtcNow.AddDays(1);
        var rows = Enumerable.Range(0, 205).Select(index => new PrintJob(Guid.NewGuid(), sale.Id, user, start.AddSeconds(index), true, "Ensayo de límite", "Simulated", 1, "")).ToArray();
        fixture.Store.Write(data => { foreach (var job in rows) data.SaveState("print", job.Id, job, true); return true; });
        var workspace = fixture.Admin.GetPrinterWorkspace();
        Assert.Equal(200, workspace.Tickets.Count); Assert.Equal(rows[^1].Id, workspace.Tickets[0].Id);
        Assert.DoesNotContain(workspace.Tickets, job => rows.Take(5).Any(old => old.Id == job.Id));
    }

    [Fact]
    public void DiagnosticAndDrawerHistoryIsScopedToTerminalActorAndCashMovePermission()
    {
        using var fixture = new Fixture(); var original = fixture.Admin.GetPublicProfile()!;
        var diagnostic = fixture.Admin.PrintPrinterDiagnostic(Guid.NewGuid());
        fixture.Admin.CreateUser(new("cajero", "Cajero", UserRole.Cashier, fixture.Password));
        fixture.Admin.CreateUser(new("supervisor", "Supervisor", UserRole.Supervisor, fixture.Password));
        var cashier = fixture.Other("cajero"); var supervisor = fixture.Other("supervisor");
        Assert.Empty(cashier.GetPrinterWorkspace().PeripheralOperations!);
        Assert.Contains(supervisor.GetPrinterWorkspace().PeripheralOperations!, operation => operation.Id == diagnostic.Id);
        var drawer = supervisor.OpenDrawer(Guid.NewGuid(), "Control ficticio de caja");
        Assert.Contains(supervisor.GetPrinterWorkspace().PeripheralOperations!, operation => operation.Id == drawer.Id);
        Assert.Equal(2, fixture.Admin.GetPrinterWorkspace().PeripheralOperations!.Count);
        var terminal = fixture.Admin.RegisterTerminal(Guid.NewGuid(), original.BranchId, original.BranchName, "Caja B", "Terminal B", []);
        var second = fixture.Other("admin", terminal.Id); Assert.Empty(second.GetPrinterWorkspace().PeripheralOperations!);
        var otherDiagnostic = second.PrintPrinterDiagnostic(Guid.NewGuid());
        Assert.Single(second.GetPrinterWorkspace().PeripheralOperations!);
        Assert.DoesNotContain(fixture.Admin.GetPrinterWorkspace().PeripheralOperations!, operation => operation.Id == otherDiagnostic.Id);
        Assert.DoesNotContain(second.GetPrinterWorkspace().PeripheralOperations!, operation => operation.Id == diagnostic.Id || operation.Id == drawer.Id);
    }

    private static void Error(string code, Action action) => Assert.Equal(code, Assert.Throws<PosException>(action).Code);
    private sealed class Fixture : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "PosRopaPrinterWorkspace", Guid.NewGuid().ToString("N"));
        private readonly Guid _variant;
        public string Password { get; } = "Ensayo-" + Guid.NewGuid().ToString("N");
        public SimulatedReceiptPrinter Printer { get; } = new();
        public SqlitePosStore Store { get; }
        public PosService Admin { get; }
        private TestHasher Hasher { get; } = new();
        public Fixture()
        {
            Store = new(Path.Combine(_directory, "data", "posropa.db")); Admin = new(Store, Hasher, receiptPrinter: Printer, drawerController: Printer); Admin.Initialize();
            Admin.Setup(new("Tienda ficticia", "Principal", "Caja A", "Terminal A", "CO", "COP", 2, "America/Bogota", true, 120, "admin", "Administrador", Password)); Admin.Login("admin", Password);
            _variant = Admin.CreateMatrix(new(new("PRUEBA", "Prenda", "Ropa"), ["M"], ["Azul"], 100m, 20m))[0].VariantId;
        }
        public PosService Other(string username, Guid? terminal = null)
        {
            var other = new PosService(new SqlitePosStore(Store.DatabasePath, terminal), Hasher, receiptPrinter: Printer, drawerController: Printer); other.Login(username, Password); return other;
        }
        public SaleRecord Sale(PosService service)
        {
            var location = service.GetInventoryLocations()[0].Id;
            var stock = service.GetInventory().SingleOrDefault(item => item.VariantId == _variant && item.LocationId == location && item.Condition == InventoryCondition.Salable);
            service.AdjustStock(new(Guid.NewGuid(), _variant, location, InventoryCondition.Salable, 1, stock?.Version ?? 0, "Stock ficticio de prueba", 20m));
            service.OpenShift(Guid.NewGuid(), 0);
            return service.ConfirmSale(new(Guid.NewGuid(), location, [new(_variant, 1)], [new(TenderKind.Cash, 10000, 10000)]));
        }
        public void SetInventoryRolePermissions(params string[] permissions)
        {
            using var connection = new SqliteConnection("Data Source=" + Store.DatabasePath); connection.Open();
            using var command = connection.CreateCommand(); command.CommandText = "DELETE FROM RolePermissions WHERE Role='Inventory'"; command.ExecuteNonQuery();
            foreach (var permission in permissions) { command.Parameters.Clear(); command.CommandText = "INSERT INTO RolePermissions(Role,Permission) VALUES('Inventory',$permission)"; command.Parameters.AddWithValue("$permission", permission); command.ExecuteNonQuery(); }
        }
        public void Dispose()
        {
            SqliteConnection.ClearAllPools(); var actual = Path.GetFullPath(_directory);
            if (!actual.StartsWith(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "PosRopaPrinterWorkspace")) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Carpeta de ensayo fuera de su raíz");
            if (Directory.Exists(actual)) Directory.Delete(actual, recursive: true);
        }
    }
    private sealed class TestHasher : IPasswordHasher
    {
        public string Hash(string password) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(password)));
        public bool Verify(string password, string encodedHash) => Hash(password) == encodedHash;
        public void SimulateVerification(string password) { }
    }
}
