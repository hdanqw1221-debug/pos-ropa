namespace PosRopa.Domain;

public enum UserRole { Administrator, Supervisor, Cashier, Inventory }

/// <summary>Acciones estables comprobadas por los casos de uso, además de la interfaz.</summary>
public static class Permissions
{
    public const string UsersManage = "usuarios.administrar";
    public const string SettingsManage = "configuracion.administrar";
    public const string AuditRead = "auditoria.consultar";
    public const string CatalogManage = "catalogo.administrar";
    public const string CostsRead = "costos.consultar";
    public const string Sell = "ventas.cobrar";
    public const string Discount = "ventas.descontar";
    public const string DrawerOpen = "cajon.abrir";
    public const string Returns = "ventas.devolver";
    public const string CashMove = "caja.mover";
    public const string CashClose = "caja.cerrar";
    public const string InventoryAdjust = "inventario.ajustar";
    public const string Backup = "respaldos.crear";
    public const string Restore = "respaldos.restaurar";
    public const string IntegrationsManage = "integraciones.administrar";
    public const string CustomersManage = "clientes.administrar";
    public const string ReportsRead = "reportes.consultar";

    public static readonly IReadOnlyList<string> All = Array.AsReadOnly(new[]
    {
        UsersManage, SettingsManage, AuditRead, CatalogManage, CostsRead, Sell,
        Discount, DrawerOpen, Returns, CashMove, CashClose, InventoryAdjust,
        Backup, Restore, IntegrationsManage, CustomersManage, ReportsRead
    });

    public static IReadOnlyList<string> ForRole(UserRole role) => role switch
    {
        UserRole.Administrator => All,
        UserRole.Supervisor => Array.AsReadOnly(new[] { CostsRead, Sell, Discount, DrawerOpen, Returns, CashMove, CashClose, InventoryAdjust, CustomersManage, ReportsRead }),
        UserRole.Cashier => Array.AsReadOnly(new[] { Sell, CashClose, CustomersManage }),
        UserRole.Inventory => Array.AsReadOnly(new[] { CatalogManage, CostsRead, InventoryAdjust }),
        _ => Array.Empty<string>()
    };

    public static string RoleLabel(UserRole role) => role switch
    {
        UserRole.Administrator => "Administrador",
        UserRole.Supervisor => "Supervisor",
        UserRole.Cashier => "Cajero",
        UserRole.Inventory => "Inventario",
        _ => "Sin rol"
    };
}

/// <summary>Error recuperable con código estable y mensaje para el operador.</summary>
public sealed class PosException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
