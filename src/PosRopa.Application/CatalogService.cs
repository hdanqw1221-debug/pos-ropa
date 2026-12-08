using System.Globalization;
using System.Text.RegularExpressions;
using System.Text.Json;
using PosRopa.Domain;

namespace PosRopa.Application;

public sealed partial class PosService
{
    private readonly Dictionary<Guid, PendingCatalogImport> _catalogPreviews = [];

    public LabelSettings GetLabelSettings()
    {
        lock (_gate) return store.Read(data =>
        {
            RequireCatalogManager(data);
            try
            {
                var value = data.GetSetting("catalog.labels.v1");
                var settings = value is null ? new LabelSettings() : JsonSerializer.Deserialize<LabelSettings>(value) ?? new LabelSettings();
                settings.EnsureValid(); return settings;
            }
            catch (JsonException) { return new LabelSettings(); }
            catch (PosException) { return new LabelSettings(); }
        });
    }

    public void SaveLabelSettings(LabelSettings settings)
    {
        settings.EnsureValid();
        lock (_gate) store.Write(data =>
        {
            var actor = RequireCatalogManager(data);
            data.SetSetting("catalog.labels.v1", JsonSerializer.Serialize(settings));
            data.AddAudit(Event(actor.Id, data.GetProfile(), "catalogo.formato_etiqueta_guardado", "Dimensiones, densidad y campos guardados", null));
            return true;
        });
    }

    /// <summary>Consulta modelos y variantes; el costo solo se presenta con costos.consultar.</summary>
    public IReadOnlyList<CatalogItem> SearchCatalog(string query = "", bool includeArchived = false)
    {
        query = CatalogRules.Text(query, "Búsqueda", 200, false);
        lock (_gate) return store.Read(data =>
        {
            var actor = RequireCatalogReader(data);
            var scale = data.GetProfile()!.CurrencyScale;
            var showCost = data.HasPermission(actor.Role, Permissions.CostsRead);
            var key = CatalogRules.SearchKey(query);
            return data.GetCatalog().Where(entry => (includeArchived || entry.Product.Active && entry.Variant.Active) &&
                CatalogRules.SearchKey(string.Join(" ", entry.Product.Reference, entry.Product.Name, entry.Product.Category,
                    entry.Product.Brand, entry.Product.Collection, entry.Product.Season, entry.Variant.Sku,
                    entry.Variant.Size, entry.Variant.Color, string.Join(" ", entry.Barcodes.Select(code => code.Code)))).Contains(key, StringComparison.Ordinal))
                .Select(entry => Item(entry, scale, showCost)).ToList().AsReadOnly();
        });
    }

    public CatalogItem? ResolveBarcode(string code)
    {
        lock (_gate) return store.Read(data =>
        {
            var actor = RequireCatalogReader(data);
            var entry = data.GetCatalog().SingleOrDefault(entry => entry.Product.Active && entry.Variant.Active && entry.Barcodes.Any(barcode => barcode.Code == code));
            return entry is null ? null : Item(entry, data.GetProfile()!.CurrencyScale, data.HasPermission(actor.Role, Permissions.CostsRead));
        });
    }

