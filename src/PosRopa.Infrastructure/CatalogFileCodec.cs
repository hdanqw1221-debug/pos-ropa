using System.Globalization;
using System.IO.Compression;
using System.Text;
using ClosedXML.Excel;
using Microsoft.VisualBasic.FileIO;
using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Infrastructure;

/// <summary>CSV UTF-8 y Excel XLSX. Los identificadores siempre se escriben como texto.</summary>
public sealed class CatalogFileCodec : ICatalogFileCodec
{
    private static readonly string[] Headers = ["producto", "referencia", "categoria", "marca", "coleccion", "temporada", "talla", "color", "sku", "codigo", "precio", "costo", "stock_minimo", "orden_talla", "unidad", "impuesto", "activo", "imagen", "modelo_activo"];
    private static readonly string[] RequiredHeaders = ["producto", "referencia", "talla", "color", "sku", "codigo", "precio", "costo"];
    private static readonly string[] TextIdentifiers = ["referencia", "sku", "codigo"];

    public CatalogFileData Read(string path)
    {
        if (!File.Exists(path) || new FileInfo(path).Length > 10 * 1024 * 1024)
            throw new PosException("import_file", "El archivo no existe o supera 10 MB.");
        try
        {
            return Extension(path) switch
            {
                ".csv" => ReadCsv(new StreamReader(path, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true)),
                ".xlsx" => ReadExcel(path),
                _ => throw new PosException("import_file", "Selecciona un archivo CSV UTF-8 o Excel .xlsx.")
            };
        }
        catch (DecoderFallbackException) { throw new PosException("import_file", "Guarda el CSV con codificación UTF-8 y vuelve a seleccionarlo."); }
        catch (InvalidDataException) { throw new PosException("import_file", "El archivo Excel no es válido o excede los límites de tamaño."); }
        catch (IOException) { throw new PosException("import_file", "No se pudo leer el archivo. Comprueba que existe y que otra aplicación no lo esté bloqueando."); }
    }

    public CatalogFileData ReadTemplate()
    {
        var stream = typeof(CatalogFileCodec).Assembly.GetManifestResourceStream("PosRopa.Infrastructure.Templates.Catalog.csv")
            ?? throw new InvalidOperationException("Plantilla de catálogo ausente.");
        return ReadCsv(new StreamReader(stream, Encoding.UTF8));
    }

    public void WriteTemplate(string path)
    {
        var data = ReadTemplate();
        WriteRows(path, data.Rows.Select(row => Headers.Select(header => row.Cells.GetValueOrDefault(header, "")).ToArray()).ToList());
    }

    public void Write(string path, IReadOnlyList<CatalogItem> items, int scale)
    {
        if (items.Any(item => item.InitialCost is null)) throw new PosException("forbidden", "La exportación de catálogo requiere acceso a los costos.");
        WriteRows(path, items.Select(item => new[]
        {
            item.Name,item.Reference,item.Category,item.Brand,item.Collection,item.Season,item.Size,item.Color,item.Sku,item.CodesText,
            item.Price.ToString($"F{scale}",CultureInfo.InvariantCulture),item.InitialCost!.Value.ToString($"F{scale}",CultureInfo.InvariantCulture),
            item.MinimumStock.ToString(CultureInfo.InvariantCulture),item.SizeOrder.ToString(CultureInfo.InvariantCulture),item.Unit,item.TaxProfile,
            item.VariantActive ? "1" : "0",item.ImageKey ?? "", item.ProductActive ? "1" : "0"
        }).ToList());
    }

    private static string Extension(string path) => Path.GetExtension(path).ToLowerInvariant();

