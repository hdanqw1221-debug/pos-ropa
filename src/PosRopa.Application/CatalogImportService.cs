using System.Globalization;
using System.Text.RegularExpressions;
using PosRopa.Domain;

namespace PosRopa.Application;

public sealed partial class PosService
{
    private sealed record PlannedVariant(int Row, CatalogEntry Entry, long? PreviousVersion);
    private sealed record PlannedProduct(ProductRecord Product, long? PreviousVersion);
    private sealed record PendingCatalogImport(Guid UserId, Guid SecurityStamp, long Timestamp, long Revision,
        string Currency, int Scale, IReadOnlyList<PlannedProduct> Products, IReadOnlyList<PlannedVariant> Variants);

    /// <summary>Valida un archivo sin escribir catálogo; conserva un plan privado asociado a la sesión.</summary>
    public CatalogImportPreview PreviewCatalogImport(CatalogFileData file, CatalogImportMode mode)
    {
        if (!Enum.IsDefined(mode)) throw new PosException("validation", "Elige un modo de importación válido.");
        lock (_gate)
        {
            _catalogPreviews.Clear();
            return store.Read(data =>
            {
                var actor = RequireCatalogManager(data, costs: true);
                var profile = data.GetProfile()!;
                var catalog = data.GetCatalog();
                var issues = file.Issues.ToList();
                if (file.Rows.Count is < 1 or > 5000) issues.Add(new(0, "archivo", "El lote debe contener entre 1 y 5000 filas."));
                var rows = new List<ImportPreviewRow>();
                var products = new Dictionary<string, PlannedProduct>(StringComparer.OrdinalIgnoreCase);
                var variants = new List<PlannedVariant>();
                var inputSkus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var raw in file.Rows.Take(5000))
                {
                    var firstIssue = issues.Count;
                    string Cell(string key, string fallback = "") => raw.Cells.TryGetValue(key, out var value) ? value : fallback;
                    T Check<T>(string column, Func<T> parse, T fallback)
                    {
                        try { return parse(); }
                        catch (PosException exception) { issues.Add(new(raw.Row, column, exception.Message)); return fallback; }
                    }
                    string Text(string key, string title, int max, bool required = false) => Check(key, () => CatalogRules.Text(Cell(key), title, max, required), "");
                    var reference = Check("referencia", () => CatalogRules.Identifier(Cell("referencia"), "Referencia", 40), "");
                    var name = Text("producto", "Producto", 120, true);
                    var category = Text("categoria", "Categoría", 80);
                    var brand = Text("marca", "Marca", 80);
                    var collection = Text("coleccion", "Colección", 80);
                    var season = Text("temporada", "Temporada", 80);
                    var image = Cell("imagen");
                    if (image != "" && !Regex.IsMatch(image, @"\A[a-f0-9]{64}\.(png|jpg)\z")) issues.Add(new(raw.Row, "imagen", "Usa una clave de imagen ya cargada en la aplicación o deja la celda vacía."));
                    var productDraft = new ProductDraft(reference, name, category, brand, collection, season, image == "" ? null : image);
                    var sku = Check("sku", () => CatalogRules.Identifier(Cell("sku"), "SKU"), "");
                    var size = Text("talla", "Talla", 20, true);
                    var color = Text("color", "Color", 40, true);
                    var unit = Check("unidad", () => CatalogRules.Text(Cell("unidad", "prenda"), "Unidad", 20), "prenda");
                    var tax = Check("impuesto", () => CatalogRules.Text(Cell("impuesto", "demo-sin-impuesto"), "Impuesto", 60), "demo-sin-impuesto");
                    var order = Check("orden_talla", () => ImportInteger(Cell("orden_talla", "0"), 1000, "Orden de talla"), 0);
                    var minimum = Check("stock_minimo", () => ImportInteger(Cell("stock_minimo", "0"), 1_000_000, "Stock mínimo"), 0);
                    var price = Check("precio", () => ImportMoney(Cell("precio"), profile.CurrencyScale, "Precio"), 0m);
                    var cost = Check("costo", () => ImportMoney(Cell("costo"), profile.CurrencyScale, "Costo"), 0m);
                    var active = Check("activo", () => ImportActive(Cell("activo", "1")), true);
                    var modelActive = raw.Cells.ContainsKey("modelo_activo")
                        ? Check<bool?>("modelo_activo", () => ImportActive(Cell("modelo_activo")), true) : null;
                    var codes = Check<IReadOnlyList<BarcodeValue>>("codigo", () => ParseBarcodes(Cell("codigo"), Cell("formato", "Code128")), Array.Empty<BarcodeValue>());
                    var existing = catalog.SingleOrDefault(entry => entry.Variant.Sku.Equals(sku, StringComparison.OrdinalIgnoreCase));
                    var action = existing is null ? "Crear" : "Actualizar";
                    rows.Add(new(raw.Row, sku, name, size, color, action, price.ToString($"F{profile.CurrencyScale}", CultureInfo.InvariantCulture),
                        cost.ToString($"F{profile.CurrencyScale}", CultureInfo.InvariantCulture), Cell("codigo")));
                    if (!inputSkus.Add(sku)) issues.Add(new(raw.Row, "sku", "El SKU aparece más de una vez en este archivo."));
                    if (existing is not null && mode == CatalogImportMode.CreateOnly)
                        issues.Add(new(raw.Row, "sku", "El SKU ya existe. Habilita Crear y actualizar para modificarlo."));
                    if (issues.Count != firstIssue) continue;
                    if (!products.TryGetValue(reference, out var planned))
                    {
                        var current = catalog.FirstOrDefault(entry => entry.Product.Reference.Equals(reference, StringComparison.OrdinalIgnoreCase))?.Product;
                        if (current is not null && (Draft(current) != productDraft || modelActive is bool desired && current.Active != desired) && mode == CatalogImportMode.CreateOnly)
                        {
                            issues.Add(new(raw.Row, "producto", "El modelo existe con otros datos. Copia sus metadatos actuales o habilita actualización."));
                            continue;
                        }
                        var product = current is null ? NewProduct(productDraft) with { Active = modelActive ?? true } : current with
                        {
                            Name = name, Category = category, Brand = brand, Collection = collection, Season = season,
                            ImageKey = productDraft.ImageKey, Active = modelActive ?? current.Active, Version = current.Version + 1
                        };
                        products[reference] = planned = new(product, current?.Version);
                    }
                    else if (Draft(planned.Product) != productDraft || modelActive is bool desired && planned.Product.Active != desired)
                    {
                        issues.Add(new(raw.Row, "producto", "Las filas de una misma referencia deben tener los mismos datos de modelo.")); continue;
                    }
                    if (existing is not null && existing.Product.Id != planned.Product.Id)
                    {
                        issues.Add(new(raw.Row, "referencia", "Un SKU existente no se puede mover a otro modelo mediante importación.")); continue;
                    }
                    if (catalog.Any(entry => entry.Variant.Id != existing?.Variant.Id && entry.Product.Id == planned.Product.Id &&
                        entry.Variant.Size.Equals(size, StringComparison.OrdinalIgnoreCase) && entry.Variant.Color.Equals(color, StringComparison.OrdinalIgnoreCase)))
                    {
                        issues.Add(new(raw.Row, "talla/color", "La combinación ya pertenece a otra variante. No se intercambian atributos ocupados dentro del lote.")); continue;
                    }
                    var draft = new VariantDraft(sku, size, order, color, unit, price, cost, minimum, tax, codes, active);
                    var entry = ValidateVariant(planned.Product, existing?.Variant.Id ?? Guid.NewGuid(), (existing?.Variant.Version ?? -1) + 1, draft, profile.CurrencyScale);
                    variants.Add(new(raw.Row, entry, existing?.Variant.Version));
                }
                // Se excluyen los códigos de las variantes que serán sustituidas para permitir su actualización completa.
                var replaced = variants.Select(variant => variant.Entry.Variant.Id).ToHashSet();
                var available = catalog.Where(entry => !replaced.Contains(entry.Variant.Id)).ToList();
                foreach (var variant in variants)
                {
                    try { EnsureUnique(available.Append(variant.Entry)); available.Add(variant.Entry); }
                    catch (PosException exception)
                    {
                        var column = exception.Code switch { "duplicate_sku" => "sku", "duplicate_barcode" => "codigo", _ => "talla/color" };
                        issues.Add(new(variant.Row, column, exception.Message));
                    }
                }
                var token = Guid.NewGuid();
                if (issues.Count == 0)
                    _catalogPreviews[token] = new(actor.Id, actor.SecurityStamp, _clock.GetTimestamp(), data.GetCatalogRevision(),
                        profile.CurrencyCode, profile.CurrencyScale, products.Values.ToList().AsReadOnly(), variants.AsReadOnly());
                return new CatalogImportPreview(token, rows.AsReadOnly(), issues.AsReadOnly(), profile.CurrencyCode, profile.CurrencyScale, mode);
            });
        }
    }

    /// <summary>Confirma exactamente el lote revisado; revalida revisión, moneda, sesión y permisos dentro de la transacción.</summary>
    /// <remarks>El token y su resultado se persisten para que repetir una confirmación no duplique el lote.</remarks>
    public CatalogImportResult ApplyCatalogImport(Guid token)
    {
        lock (_gate)
        {
            var result = store.Write(data =>
            {
                var actor = RequireCatalogManager(data, costs: true);
                var completed = data.GetCatalogImportResult(token, actor.Id);
                if (completed is not null) return completed;
                if (!_catalogPreviews.TryGetValue(token, out var pending) || pending.UserId != actor.Id ||
                    pending.SecurityStamp != actor.SecurityStamp || _clock.GetElapsedTime(pending.Timestamp) > TimeSpan.FromMinutes(30))
                    throw new PosException("import_expired", "La vista previa venció o pertenece a otra sesión. Previsualiza el archivo de nuevo.");
                var profile = data.GetProfile()!;
                if (pending.Revision != data.GetCatalogRevision() || pending.Currency != profile.CurrencyCode || pending.Scale != profile.CurrencyScale)
                    throw new PosException("preview_stale", "El catálogo o la moneda cambió desde la vista previa. Vuelve a validar el archivo.");
                foreach (var product in pending.Products)
                {
                    if (product.PreviousVersion is long previous) data.UpdateProduct(product.Product, previous);
                    else data.InsertProduct(product.Product);
                }
                foreach (var variant in pending.Variants.Where(variant => variant.PreviousVersion is not null))
                    data.ReplaceBarcodes(variant.Entry.Variant.Id, []);
                foreach (var variant in pending.Variants)
                {
                    if (variant.PreviousVersion is long previous) data.UpdateVariant(variant.Entry.Variant, previous);
                    else data.InsertVariant(variant.Entry.Variant);
                    data.ReplaceBarcodes(variant.Entry.Variant.Id, variant.Entry.Barcodes);
                }
                var applied = new CatalogImportResult(pending.Variants.Count(variant => variant.PreviousVersion is null), pending.Variants.Count(variant => variant.PreviousVersion is not null));
                data.AddCatalogImportResult(token, actor.Id, _clock.GetUtcNow(), applied);
                data.AddAudit(Event(actor.Id, profile, "catalogo.importado", $"{applied.Created} creadas y {applied.Updated} actualizadas", token.ToString()) with { OperationId = token });
                return applied;
            });
            _catalogPreviews.Remove(token);
            return result;
        }
    }

    public static IReadOnlyList<BarcodeValue> ParseBarcodes(string text, string defaultFormat = "Code128")
    {
        BarcodeKind Format(string value)
        {
            if (!Enum.TryParse<BarcodeKind>(value.Replace("-", "", StringComparison.Ordinal), true, out var format) || !Enum.IsDefined(format))
                throw new PosException("validation", "Formato: usa Code128, Ean13, Ean8 o UpcA.");
            return format;
        }
        var fallback = Format(defaultFormat);
        var values = text.Split(';', StringSplitOptions.None).Select(part =>
        {
            var separator = part.IndexOf(':');
            return CatalogRules.Barcode(separator < 0 ? new(part, fallback) : new(part[(separator + 1)..], Format(part[..separator])));
        }).ToList();
        if (values.Count is < 1 or > 10) throw new PosException("validation", "Código: asigna entre 1 y 10 códigos separados por punto y coma.");
        return values.AsReadOnly();
    }

    private static decimal ImportMoney(string value, int scale, string field)
    {
        if (!decimal.TryParse(value, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var amount))
            throw new PosException("validation", $"{field}: usa números con punto decimal y sin separador de miles.");
        _ = CatalogRules.ToMinor(amount, scale, field); return amount;
    }
    private static int ImportInteger(string value, int max, string field)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 0 || number > max)
            throw new PosException("validation", $"{field}: usa un entero entre 0 y {max}.");
        return number;
    }
    private static bool ImportActive(string value) => value.Trim().ToLowerInvariant() switch
    {
        "1" or "true" or "si" or "sí" => true,
        "0" or "false" or "no" => false,
        _ => throw new PosException("validation", "Activo: usa 1/0 o true/false.")
    };
}