    /// <summary>Crea una matriz completa o agrega combinaciones a un modelo existente de forma atómica.</summary>
    /// <remarks>Genera SKU y Code128 estables a partir de referencia, talla y color; los conflictos revierten toda la matriz.</remarks>
    public IReadOnlyList<CatalogItem> CreateMatrix(MatrixRequest request, Guid? existingProductId = null, long expectedProductVersion = 0)
    {
        lock (_gate) return store.Write(data =>
        {
            var actor = RequireCatalogManager(data, costs: true);
            var catalog = data.GetCatalog();
            var draft = ValidateProduct(request.Product);
            var product = existingProductId is Guid id ? data.GetProduct(id) ?? throw NotFound() : NewProduct(draft);
            if (existingProductId is not null)
            {
                CheckVersion(product.Version, expectedProductVersion);
                if (draft != Draft(product)) throw new PosException("validation", "Guarda primero los cambios del modelo antes de agregar una matriz.");
            }
            else if (catalog.Any(entry => entry.Product.Reference.Equals(draft.Reference, StringComparison.OrdinalIgnoreCase)))
                throw new PosException("duplicate_reference", "Esa referencia ya existe. Selecciona el modelo para agregar tallas y colores.");
            var sizes = Values(request.Sizes, "Tallas", 20);
            var colors = Values(request.Colors, "Colores", 40);
            var additions = new List<CatalogEntry>();
            var scale = data.GetProfile()!.CurrencyScale;
            for (var order = 0; order < sizes.Count; order++)
            foreach (var color in colors)
            {
                var sku = CatalogRules.Identifier($"{product.Reference}-{CatalogRules.SkuPart(sizes[order])}-{CatalogRules.SkuPart(color)}", "SKU generado");
                var variantDraft = new VariantDraft(sku, sizes[order], order, color, "prenda", request.Price, request.InitialCost,
                    request.MinimumStock, request.TaxProfile, [new(sku, BarcodeKind.Code128)]);
                additions.Add(ValidateVariant(product, Guid.NewGuid(), 0, variantDraft, scale));
            }
            EnsureUnique([.. catalog, .. additions]);
            if (existingProductId is null) data.InsertProduct(product);
            foreach (var entry in additions) { data.InsertVariant(entry.Variant); data.ReplaceBarcodes(entry.Variant.Id, entry.Barcodes); }
            data.AddAudit(Event(actor.Id, data.GetProfile(), "catalogo.matriz_creada", $"{additions.Count} variantes creadas", product.Id.ToString()));
            return additions.Select(entry => Item(entry, scale, true)).ToList().AsReadOnly();
        });
    }

    public void SaveProduct(Guid productId, long expectedVersion, ProductDraft draft)
    {
        lock (_gate) store.Write(data =>
        {
            var actor = RequireCatalogManager(data);
            var current = data.GetProduct(productId) ?? throw NotFound();
            CheckVersion(current.Version, expectedVersion);
            var valid = ValidateProduct(draft);
            var next = current with { Reference = valid.Reference, Name = valid.Name, Category = valid.Category,
                Brand = valid.Brand, Collection = valid.Collection, Season = valid.Season, ImageKey = valid.ImageKey, Version = current.Version + 1 };
            var catalog = data.GetCatalog();
            if (catalog.Any(entry => entry.Product.Id != productId && entry.Product.Reference.Equals(next.Reference, StringComparison.OrdinalIgnoreCase)))
                throw new PosException("duplicate_reference", "Esa referencia pertenece a otro modelo.");
            data.UpdateProduct(next, expectedVersion);
            data.AddAudit(Event(actor.Id, data.GetProfile(), "catalogo.modelo_actualizado", "Datos del modelo actualizados", productId.ToString()));
            return true;
        });
    }

    /// <summary>Actualiza precio, atributos y todos los códigos sin perder el ID de variante ni referencias históricas.</summary>
    public void SaveVariant(Guid variantId, long expectedVersion, VariantDraft draft)
    {
        lock (_gate) store.Write(data =>
        {
            var actor = RequireCatalogManager(data, costs: true);
            var catalog = data.GetCatalog();
            var current = catalog.SingleOrDefault(entry => entry.Variant.Id == variantId) ?? throw NotFound();
            CheckVersion(current.Variant.Version, expectedVersion);
            var next = ValidateVariant(current.Product, variantId, current.Variant.Version + 1, draft, data.GetProfile()!.CurrencyScale);
            EnsureUnique(catalog.Where(entry => entry.Variant.Id != variantId).Append(next));
            data.UpdateVariant(next.Variant, expectedVersion); data.ReplaceBarcodes(variantId, next.Barcodes);
            data.AddAudit(Event(actor.Id, data.GetProfile(), "catalogo.variante_actualizada", "Variante y códigos actualizados", variantId.ToString()));
            return true;
        });
    }

    public void SetCatalogActive(Guid id, bool product, long expectedVersion, bool active, string reason)
    {
        reason = CatalogRules.Text(reason, "Motivo", 200);
        lock (_gate) store.Write(data =>
        {
            var actor = RequireCatalogManager(data);
            if (product)
            {
                var current = data.GetProduct(id) ?? throw NotFound(); CheckVersion(current.Version, expectedVersion);
                data.UpdateProduct(current with { Active = active, Version = current.Version + 1 }, expectedVersion);
            }
            else
            {
                var current = data.GetCatalog().SingleOrDefault(entry => entry.Variant.Id == id)?.Variant ?? throw NotFound();
                CheckVersion(current.Version, expectedVersion);
                data.UpdateVariant(current with { Active = active, Version = current.Version + 1 }, expectedVersion);
            }
            data.AddAudit(Event(actor.Id, data.GetProfile(), active ? "catalogo.reactivado" : "catalogo.archivado", reason, id.ToString()));
            return true;
        });
    }

