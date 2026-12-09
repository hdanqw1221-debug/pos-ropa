using PosRopa.Domain;

namespace PosRopa.Application;

public sealed partial class PosService
{
    // El conteo y el libro deben corresponder al mismo corte, también en un cierre
    // hecho por el propio cajero. Un supervisor no puede omitir esta comprobación.
    private static void ValidateCurrentShiftCount(IPosData data, ShiftRecord shift, CashCount count)
    {
        if (count.ShiftId != shift.Id || count.UserId != shift.UserId)
            throw new PosException("count", "El conteo debe pertenecer al turno y a su cajero original.");
        if (LatestShiftCount(data, shift.Id)?.Id != count.Id)
            throw new PosException("count_superseded", "Existe un conteo posterior. Actualiza y revisa el último antes de cerrar.");
        if (count.Revision is null || count.LedgerVersion != ShiftLedgerVersion(data, shift.Id))
            throw new PosException("count_stale", "Hubo movimientos después del conteo o falta su revisión. Registra un nuevo conteo antes de cerrar.");
    }
}
