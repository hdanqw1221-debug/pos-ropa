using PosRopa.Domain;

namespace PosRopa.Application;

/// <summary>Unidad de trabajo local. La implementación mantiene una conexión y transacción por llamada.</summary>
public interface IPosStore
{
    string DatabasePath { get; }
    void Migrate();
    T Read<T>(Func<IPosData, T> operation);
    /// <summary>Serializa escrituras y confirma solo si la función termina sin error.</summary>
    T Write<T>(Func<IPosData, T> operation);
}

/// <summary>Operaciones válidas únicamente dentro de la unidad de trabajo que entrega esta instancia.</summary>
public partial interface IPosData
{
    StoreProfile? GetProfile();
    void InsertProfile(StoreProfile profile);
    void UpdateProfile(StoreProfile profile);
    UserAccount? FindUser(string normalizedUsername);
    UserAccount? GetUser(Guid id);
    IReadOnlyList<UserSummary> ListUsers();
    int CountActiveAdministrators();
    bool HasPermission(UserRole role, string permission);
    void InsertUser(UserAccount user);
    void UpdateUser(UserAccount user);
    void AddAudit(AuditEntry entry);
    IReadOnlyList<AuditEntry> ListAudit(int limit);
    StoreDiagnostics GetDiagnostics();
    long GetCatalogRevision();
    IReadOnlyList<CatalogEntry> GetCatalog();
    ProductRecord? GetProduct(Guid id);
    void InsertProduct(ProductRecord product);
    void UpdateProduct(ProductRecord product, long expectedVersion);
    void InsertVariant(VariantRecord variant);
    void UpdateVariant(VariantRecord variant, long expectedVersion);
    void ReplaceBarcodes(Guid variantId, IReadOnlyList<BarcodeValue> codes);
    CatalogImportResult? GetCatalogImportResult(Guid token, Guid userId);
    void AddCatalogImportResult(Guid token, Guid userId, DateTimeOffset utc, CatalogImportResult result);
    string? GetSetting(string key);
    void SetSetting(string key, string value);
}

public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string password, string encodedHash);
    void SimulateVerification(string password);
}

/// <summary>Almacén protegido del sistema operativo para futuros secretos de integración.</summary>
public interface ISecretStore
{
    void Save(string key, string value);
    string? Read(string key);
    void Delete(string key);
}

public sealed record SetupRequest(
    string StoreName, string BranchName, string RegisterName, string TerminalName,
    string CountryCode, string CurrencyCode, int CurrencyScale, string TimeZoneId,
    bool IsDemo, int InactivityMinutes,
    string AdminUsername, string AdminDisplayName, string AdminPassword);

public sealed record SettingsRequest(
    string StoreName, string BranchName, string RegisterName, string TerminalName,
    string CountryCode, string CurrencyCode, int CurrencyScale, string TimeZoneId,
    bool IsDemo, int InactivityMinutes);

public sealed record CreateUserRequest(string Username, string DisplayName, UserRole Role, string Password);
public sealed record SessionInfo(Guid UserId, string Username, string DisplayName, UserRole Role, bool IsLocked)
{
    public string RoleLabel => Permissions.RoleLabel(Role);
}
public sealed record DashboardInfo(StoreProfile Profile, SessionInfo Session, int ActiveUsers);
