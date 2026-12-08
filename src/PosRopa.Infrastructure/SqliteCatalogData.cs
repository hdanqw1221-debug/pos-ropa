using System.Globalization;
using PosRopa.Domain;
using PosRopa.Application;

namespace PosRopa.Infrastructure;

public sealed partial class SqlitePosStore
{
    private sealed partial class SqlitePosData
    {
        public long GetCatalogRevision()
        {
            using var command = Command("SELECT Revision FROM CatalogState WHERE Id=1");
            return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        public string? GetSetting(string key)
        {
            using var command = Command("SELECT Value FROM Settings WHERE Key=$key", ("$key", key));
            return command.ExecuteScalar() as string;
        }
        public void SetSetting(string key, string value) => Write(
            "INSERT INTO Settings(Key,Value) VALUES($key,$value) ON CONFLICT(Key) DO UPDATE SET Value=excluded.Value", ("$key", key), ("$value", value));

        public CatalogImportResult? GetCatalogImportResult(Guid token, Guid userId)
        {
            using var command = Command("SELECT CreatedCount,UpdatedCount FROM CatalogImports WHERE Token=$token AND UserId=$user",
                ("$token", token.ToString()), ("$user", userId.ToString()));
            using var reader = command.ExecuteReader();
            return reader.Read() ? new(reader.GetInt32(0), reader.GetInt32(1)) : null;
        }

        public void AddCatalogImportResult(Guid token, Guid userId, DateTimeOffset utc, CatalogImportResult result) =>
            Write("INSERT INTO CatalogImports VALUES($token,$user,$utc,$created,$updated)", ("$token", token.ToString()),
                ("$user", userId.ToString()), ("$utc", utc.ToString("O")), ("$created", result.Created), ("$updated", result.Updated));

        public ProductRecord? GetProduct(Guid id)
        {
            using var command = Command("SELECT Id,Reference,Name,Category,Brand,Collection,Season,ImagePath,Active,Version FROM Products WHERE Id=$id", ("$id", id.ToString()));
            using var reader = command.ExecuteReader();
            return reader.Read() ? Product(reader) : null;
        }

        private static ProductRecord Product(Microsoft.Data.Sqlite.SqliteDataReader reader) => new(
            Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), reader.GetString(3),
            reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetString(7), reader.GetBoolean(8), reader.GetInt64(9));

