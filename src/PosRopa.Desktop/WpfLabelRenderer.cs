using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Desktop;

/// <summary>Renderiza etiquetas a DPI físico con barras sin interpolación y áreas separadas para texto.</summary>
public sealed class WpfLabelRenderer(IBarcodeRenderer barcodes)
{
    public BitmapSource Render(LabelData data, LabelSettings settings)
    {
        settings.EnsureValid();
        var width = (int)Math.Round(settings.WidthMm * settings.Dpi / 25.4);
        var height = (int)Math.Round(settings.HeightMm * settings.Dpi / 25.4);
        var margin = (int)Math.Ceiling(settings.MarginMm * settings.Dpi / 25.4);
        var fontSize = settings.Dpi * 2.4 / 25.4;
        var line = (int)Math.Ceiling(fontSize * 1.35);
        var nameLines = settings.ShowName ? 2 : 0;
        var topLines = nameLines + (settings.ShowSku ? 1 : 0) + (settings.ShowAttributes ? 1 : 0) + (settings.ShowPrice ? 1 : 0);
        var codeLines = settings.ShowCode ? 1 : 0;
        var barcodeHeight = height - margin * 2 - (topLines + codeLines) * line - 8;
        if (barcodeHeight < Math.Ceiling(settings.Dpi * 8 / 25.4))
            throw new PosException("label_size", "No caben los campos y el código con este alto. Aumenta el alto o desmarca algunos campos.");
        var barcode = barcodes.Render(data.Barcode, width - margin * 2, barcodeHeight);
        var barcodeImage = BitmapSource.Create(barcode.Width, barcode.Height, 96, 96, PixelFormats.Bgra32, null, barcode.Bgra, barcode.Width * 4);
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
        using (var drawing = visual.RenderOpen())
        {
            drawing.PushTransform(new ScaleTransform(96d / settings.Dpi, 96d / settings.Dpi));
            drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            var y = margin;
            if (settings.ShowName) Text(data.Name, 2, true);
            if (settings.ShowSku) Text(data.Sku, 1);
            if (settings.ShowAttributes) Text($"Talla {data.Size} · {data.Color}", 1);
            if (settings.ShowPrice) Text($"{data.Currency} {data.Price.ToString($"F{data.Scale}", CultureInfo.GetCultureInfo("es-CO"))}", 1, true);
            drawing.DrawImage(barcodeImage, new Rect(margin, y + 4, barcode.Width, barcode.Height));
            y += barcode.Height + 8;
            if (settings.ShowCode) Text(data.Barcode.Code, 1);
            drawing.Pop();

            void Text(string value, int lines, bool bold = false)
            {
                var text = new FormattedText(value, CultureInfo.GetCultureInfo("es"), FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
                    fontSize, Brushes.Black, 1)
                {
                    MaxTextWidth = width - margin * 2,
                    MaxLineCount = lines,
                    MaxTextHeight = line * lines,
                    LineHeight = line,
                    Trimming = TextTrimming.CharacterEllipsis
                };
                drawing.DrawText(text, new Point(margin, y));
                y += line * lines;
            }
        }
        var bitmap = new RenderTargetBitmap(width, height, settings.Dpi, settings.Dpi, PixelFormats.Pbgra32);
        bitmap.Render(visual); bitmap.Freeze();
        return bitmap;
    }

    public static void SavePng(BitmapSource bitmap, string path)
    {
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var target = Path.GetFullPath(path);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { using (var file = File.Create(temporary)) encoder.Save(file); File.Move(temporary, target, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

}

/// <summary>Una etiqueta por página, sin ajustar a otra escala. El controlador debe admitir el papel elegido.</summary>
internal sealed class LabelPaginator(IReadOnlyList<BitmapSource> labels, Size size) : DocumentPaginator
{
    public override bool IsPageCountValid => true;
    public override int PageCount => labels.Count;
    public override Size PageSize { get; set; } = size;
    public override IDocumentPaginatorSource Source => null!;
    public override DocumentPage GetPage(int pageNumber)
    {
        if (pageNumber < 0 || pageNumber >= labels.Count) return DocumentPage.Missing;
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
        using (var context = visual.RenderOpen()) context.DrawImage(labels[pageNumber], new Rect(new Point(), PageSize));
        return new DocumentPage(visual, PageSize, new Rect(new Point(), PageSize), new Rect(new Point(), PageSize));
    }
}
