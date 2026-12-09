using PosRopa.Domain;

namespace PosRopa.Application;

public sealed record ProductDraft(string Reference, string Name, string Category = "", string Brand = "",
    string Collection = "", string Season = "", string? ImageKey = null);
public sealed record MatrixRequest(ProductDraft Product, IReadOnlyList<string> Sizes, IReadOnlyList<string> Colors,
    decimal Price, decimal InitialCost, int MinimumStock = 0, string TaxProfile = "demo-sin-impuesto");
public sealed record VariantDraft(string Sku, string Size, int SizeOrder, string Color, string Unit,
    decimal Price, decimal InitialCost, int MinimumStock, string TaxProfile, IReadOnlyList<BarcodeValue> Barcodes, bool Active = true);

/// <summary>Vista de catálogo con costo anulable según permiso; las existencias se consultan en el módulo de inventario.</summary>
public sealed record CatalogItem(Guid ProductId, Guid VariantId, string Reference, string Name, string Category,
    string Brand, string Collection, string Season, string? ImageKey, bool ProductActive, long ProductVersion,
    string Sku, string Size, int SizeOrder, string Color, string Unit, decimal Price, decimal? InitialCost,
    int MinimumStock, string TaxProfile, bool VariantActive, long VariantVersion, IReadOnlyList<BarcodeValue> Barcodes)
{
    public bool Active => ProductActive && VariantActive;
    public string StatusLabel => Active ? "Activo" : "Archivado";
    public string CodesText => string.Join(";", Barcodes.Select(code => $"{code.Format}:{code.Code}"));
}

public enum CatalogImportMode { CreateOnly, CreateAndUpdate }
public sealed record ImportIssue(int Row, string Column, string Message);
public sealed record CatalogRawRow(int Row, IReadOnlyDictionary<string, string> Cells);
public sealed record CatalogFileData(IReadOnlyList<CatalogRawRow> Rows, IReadOnlyList<ImportIssue> Issues);
public sealed record ImportPreviewRow(int Row, string Sku, string Product, string Size, string Color, string Action, string Price, string Cost, string Codes);
public sealed record CatalogImportPreview(Guid Token, IReadOnlyList<ImportPreviewRow> Rows, IReadOnlyList<ImportIssue> Issues,
    string Currency, int Scale, CatalogImportMode Mode)
{
    public bool CanApply => Rows.Count > 0 && Issues.Count == 0;
}
public sealed record CatalogImportResult(int Created, int Updated);

public interface ICatalogFileCodec
{
    CatalogFileData Read(string path);
    void Write(string path, IReadOnlyList<CatalogItem> items, int scale);
    void WriteTemplate(string path);
    CatalogFileData ReadTemplate();
}
public interface ICatalogImageStore
{
    string Save(string sourcePath);
    string? Resolve(string? key);
}

public sealed record LabelSettings(double WidthMm = 60, double HeightMm = 40, double MarginMm = 2, int Dpi = 203,
    bool ShowName = true, bool ShowSku = true, bool ShowAttributes = true, bool ShowPrice = true, bool ShowCode = true)
{
    public void EnsureValid()
    {
        if (!double.IsFinite(WidthMm) || !double.IsFinite(HeightMm) || !double.IsFinite(MarginMm) ||
            WidthMm is < 30 or > 120 || HeightMm is < 20 or > 100 || MarginMm is < 1 or > 10 ||
            MarginMm * 2 >= Math.Min(WidthMm, HeightMm) || Dpi is not (203 or 300))
            throw new PosException("label_size", "Etiqueta: ancho 30–120 mm, alto 20–100 mm, margen 1–10 mm y densidad 203 o 300 DPI.");
    }
}
public sealed record LabelData(string Name, string Sku, string Size, string Color, decimal Price, string Currency, int Scale, BarcodeValue Barcode);
public sealed record BarcodeBitmap(int Width, int Height, byte[] Bgra);
public interface IBarcodeRenderer
{
    BarcodeBitmap Render(BarcodeValue barcode, int width, int height);
}
