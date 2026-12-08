namespace PosRopa.Domain;

/// <summary>Configuración de una instalación local; los identificadores no cambian al editarla.</summary>
public sealed record StoreProfile(
    Guid BusinessId, string StoreName, Guid BranchId, string BranchName,
    Guid RegisterId, string RegisterName, Guid TerminalId, string TerminalName,
    string CountryCode, string CurrencyCode, int CurrencyScale, string TimeZoneId,
    bool IsDemo, int InactivityMinutes);

/// <summary>Credencial persistida; nunca se devuelve a las pantallas ni a la auditoría.</summary>
public sealed record UserAccount(
    Guid Id, string Username, string DisplayName, UserRole Role, bool Active,
    string PasswordHash, int FailedAttempts, DateTimeOffset? LockoutUntilUtc,
    Guid SecurityStamp, long Version);

public sealed record UserSummary(Guid Id, string Username, string DisplayName, UserRole Role, bool Active)
{
    public string RoleLabel => Permissions.RoleLabel(Role);
    public string StatusLabel => Active ? "Activo" : "Inactivo";
}

/// <summary>Suceso UTC con operación, actor y contexto; no contiene credenciales.</summary>
public sealed record AuditEntry(
    Guid Id, Guid OperationId, DateTimeOffset OccurredUtc, Guid? UserId,
    Guid? BranchId, Guid? RegisterId, string Action, string Reason, string? Reference);

public sealed record StoreDiagnostics(int SchemaVersion, string Integrity, int Users, int Locations);
