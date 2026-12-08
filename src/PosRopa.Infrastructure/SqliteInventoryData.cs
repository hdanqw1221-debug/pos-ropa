using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PosRopa.Domain;

namespace PosRopa.Infrastructure;

public sealed partial class SqlitePosStore
{
    private sealed partial class SqlitePosData
    {
        public IReadOnlyList<InventoryLocation> ListLocations()
        {
            using var command = Command("SELECT Id,BranchId,Name,Kind FROM Locations ORDER BY Name");
            using var reader = command.ExecuteReader();
            var values = new List<InventoryLocation>();
            while (reader.Read()) values.Add(new(Guid.Parse(reader.GetString(0)), Guid.Parse(reader.GetString(1)), reader.GetString(2), reader.GetString(3)));
            return values.AsReadOnly();
        }

        public StockBalance GetStockBalance(Guid variantId, Guid locationId, InventoryCondition condition)
        {
            using var command = Command("SELECT Quantity,Reserved,Transit,Version FROM StockBalances WHERE VariantId=$variant AND LocationId=$location AND Condition=$condition",
                ("$variant", variantId.ToString()), ("$location", locationId.ToString()), ("$condition", condition.ToString()));
            using var reader = command.ExecuteReader();
            return reader.Read() ? new(variantId, locationId, condition, reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt64(3))
                : new(variantId, locationId, condition, 0, 0, 0, 0);
        }

        public IReadOnlyList<StockBalance> GetStockBalances()
        {
            using var command = Command("SELECT VariantId,LocationId,Condition,Quantity,Reserved,Transit,Version FROM StockBalances ORDER BY VariantId,LocationId,Condition");
            using var reader = command.ExecuteReader();
            var values = new List<StockBalance>();
            while (reader.Read()) values.Add(new(Guid.Parse(reader.GetString(0)), Guid.Parse(reader.GetString(1)), Enum.Parse<InventoryCondition>(reader.GetString(2)),
                reader.GetInt32(3), reader.GetInt32(4), reader.GetInt32(5), reader.GetInt64(6)));
            return values.AsReadOnly();
        }