    public void AttachProductImage(Guid productId, long expectedVersion, string sourcePath)
    {
        lock (_gate)
        {
            store.Read(data => { RequireCatalogManager(data); CheckVersion((data.GetProduct(productId) ?? throw NotFound()).Version, expectedVersion); return true; });
            var key = (images ?? throw new PosException("image_store", "El almacén de imágenes no está configurado.")).Save(sourcePath);
            store.Write(data =>
            {
                var actor = RequireCatalogManager(data);
                var current = data.GetProduct(productId) ?? throw NotFound(); CheckVersion(current.Version, expectedVersion);
                data.UpdateProduct(current with { ImageKey = key, Version = current.Version + 1 }, expectedVersion);
                data.AddAudit(Event(actor.Id, data.GetProfile(), "catalogo.imagen_actualizada", "Imagen del modelo actualizada", productId.ToString()));
                return true;
            });
        }
    }

    public IReadOnlyList<CatalogItem> GetCatalogForExport()
    {
        lock (_gate) return store.Write(data =>
        {
            var actor = RequireCatalogManager(data, costs: true);
            var items = data.GetCatalog().Select(entry => Item(entry, data.GetProfile()!.CurrencyScale, true)).ToList().AsReadOnly();
            data.AddAudit(Event(actor.Id, data.GetProfile(), "catalogo.exportacion_preparada", $"{items.Count} variantes preparadas para exportar", null));
            return items;
        });
    }

    public IReadOnlyList<LabelData> GetLabels(IReadOnlyList<Guid> variantIds, string? preferredCode = null)
    {
        lock (_gate) return store.Read(data =>
        {
            RequireCatalogManager(data);
            if (variantIds.Count is < 1 or > 500) throw new PosException("validation", "Selecciona de 1 a 500 variantes para etiquetas.");
            var profile = data.GetProfile()!;
            var all = data.GetCatalog().ToDictionary(entry => entry.Variant.Id);
            return variantIds.Select(id =>
            {
                if (!all.TryGetValue(id, out var entry) || !entry.Product.Active || !entry.Variant.Active || entry.Barcodes.Count == 0)
                    throw new PosException("validation", "Las etiquetas requieren variantes activas con al menos un código.");
                var barcode = preferredCode is null ? entry.Barcodes[0] : entry.Barcodes.SingleOrDefault(code => code.Code == preferredCode)
                    ?? throw new PosException("validation", "El código seleccionado ya no pertenece a esta variante.");
                return new LabelData(entry.Product.Name, entry.Variant.Sku, entry.Variant.Size, entry.Variant.Color,
                    entry.Variant.PriceMinor / CatalogRules.Factor(profile.CurrencyScale), profile.CurrencyCode, profile.CurrencyScale, barcode);
            }).ToList().AsReadOnly();
        });
    }

