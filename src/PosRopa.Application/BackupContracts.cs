using PosRopa.Domain;

namespace PosRopa.Application;

public sealed record BackupPlan(bool Enabled, string Directory, int IntervalHours, int KeepCount, Guid AuthorizedBy);
public sealed record DenominationCount(long ValueMinor, int Quantity);
public sealed partial class PosService
{
    public (CommercePolicy Policy, IReadOnlyList<TaxRule> Taxes) GetCommerceConfiguration()
    {
        lock (_gate) return store.Read(data => { Require(data, Permissions.SettingsManage); return (Policy(data), (IReadOnlyList<TaxRule>)(System.Text.Json.JsonSerializer.Deserialize<TaxRule[]>(data.GetSetting("commerce.taxes") ?? "[]") ?? [])); });
    }
    public BackupPlan? GetBackupPlan()
    {
        lock (_gate) return store.Read(data => { Require(data, Permissions.Backup); return System.Text.Json.JsonSerializer.Deserialize<BackupPlan>(data.GetSetting("backup.plan") ?? "null"); });
    }
    public void SaveBackupPlan(bool enabled, string directory, int intervalHours, int keepCount)
    {
        if (intervalHours is < 1 or > 8760 || keepCount is < 1 or > 3650) throw new PosException("validation", "Intervalo: 1–8760 horas; retención: 1–3650 copias.");
        directory = Path.GetFullPath(Required(directory, "carpeta de respaldos", 500));
        lock (_gate) store.Write(data =>
        {
            var actor = Require(data, Permissions.Backup); Require(data, Permissions.SettingsManage);
            data.SetSetting("backup.plan", System.Text.Json.JsonSerializer.Serialize(new BackupPlan(enabled, directory, intervalHours, keepCount, actor.Id)));
            data.SetSetting("backup.next", _clock.GetUtcNow().ToString("O"));
            data.AddAudit(Event(actor.Id, data.GetProfile(), "respaldo.plan_guardado", "Destino, intervalo y retención actualizados", null)); return true;
        });
    }
    public CashCount SubmitDenominationCount(Guid operationId, IReadOnlyList<DenominationCount> denominations, string reason)
    {
        if (denominations is null || denominations.Count is < 1 or > 50 || denominations.Any(item => item is null || item.ValueMinor <= 0 || item.Quantity is < 0 or > 1000000) || denominations.Select(item => item.ValueMinor).Distinct().Count() != denominations.Count)
            throw new PosException("denominations", "Registra hasta cincuenta denominaciones positivas distintas y cantidades enteras no negativas.");
        long total;
        try { total = denominations.Sum(item => checked(item.ValueMinor * item.Quantity)); }
        catch (OverflowException) { throw new PosException("amount_range", "El total de denominaciones supera el rango admitido. Revisa los valores y cantidades."); }
        return SubmitCashCount(operationId, total, System.Text.Json.JsonSerializer.Serialize(denominations), reason);
    }
    public SaleRecord ExchangeWithCredit(Guid operationId, Guid saleId, IReadOnlyList<ReturnInput> returned,
        Guid locationId, IReadOnlyList<CartLine> replacement, IReadOnlyList<TenderInput> difference, string reason)
    {
        var sale = Mutate(Permissions.Returns,
            "venta.cambio_credito", operationId, new { operationId, saleId, returned, locationId, replacement, difference, reason }, (data, actor) =>
    {
        if (!data.HasPermission(actor.Role, Permissions.Sell)) throw new PosException("forbidden", "Necesitas permiso de cobro para el cambio.");
        var original = Find<SaleRecord>(data, "sale", saleId);
        var refund = ReturnCore(data, actor, new(operationId, saleId, returned, TenderKind.StoreCredit, reason, ExchangeId: operationId));
        var draft = new SaleRequest(operationId, locationId, replacement, difference, CustomerId: original.CustomerId, ExchangeId: operationId);
        var quote = Quote(data, actor, draft); var applied = Math.Min(quote.TotalMinor, refund.TotalMinor);
        var payments = difference.ToList();
        if (applied > 0) payments.Add(new(TenderKind.StoreCredit, applied, applied, "Cambio " + refund.Number, refund.CreditId));
        return ConfirmSaleCore(data, actor, draft with { Payments = payments });
        });
        TryAutomaticSaleEffects(sale.Id); return sale;
    }
}
