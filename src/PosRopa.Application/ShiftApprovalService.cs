using PosRopa.Domain;

namespace PosRopa.Application;

public sealed record PendingShiftClosure(Guid ShiftId, Guid CountId, Guid CountedByUserId, string OperatorName,
    string RegisterName, DateOnly BusinessDate, long CountedMinor, long ExpectedMinor, long DifferenceMinor,
    long LedgerVersion, bool RequiresRecount);

public sealed partial class PosService
{
    // Los documentos y asientos son inmutables; esta revisión aumenta con cada modificación financiera del turno,
    // incluso cuando dos operaciones comparten UTC o una venta no recibe efectivo.
    private static long ShiftLedgerVersion(IPosData data, Guid shiftId) => checked(
        (long)data.ListState<CashEntry>("cash").Count(entry => entry.ShiftId == shiftId) +
        data.ListState<SaleRecord>("sale").Count(sale => sale.ShiftId == shiftId) +
        data.ListState<ReturnRecord>("return").Count(document => document.ShiftId == shiftId));
    private static CashCount? LatestShiftCount(IPosData data, Guid shiftId) => data.ListState<CashCount>("count")
        .Where(count => count.ShiftId == shiftId).OrderByDescending(count => count.Revision ?? 0)
        .ThenByDescending(count => count.OccurredUtc).ThenByDescending(count => count.Id).FirstOrDefault();

    /// <summary>Presenta conteos de la caja actual para revisión de un supervisor, sin dar acceso a otras cajas.</summary>
    public IReadOnlyList<PendingShiftClosure> GetPendingShiftClosures()
    {
        lock (_gate) return store.Read(data =>
        {
            Require(data, Permissions.CashClose); Require(data, Permissions.CashMove);
            var profile = data.GetProfile()!;
            return data.ListState<ShiftRecord>("shift").Where(shift => shift.RegisterId == profile.RegisterId && shift.ClosedUtc is null)
                .Select(shift =>
                {
                    var count = LatestShiftCount(data, shift.Id); if (count is null) return null;
                    var version = ShiftLedgerVersion(data, shift.Id); var expected = Expected(data, shift);
                    return new PendingShiftClosure(shift.Id, count.Id, count.UserId, data.GetUser(shift.UserId)?.DisplayName ?? shift.UserId.ToString(),
                        profile.RegisterName, shift.BusinessDate, count.CountedMinor, expected, checked(count.CountedMinor - expected), version,
                        count.LedgerVersion != version || count.Revision is null || count.UserId != shift.UserId);
                }).OfType<PendingShiftClosure>().ToArray();
        });
    }

    /// <summary>Autoriza y cierra un turno contado por su cajero, conservando identidades de quien contó y quien aprueba.</summary>
    /// <param name="operationId">ID estable para repetir exactamente una aprobación tras respuesta perdida.</param>
    /// <param name="shiftId">Turno abierto de la caja y sucursal del contexto autorizado.</param>
    /// <param name="countId">Último conteo inmutable, registrado por el dueño del turno.</param>
    /// <param name="expectedLedgerVersion">Revisión financiera presentada al supervisor; debe coincidir con el conteo y la base.</param>
    /// <param name="reason">Motivo obligatorio que queda unido al cierre y su auditoría.</param>
    /// <returns>Turno cerrado con conteo, diferencia y autorizador históricos.</returns>
    /// <exception cref="PosException">Permisos insuficientes, otra caja, turno cerrado, reconteo o movimientos posteriores al conteo.</exception>
    /// <remarks>Aprobación y bloqueo de operaciones posteriores comparten una transacción con ventas, reembolsos y abonos.</remarks>
    public ShiftRecord ApproveAndCloseShift(Guid operationId, Guid shiftId, Guid countId, long expectedLedgerVersion, string reason) =>
        Mutate(Permissions.CashMove, "caja.cierre_aprobado", operationId, new { operationId, shiftId, countId, expectedLedgerVersion, reason }, (data, actor) =>
        {
            reason = Required(reason, "motivo de autorización", 200);
            var profile = data.GetProfile()!; var shift = Find<ShiftRecord>(data, "shift", shiftId);
            if (shift.RegisterId != profile.RegisterId || !data.ListTerminals().Any(terminal => terminal.RegisterId == shift.RegisterId && terminal.BranchId == profile.BranchId))
                throw new PosException("forbidden", "La aprobación corresponde a la caja y sucursal de la sesión actual.");
            if (shift.ClosedUtc is not null) throw new PosException("shift_closed", "El turno ya está cerrado. Consulta su comprobante; no lo vuelvas a cerrar.");
            var count = Find<CashCount>(data, "count", countId);
            if (count.ShiftId != shift.Id || count.UserId != shift.UserId) throw new PosException("count", "El conteo debe pertenecer al turno y a su cajero original.");
            if (LatestShiftCount(data, shift.Id)?.Id != countId) throw new PosException("count_superseded", "Existe un conteo posterior. Actualiza y revisa el último antes de autorizar.");
            var version = ShiftLedgerVersion(data, shift.Id);
            if (count.Revision is null || count.LedgerVersion != version || expectedLedgerVersion != version)
                throw new PosException("count_stale", "Hubo movimientos después del conteo o falta su revisión. El cajero debe registrar un nuevo conteo antes de aprobar.");
            var closed = shift with { ClosedUtc = _clock.GetUtcNow(), CountedMinor = count.CountedMinor, ExpectedMinor = Expected(data, shift),
                CloseReason = reason, ApprovedByUserId = actor.Id, ApprovalReason = reason, ApprovalCountId = count.Id };
            data.SaveState("shift", shift.Id, closed);
            FreezeShiftClosureSnapshot(data, closed);
            data.AddAudit(Event(actor.Id, profile, "caja.autorizacion_cierre", reason, countId.ToString()) with { OperationId = operationId });
            return closed;
        }, additionalPermission: Permissions.CashClose);
}