        public IReadOnlyList<CatalogEntry> GetCatalog()
        {
            var entries = new List<(ProductRecord Product, VariantRecord Variant)>();
            using (var command = Command("""
                SELECT p.Id,p.Reference,p.Name,p.Category,p.Brand,p.Collection,p.Season,p.ImagePath,p.Active,p.Version,
                 v.Id,v.Sku,v.Size,v.SizeOrder,v.Color,v.Unit,v.PriceMinor,v.InitialCostMinor,v.MinimumStock,v.TaxProfile,v.Active,v.Version
                FROM Products p JOIN Variants v ON v.ProductId=p.Id ORDER BY p.Name COLLATE NOCASE,v.SizeOrder,v.Color,v.Sku
                """))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    var product = Product(reader);
                    var variant = new VariantRecord(Guid.Parse(reader.GetString(10)), product.Id, reader.GetString(11), reader.GetString(12),
                        reader.GetInt32(13), reader.GetString(14), reader.GetString(15), reader.GetInt64(16), reader.GetInt64(17), reader.GetInt32(18),
                        reader.GetString(19), reader.GetBoolean(20), reader.GetInt64(21));
                    entries.Add((product, variant));
                }
            }
            var codes = new Dictionary<Guid, List<BarcodeValue>>();
            using (var command = Command("SELECT VariantId,Code,Format FROM Barcodes ORDER BY Code COLLATE BINARY"))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    var id = Guid.Parse(reader.GetString(0));
                    if (!codes.TryGetValue(id, out var values)) codes[id] = values = [];
                    values.Add(new(reader.GetString(1), Enum.Parse<BarcodeKind>(reader.GetString(2), ignoreCase: true)));
                }
            }
            return entries.Select(entry => new CatalogEntry(entry.Product, entry.Variant,
                codes.TryGetValue(entry.Variant.Id, out var values) ? values.AsReadOnly() : Array.Empty<BarcodeValue>())).ToList().AsReadOnly();
        }

        public void InsertProduct(ProductRecord product) => Write("""
            INSERT INTO Products(Id,Reference,Name,Category,Brand,Collection,Season,ImagePath,Active,Version)
            VALUES($id,$reference,$name,$category,$brand,$collection,$season,$image,$active,$version)
            """, ProductParameters(product));

        public void UpdateProduct(ProductRecord product, long expectedVersion)
        {
            UpdateOne("""
                UPDATE Products SET Reference=$reference,Name=$name,Category=$category,Brand=$brand,Collection=$collection,
                  Season=$season,ImagePath=$image,Active=$active,Version=$version WHERE Id=$id AND Version=$expected
                """, [.. ProductParameters(product), ("$expected", expectedVersion)]);
        }

        private static (string, object?)[] ProductParameters(ProductRecord product) =>
        [
            ("$id",product.Id.ToString()), ("$reference",product.Reference), ("$name",product.Name),
            ("$category",product.Category), ("$brand",product.Brand), ("$collection",product.Collection),
            ("$season",product.Season), ("$image",product.ImageKey), ("$active",product.Active), ("$version",product.Version)
        ];

        public void InsertVariant(VariantRecord variant) => Write("""
            INSERT INTO Variants(Id,ProductId,Sku,Size,SizeOrder,Color,Unit,PriceMinor,InitialCostMinor,MinimumStock,TaxProfile,Active,Version)
            VALUES($id,$product,$sku,$size,$order,$color,$unit,$price,$cost,$minimum,$tax,$active,$version)
            """, VariantParameters(variant));

        public void UpdateVariant(VariantRecord variant, long expectedVersion) => UpdateOne("""
            UPDATE Variants SET Sku=$sku,Size=$size,SizeOrder=$order,Color=$color,Unit=$unit,PriceMinor=$price,
             InitialCostMinor=$cost,MinimumStock=$minimum,TaxProfile=$tax,Active=$active,Version=$version
            WHERE Id=$id AND ProductId=$product AND Version=$expected
            """, [.. VariantParameters(variant), ("$expected", expectedVersion)]);

        private static (string, object?)[] VariantParameters(VariantRecord variant) =>
        [
            ("$id",variant.Id.ToString()), ("$product",variant.ProductId.ToString()), ("$sku",variant.Sku), ("$size",variant.Size),
            ("$order",variant.SizeOrder), ("$color",variant.Color), ("$unit",variant.Unit), ("$price",variant.PriceMinor),
            ("$cost",variant.InitialCostMinor), ("$minimum",variant.MinimumStock), ("$tax",variant.TaxProfile),
            ("$active",variant.Active), ("$version",variant.Version)
        ];

        private void UpdateOne(string sql, params (string, object?)[] parameters)
        {
            if (readOnly) throw new InvalidOperationException("No se permite escribir en una unidad de lectura.");
            using var command = Command(sql, parameters);
            if (command.ExecuteNonQuery() != 1)
                throw new PosException("catalog_changed", "El catálogo cambió. Actualiza la pantalla antes de guardar.");
        }

        public void ReplaceBarcodes(Guid variantId, IReadOnlyList<BarcodeValue> codes)
        {
            Write("DELETE FROM Barcodes WHERE VariantId=$id", ("$id", variantId.ToString()));
            foreach (var code in codes)
                Write("INSERT INTO Barcodes(Code,VariantId,Format) VALUES($code,$id,$format)",
                    ("$code", code.Code), ("$id", variantId.ToString()), ("$format", code.Format.ToString()));
        }
    }
}
