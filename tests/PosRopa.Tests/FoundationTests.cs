using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace PosRopa.Tests;

public sealed class FoundationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PosRopaTests");
    private readonly string _directory;
    private readonly string _password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
    private readonly ManualClock _clock = new();
    private readonly Pbkdf2PasswordHasher _hasher = new();
    private readonly SqlitePosStore _store;
    private readonly PosService _service;

    public FoundationTests()
    {
        _directory = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        _store = new SqlitePosStore(Path.Combine(_directory, "test.db"));
        _service = Service();
        _service.Initialize();
    }

    private PosService Service() => new(_store, _hasher, _clock);
    private SetupRequest Request => new("Tienda Demo", "Principal", "Caja 01", "Terminal 01", "CO", "COP", 2, "America/Bogota", true, 5, "admin.demo", "Administrador Demo", _password);
    private SettingsRequest Settings => new("Tienda Demo", "Principal", "Caja 01", "Terminal 01", "CO", "COP", 2, "America/Bogota", true, 5);
    private void Configure() => _service.Setup(Request);
    private void Admin() { Configure(); _service.Login("admin.demo", _password); }
    private static PosException Error(string code, Action action)
    {
        var exception = Assert.Throws<PosException>(action);
        Assert.Equal(code, exception.Code);
        return exception;
    }

    [Fact]
    public void SetupAndCredentialsSurviveReopeningTheDatabase()
    {
        Configure();
        var reopened = new PosService(new SqlitePosStore(_store.DatabasePath), _hasher, _clock);
        reopened.Initialize();
        Assert.Equal("Tienda Demo", reopened.GetPublicProfile()!.StoreName);
        Assert.Equal(UserRole.Administrator, reopened.Login("  ADMIN.DEMO  ", _password).Role);
        Assert.Equal(new StoreDiagnostics(8, "ok", 1, 2), reopened.GetDiagnostics());
        Assert.Single(reopened.ListAudit(), entry => entry.Action == "instalacion.creada");
    }

    [Fact]
    public void InvalidSetupLeavesDatabaseUnconfigured()
    {
        Error("validation", () => _service.Setup(Request with { CurrencyScale = 9 }));
        Error("validation", () => _service.Setup(Request with { TimeZoneId = "zona-inexistente" }));
        Error("validation", () => _service.Setup(Request with { AdminPassword = "corta" }));
        Assert.False(_service.IsConfigured);
        Assert.Empty(_store.Read(data => data.ListUsers()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CurrencyAndScaleCannotChangeWithAnEmptyCatalogAfterOpeningAnyShift(bool closeShift)
    {
        Admin(); Assert.Empty(_service.SearchCatalog()); _service.OpenShift(Guid.NewGuid(), 0);
        if (closeShift)
        {
            var count = _service.SubmitCashCount(Guid.NewGuid(), 0, "", "Conteo de cero");
            _service.CloseShift(Guid.NewGuid(), count.Id, "Cierre sin ventas");
        }
        Error("currency_in_use", () => _service.UpdateSettings(Settings with { CurrencyCode = "USD" }));
        Error("currency_in_use", () => _service.UpdateSettings(Settings with { CurrencyScale = 0 }));
        Assert.Equal("COP", _service.GetPublicProfile()!.CurrencyCode); Assert.Equal(2, _service.GetPublicProfile()!.CurrencyScale);
    }

    [Fact]
    public void FailureDuringSetupRollsBackEveryEntityAndCanBeRetried()
    {
        Sql("CREATE TRIGGER FailSetup BEFORE INSERT ON Users BEGIN SELECT RAISE(ABORT,'forced'); END;");
        Error("database_constraint", Configure);
        Assert.False(_service.IsConfigured);
        Assert.Equal(0L, Scalar("SELECT COUNT(*) FROM Businesses"));
        Assert.Equal(0L, Scalar("SELECT COUNT(*) FROM Locations"));
        Assert.Equal(0L, Scalar("SELECT COUNT(*) FROM Audit"));
        Sql("DROP TRIGGER FailSetup;");
        Configure();
        Assert.True(_service.IsConfigured);
    }

    [Fact]
    public async Task ConcurrentSetupCreatesOneInstallationAndOneAdministrator()
    {
        using var barrier = new Barrier(2);
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
        {
            var service = Service();
            barrier.SignalAndWait(TimeSpan.FromSeconds(10));
            try { service.Setup(Request); return "created"; }
            catch (PosException exception) { return exception.Code; }
        })));
        Assert.Single(outcomes, outcome => outcome == "created");
        Assert.Single(outcomes, outcome => outcome == "already_configured");
        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM Businesses"));
        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM Users"));
        Assert.Equal(2L, Scalar("SELECT COUNT(*) FROM Locations"));
    }

    [Fact]
    public void CashierCannotInvokeAdministrationCasesDirectly()
    {
        Admin();
        var cashier = _service.CreateUser(new("cajero.ana", "Ana Demo", UserRole.Cashier, _password));
        _service.Logout();
        _service.Login(cashier.Username, _password);
        Assert.True(_service.HasPermission(Permissions.Sell));
        Assert.False(_service.HasPermission(Permissions.UsersManage));
        Error("forbidden", () => _service.ListUsers());
        Error("forbidden", () => _service.ListAudit());
        Error("forbidden", () => _service.GetDiagnostics());
        Error("forbidden", () => _service.UpdateSettings(Settings));
        Error("forbidden", () => _service.CreateUser(new("otro.usuario", "Otra Persona", UserRole.Administrator, _password)));
        Error("forbidden", () => _service.SetUserActive(cashier.Id, false, "Intento sin permiso"));
        Assert.Equal(2L, Scalar("SELECT COUNT(*) FROM Users"));
    }

    [Fact]
    public void DatabaseRolePermissionsMatchTheDomainPolicy()
    {
        foreach (var role in Enum.GetValues<UserRole>())
        foreach (var permission in Permissions.All)
            Assert.Equal(Permissions.ForRole(role).Contains(permission), _store.Read(data => data.HasPermission(role, permission)));
    }

    [Fact]
    public void NormalizedUsernameCannotBeDuplicated()
    {
        Admin();
        _service.CreateUser(new("cajero.ana", "Ana Demo", UserRole.Cashier, _password));
        Error("duplicate_username", () => _service.CreateUser(new("  CAJERO.ANA  ", "Duplicado", UserRole.Supervisor, _password)));
        Assert.Equal(2, _service.ListUsers().Count);
    }

    [Fact]
    public void LastAdministratorCannotBeDeactivated()
    {
        Admin();
        var admin = _service.GetSession()!;
        Error("last_administrator", () => _service.SetUserActive(admin.UserId, false, "Prueba"));
        Assert.True(_service.ListUsers().Single().Active);
    }

    [Fact]
    public async Task ConcurrentDeactivationAlwaysPreservesAnActiveAdministrator()
    {
        Admin();
        var first = _service.GetSession()!.UserId;
        var second = _service.CreateUser(new("admin.segundo", "Segundo Admin", UserRole.Administrator, _password)).Id;
        var other = Service(); other.Login("admin.segundo", _password);
        using var barrier = new Barrier(2);
        var outcomes = await Task.WhenAll(new[] { (_service, first), (other, second) }.Select(pair => Task.Run(() =>
        {
            barrier.SignalAndWait(TimeSpan.FromSeconds(10));
            try { pair.Item1.SetUserActive(pair.Item2, false, "Ensayo concurrente"); return "changed"; }
            catch (PosException exception) { return exception.Code; }
        })));
        Assert.Single(outcomes, outcome => outcome == "changed");
        Assert.Single(outcomes, outcome => outcome == "last_administrator");
        Assert.Equal(1, _store.Read(data => data.CountActiveAdministrators()));
    }

    [Fact]
    public void DeactivationRevokesAnAlreadyOpenSession()
    {
        Admin();
        var cashier = _service.CreateUser(new("cajero.ana", "Ana Demo", UserRole.Cashier, _password));
        var other = Service(); other.Login(cashier.Username, _password);
        _service.SetUserActive(cashier.Id, false, "Baja de prueba");
        Error("session_expired", () => other.GetDashboard());
        Assert.True(other.GetSession()!.IsLocked);
        Error("invalid_credentials", () => other.UnlockSession(_password));
    }

    [Fact]
    public void PermissionIsReadAgainForEveryProtectedOperation()
    {
        Admin();
        Sql("DELETE FROM RolePermissions WHERE Role='Administrator' AND Permission='usuarios.administrar'");
        Error("forbidden", () => _service.CreateUser(new("otro.usuario", "Otro", UserRole.Cashier, _password)));
        Assert.Single(_store.Read(data => data.ListUsers()));
    }

    [Fact]
    public void InactivityUsesMonotonicTimeAndEveryCaseChecksIt()
    {
        Admin();
        _clock.Advance(TimeSpan.FromMinutes(6), utcDelta: TimeSpan.FromHours(-2));
        // No se depende del temporizador de la interfaz.
        Error("session_locked", () => _service.ListUsers());
        Assert.True(_service.GetSession()!.IsLocked);
        _service.UnlockSession(_password);
        Assert.Single(_service.ListUsers());
    }

    [Fact]
    public void ActivityExtendsTheSessionButCannotUnlockIt()
    {
        Admin();
        _clock.Advance(TimeSpan.FromMinutes(4)); _service.RegisterActivity();
        _clock.Advance(TimeSpan.FromMinutes(4)); Assert.False(_service.CheckInactivity());
        _clock.Advance(TimeSpan.FromMinutes(2)); _service.RegisterActivity();
        Assert.True(_service.GetSession()!.IsLocked);
        Error("session_locked", () => _service.GetDashboard());
    }

    [Fact]
    public void LockPreservesIdentityAndRequiresPassword()
    {
        Admin();
        var id = _service.GetSession()!.UserId;
        _service.LockSession("Bloqueo de prueba");
        Assert.Equal(id, _service.GetSession()!.UserId);
        Error("session_locked", () => _service.UpdateSettings(Settings));
        Error("invalid_credentials", () => _service.UnlockSession("incorrecta"));
        Assert.False(_service.UnlockSession(_password).IsLocked);
        Assert.Contains(_service.ListAudit(), entry => entry.Action == "sesion.bloqueada");
    }

    [Fact]
    public void LockoutPersistsAcrossServiceRestartAndExpiresAfterFifteenMinutes()
    {
        Configure();
        for (var attempt = 0; attempt < 5; attempt++) Error("invalid_credentials", () => _service.Login("admin.demo", "incorrecta"));
        var restarted = Service();
        Error("invalid_credentials", () => restarted.Login("admin.demo", _password));
        Assert.Equal(5, _store.Read(data => data.FindUser("admin.demo")!.FailedAttempts));
        _clock.Advance(TimeSpan.FromMinutes(15).Add(TimeSpan.FromSeconds(1)));
        Assert.False(restarted.Login("admin.demo", _password).IsLocked);
        Assert.Equal(0, _store.Read(data => data.FindUser("admin.demo")!.FailedAttempts));
    }

    [Fact]
    public async Task ConcurrentFailedLoginsDoNotLoseAttemptCounters()
    {
        Configure();
        using var barrier = new Barrier(5);
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(() =>
        {
            var service = Service(); barrier.SignalAndWait(TimeSpan.FromSeconds(10));
            Error("invalid_credentials", () => service.Login("admin.demo", "incorrecta"));
        })));
        var account = _store.Read(data => data.FindUser("admin.demo"))!;
        Assert.Equal(5, account.FailedAttempts);
        Assert.Equal(_clock.GetUtcNow().AddMinutes(15), account.LockoutUntilUtc);
        Error("invalid_credentials", () => Service().Login("admin.demo", _password));
    }

    [Fact]
    public void LoginDoesNotRevealWhetherAUserExistsOrIsInactive()
    {
        Admin();
        var cashier = _service.CreateUser(new("cajero.ana", "Ana Demo", UserRole.Cashier, _password));
        _service.SetUserActive(cashier.Id, false, "Baja de prueba");
        var unknown = Error("invalid_credentials", () => Service().Login("no.existe", "incorrecta"));
        var inactive = Error("invalid_credentials", () => Service().Login(cashier.Username, _password));
        var wrong = Error("invalid_credentials", () => Service().Login("admin.demo", "incorrecta"));
        Assert.Equal(unknown.Message, inactive.Message); Assert.Equal(unknown.Message, wrong.Message);
    }

    [Fact]
    public void PasswordChangeInvalidatesOtherSessionsAndOldPassword()
    {
        Admin();
        var other = Service(); other.Login("admin.demo", _password);
        var next = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        _service.ChangePassword(_password, next);
        Assert.Single(_service.ListUsers());
        Error("session_expired", () => other.ListUsers());
        Error("invalid_credentials", () => Service().Login("admin.demo", _password));
        Assert.NotNull(Service().Login("admin.demo", next));
    }

    [Fact]
    public void PasswordHashUsesIndividualSaltAndRejectsMalformedValues()
    {
        var first = _hasher.Hash(_password); var second = _hasher.Hash(_password);
        Assert.NotEqual(first, second); Assert.DoesNotContain(_password, first);
        Assert.True(_hasher.Verify(_password, first));
        Assert.False(_hasher.Verify(_password.TrimEnd('=') + "x", first));
        Assert.False(_hasher.Verify(_password, "corrupto"));
        Assert.False(_hasher.Verify(_password, "pbkdf2-sha256$v1$999999999$AA==$AA=="));
        Assert.False(_hasher.Verify(_password, "pbkdf2-sha256$v1$600000$invalido$invalido"));
    }

    [Fact]
    public void PasswordSpacesArePreserved()
    {
        var password = "  " + _password + "  ";
        _service.Setup(Request with { AdminPassword = password });
        Error("invalid_credentials", () => _service.Login("admin.demo", password.Trim()));
        Assert.NotNull(_service.Login("admin.demo", password));
    }

    [Fact]
    public void FailedAuditInsertPreventsPublishingAnAuthenticatedSession()
    {
        Configure();
        var initial = _store.Read(data => data.FindUser("admin.demo"))!;
        Sql("CREATE TRIGGER FailLoginAudit BEFORE INSERT ON Audit WHEN NEW.Action='acceso.aceptado' BEGIN SELECT RAISE(ABORT,'forced'); END;");
        Error("database_constraint", () => _service.Login("admin.demo", _password));
        Assert.Null(_service.GetSession());
        Assert.Equal(initial.Version, _store.Read(data => data.FindUser("admin.demo"))!.Version);
    }

    [Fact]
    public void FailedUserAuditRollsBackTheAccount()
    {
        Admin();
        Sql("CREATE TRIGGER FailUserAudit BEFORE INSERT ON Audit WHEN NEW.Action='usuario.creado' BEGIN SELECT RAISE(ABORT,'forced'); END;");
        Error("database_constraint", () => _service.CreateUser(new("cajero.ana", "Ana Demo", UserRole.Cashier, _password)));
        Assert.Single(_service.ListUsers());
    }

    [Fact]
    public void FailedDeactivationAuditPreservesTheAccountAndItsSession()
    {
        Admin();
        _service.CreateUser(new("admin.segundo", "Segundo Admin", UserRole.Administrator, _password));
        var actor = _service.GetSession()!.UserId;
        Sql("CREATE TRIGGER FailDeactivation BEFORE INSERT ON Audit WHEN NEW.Action='usuario.desactivado' BEGIN SELECT RAISE(ABORT,'forced'); END;");
        Error("database_constraint", () => _service.SetUserActive(actor, false, "Ensayo de rollback"));
        Assert.False(_service.GetSession()!.IsLocked);
        Assert.True(_service.ListUsers().Single(user => user.Id == actor).Active);
    }

    [Fact]
    public void SettingsPersistWithStableIdsAndAudit()
    {
        Admin(); var before = _service.GetPublicProfile()!;
        _service.UpdateSettings(Settings with { StoreName = "Otra Demo", CurrencyCode = "USD", InactivityMinutes = 10 });
        var after = Service().GetPublicProfile()!;
        Assert.Equal(before.BusinessId, after.BusinessId); Assert.Equal(before.RegisterId, after.RegisterId);
        Assert.Equal("Otra Demo", after.StoreName); Assert.Equal("USD", after.CurrencyCode);
        Assert.Contains(_service.ListAudit(), entry => entry.Action == "configuracion.actualizada" && entry.UserId == _service.GetSession()!.UserId);
    }

    [Fact]
    public void UpgradeFromVersionOnePreservesProfileAndCredentials()
    {
        // Base anterior independiente creada por el migrador real, no por un esquema falso en la prueba.
        var previous = new SqlitePosStore(Path.Combine(_directory, "previous.db"));
        previous.ApplyMigrations(1);
        var oldService = new PosService(previous, _hasher, _clock); oldService.Setup(Request);
        var before = oldService.GetPublicProfile();
        oldService.Initialize(); oldService.Login("admin.demo", _password);
        Assert.Equal(before, oldService.GetPublicProfile()); Assert.Equal(8, oldService.GetDiagnostics().SchemaVersion);
        oldService.Initialize(); Assert.Single(oldService.ListUsers());
    }

    [Fact]
    public async Task ConcurrentMigrationsDoNotApplyAScriptTwice()
    {
        var path = Path.Combine(_directory, "concurrent.db");
        await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() => new SqlitePosStore(path).Migrate())));
        using var connection = new SqliteConnection($"Data Source={path}"); connection.Open();
        using var command = connection.CreateCommand(); command.CommandText = "SELECT COUNT(*) FROM SchemaMigrations";
        Assert.Equal(8L, command.ExecuteScalar());
    }

    [Fact]
    public void ModifiedMigrationOrFutureSchemaStopsStartup()
    {
        Sql("UPDATE SchemaMigrations SET Checksum='alterado' WHERE Version=1;");
        Error("migration_checksum", _service.Initialize);
        Sql("INSERT INTO SchemaMigrations VALUES(99,'future','unknown','2026-12-07T00:00:00Z');");
        Error("migration_version", _service.Initialize);
    }

    [Fact]
    public void ReadOnlyWorkCannotModifyAccounts()
    {
        Configure();
        Assert.Throws<InvalidOperationException>(() => _store.Read(data =>
        {
            var account = data.FindUser("admin.demo")!;
            data.UpdateUser(account with { Active = false, Version = account.Version + 1 }); return true;
        }));
        Assert.True(_store.Read(data => data.FindUser("admin.demo")!.Active));
    }

    [Fact]
    public void SchemaEnforcesReferencesAndPreservesLeadingBarcodeZeros()
    {
        using var connection = Connection();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO Barcodes VALUES('001000000001','missing','Code128')";
        Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
        command.CommandText = "INSERT INTO Products(Id,Reference,Name) VALUES('product','CAM-001','Camiseta Demo'); INSERT INTO Variants(Id,ProductId,Sku,Size,Color,PriceMinor,InitialCostMinor) VALUES('variant','product','CAM-001-M-NEG','M','Negro',5000,2000); INSERT INTO Barcodes VALUES('001000000001','variant','Code128');";
        command.ExecuteNonQuery();
        command.CommandText = "SELECT Code FROM Barcodes"; Assert.Equal("001000000001", command.ExecuteScalar());
        command.CommandText = "INSERT INTO Barcodes VALUES('001000000001','variant','Code128')";
        Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
    }

    [Fact]
    public void AuditAndTechnicalLogDoNotContainPasswordsOrHashes()
    {
        Admin();
        Error("invalid_credentials", () => Service().Login("admin.demo", _password + "x"));
        var audit = string.Join("\n", _service.ListAudit().Select(entry => entry.ToString()));
        Assert.DoesNotContain(_password, audit); Assert.DoesNotContain("pbkdf2-sha256", audit);
        var log = new DiagnosticLog(_directory);
        log.Write(new InvalidOperationException(_password));
        var content = File.ReadAllText(Directory.GetFiles(_directory, "errores-*.log").Single());
        Assert.DoesNotContain(_password, content); Assert.Contains("InvalidOperationException", content);
    }

    [Fact]
    public void WindowsSecretStoreEncryptsAndValidatesKeys()
    {
        if (!OperatingSystem.IsWindows()) return;
        var secrets = new WindowsSecretStore(_directory);
        secrets.Save("pagos.demo", _password);
        Assert.Equal(_password, secrets.Read("pagos.demo"));
        var content = Convert.ToBase64String(File.ReadAllBytes(Path.Combine(_directory, "pagos.demo.secret")));
        Assert.DoesNotContain(_password, content);
        Assert.Throws<ArgumentException>(() => { if (OperatingSystem.IsWindows()) secrets.Save("../outside", _password); });
        secrets.Delete("pagos.demo"); Assert.Null(secrets.Read("pagos.demo"));
    }

    private SqliteConnection Connection()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _store.DatabasePath, ForeignKeys = true }.ToString());
        connection.Open(); return connection;
    }
    private void Sql(string sql)
    {
        using var connection = Connection(); using var command = connection.CreateCommand();
        command.CommandText = sql; command.ExecuteNonQuery();
    }
    private object? Scalar(string sql)
    {
        using var connection = Connection(); using var command = connection.CreateCommand();
        command.CommandText = sql; return command.ExecuteScalar();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        var fullPath = Path.GetFullPath(_directory);
        var allowedRoot = Path.GetFullPath(_root) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(allowedRoot, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Ruta de prueba fuera de su raíz.");
        // Solo archivos de esta carpeta GUID propia; no se hace eliminación recursiva.
        foreach (var file in Directory.GetFiles(fullPath)) File.Delete(file);
        Directory.Delete(fullPath);
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _utc = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        private long _timestamp;
        public override DateTimeOffset GetUtcNow() => _utc;
        public override long GetTimestamp() => _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public void Advance(TimeSpan delta, TimeSpan? utcDelta = null)
        {
            _timestamp += delta.Ticks; _utc += utcDelta ?? delta;
        }
    }
}