    private UserAccount RequireCatalogManager(IPosData data, bool costs = false)
    {
        var actor = Require(data, Permissions.CatalogManage);
        if (costs && !data.HasPermission(actor.Role, Permissions.CostsRead))
            throw new PosException("forbidden", "Se necesita permiso de costos para modificar o exportar precios de costo.");
        return actor;
    }
    private UserAccount RequireCatalogReader(IPosData data)
    {
        var actor = Require(data);
        if (!data.HasPermission(actor.Role, Permissions.CatalogManage) && !data.HasPermission(actor.Role, Permissions.Sell))
            throw new PosException("forbidden", "Tu usuario no tiene permiso para consultar el catálogo.");
        return actor;
    }
    private static PosException NotFound() => new("catalog_not_found", "El modelo o variante ya no existe. Actualiza el catálogo.");
    private static void CheckVersion(long actual, long expected)
    {
        if (actual != expected) throw new PosException("catalog_changed", "El catálogo cambió. Actualiza la pantalla antes de guardar.");
    }
    private static ProductDraft ValidateProduct(ProductDraft draft)
    {
        var key = string.IsNullOrWhiteSpace(draft.ImageKey) ? null : draft.ImageKey;
        if (key is not null && !Regex.IsMatch(key, @"\A[a-f0-9]{64}\.(png|jpg)\z"))
            throw new PosException("validation", "Imagen: selecciona un archivo desde el catálogo; no se admiten rutas externas.");
        return new(CatalogRules.Identifier(draft.Reference, "Referencia", 40), CatalogRules.Text(draft.Name, "Producto", 120),
            CatalogRules.Text(draft.Category, "Categoría", required: false), CatalogRules.Text(draft.Brand, "Marca", required: false),
            CatalogRules.Text(draft.Collection, "Colección", required: false), CatalogRules.Text(draft.Season, "Temporada", required: false), key);
    }
    private static ProductDraft Draft(ProductRecord product) => new(product.Reference, product.Name, product.Category, product.Brand, product.Collection, product.Season, product.ImageKey);
    private static ProductRecord NewProduct(ProductDraft draft) => new(Guid.NewGuid(), draft.Reference, draft.Name, draft.Category, draft.Brand, draft.Collection, draft.Season, draft.ImageKey, true, 0);
    private static IReadOnlyList<string> Values(IReadOnlyList<string> values, string field, int maxLength)
    {
        if (values.Count is < 1 or > 20) throw new PosException("validation", $"{field}: indica entre 1 y 20 valores.");
        var normalized = values.Select(value => CatalogRules.Text(value, field, maxLength)).ToList();
        if (normalized.Distinct(StringComparer.OrdinalIgnoreCase).Count() != normalized.Count)
            throw new PosException("validation", $"{field}: elimina valores repetidos.");
        return normalized;
    }
    private static CatalogEntry ValidateVariant(ProductRecord product, Guid id, long version, VariantDraft draft, int scale)
    {
        if (draft.MinimumStock is < 0 or > 1_000_000 || draft.SizeOrder is < 0 or > 1000)
            throw new PosException("validation", "Mínimo: usa 0–1000000; orden de talla: usa 0–1000.");
        if (draft.Barcodes.Count is < 1 or > 10) throw new PosException("validation", "Código: asigna entre 1 y 10 códigos a la variante.");
        var codes = draft.Barcodes.Select(CatalogRules.Barcode).ToList().AsReadOnly();
        var variant = new VariantRecord(id, product.Id, CatalogRules.Identifier(draft.Sku, "SKU"), CatalogRules.Text(draft.Size, "Talla", 20),
            draft.SizeOrder, CatalogRules.Text(draft.Color, "Color", 40), CatalogRules.Text(draft.Unit, "Unidad", 20),
            CatalogRules.ToMinor(draft.Price, scale, "Precio"), CatalogRules.ToMinor(draft.InitialCost, scale, "Costo"), draft.MinimumStock,
            CatalogRules.Text(draft.TaxProfile, "Impuesto", 60), draft.Active, version);
        return new(product, variant, codes);
    }
    private static void EnsureUnique(IEnumerable<CatalogEntry> entries)
    {
        var skus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var attributes = new HashSet<(Guid ProductId, string Size, string Color)>();
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (!skus.Add(entry.Variant.Sku)) throw new PosException("duplicate_sku", $"SKU duplicado: {entry.Variant.Sku}.");
            if (!attributes.Add((entry.Product.Id, entry.Variant.Size.ToUpperInvariant(), entry.Variant.Color.ToUpperInvariant())))
                throw new PosException("duplicate_attributes", $"Talla y color repetidos para {entry.Product.Reference}: {entry.Variant.Size}, {entry.Variant.Color}.");
            foreach (var code in entry.Barcodes)
                if (!codes.Add(code.Code)) throw new PosException("duplicate_barcode", $"Código duplicado: {code.Code}.");
        }
    }
    private static CatalogItem Item(CatalogEntry entry, int scale, bool showCost) => new(entry.Product.Id, entry.Variant.Id, entry.Product.Reference,
        entry.Product.Name, entry.Product.Category, entry.Product.Brand, entry.Product.Collection, entry.Product.Season, entry.Product.ImageKey,
        entry.Product.Active, entry.Product.Version, entry.Variant.Sku, entry.Variant.Size, entry.Variant.SizeOrder, entry.Variant.Color, entry.Variant.Unit,
        entry.Variant.PriceMinor / CatalogRules.Factor(scale), showCost ? entry.Variant.InitialCostMinor / CatalogRules.Factor(scale) : null,
        entry.Variant.MinimumStock, entry.Variant.TaxProfile, entry.Variant.Active, entry.Variant.Version, entry.Barcodes);
}