        /// <summary>Actualiza el saldo y agrega el asiento en la misma transacción SQLite del caso de uso.</summary>
        public StockBalance ApplyStockMovement(StockMovement movement, long? expectedVersion = null)
        {
            var payload = JsonSerializer.Serialize(movement);
            using (var existing = Command("SELECT PayloadJson FROM StockMovements WHERE Id=$id", ("$id", movement.Id.ToString())))
            {
                var persisted = existing.ExecuteScalar() as string;
                if (persisted is not null)
                {
                    if (persisted != payload) throw new PosException("operation_reused", "El identificador del asiento ya corresponde a otro movimiento.");
                    return GetStockBalance(movement.VariantId, movement.LocationId, movement.Condition);
                }
            }
            if (movement.Id == Guid.Empty || movement.OperationId == Guid.Empty || movement.UnitCostMicros < 0 ||
                !Enum.IsDefined(movement.Condition) || string.IsNullOrWhiteSpace(movement.Kind) || string.IsNullOrWhiteSpace(movement.Reason) ||
                (movement.QuantityDelta == 0 && movement.ReservedDelta == 0 && movement.TransitDelta == 0))
                throw new PosException("validation", "El asiento de inventario no es válido.");
            using (var location = Command("SELECT BranchId FROM Locations WHERE Id=$id", ("$id", movement.LocationId.ToString())))
            {
                if ((location.ExecuteScalar() as string) != movement.BranchId.ToString())
                    throw new PosException("location_branch", "La ubicación no pertenece a la sucursal del movimiento.");
            }
            var before = GetStockBalance(movement.VariantId, movement.LocationId, movement.Condition);
            if (expectedVersion is not null && before.Version != expectedVersion)
                throw new PosException("stock_changed", "El inventario cambió. Actualiza los saldos y repite la operación.");
            StockBalance next;
            try { next = before with { Quantity = checked(before.Quantity + movement.QuantityDelta), Reserved = checked(before.Reserved + movement.ReservedDelta),
                Transit = checked(before.Transit + movement.TransitDelta), Version = checked(before.Version + 1) }; }
            catch (OverflowException) { throw new PosException("stock_limit", "La cantidad excede el límite de inventario."); }
            if (next.Quantity < 0 || next.Reserved < 0 || next.Reserved > next.Quantity || next.Transit < 0 ||
                (next.Condition != InventoryCondition.Salable && (next.Reserved != 0 || next.Transit != 0)))
                throw new PosException("insufficient_stock", "No hay existencias disponibles suficientes; las reservas y el tránsito no se pueden vender.");

            var ownedDelta = (long)movement.QuantityDelta + movement.TransitDelta;
            if (movement.Revalue)
            {
                if (ownedDelta <= 0) throw new PosException("validation", "Solo una entrada externa positiva puede recalcular el costo promedio.");
                using var unitsCommand = Command("SELECT COALESCE(SUM(s.Quantity+s.Transit),0) FROM StockBalances s JOIN Locations l ON l.Id=s.LocationId WHERE s.VariantId=$variant AND l.BranchId=$branch",
                    ("$variant", movement.VariantId.ToString()), ("$branch", movement.BranchId.ToString()));
                var priorUnits = Convert.ToInt64(unitsCommand.ExecuteScalar(), CultureInfo.InvariantCulture);
                var average = InventoryCost.Weighted(GetAverageCostMicros(movement.VariantId, movement.BranchId), priorUnits, movement.UnitCostMicros, ownedDelta);
                Write("INSERT INTO InventoryCosts(VariantId,BranchId,AverageCostMicros) VALUES($variant,$branch,$cost) ON CONFLICT(VariantId,BranchId) DO UPDATE SET AverageCostMicros=excluded.AverageCostMicros",
                    ("$variant", movement.VariantId.ToString()), ("$branch", movement.BranchId.ToString()), ("$cost", average));
            }

            Write("""
                INSERT INTO StockBalances(VariantId,LocationId,Condition,Quantity,Reserved,Transit,Version)
                VALUES($variant,$location,$condition,$quantity,$reserved,$transit,$version)
                ON CONFLICT(VariantId,LocationId,Condition) DO UPDATE SET Quantity=excluded.Quantity,Reserved=excluded.Reserved,Transit=excluded.Transit,Version=excluded.Version
                """, ("$variant", next.VariantId.ToString()), ("$location", next.LocationId.ToString()), ("$condition", next.Condition.ToString()),
                ("$quantity", next.Quantity), ("$reserved", next.Reserved), ("$transit", next.Transit), ("$version", next.Version));
            Write("""
                INSERT INTO StockMovements(Id,OperationId,VariantId,LocationId,Condition,QuantityDelta,ReservedDelta,TransitDelta,UnitCostMicros,Revalue,Kind,Reason,Reference,OccurredUtc,UserId,BranchId,PayloadJson)
                VALUES($id,$operation,$variant,$location,$condition,$quantity,$reserved,$transit,$cost,$revalue,$kind,$reason,$reference,$utc,$user,$branch,$payload)
                """, ("$id", movement.Id.ToString()), ("$operation", movement.OperationId.ToString()), ("$variant", movement.VariantId.ToString()),
                ("$location", movement.LocationId.ToString()), ("$condition", movement.Condition.ToString()), ("$quantity", movement.QuantityDelta),
                ("$reserved", movement.ReservedDelta), ("$transit", movement.TransitDelta), ("$cost", movement.UnitCostMicros), ("$revalue", movement.Revalue ? 1 : 0),
                ("$kind", movement.Kind), ("$reason", movement.Reason), ("$reference", movement.Reference), ("$utc", movement.OccurredUtc.ToString("O")),
                ("$user", movement.UserId.ToString()), ("$branch", movement.BranchId.ToString()), ("$payload", payload));
            return next;
        }

        public IReadOnlyList<StockMovement> ListStockMovements(Guid? variantId = null, Guid? locationId = null)
        {
            using var command = Command("SELECT PayloadJson FROM StockMovements WHERE ($variant IS NULL OR VariantId=$variant) AND ($location IS NULL OR LocationId=$location) ORDER BY OccurredUtc,Id",
                ("$variant", variantId?.ToString()), ("$location", locationId?.ToString()));
            using var reader = command.ExecuteReader();
            var values = new List<StockMovement>();
            while (reader.Read()) values.Add(InventoryJson<StockMovement>(reader.GetString(0)));
            return values.AsReadOnly();
        }

        public long GetAverageCostMicros(Guid variantId, Guid branchId)
        {
            using (var cost = Command("SELECT AverageCostMicros FROM InventoryCosts WHERE VariantId=$variant AND BranchId=$branch",
                ("$variant", variantId.ToString()), ("$branch", branchId.ToString())))
            {
                var value = cost.ExecuteScalar();
                if (value is not null && value is not DBNull) return Convert.ToInt64(value, CultureInfo.InvariantCulture);
            }
            using var initial = Command("SELECT InitialCostMinor FROM Variants WHERE Id=$variant", ("$variant", variantId.ToString()));
            var minor = initial.ExecuteScalar();
            if (minor is null) throw new PosException("variant_missing", "La variante no existe.");
            try { return checked(Convert.ToInt64(minor, CultureInfo.InvariantCulture) * InventoryCost.MicrosPerMinor); }
            catch (OverflowException) { throw new PosException("cost_limit", "El costo inicial excede la precisión de inventario."); }
        }

