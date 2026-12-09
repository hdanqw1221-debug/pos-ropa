using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Infrastructure;

/// <summary>SQLite local con migraciones incrustadas, claves foráneas y unidades de trabajo transaccionales.</summary>
public sealed partial class SqlitePosStore : IPosStore
{
    private static readonly string[] MigrationNames = ["001_Initial.sql", "002_AuditIndexes.sql", "003_Catalog.sql", "004_Inventory.sql", "005_Commerce.sql", "006_CommercePermissions.sql", "007_TerminalAccess.sql", "008_ImmutableDocuments.sql"];
    private readonly Guid? _terminalId;
    private readonly bool _pooling;
    public string DatabasePath { get; }

    public SqlitePosStore(string databasePath, Guid? terminalId = null, bool pooling = true)
    {
        DatabasePath = ValidateLocalDatabasePath(databasePath);
        _terminalId = terminalId;
        _pooling = pooling;
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
    }

    /// <summary>Exige disco local antes de crear directorios o abrir SQLite; los respaldos pueden usar otro destino.</summary>
    public static string ValidateLocalDatabasePath(string databasePath)
    {
        if (databasePath.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ||
            databasePath.StartsWith(@"\\", StringComparison.Ordinal) && !databasePath.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            databasePath.StartsWith("//", StringComparison.Ordinal))
            throw new PosException("database_network", "La base debe estar en disco local. Para varias cajas usa el servidor; no abras SQLite en una carpeta compartida.");
        var full = Path.GetFullPath(databasePath);
        var drivePath = full.StartsWith(@"\\?\", StringComparison.Ordinal) ? full[4..] : full;
        if (new DriveInfo(Path.GetPathRoot(drivePath)!).DriveType == DriveType.Network)
            throw new PosException("database_network", "La base debe estar en disco local. Para varias cajas usa el servidor; no abras SQLite en una unidad de red.");
        return full;
    }

    public void Migrate() => ApplyMigrations();

    /// <summary>Aplica migraciones hasta una versión conocida; un objetivo menor permite ensayar actualizaciones.</summary>
    /// <remarks>No admite retrocesos. Compara SHA256 de todo script ya aplicado y rechaza versiones futuras.</remarks>
    public void ApplyMigrations(int? targetVersion = null)
    {
        var target = targetVersion ?? MigrationNames.Length;
        if (target < 1 || target > MigrationNames.Length) throw new ArgumentOutOfRangeException(nameof(targetVersion));
        using var connection = Open();
        Execute(connection, null, "PRAGMA journal_mode=WAL;");
        using var transaction = connection.BeginTransaction(deferred: false);
        Execute(connection, transaction, """
            CREATE TABLE IF NOT EXISTS SchemaMigrations (
                Version INTEGER PRIMARY KEY, Name TEXT NOT NULL, Checksum TEXT NOT NULL, AppliedUtc TEXT NOT NULL
            );
            """);
        var applied = new Dictionary<int, string>();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT Version,Checksum FROM SchemaMigrations ORDER BY Version";
            using var reader = command.ExecuteReader();
            while (reader.Read()) applied.Add(reader.GetInt32(0), reader.GetString(1));
        }
        if (applied.Keys.Any(version => version > MigrationNames.Length) ||
            !applied.Keys.SequenceEqual(Enumerable.Range(1, applied.Count)))
            throw new PosException("migration_version", "La base tiene una versión desconocida o incompleta. Usa la versión correcta del programa y conserva una copia.");
        if (applied.Count > target)
            throw new PosException("migration_downgrade", "No se permite retroceder la versión de la base de datos.");
        for (var version = 1; version <= target; version++)
        {
            var name = MigrationNames[version - 1];
            using var stream = typeof(SqlitePosStore).Assembly.GetManifestResourceStream($"PosRopa.Infrastructure.Migrations.{name}")
                ?? throw new InvalidOperationException($"Migración incrustada ausente: {name}");
            using var resourceReader = new StreamReader(stream, Encoding.UTF8);
            var sql = resourceReader.ReadToEnd();
            var checksum = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sql)));
            if (applied.TryGetValue(version, out var previous))
            {
                if (!string.Equals(previous, checksum, StringComparison.Ordinal))
                    throw new PosException("migration_checksum", "Una migración aplicada no coincide con esta versión del programa. Conserva la base y consulta soporte.");
                continue;
            }
            Execute(connection, transaction, sql);
            Execute(connection, transaction,
                "INSERT INTO SchemaMigrations(Version,Name,Checksum,AppliedUtc) VALUES($version,$name,$checksum,$now)",
                ("$version", version), ("$name", name), ("$checksum", checksum), ("$now", DateTimeOffset.UtcNow.ToString("O")));
        }
        transaction.Commit();
    }

    public T Read<T>(Func<IPosData, T> operation) => Run(operation, readOnly: true);
    public T Write<T>(Func<IPosData, T> operation) => Run(operation, readOnly: false);

    private T Run<T>(Func<IPosData, T> operation, bool readOnly)
    {
        try
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: readOnly);
            var result = operation(new SqlitePosData(connection, transaction, readOnly, _terminalId));
            transaction.Commit();
            return result;
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode is 5 or 6)
        {
            throw new PosException("database_busy", "La base está ocupada. Espera unos segundos y vuelve a intentar la operación.");
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
        {
            throw new PosException("database_constraint", "Los datos tienen una referencia inválida o un valor duplicado. Actualiza la pantalla y revisa la operación.");
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 13)
        {
            throw new PosException("storage_full", "No hay espacio suficiente para confirmar. Libera espacio y consulta la operación antes de reintentar con su mismo identificador.");
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode is 8 or 14)
        {
            throw new PosException("database_access", "No se puede escribir o abrir la base. Revisa permisos, unidad y carpeta de datos antes de continuar.");
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode is 11 or 26)
        {
            throw new PosException("database_corrupt", "La base no pasó la lectura. Conserva sus archivos y restaura una copia verificada en otra carpeta.");
        }
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath, Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true, DefaultTimeout = 5, Pooling = _pooling
        }.ToString());
        connection.Open();
        Execute(connection, null, "PRAGMA busy_timeout=5000;");
        return connection;
    }

    internal static int Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Key, object? Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (key, value) in parameters) command.Parameters.AddWithValue(key, value ?? DBNull.Value);
        return command.ExecuteNonQuery();
    }

    private sealed partial class SqlitePosData(SqliteConnection connection, SqliteTransaction transaction, bool readOnly, Guid? terminalId) : IPosData
    {
        private SqliteCommand Command(string sql, params (string Key, object? Value)[] parameters)
        {
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            foreach (var (key, value) in parameters) command.Parameters.AddWithValue(key, value ?? DBNull.Value);
            return command;
        }

        private void Write(string sql, params (string Key, object? Value)[] parameters)
        {
            if (readOnly) throw new InvalidOperationException("No se permite escribir en una unidad de lectura.");
            Execute(connection, transaction, sql, parameters);
        }

        public StoreProfile? GetProfile()
        {
            using var command = Command("""
                SELECT b.Id,b.Name,r.Id,r.Name,c.Id,c.Name,t.Id,t.Name,
                       b.CountryCode,b.CurrencyCode,b.CurrencyScale,b.TimeZoneId,b.IsDemo,b.InactivityMinutes
                FROM AppState s JOIN Businesses b ON b.Id=s.BusinessId
                JOIN Terminals t ON t.Id=COALESCE($terminal,s.TerminalId)
                JOIN Registers c ON c.Id=t.RegisterId JOIN Branches r ON r.Id=c.BranchId
                WHERE s.Id=1 AND r.BusinessId=s.BusinessId
                """, ("$terminal", terminalId?.ToString()));
            using var reader = command.ExecuteReader();
            if (!reader.Read()) return null;
            return new(Guid.Parse(reader.GetString(0)), reader.GetString(1), Guid.Parse(reader.GetString(2)), reader.GetString(3),
                Guid.Parse(reader.GetString(4)), reader.GetString(5), Guid.Parse(reader.GetString(6)), reader.GetString(7),
                reader.GetString(8), reader.GetString(9), reader.GetInt32(10), reader.GetString(11), reader.GetBoolean(12), reader.GetInt32(13));
        }

        public void InsertProfile(StoreProfile profile)
        {
            Write("""
                INSERT INTO Businesses(Id,Name,CountryCode,CurrencyCode,CurrencyScale,TimeZoneId,IsDemo,InactivityMinutes)
                VALUES($id,$name,$country,$currency,$scale,$zone,$demo,$inactive)
                """, ("$id", profile.BusinessId.ToString()), ("$name", profile.StoreName), ("$country", profile.CountryCode),
                ("$currency", profile.CurrencyCode), ("$scale", profile.CurrencyScale), ("$zone", profile.TimeZoneId),
                ("$demo", profile.IsDemo), ("$inactive", profile.InactivityMinutes));
            Write("INSERT INTO Branches VALUES($id,$business,$name)", ("$id", profile.BranchId.ToString()), ("$business", profile.BusinessId.ToString()), ("$name", profile.BranchName));
            foreach (var kind in new[] { "Mostrador", "Bodega" })
                Write("INSERT INTO Locations VALUES($id,$branch,$name,$kind)", ("$id", Guid.NewGuid().ToString()), ("$branch", profile.BranchId.ToString()), ("$name", kind), ("$kind", kind));
            Write("INSERT INTO Registers VALUES($id,$branch,$name)", ("$id", profile.RegisterId.ToString()), ("$branch", profile.BranchId.ToString()), ("$name", profile.RegisterName));
            Write("INSERT INTO Terminals VALUES($id,$register,$name)", ("$id", profile.TerminalId.ToString()), ("$register", profile.RegisterId.ToString()), ("$name", profile.TerminalName));
            Write("INSERT INTO AppState VALUES(1,$business,$branch,$register,$terminal)",
                ("$business", profile.BusinessId.ToString()), ("$branch", profile.BranchId.ToString()),
                ("$register", profile.RegisterId.ToString()), ("$terminal", profile.TerminalId.ToString()));
        }

        public void UpdateProfile(StoreProfile profile)
        {
            Write("""
                UPDATE Businesses SET Name=$name,CountryCode=$country,CurrencyCode=$currency,CurrencyScale=$scale,
                TimeZoneId=$zone,IsDemo=$demo,InactivityMinutes=$inactive WHERE Id=$id
                """, ("$id", profile.BusinessId.ToString()), ("$name", profile.StoreName), ("$country", profile.CountryCode),
                ("$currency", profile.CurrencyCode), ("$scale", profile.CurrencyScale), ("$zone", profile.TimeZoneId),
                ("$demo", profile.IsDemo), ("$inactive", profile.InactivityMinutes));
            Write("UPDATE Branches SET Name=$name WHERE Id=$id", ("$name", profile.BranchName), ("$id", profile.BranchId.ToString()));
            Write("UPDATE Registers SET Name=$name WHERE Id=$id", ("$name", profile.RegisterName), ("$id", profile.RegisterId.ToString()));
            Write("UPDATE Terminals SET Name=$name WHERE Id=$id", ("$name", profile.TerminalName), ("$id", profile.TerminalId.ToString()));
        }

        public UserAccount? FindUser(string normalizedUsername) => ReadUser("Username=$value", normalizedUsername);
        public UserAccount? GetUser(Guid id) => ReadUser("Id=$value", id.ToString());
        private UserAccount? ReadUser(string predicate, string value)
        {
            using var command = Command($"SELECT Id,Username,DisplayName,Role,Active,PasswordHash,FailedAttempts,LockoutUntilUtc,SecurityStamp,Version FROM Users WHERE {predicate}", ("$value", value));
            using var reader = command.ExecuteReader();
            if (!reader.Read()) return null;
            return new(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), Enum.Parse<UserRole>(reader.GetString(3)),
                reader.GetBoolean(4), reader.GetString(5), reader.GetInt32(6),
                reader.IsDBNull(7) ? null : DateTimeOffset.Parse(reader.GetString(7), CultureInfo.InvariantCulture),
                Guid.Parse(reader.GetString(8)), reader.GetInt64(9));
        }

        public IReadOnlyList<UserSummary> ListUsers()
        {
            using var command = Command("SELECT Id,Username,DisplayName,Role,Active FROM Users ORDER BY DisplayName,Username");
            using var reader = command.ExecuteReader();
            var users = new List<UserSummary>();
            while (reader.Read()) users.Add(new(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), Enum.Parse<UserRole>(reader.GetString(3)), reader.GetBoolean(4)));
            return users;
        }

        public int CountActiveAdministrators()
        {
            using var command = Command("SELECT COUNT(*) FROM Users WHERE Role='Administrator' AND Active=1");
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        public bool HasPermission(UserRole role, string permission)
        {
            using var command = Command("SELECT COUNT(*) FROM RolePermissions WHERE Role=$role AND Permission=$permission", ("$role", role.ToString()), ("$permission", permission));
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
        }

        public void InsertUser(UserAccount user) => Write("""
            INSERT INTO Users(Id,Username,DisplayName,Role,Active,PasswordHash,FailedAttempts,LockoutUntilUtc,SecurityStamp,Version)
            VALUES($id,$username,$display,$role,$active,$hash,$failures,$until,$stamp,$version)
            """, UserParameters(user));

        public void UpdateUser(UserAccount user)
        {
            if (readOnly) throw new InvalidOperationException("No se permite escribir en una unidad de lectura.");
            using var command = Command("""
                UPDATE Users SET DisplayName=$display,Role=$role,Active=$active,PasswordHash=$hash,
                FailedAttempts=$failures,LockoutUntilUtc=$until,SecurityStamp=$stamp,Version=$version
                WHERE Id=$id AND Username=$username AND Version=$version-1
                """, UserParameters(user));
            if (command.ExecuteNonQuery() != 1)
                throw new PosException("concurrent_change", "La cuenta cambió durante la operación. Actualiza la pantalla y vuelve a intentar.");
        }

        private static (string, object?)[] UserParameters(UserAccount user) =>
        [
            ("$id", user.Id.ToString()), ("$username", user.Username), ("$display", user.DisplayName),
            ("$role", user.Role.ToString()), ("$active", user.Active), ("$hash", user.PasswordHash),
            ("$failures", user.FailedAttempts), ("$until", user.LockoutUntilUtc?.ToString("O")),
            ("$stamp", user.SecurityStamp.ToString()), ("$version", user.Version)
        ];

        public void AddAudit(AuditEntry entry) => Write("""
            INSERT INTO Audit(Id,OperationId,OccurredUtc,UserId,BranchId,RegisterId,Action,Reason,Reference)
            VALUES($id,$operation,$utc,$user,$branch,$register,$action,$reason,$reference)
            """, ("$id", entry.Id.ToString()), ("$operation", entry.OperationId.ToString()), ("$utc", entry.OccurredUtc.ToString("O")),
            ("$user", entry.UserId?.ToString()), ("$branch", entry.BranchId?.ToString()), ("$register", entry.RegisterId?.ToString()),
            ("$action", entry.Action), ("$reason", entry.Reason), ("$reference", entry.Reference));

        public IReadOnlyList<AuditEntry> ListAudit(int limit)
        {
            using var command = Command("SELECT Id,OperationId,OccurredUtc,UserId,BranchId,RegisterId,Action,Reason,Reference FROM Audit ORDER BY OccurredUtc DESC,rowid DESC LIMIT $limit", ("$limit", limit));
            using var reader = command.ExecuteReader();
            var entries = new List<AuditEntry>();
            while (reader.Read()) entries.Add(new(Guid.Parse(reader.GetString(0)), Guid.Parse(reader.GetString(1)),
                DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture),
                reader.IsDBNull(3) ? null : Guid.Parse(reader.GetString(3)),
                reader.IsDBNull(4) ? null : Guid.Parse(reader.GetString(4)),
                reader.IsDBNull(5) ? null : Guid.Parse(reader.GetString(5)),
                reader.GetString(6), reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetString(8)));
            return entries;
        }

        public StoreDiagnostics GetDiagnostics()
        {
            using var version = Command("SELECT MAX(Version) FROM SchemaMigrations");
            using var integrity = Command("PRAGMA quick_check");
            using var locations = Command("SELECT COUNT(*) FROM Locations");
            return new(Convert.ToInt32(version.ExecuteScalar(), CultureInfo.InvariantCulture), (string?)integrity.ExecuteScalar() ?? "sin resultado",
                ListUsers().Count, Convert.ToInt32(locations.ExecuteScalar(), CultureInfo.InvariantCulture));
        }
    }
}
