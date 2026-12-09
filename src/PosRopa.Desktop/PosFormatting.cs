using System.Globalization;
using System.IO;
using System.Windows.Media.Imaging;
using PosRopa.Domain;

namespace PosRopa.Desktop;

/// <summary>Formato uniforme de moneda, horas locales y etiquetas operativas en el POS.</summary>
public static class PosFormatting
{
    private static readonly CultureInfo CoCulture = CultureInfo.GetCultureInfo("es-CO");
    private static readonly CultureInfo EnCulture = CultureInfo.GetCultureInfo("en-US");

    /// <summary>Formatea un importe en unidades menores según la moneda, escala y país de la tienda.</summary>
    public static string Money(long minor, string currencyCode = "COP", int scale = 2, string countryCode = "CO")
    {
        var amount = minor / CatalogRules.Factor(scale);
        return Money(amount, currencyCode, scale, countryCode);
    }

    /// <summary>Formatea un importe decimal según la moneda y país configurados en la tienda.</summary>
    public static string Money(decimal amount, string currencyCode = "COP", int scale = 2, string countryCode = "CO")
    {
        var negative = amount < 0;
        var abs = Math.Abs(amount);
        var code = (currencyCode ?? "COP").Trim().ToUpperInvariant();
        var country = (countryCode ?? "CO").Trim().ToUpperInvariant();
        var symbol = code switch
        {
            "COP" or "USD" or "MXN" or "CLP" or "ARS" => "$ ",
            "EUR" => "€ ",
            _ => code + " "
        };
        var culture = country is "CO" or "ES" or "AR" or "CL" ? CoCulture : EnCulture;
        var hasFraction = scale > 0 && abs != decimal.Truncate(abs);
        var number = code == "COP" && !hasFraction
            ? abs.ToString("#,0", culture)
            : scale == 0 || !hasFraction && scale <= 2 && country == "CO"
                ? abs.ToString("#,0", culture)
                : abs.ToString($"N{scale}", culture);
        return negative ? $"-{symbol}{number}" : $"{symbol}{number}";
    }

    /// <summary>Formatea un importe firmado para tablas de movimientos.</summary>
    public static string SignedMoney(long minor, string currencyCode = "COP", int scale = 2, string countryCode = "CO") =>
        minor >= 0 ? "+ " + Money(minor, currencyCode, scale, countryCode) : Money(minor, currencyCode, scale, countryCode);

    /// <summary>Formatea un importe decimal en representación editable sin separadores de miles.</summary>
    public static string EditableAmount(decimal amount, int scale = 2) =>
        decimal.Truncate(amount) == amount
            ? decimal.Truncate(amount).ToString(CultureInfo.InvariantCulture)
            : amount.ToString($"F{scale}", CultureInfo.InvariantCulture);

    /// <summary>Traduce medios de pago y reembolso a etiquetas comprensibles en mostrador.</summary>
    public static string TenderLabel(TenderKind kind) => kind switch
    {
        TenderKind.Cash => "Efectivo",
        TenderKind.ManualCard => "Tarjeta (manual)",
        TenderKind.IntegratedCard => "Tarjeta (terminal)",
        TenderKind.Transfer => "Transferencia",
        TenderKind.GiftCard => "Tarjeta regalo",
        TenderKind.StoreCredit => "Saldo a favor",
        TenderKind.Deposit => "Anticipo",
        _ => kind.ToString()
    };

    /// <summary>Traduce la disposición física de devolución.</summary>
    public static string DispositionLabel(StockDisposition disposition) => disposition switch
    {
        StockDisposition.Salable => "Vendible",
        StockDisposition.Damaged => "Dañado",
        StockDisposition.Review => "En revisión",
        _ => disposition.ToString()
    };

    /// <summary>Traduce estado de inventario a texto corto de interfaz.</summary>
    public static string ConditionLabel(InventoryCondition condition) => condition switch
    {
        InventoryCondition.Salable => "Vendible",
        InventoryCondition.Damaged => "Dañado",
        _ => "En revisión"
    };

    /// <summary>Convierte una marca UTC a la zona horaria local de la tienda sin fallar ante zonas históricas.</summary>
    public static string LocalTime(DateTimeOffset utc, string timeZoneId, string format = "dd/MM/yyyy HH:mm")
    {
        if (string.IsNullOrWhiteSpace(timeZoneId)) return utc.ToLocalTime().ToString(format, CultureInfo.InvariantCulture);
        try
        {
            var local = TimeZoneInfo.ConvertTime(utc, TimeZoneInfo.FindSystemTimeZoneById(timeZoneId));
            return local.ToString(format, CultureInfo.InvariantCulture);
        }
        catch (TimeZoneNotFoundException) { return utc.UtcDateTime.ToString(format, CultureInfo.InvariantCulture) + " UTC"; }
        catch (InvalidTimeZoneException) { return utc.UtcDateTime.ToString(format, CultureInfo.InvariantCulture) + " UTC"; }
    }

    /// <summary>Sugiere billetes frecuentes en moneda mayor según la divisa de la tienda.</summary>
    public static IReadOnlyList<decimal> QuickDenominations(string currencyCode) =>
        currencyCode.Equals("COP", StringComparison.OrdinalIgnoreCase)
            ? [2000m, 5000m, 10000m, 20000m, 50000m, 100000m]
            : [5m, 10m, 20m, 50m, 100m];

    /// <summary>Denominaciones predeterminadas para conteo físico de caja.</summary>
    public static IReadOnlyList<decimal> CountDenominations(string currencyCode, int scale)
    {
        decimal[] raw = currencyCode.Equals("COP", StringComparison.OrdinalIgnoreCase)
            ? [100000m, 50000m, 20000m, 10000m, 5000m, 2000m, 1000m, 500m, 200m, 100m, 50m]
            : [100m, 50m, 20m, 10m, 5m, 2m, 1m, 0.5m, 0.25m, 0.1m, 0.05m, 0.01m];
        var factor = CatalogRules.Factor(scale);
        return raw.Where(value => value * factor == decimal.Truncate(value * factor)).ToArray();
    }

    /// <summary>Analiza un importe escrito por el operador usando separador decimal estándar y validando límites.</summary>
    public static decimal ParseNonNegativeAmount(string text, string fieldName)
    {
        var clean = (text ?? "").Trim().Replace("$", "").Replace(" ", "");
        if (clean.Length == 0) return 0m;
        var normalized = clean.Replace(',', '.');
        if (decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed) && parsed >= 0m)
            return parsed;
        throw new PosException("form_validation", $"Introduce un importe válido en {fieldName} (sin separadores de miles).");
    }

    /// <summary>Carga una miniatura de producto en memoria sin bloquear el archivo en disco.</summary>
    public static BitmapImage? LoadThumbnail(string? resolvedPath, int decodePixelWidth = 140)
    {
        if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath)) return null;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = decodePixelWidth;
            bitmap.UriSource = new Uri(resolvedPath, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception) { return null; }
    }
}
