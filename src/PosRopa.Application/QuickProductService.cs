using System.Globalization;
using PosRopa.Domain;

namespace PosRopa.Application;

public sealed record QuickProductRequest(Guid OperationId, string Name, string Barcode, decimal Price,
    decimal Cost, int Quantity, Guid LocationId, string Size = "Única", string Color = "Sin color",
    string Category = "", string TaxProfile = "demo-sin-impuesto", string Reason = "Alta inicial de producto");
public sealed record QuickProductResult(CatalogItem Item, int InitialQuantity, Guid LocationId);

public sealed partial class PosService
{
    /// <summary>Crea una prenda, su código y existencias iniciales en una única transacción idempotente.</summary>
    /// <remarks>Requiere catálogo, costos e inventario también al recuperar un resultado anterior.</remarks>
    public QuickProductResult CreateQuickProduct(QuickProductRequest request)
    {
        if (request is null) throw new PosException("validation", "Completa los datos del producto.");
        lock (_gate) return store.Write(data =>
        {
            var actor = RequireCatalogManager(data, costs: true);
            Require(data, Permissions.InventoryAdjust);
            return InventoryOnce(data, actor.Id, request.OperationId, "catalog.quick-create", request, () =>
            {
                var profile = data.GetProfile()!;
                InventoryLocationInBranch(data, request.LocationId);
                if (request.Quantity is < 0 or > 1_000_000)
                    throw new PosException("validation", "La existencia inicial debe estar entre cero y un millón de unidades.");
                var reason = CatalogRules.Text(request.Reason, "Motivo", 500);
                var reference = "P" + request.OperationId.ToString("N")[..12].ToUpperInvariant();
                var barcode = string.IsNullOrEmpty(request.Barcode)
                    ? "20" + (ulong.Parse(request.OperationId.ToString("N")[..12], NumberStyles.HexNumber, CultureInfo.InvariantCulture) % 10_000_000_000UL).ToString("D10", CultureInfo.InvariantCulture)
                    : request.Barcode;
                var product = NewProduct(ValidateProduct(new(reference, request.Name, request.Category)));
                var entry = ValidateVariant(product, Guid.NewGuid(), 0, new(reference, request.Size, 0, request.Color,
                    "prenda", request.Price, request.Cost, 0, request.TaxProfile, [new(barcode, BarcodeKind.Code128)]), profile.CurrencyScale);
                var catalog = data.GetCatalog();
                if (catalog.Any(existing => existing.Product.Reference.Equals(reference, StringComparison.OrdinalIgnoreCase)))
                    throw new PosException("duplicate_reference", "La referencia generada ya existe. Revisa el catálogo.");
                EnsureUnique(catalog.Append(entry));
                data.InsertProduct(product); data.InsertVariant(entry.Variant); data.ReplaceBarcodes(entry.Variant.Id, entry.Barcodes);
                var costMicros = InventoryCost.FromAmount(request.Cost, profile.CurrencyScale);
                if (request.Quantity > 0)
                    data.ApplyStockMovement(InventoryMovement(request.OperationId, entry.Variant.Id, request.LocationId,
                        InventoryCondition.Salable, request.Quantity, 0, 0, costMicros,
                        true, "opening", reason, product.Reference, actor.Id, profile.BranchId), 0);
                InventoryAudit(data, actor.Id, request.OperationId, "catalogo.alta_rapida", reason, entry.Variant.Id.ToString());
                return new QuickProductResult(Item(entry, profile.CurrencyScale, true), request.Quantity, request.LocationId);
            });
        });
    }
}
