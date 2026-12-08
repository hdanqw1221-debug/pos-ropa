using PosRopa.Application;
using PosRopa.Domain;
using ZXing;
using ZXing.Common;

namespace PosRopa.Infrastructure;

public sealed class ZxingBarcodeRenderer : IBarcodeRenderer
{
    public BarcodeBitmap Render(BarcodeValue barcode, int width, int height)
    {
        CatalogRules.Barcode(barcode);
        if (width is < 80 or > 2400 || height is < 30 or > 1200)
            throw new PosException("label_size", "El área del código debe medir entre 80 y 2400 píxeles de ancho y entre 30 y 1200 de alto.");
        var format = barcode.Format switch
        {
            BarcodeKind.Code128 => BarcodeFormat.CODE_128,
            BarcodeKind.Ean13 => BarcodeFormat.EAN_13,
            BarcodeKind.Ean8 => BarcodeFormat.EAN_8,
            BarcodeKind.UpcA => BarcodeFormat.UPC_A,
            _ => throw new PosException("validation", "Formato de etiqueta no admitido.")
        };
        var writer = new BarcodeWriterPixelData
        {
            Format = format,
            Options = new EncodingOptions { Width = width, Height = height, Margin = 24, PureBarcode = true }
        };
        var pixel = writer.Write(barcode.Code);
        // ZXing puede ampliar el ancho solicitado para conservar todos los módulos. No se comprime para forzarlo.
        if (pixel.Width > width) throw new PosException("label_size", "El código es demasiado largo para esta etiqueta. Aumenta el ancho o usa un código más corto.");
        return new(pixel.Width, pixel.Height, pixel.Pixels);
    }
}