        public IReadOnlyList<SupplierRecord> ListSuppliers()
        {
            using var command = Command("SELECT Id,Name,Reference,Phone,Email,Active FROM Suppliers ORDER BY Name COLLATE NOCASE");
            using var reader = command.ExecuteReader();
            var values = new List<SupplierRecord>();
            while (reader.Read()) values.Add(new(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetBoolean(5)));
            return values.AsReadOnly();
        }
        public void SaveSupplier(SupplierRecord supplier) => Write("""
            INSERT INTO Suppliers VALUES($id,$name,$reference,$phone,$email,$active)
            ON CONFLICT(Id) DO UPDATE SET Name=excluded.Name,Reference=excluded.Reference,Phone=excluded.Phone,Email=excluded.Email,Active=excluded.Active
            """, ("$id", supplier.Id.ToString()), ("$name", supplier.Name), ("$reference", supplier.Reference),
            ("$phone", supplier.Phone), ("$email", supplier.Email), ("$active", supplier.Active ? 1 : 0));

        public PurchaseOrderRecord? GetPurchaseOrder(Guid id) => ListPurchaseOrders().SingleOrDefault(order => order.Id == id);
        public IReadOnlyList<PurchaseOrderRecord> ListPurchaseOrders()
        {
            using var command = Command("SELECT Id,OperationId,SupplierId,BranchId,CreatedUtc,UserId,Status,LinesJson,Version FROM PurchaseOrders ORDER BY CreatedUtc DESC,Id");
            using var reader = command.ExecuteReader();
            var values = new List<PurchaseOrderRecord>();
            while (reader.Read()) values.Add(new(Guid.Parse(reader.GetString(0)), Guid.Parse(reader.GetString(1)), Guid.Parse(reader.GetString(2)), Guid.Parse(reader.GetString(3)),
                DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture), Guid.Parse(reader.GetString(5)), Enum.Parse<PurchaseOrderStatus>(reader.GetString(6)),
                InventoryJson<List<PurchaseOrderLine>>(reader.GetString(7)).AsReadOnly(), reader.GetInt64(8)));
            return values.AsReadOnly();
        }
        public void SavePurchaseOrder(PurchaseOrderRecord order, long? expectedVersion)
        {
            CheckInventoryDocumentVersion("PurchaseOrders", order.Id, expectedVersion);
            Write("""
                INSERT INTO PurchaseOrders VALUES($id,$operation,$supplier,$branch,$utc,$user,$status,$lines,$version)
                ON CONFLICT(Id) DO UPDATE SET Status=excluded.Status,LinesJson=excluded.LinesJson,Version=excluded.Version
                """, ("$id", order.Id.ToString()), ("$operation", order.OperationId.ToString()), ("$supplier", order.SupplierId.ToString()), ("$branch", order.BranchId.ToString()),
                ("$utc", order.CreatedUtc.ToString("O")), ("$user", order.UserId.ToString()), ("$status", order.Status.ToString()),
                ("$lines", JsonSerializer.Serialize(order.Lines)), ("$version", order.Version));
        }

