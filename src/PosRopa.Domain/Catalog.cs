using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PosRopa.Domain;

public enum BarcodeKind { Code128, Ean13, Ean8, UpcA }
public sealed record BarcodeValue(string Code, BarcodeKind Format);
public sealed record ProductRecord(Guid Id, string Reference, string Name, string Category, string Brand,
    string Collection, string Season, string? ImageKey, bool Active, long Version);
public sealed record VariantRecord(Guid Id, Guid ProductId, string Sku, string Size, int SizeOrder, string Color,
    string Unit, long PriceMinor, long InitialCostMinor, int MinimumStock, string TaxProfile, bool Active, long Version);
public sealed record CatalogEntry(ProductRecord Product, VariantRecord Variant, IReadOnlyList<BarcodeValue> Barcodes);

/// <summary>Validaciones compartidas por matriz, edición, importación y generación de etiquetas.</summary>
public static class CatalogRules
{
    public static string Text(string? value, string field, int max = 80, bool required = true)
    {
        var text = (value ?? "").Trim();
        if ((required && text.Length == 0) || text.Length > max || text.Any(char.IsControl))
            throw new PosException("validation", $"{field}: revisa el valor (máximo {max} caracteres sin controles).");
        return text;
    }

    public static string Identifier(string value, string field, int max = 64)
    {
        var text = Text(value, field, max).ToUpperInvariant();
        if (!Regex.IsMatch(text, @"\A[A-Z0-9][A-Z0-9._-]*\z", RegexOptions.CultureInvariant))
            throw new PosException("validation", $"{field}: usa letras sin tildes, números, punto, guion o guion bajo; comienza con letra o número.");
        return text;
    }

    /// <summary>Convierte sin redondeo silencioso ni coma flotante; rechaza exceso de escala y desbordamientos.</summary>
    public static long ToMinor(decimal amount, int scale, string field)
    {
        if (scale is < 0 or > 4) throw new PosException("validation", "Escala monetaria inválida.");
        var factor = Factor(scale);
        try
        {
            var units = checked(amount * factor);
            if (amount < 0 || units != decimal.Truncate(units) || units > long.MaxValue)
                throw new PosException("validation", $"{field}: usa un importe positivo o cero con hasta {scale} decimales y dentro del rango admitido.");
            return checked((long)units);
        }
        catch (OverflowException) { throw new PosException("validation", $"{field}: el importe supera el rango admitido."); }
    }
    public static decimal Factor(int scale) => scale switch { 0 => 1m, 1 => 10m, 2 => 100m, 3 => 1000m, 4 => 10000m, _ => throw new ArgumentOutOfRangeException(nameof(scale)) };

    public static BarcodeValue Barcode(BarcodeValue value)
    {
        if (!Enum.IsDefined(value.Format)) throw new PosException("validation", "Formato de código no admitido.");
        // No se convierten números, no se eliminan ceros y no se recortan espacios del código.
        var code = value.Code ?? "";
        if (value.Format == BarcodeKind.Code128)
        {
            if (code.Length is < 1 or > 64 || code.Any(character => character is < '!' or > '~'))
                throw new PosException("validation", "Código: Code128 admite de 1 a 64 caracteres ASCII visibles sin espacios.");
            return value;
        }
        var length = value.Format switch { BarcodeKind.Ean13 => 13, BarcodeKind.Ean8 => 8, BarcodeKind.UpcA => 12, _ => 0 };
        if (code.Length != length || code.Any(character => character is < '0' or > '9'))
            throw new PosException("validation", $"Código: {value.Format} requiere {length} dígitos guardados como texto.");
        var sum = 0;
        for (var index = code.Length - 2; index >= 0; index--)
            sum += (code[index] - '0') * ((code.Length - 2 - index) % 2 == 0 ? 3 : 1);
        if ((10 - sum % 10) % 10 != code[^1] - '0')
            throw new PosException("validation", $"Código: el dígito verificador de {value.Format} no es válido.");
        return value;
    }

    public static string SearchKey(string value) => new(value.Normalize(NormalizationForm.FormD)
        .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
        .Select(char.ToLowerInvariant).ToArray());

    public static string SkuPart(string value) => Regex.Replace(SearchKey(value).ToUpperInvariant(), "[^A-Z0-9]+", "-").Trim('-');
}