    private static void WriteRows(string path, IReadOnlyList<string[]> rows)
    {
        var extension = Extension(path);
        if (extension is not (".csv" or ".xlsx")) throw new PosException("export_file", "Elige la extensión .csv o .xlsx.");
        if (extension == ".csv" && rows.SelectMany(row => row).Any(value => value.TrimStart() is { Length: > 0 } text && "=+-@".Contains(text[0])))
            throw new PosException("export_file", "Hay textos que Excel podría interpretar como fórmulas en CSV. Elige Excel (.xlsx) para conservar esos textos de forma segura.");
        var target = Path.GetFullPath(path);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (extension == ".csv")
            {
                using var writer = new StreamWriter(temporary, false, new UTF8Encoding(true));
                writer.WriteLine(string.Join(',', Headers.Select(Quote)));
                foreach (var row in rows) writer.WriteLine(string.Join(',', row.Select(Quote)));
            }
            else
            {
                using var workbook = new XLWorkbook();
                var sheet = workbook.AddWorksheet("Catalogo");
                for (var column = 0; column < Headers.Length; column++) sheet.Cell(1, column + 1).Value = Headers[column];
                for (var row = 0; row < rows.Count; row++)
                for (var column = 0; column < Headers.Length; column++)
                {
                    var cell = sheet.Cell(row + 2, column + 1);
                    cell.Style.NumberFormat.Format = "@";
                    cell.Value = rows[row][column]; // String: no se ejecutan fórmulas ni se convierten códigos.
                }
                sheet.Row(1).Style.Font.Bold = true;
                sheet.SheetView.FreezeRows(1);
                sheet.Columns().Width = 22;
                using var output = File.Create(temporary);
                workbook.SaveAs(output);
            }
            File.Move(temporary, target, true);
        }
        catch (IOException) { throw new PosException("export_file", "No se pudo guardar el archivo. Cierra Excel o elige otra carpeta."); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static string Quote(string value) => "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static CatalogFileData ReadCsv(TextReader input)
    {
        using var parser = new TextFieldParser(input) { HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false };
        parser.SetDelimiters(",");
        var issues = new List<ImportIssue>();
        var rows = new List<CatalogRawRow>();
        string[] headers;
        try { headers = parser.ReadFields() ?? []; }
        catch (MalformedLineException) { return new([], [new(1, "cabecera", "La cabecera CSV tiene comillas incorrectas.")]); }
        if (headers.Length == 1 && headers[0].Contains(';'))
            return new([], [new(1, "cabecera", "Usa coma como delimitador; el punto y coma separa varios códigos dentro de la celda.")]);
        headers = ValidateHeaders(headers, issues);
        while (!parser.EndOfData && rows.Count <= 5000)
        {
            var line = (int)parser.LineNumber;
            try
            {
                var values = parser.ReadFields() ?? [];
                if (values.Length != headers.Length) { issues.Add(new(line, "fila", $"Se esperaban {headers.Length} columnas y se encontraron {values.Length}.")); continue; }
                AddRow(line, headers, values, rows, issues);
            }
            catch (MalformedLineException) { issues.Add(new((int)parser.ErrorLineNumber, "fila", "Comillas CSV inválidas. Revisa esa fila.")); }
        }
        if (!parser.EndOfData) issues.Add(new(0, "archivo", "El archivo supera 5000 filas."));
        return new(rows.AsReadOnly(), issues.AsReadOnly());
    }

    private static CatalogFileData ReadExcel(string path)
    {
        using (var archive = ZipFile.OpenRead(path))
        {
            if (archive.Entries.Count > 5000 || archive.Entries.Sum(entry => entry.Length) > 50 * 1024 * 1024)
                throw new InvalidDataException("Límite de archivo expandido.");
        }
        using var workbook = new XLWorkbook(path);
        if (workbook.Worksheets.Count != 1)
            return new([], [new(0, "archivo", "Deja una sola hoja de catálogo en el archivo Excel.")]);
        var sheet = workbook.Worksheet(1);
        var issues = new List<ImportIssue>(); var rows = new List<CatalogRawRow>();
        var columns = sheet.LastColumnUsed()?.ColumnNumber() ?? 0;
        if (columns > 30) return new([], [new(1, "cabecera", "El archivo contiene demasiadas columnas.")]);
        var headers = ValidateHeaders(Enumerable.Range(1, columns).Select(column =>
        {
            var cell = sheet.Cell(1, column);
            if (!cell.HasFormula) return cell.GetString();
            issues.Add(new(1, $"columna {column}", "La cabecera no admite fórmulas.")); return "";
        }).ToArray(), issues);
        var last = sheet.LastRowUsed()?.RowNumber() ?? 1;
        if (last > 5001) return new([], [new(0, "archivo", "El archivo supera 5000 filas.")]);
        for (var row = 2; row <= last; row++)
        {
            var values = new string[headers.Length];
            for (var column = 0; column < headers.Length; column++)
            {
                var cell = sheet.Cell(row, column + 1);
                if (cell.HasFormula) { issues.Add(new(row, headers[column], "No se admiten fórmulas. Pega el valor como texto.")); values[column] = ""; continue; }
                if (!cell.IsEmpty() && TextIdentifiers.Contains(headers[column]) && cell.DataType != XLDataType.Text)
                    issues.Add(new(row, headers[column], "Esta columna debe ser texto; un número puede haber perdido ceros iniciales."));
                values[column] = cell.Value.ToString(CultureInfo.InvariantCulture);
            }
            if (values.All(string.IsNullOrWhiteSpace)) continue;
            AddRow(row, headers, values, rows, issues);
        }
        return new(rows.AsReadOnly(), issues.AsReadOnly());
    }

    private static string[] ValidateHeaders(string[] source, List<ImportIssue> issues)
    {
        var headers = source.Select(value => value.Trim().TrimStart('\uFEFF').ToLowerInvariant()).ToArray();
        foreach (var required in RequiredHeaders)
            if (!headers.Contains(required)) issues.Add(new(1, required, "Falta esta columna obligatoria."));
        foreach (var header in headers)
            if (!Headers.Contains(header) && header != "formato") issues.Add(new(1, header, "Columna desconocida. Usa la plantilla de catálogo de fase 02."));
        foreach (var duplicate in headers.GroupBy(value => value).Where(group => group.Count() > 1))
            issues.Add(new(1, duplicate.Key, "La columna está repetida."));
        return headers;
    }

    private static void AddRow(int row, string[] headers, string[] values, List<CatalogRawRow> rows, List<ImportIssue> issues)
    {
        if (values.Any(value => value.Length > 4096)) { issues.Add(new(row, "fila", "Una celda supera 4096 caracteres.")); return; }
        var cells = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var column = 0; column < headers.Length; column++) cells.TryAdd(headers[column], values[column]);
        rows.Add(new(row, new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(cells)));
    }
}