        public StockTransferRecord? GetStockTransfer(Guid id) => ListStockTransfers().SingleOrDefault(transfer => transfer.Id == id);
        public IReadOnlyList<StockTransferRecord> ListStockTransfers()
        {
            using var command = Command("SELECT Id,OperationId,BranchId,OriginLocationId,DestinationLocationId,Status,CreatedUtc,UserId,LinesJson,Version FROM StockTransfers ORDER BY CreatedUtc DESC,Id");
            using var reader = command.ExecuteReader();
            var values = new List<StockTransferRecord>();
            while (reader.Read()) values.Add(new(Guid.Parse(reader.GetString(0)), Guid.Parse(reader.GetString(1)), Guid.Parse(reader.GetString(2)), Guid.Parse(reader.GetString(3)),
                Guid.Parse(reader.GetString(4)), Enum.Parse<TransferStatus>(reader.GetString(5)), DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture),
                Guid.Parse(reader.GetString(7)), InventoryJson<List<TransferLine>>(reader.GetString(8)).AsReadOnly(), reader.GetInt64(9)));
            return values.AsReadOnly();
        }
        public void SaveStockTransfer(StockTransferRecord transfer, long? expectedVersion)
        {
            CheckInventoryDocumentVersion("StockTransfers", transfer.Id, expectedVersion);
            Write("""
                INSERT INTO StockTransfers VALUES($id,$operation,$branch,$origin,$destination,$status,$utc,$user,$lines,$version)
                ON CONFLICT(Id) DO UPDATE SET Status=excluded.Status,LinesJson=excluded.LinesJson,Version=excluded.Version
                """, ("$id", transfer.Id.ToString()), ("$operation", transfer.OperationId.ToString()), ("$branch", transfer.BranchId.ToString()),
                ("$origin", transfer.OriginLocationId.ToString()), ("$destination", transfer.DestinationLocationId.ToString()), ("$status", transfer.Status.ToString()),
                ("$utc", transfer.CreatedUtc.ToString("O")), ("$user", transfer.UserId.ToString()), ("$lines", JsonSerializer.Serialize(transfer.Lines)), ("$version", transfer.Version));
        }

        public PhysicalCountRecord? GetPhysicalCount(Guid id) => ListPhysicalCounts().SingleOrDefault(count => count.Id == id);
        public IReadOnlyList<PhysicalCountRecord> ListPhysicalCounts()
        {
            using var command = Command("SELECT Id,OperationId,LocationId,BranchId,CreatedUtc,UserId,Status,LinesJson,Version FROM PhysicalCounts ORDER BY CreatedUtc DESC,Id");
            using var reader = command.ExecuteReader();
            var values = new List<PhysicalCountRecord>();
            while (reader.Read()) values.Add(new(Guid.Parse(reader.GetString(0)), Guid.Parse(reader.GetString(1)), Guid.Parse(reader.GetString(2)), Guid.Parse(reader.GetString(3)),
                DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture), Guid.Parse(reader.GetString(5)), Enum.Parse<PhysicalCountStatus>(reader.GetString(6)),
                InventoryJson<List<PhysicalCountLine>>(reader.GetString(7)).AsReadOnly(), reader.GetInt64(8)));
            return values.AsReadOnly();
        }
        public void SavePhysicalCount(PhysicalCountRecord count, long? expectedVersion)
        {
            CheckInventoryDocumentVersion("PhysicalCounts", count.Id, expectedVersion);
            Write("""
                INSERT INTO PhysicalCounts VALUES($id,$operation,$location,$branch,$utc,$user,$status,$lines,$version)
                ON CONFLICT(Id) DO UPDATE SET Status=excluded.Status,LinesJson=excluded.LinesJson,Version=excluded.Version
                """, ("$id", count.Id.ToString()), ("$operation", count.OperationId.ToString()), ("$location", count.LocationId.ToString()), ("$branch", count.BranchId.ToString()),
                ("$utc", count.CreatedUtc.ToString("O")), ("$user", count.UserId.ToString()), ("$status", count.Status.ToString()),
                ("$lines", JsonSerializer.Serialize(count.Lines)), ("$version", count.Version));
        }

        private void CheckInventoryDocumentVersion(string table, Guid id, long? expectedVersion)
        {
            // Table names are private constants supplied exclusively by the three methods above.
            using var command = Command($"SELECT Version FROM {table} WHERE Id=$id", ("$id", id.ToString()));
            var persisted = command.ExecuteScalar();
            if ((expectedVersion is null && persisted is not null) || (expectedVersion is not null &&
                (persisted is null || Convert.ToInt64(persisted, CultureInfo.InvariantCulture) != expectedVersion)))
                throw new PosException("inventory_document_changed", "El documento cambió. Actualiza antes de continuar.");
        }

        public InventoryOperationRecord? GetInventoryOperation(Guid operationId)
        {
            using var command = Command("SELECT Kind,UserId,PayloadHash,ResultJson FROM InventoryOperations WHERE OperationId=$id", ("$id", operationId.ToString()));
            using var reader = command.ExecuteReader();
            return reader.Read() ? new(operationId, reader.GetString(0), Guid.Parse(reader.GetString(1)), reader.GetString(2), reader.GetString(3)) : null;
        }
        public void AddInventoryOperation(InventoryOperationRecord operation) => Write("INSERT INTO InventoryOperations VALUES($id,$kind,$user,$hash,$result)",
            ("$id", operation.OperationId.ToString()), ("$kind", operation.Kind), ("$user", operation.UserId.ToString()), ("$hash", operation.PayloadHash), ("$result", operation.ResultJson));
        private static T InventoryJson<T>(string json) => JsonSerializer.Deserialize<T>(json) ?? throw new InvalidDataException("Documento de inventario ilegible.");
    }
}
