using PosRopa.Domain;

namespace PosRopa.Application;

/// <summary>Historia del cliente: documentos de la sucursal y saldos/puntos compartidos por el negocio.</summary>
public sealed record CustomerWorkspaceSnapshot(CustomerRecord Customer, IReadOnlyList<SaleRecord> Sales,
    IReadOnlyList<ReturnRecord> Returns, IReadOnlyList<LayawayRecord> Layaways,
    IReadOnlyList<BalanceRecord> Balances, IReadOnlyList<BalanceEntry> BalanceHistory,
    IReadOnlyList<LoyaltyEntry> LoyaltyHistory, LoyaltyPolicy LoyaltyPolicy, bool CanManageLoyalty);

/// <summary>Importes enteros en unidades menores: gasto requerido por punto y crédito recibido por cada punto canjeado.</summary>
public sealed record LoyaltyPolicy(bool Enabled = true, long SpendMinorPerPoint = 10000, long CreditMinorPerPoint = 1);

public sealed partial class PosService
{
    private static LoyaltyPolicy EffectiveLoyaltyPolicy(IPosData data)
    {
        var policy = Policy(data);
        return new(policy.LoyaltyEnabled, policy.LoyaltySpendMinorPerPoint ?? checked((long)(100 * CatalogRules.Factor(data.GetProfile()!.CurrencyScale))), policy.LoyaltyCreditMinorPerPoint);
    }

    /// <summary>Cambia únicamente fidelización; conserva impuestos y las demás políticas comerciales.</summary>
    public LoyaltyPolicy SaveLoyaltyPolicy(Guid operationId, LoyaltyPolicy policy) => Mutate(Permissions.SettingsManage, "fidelidad.politica", operationId, policy, (data, actor) =>
    {
        if (policy is null || policy.SpendMinorPerPoint <= 0 || policy.CreditMinorPerPoint is <= 0 or > long.MaxValue / 1_000_000)
            throw new PosException("validation", "El gasto por punto y el crédito por punto deben ser positivos y estar dentro del rango permitido.");
        var current = Policy(data);
        data.SaveState("policy", Guid.Empty, current with { LoyaltyEnabled = policy.Enabled, LoyaltySpendMinorPerPoint = policy.SpendMinorPerPoint, LoyaltyCreditMinorPerPoint = policy.CreditMinorPerPoint });
        return policy;
    });

    /// <summary>Consulta autorizada y coherente; nunca devuelve costos si el operador no puede consultarlos.</summary>
    public CustomerWorkspaceSnapshot GetCustomerWorkspace(Guid customerId)
    {
        lock (_gate) return store.Read(data =>
        {
            var actor = Require(data, Permissions.CustomersManage);
            var customer = Find<CustomerRecord>(data, "customer", customerId);
            var branch = data.GetProfile()!.BranchId;
            var locations = data.ListLocations().Where(item => item.BranchId == branch).Select(item => item.Id).ToHashSet();
            var sales = data.ListState<SaleRecord>("sale").Where(item => item.CustomerId == customerId && item.BranchId == branch)
                .OrderByDescending(item => item.OccurredUtc).Select(item => ProtectResult(data, actor, item)).ToArray();
            var saleIds = sales.Select(item => item.Id).ToHashSet();
            var refunds = data.ListState<ReturnRecord>("return").Where(item => saleIds.Contains(item.SaleId))
                .OrderByDescending(item => item.OccurredUtc).Select(item => ProtectResult(data, actor, item)).ToArray();
            var layaways = data.ListState<LayawayRecord>("layaway").Where(item => item.CustomerId == customerId && locations.Contains(item.LocationId))
                .OrderByDescending(item => item.CreatedUtc).Select(item => ProtectResult(data, actor, item)).ToArray();
            var balances = data.ListState<BalanceRecord>("balance").Where(item => item.CustomerId == customerId).OrderByDescending(item => item.CreatedUtc).ToArray();
            var balanceIds = balances.Select(item => item.Id).ToHashSet();
            return new CustomerWorkspaceSnapshot(customer, sales, refunds, layaways, balances,
                data.ListState<BalanceEntry>("balance.entry").Where(item => balanceIds.Contains(item.BalanceId)).OrderByDescending(item => item.OccurredUtc).ToArray(),
                data.ListState<LoyaltyEntry>("loyalty").Where(item => item.CustomerId == customerId).OrderByDescending(item => item.OccurredUtc).ToArray(),
                EffectiveLoyaltyPolicy(data), data.HasPermission(actor.Role, Permissions.SettingsManage));
        });
    }

    /// <summary>Historia de un saldo localizado previamente por código exacto, sin enumerar otros códigos.</summary>
    public IReadOnlyList<BalanceEntry> ListBalanceHistory(Guid balanceId)
    {
        lock (_gate) return store.Read(data =>
        {
            Require(data, Permissions.Sell); Find<BalanceRecord>(data, "balance", balanceId);
            return data.ListState<BalanceEntry>("balance.entry").Where(item => item.BalanceId == balanceId)
                .OrderByDescending(item => item.OccurredUtc).ToArray();
        });
    }
}
