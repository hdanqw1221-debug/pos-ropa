using System.Text.RegularExpressions;
using PosRopa.Domain;

namespace PosRopa.Application;

/// <summary>Casos de uso de configuración, acceso y administración de la instalación local.</summary>
/// <remarks>
/// La sesión se mantiene en memoria y no se acepta un rol enviado por la interfaz.
/// Cada operación protegida vuelve a consultar usuario y permiso dentro de su unidad de trabajo.
/// Los casos de uso comerciales se distribuyen en archivos parciales del mismo servicio.
/// </remarks>
public sealed partial class PosService(IPosStore store, IPasswordHasher passwords, TimeProvider? timeProvider = null, ICatalogImageStore? images = null,
    IReceiptPrinter? receiptPrinter = null, IDrawerController? drawerController = null,
    IIntegratedPaymentProvider? integratedPayments = null, IFiscalProvider? fiscalProvider = null)
{
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly object _gate = new();
    private sealed record DiscountGrant(Guid ApproverUserId, Guid SecurityStamp, string ApproverName, string Reason, DateTimeOffset ExpiresUtc, Guid? ConsumedBySaleOperationId = null);
    private readonly Dictionary<Guid, DiscountGrant> _discountAuthorizations = [];
    private SessionInfo? _session;
    private Guid _securityStamp;
    private long _lastActivity;
    private int _inactivityMinutes = 5;
    private const string InvalidCredentials = "No se pudo iniciar sesión. Revisa tus credenciales o consulta al administrador.";

    public string DatabasePath => store.DatabasePath;
    public void Initialize() => store.Migrate();
    public StoreProfile? GetPublicProfile() => store.Read(data => data.GetProfile());
    public bool IsConfigured => GetPublicProfile() is not null;

    /// <summary>Crea comercio, ubicaciones, caja, terminal y administrador en una única transacción.</summary>
    /// <param name="request">Identidad, configuración editable y contraseña elegida por el operador.</param>
    /// <exception cref="PosException">Datos inválidos o instalación ya configurada.</exception>
    /// <remarks>Una segunda instancia comprueba de nuevo la configuración bajo el bloqueo de escritura.</remarks>
    public void Setup(SetupRequest request)
    {
        var settings = ValidateSettings(new(request.StoreName, request.BranchName, request.RegisterName,
            request.TerminalName, request.CountryCode, request.CurrencyCode, request.CurrencyScale,
            request.TimeZoneId, request.IsDemo, request.InactivityMinutes));
        var username = NormalizeUsername(request.AdminUsername);
        var displayName = Required(request.AdminDisplayName, "nombre del administrador", 80);
        ValidatePassword(request.AdminPassword);
        var hash = passwords.Hash(request.AdminPassword); // Fuera de la transacción de escritura.
        lock (_gate)
        {
            store.Write(data =>
            {
                if (data.GetProfile() is not null)
                    throw new PosException("already_configured", "La tienda ya está configurada. Inicia sesión.");
                var profile = new StoreProfile(Guid.NewGuid(), settings.StoreName, Guid.NewGuid(), settings.BranchName,
                    Guid.NewGuid(), settings.RegisterName, Guid.NewGuid(), settings.TerminalName, settings.CountryCode,
                    settings.CurrencyCode, settings.CurrencyScale, settings.TimeZoneId, settings.IsDemo, settings.InactivityMinutes);
                var admin = new UserAccount(Guid.NewGuid(), username, displayName, UserRole.Administrator,
                    true, hash, 0, null, Guid.NewGuid(), 0);
                data.InsertProfile(profile);
                data.InsertUser(admin);
                data.AddAudit(Event(admin.Id, profile, "instalacion.creada", "Configuración inicial y administrador creados", profile.BusinessId.ToString()));
                return true;
            });
        }
    }

    /// <summary>Autentica y crea una sesión en memoria; los fallos y el bloqueo se guardan antes de informar el error.</summary>
    public SessionInfo Login(string username, string password)
    {
        lock (_gate)
        {
            if (_session is not null)
                throw new PosException("session_exists", "Cierra o desbloquea la sesión actual antes de iniciar otra.");
            var user = Authenticate(username, password);
            _securityStamp = user.SecurityStamp;
            _catalogPreviews.Clear();
            _discountAuthorizations.Clear();
            _lastActivity = _clock.GetTimestamp();
            _inactivityMinutes = GetPublicProfile()!.InactivityMinutes;
            return _session = new(user.Id, user.Username, user.DisplayName, user.Role, false);
        }
    }

    public SessionInfo? GetSession()
    {
        lock (_gate)
        {
            CheckInactivityCore();
            return _session;
        }
    }

    /// <summary>Bloquea sin descartar sesión ni datos persistentes, antes de intentar auditar.</summary>
    public void LockSession(string reason = "Bloqueo manual")
    {
        lock (_gate)
        {
            if (_session is null || _session.IsLocked) return;
            _session = _session with { IsLocked = true };
            _catalogPreviews.Clear();
            _discountAuthorizations.Clear();
            store.Write(data =>
            {
                data.AddAudit(Event(_session.UserId, data.GetProfile(), "sesion.bloqueada", Required(reason, "motivo", 200), null));
                return true;
            });
        }
    }

    public SessionInfo UnlockSession(string password)
    {
        lock (_gate)
        {
            if (_session is null) throw new PosException("session_required", "Inicia sesión para continuar.");
            if (!_session.IsLocked) return _session;
            var user = Authenticate(_session.Username, password);
            _securityStamp = user.SecurityStamp;
            _lastActivity = _clock.GetTimestamp();
            return _session = new(user.Id, user.Username, user.DisplayName, user.Role, false);
        }
    }

    public void Logout()
    {
        lock (_gate)
        {
            var previous = _session;
            _session = null;
            _catalogPreviews.Clear();
            _discountAuthorizations.Clear();
            _securityStamp = Guid.Empty;
            if (previous is null) return;
            store.Write(data =>
            {
                data.AddAudit(Event(previous.UserId, data.GetProfile(), "sesion.cerrada", "Cierre de sesión", null));
                return true;
            });
        }
    }

    public bool CheckInactivity()
    {
        lock (_gate) return CheckInactivityCore();
    }

    public void RegisterActivity()
    {
        lock (_gate)
        {
            CheckInactivityCore();
            if (_session is { IsLocked: false }) _lastActivity = _clock.GetTimestamp();
        }
    }

    public bool HasPermission(string permission)
    {
        lock (_gate)
        {
            try { return store.Read(data => { Require(data, permission); return true; }); }
            catch (PosException) { return false; }
        }
    }

    public DashboardInfo GetDashboard()
    {
        lock (_gate)
        {
            return store.Read(data =>
            {
                Require(data);
                // El total no expone identidades ni datos de acceso a los demás roles.
                var count = data.ListUsers().Count(user => user.Active);
                return new DashboardInfo(data.GetProfile()!, _session!, count);
            });
        }
    }

    public IReadOnlyList<UserSummary> ListUsers()
    {
        lock (_gate) return store.Read(data => { Require(data, Permissions.UsersManage); return data.ListUsers(); });
    }

    /// <summary>Da de alta una cuenta y su auditoría de forma atómica; el usuario normalizado es único.</summary>
    public UserSummary CreateUser(CreateUserRequest request)
    {
        var username = NormalizeUsername(request.Username);
        var name = Required(request.DisplayName, "nombre", 80);
        if (!Enum.IsDefined(request.Role)) throw new PosException("validation", "Selecciona un rol válido.");
        ValidatePassword(request.Password);
        lock (_gate)
        {
            // Rechazar primero a quien no tiene permiso; no gastar derivaciones para llamadas prohibidas.
            store.Read(data => { Require(data, Permissions.UsersManage); return true; });
            var hash = passwords.Hash(request.Password);
            return store.Write(data =>
            {
                var actor = Require(data, Permissions.UsersManage);
                if (data.FindUser(username) is not null)
                    throw new PosException("duplicate_username", "Ese nombre de usuario ya existe. Elige otro.");
                var user = new UserAccount(Guid.NewGuid(), username, name, request.Role, true, hash, 0, null, Guid.NewGuid(), 0);
                data.InsertUser(user);
                data.AddAudit(Event(actor.Id, data.GetProfile(), "usuario.creado", $"Cuenta creada con rol {Permissions.RoleLabel(user.Role)}", user.Id.ToString()));
                return Summary(user);
            });
        }
    }

    /// <summary>Activa o desactiva una cuenta, preservando siempre un administrador activo.</summary>
    /// <remarks>Comprobación de administradores y cambio ocurren bajo la misma transacción de escritura.</remarks>
    public void SetUserActive(Guid userId, bool active, string reason)
    {
        reason = Required(reason, "motivo", 200);
        lock (_gate)
        {
            store.Write(data =>
            {
                var actor = Require(data, Permissions.UsersManage);
                var target = data.GetUser(userId) ?? throw new PosException("not_found", "La cuenta ya no existe.");
                if (target.Active == active) return true;
                if (!active && target.Active && target.Role == UserRole.Administrator && data.CountActiveAdministrators() <= 1)
                    throw new PosException("last_administrator", "Debe permanecer al menos un administrador activo.");
                data.UpdateUser(target with { Active = active, SecurityStamp = Guid.NewGuid(), Version = target.Version + 1 });
                data.AddAudit(Event(actor.Id, data.GetProfile(), active ? "usuario.activado" : "usuario.desactivado", reason, userId.ToString()));
                return true;
            });
            if (userId == _session!.UserId && !active) _session = _session with { IsLocked = true };
        }
    }

    /// <summary>Cambia la propia contraseña e invalida otras sesiones mediante una marca de seguridad.</summary>
    public void ChangePassword(string currentPassword, string newPassword)
    {
        ValidatePassword(newPassword);
        lock (_gate)
        {
            var snapshot = store.Read(data => Require(data));
            if (!passwords.Verify(currentPassword, snapshot.PasswordHash))
                throw new PosException("invalid_password", "La contraseña actual no es correcta.");
            if (passwords.Verify(newPassword, snapshot.PasswordHash))
                throw new PosException("validation", "Elige una contraseña distinta de la actual.");
            var hash = passwords.Hash(newPassword);
            var updated = store.Write(data =>
            {
                var user = Require(data);
                if (user.SecurityStamp != snapshot.SecurityStamp)
                    throw new PosException("session_expired", "La cuenta cambió. Vuelve a iniciar sesión.");
                var next = user with { PasswordHash = hash, SecurityStamp = Guid.NewGuid(), FailedAttempts = 0, LockoutUntilUtc = null, Version = user.Version + 1 };
                data.UpdateUser(next);
                data.AddAudit(Event(user.Id, data.GetProfile(), "usuario.clave_cambiada", "Cambio de contraseña propia", user.Id.ToString()));
                return next;
            });
            _securityStamp = updated.SecurityStamp;
        }
    }

    public void UpdateSettings(SettingsRequest request)
    {
        var valid = ValidateSettings(request);
        lock (_gate)
        {
            store.Write(data =>
            {
                var actor = Require(data, Permissions.SettingsManage);
                var current = data.GetProfile()!;
                if ((current.CurrencyCode != valid.CurrencyCode || current.CurrencyScale != valid.CurrencyScale) &&
                    (data.GetCatalog().Count > 0 || data.ListState<ShiftRecord>("shift").Count > 0))
                    throw new PosException("currency_in_use", "La moneda y los decimales no se pueden cambiar mientras exista un catálogo o historial de caja. Conserva la unidad monetaria de los importes guardados.");
                var next = current with
                {
                    StoreName = valid.StoreName, BranchName = valid.BranchName, RegisterName = valid.RegisterName,
                    TerminalName = valid.TerminalName, CountryCode = valid.CountryCode, CurrencyCode = valid.CurrencyCode,
                    CurrencyScale = valid.CurrencyScale, TimeZoneId = valid.TimeZoneId,
                    IsDemo = valid.IsDemo, InactivityMinutes = valid.InactivityMinutes
                };
                data.UpdateProfile(next);
                data.AddAudit(Event(actor.Id, next, "configuracion.actualizada", "Actualización de parámetros de la instalación", next.BusinessId.ToString()));
                return true;
            });
            _inactivityMinutes = valid.InactivityMinutes;
        }
    }

    public IReadOnlyList<AuditEntry> ListAudit(int limit = 200)
    {
        lock (_gate) return store.Read(data => { Require(data, Permissions.AuditRead); return data.ListAudit(Math.Clamp(limit, 1, 1000)); });
    }

    public StoreDiagnostics GetDiagnostics()
    {
        lock (_gate) return store.Read(data => { Require(data, Permissions.SettingsManage); return data.GetDiagnostics(); });
    }

    private UserAccount Authenticate(string username, string password)
    {
        if (!IsConfigured) throw new PosException("not_configured", "Completa primero la configuración de la tienda.");
        var normalized = (username ?? "").Trim().ToLowerInvariant();
        var safePassword = password is { Length: <= 128 } ? password : "";
        var snapshot = store.Read(data => data.FindUser(normalized));
        var valid = snapshot is not null && passwords.Verify(safePassword, snapshot.PasswordHash);
        if (snapshot is null) passwords.SimulateVerification(safePassword);
        var result = store.Write(data =>
        {
            var current = data.FindUser(normalized);
            var profile = data.GetProfile();
            var now = _clock.GetUtcNow();
            if (current is null || !current.Active || current.LockoutUntilUtc > now)
            {
                data.AddAudit(Event(current?.Id, profile, "acceso.rechazado", "Credenciales no aceptadas", null));
                return null;
            }
            // La derivación se hizo fuera del bloqueo. Una contraseña cambiada entre lecturas no se acepta.
            if (!valid || snapshot!.PasswordHash != current.PasswordHash)
            {
                var failures = current.LockoutUntilUtc is not null ? 1 : current.FailedAttempts + 1;
                data.UpdateUser(current with
                {
                    FailedAttempts = failures,
                    LockoutUntilUtc = failures >= 5 ? now.AddMinutes(15) : null,
                    Version = current.Version + 1
                });
                data.AddAudit(Event(current.Id, profile, "acceso.rechazado", "Credenciales no aceptadas", null));
                return null;
            }
            var next = current with { FailedAttempts = 0, LockoutUntilUtc = null, Version = current.Version + 1 };
            data.UpdateUser(next);
            data.AddAudit(Event(next.Id, profile, "acceso.aceptado", "Acceso autenticado", null));
            return next;
        });
        return result ?? throw new PosException("invalid_credentials", InvalidCredentials);
    }

    private UserAccount Require(IPosData data, string? permission = null)
    {
        CheckInactivityCore();
        if (_session is null) throw new PosException("session_required", "Inicia sesión para continuar.");
        if (_session.IsLocked) throw new PosException("session_locked", "La sesión está bloqueada. Introduce tu contraseña para continuar.");
        var user = data.GetUser(_session.UserId);
        if (user is null || !user.Active || user.SecurityStamp != _securityStamp)
        {
            _session = _session with { IsLocked = true };
            _catalogPreviews.Clear();
            _discountAuthorizations.Clear();
            throw new PosException("session_expired", "La cuenta cambió o fue desactivada. Vuelve a autenticarte.");
        }
        if (permission is not null && !data.HasPermission(user.Role, permission))
            throw new PosException("forbidden", "Tu usuario no tiene permiso para esta acción.");
        if (!data.CanUseTerminal(user.Id))
            throw new PosException("forbidden", "Tu usuario no está autorizado para esta terminal.");
        return user;
    }

    private bool CheckInactivityCore()
    {
        if (_session is { IsLocked: false } &&
            _clock.GetElapsedTime(_lastActivity) >= TimeSpan.FromMinutes(_inactivityMinutes))
        {
            _session = _session with { IsLocked = true };
            _catalogPreviews.Clear();
            _discountAuthorizations.Clear();
        }
        return _session?.IsLocked == true;
    }

    private AuditEntry Event(Guid? actor, StoreProfile? profile, string action, string reason, string? reference) =>
        new(Guid.NewGuid(), Guid.NewGuid(), _clock.GetUtcNow(), actor, profile?.BranchId, profile?.RegisterId, action, reason, reference);

    private static UserSummary Summary(UserAccount user) => new(user.Id, user.Username, user.DisplayName, user.Role, user.Active);

    public static string NormalizeUsername(string username)
    {
        var value = (username ?? "").Trim().ToLowerInvariant();
        if (!Regex.IsMatch(value, "^[a-z0-9][a-z0-9._-]{2,39}$", RegexOptions.CultureInvariant))
            throw new PosException("validation", "El usuario debe tener de 3 a 40 caracteres: letras sin tildes, números, punto, guion o guion bajo.");
        return value;
    }

    public static void ValidatePassword(string password)
    {
        if (password is null || password.Length is < 12 or > 128 || string.IsNullOrWhiteSpace(password))
            throw new PosException("validation", "La contraseña debe tener entre 12 y 128 caracteres y no puede contener solo espacios.");
    }

    private static string Required(string value, string field, int max)
    {
        value = (value ?? "").Trim();
        if (value.Length == 0 || value.Length > max || value.Any(char.IsControl))
            throw new PosException("validation", $"Revisa {field}: es obligatorio y admite hasta {max} caracteres sin controles.");
        return value;
    }

    private static SettingsRequest ValidateSettings(SettingsRequest request)
    {
        var country = Required(request.CountryCode, "país", 2).ToUpperInvariant();
        var currency = Required(request.CurrencyCode, "moneda", 3).ToUpperInvariant();
        if (!Regex.IsMatch(country, "^[A-Z]{2}$") || !Regex.IsMatch(currency, "^[A-Z]{3}$"))
            throw new PosException("validation", "Usa un código de país de dos letras y uno de moneda de tres letras.");
        if (request.CurrencyScale is < 0 or > 4)
            throw new PosException("validation", "La escala monetaria debe estar entre 0 y 4 decimales.");
        if (request.InactivityMinutes is < 1 or > 120)
            throw new PosException("validation", "El bloqueo por inactividad debe estar entre 1 y 120 minutos.");
        var zone = Required(request.TimeZoneId, "zona horaria", 100);
        try { _ = TimeZoneInfo.FindSystemTimeZoneById(zone); }
        catch (TimeZoneNotFoundException) { throw new PosException("validation", "La zona horaria no existe en este equipo. Usa, por ejemplo, America/Bogota."); }
        catch (InvalidTimeZoneException) { throw new PosException("validation", "La zona horaria no es válida en este equipo."); }
        return request with
        {
            StoreName = Required(request.StoreName, "nombre de tienda", 100),
            BranchName = Required(request.BranchName, "sucursal", 80),
            RegisterName = Required(request.RegisterName, "caja", 80),
            TerminalName = Required(request.TerminalName, "terminal", 80),
            CountryCode = country, CurrencyCode = currency, TimeZoneId = zone
        };
    }
}
