using PosRopa.Domain;

namespace PosRopa.Application;

public sealed partial class PosService
{
    /// <summary>Edita o desactiva un proveedor conservando la identidad usada por los pedidos históricos.</summary>
    public SupplierRecord UpdateSupplier(Guid operationId, SupplierRecord supplier)
    {
        lock (_gate) return store.Write(data =>
        {
            var actor = Require(data, Permissions.InventoryAdjust);
            return InventoryOnce(data, actor.Id, operationId, "supplier.update", supplier, () =>
            {
                if (supplier is null || !data.ListSuppliers().Any(item => item.Id == supplier.Id))
                    throw new PosException("supplier_missing", "El proveedor no existe.");
                var name = CatalogRules.Text(supplier.Name, "Proveedor", 150);
                if (data.ListSuppliers().Any(item => item.Id != supplier.Id && item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    throw new PosException("duplicate_supplier", "Ya existe otro proveedor con ese nombre.");
                var result = supplier with { Name = name, Reference = CatalogRules.Text(supplier.Reference, "Referencia", 80, false),
                    Phone = CatalogRules.Text(supplier.Phone, "Teléfono", 80, false), Email = CatalogRules.Text(supplier.Email, "Correo", 150, false) };
                data.SaveSupplier(result);
                InventoryAudit(data, actor.Id, operationId, "compras.proveedor_actualizado", "Datos y estado del proveedor actualizados", result.Id.ToString());
                return result;
            });
        });
    }
}
