CREATE TABLE StockBalances(
 VariantId TEXT NOT NULL REFERENCES Variants(Id), LocationId TEXT NOT NULL REFERENCES Locations(Id),
 Condition TEXT NOT NULL CHECK(Condition IN('Salable','Damaged','Review')),
 Quantity INTEGER NOT NULL CHECK(Quantity>=0), Reserved INTEGER NOT NULL CHECK(Reserved>=0 AND Reserved<=Quantity),
 Transit INTEGER NOT NULL CHECK(Transit>=0), Version INTEGER NOT NULL CHECK(Version>=0),
 CHECK(Condition='Salable' OR (Reserved=0 AND Transit=0)), PRIMARY KEY(VariantId,LocationId,Condition));
CREATE TABLE InventoryCosts(VariantId TEXT NOT NULL REFERENCES Variants(Id), BranchId TEXT NOT NULL REFERENCES Branches(Id),
 AverageCostMicros INTEGER NOT NULL CHECK(AverageCostMicros>=0), PRIMARY KEY(VariantId,BranchId));
CREATE TABLE StockMovements(
 Id TEXT PRIMARY KEY, OperationId TEXT NOT NULL, VariantId TEXT NOT NULL REFERENCES Variants(Id),
 LocationId TEXT NOT NULL REFERENCES Locations(Id), Condition TEXT NOT NULL, QuantityDelta INTEGER NOT NULL,
 ReservedDelta INTEGER NOT NULL, TransitDelta INTEGER NOT NULL, UnitCostMicros INTEGER NOT NULL CHECK(UnitCostMicros>=0),
 Revalue INTEGER NOT NULL CHECK(Revalue IN(0,1)), Kind TEXT NOT NULL, Reason TEXT NOT NULL, Reference TEXT NOT NULL,
 OccurredUtc TEXT NOT NULL, UserId TEXT NOT NULL REFERENCES Users(Id), BranchId TEXT NOT NULL REFERENCES Branches(Id),
 PayloadJson TEXT NOT NULL);
CREATE INDEX IX_StockMovements_VariantLocation ON StockMovements(VariantId,LocationId,OccurredUtc,Id);
CREATE INDEX IX_StockMovements_Operation ON StockMovements(OperationId);
CREATE TRIGGER StockMovements_ImmutableUpdate BEFORE UPDATE ON StockMovements BEGIN SELECT RAISE(ABORT,'Stock ledger is immutable'); END;
CREATE TRIGGER StockMovements_ImmutableDelete BEFORE DELETE ON StockMovements BEGIN SELECT RAISE(ABORT,'Stock ledger is immutable'); END;
CREATE TABLE Suppliers(Id TEXT PRIMARY KEY, Name TEXT NOT NULL, Reference TEXT NOT NULL, Phone TEXT NOT NULL,
 Email TEXT NOT NULL, Active INTEGER NOT NULL CHECK(Active IN(0,1)));
CREATE UNIQUE INDEX IX_Suppliers_Name ON Suppliers(Name COLLATE NOCASE);
CREATE TABLE PurchaseOrders(Id TEXT PRIMARY KEY, OperationId TEXT NOT NULL UNIQUE, SupplierId TEXT NOT NULL REFERENCES Suppliers(Id),
 BranchId TEXT NOT NULL REFERENCES Branches(Id), CreatedUtc TEXT NOT NULL, UserId TEXT NOT NULL REFERENCES Users(Id),
 Status TEXT NOT NULL, LinesJson TEXT NOT NULL, Version INTEGER NOT NULL CHECK(Version>=0));
CREATE TABLE StockTransfers(Id TEXT PRIMARY KEY, OperationId TEXT NOT NULL UNIQUE, BranchId TEXT NOT NULL REFERENCES Branches(Id),
 OriginLocationId TEXT NOT NULL REFERENCES Locations(Id), DestinationLocationId TEXT NOT NULL REFERENCES Locations(Id),
 Status TEXT NOT NULL, CreatedUtc TEXT NOT NULL, UserId TEXT NOT NULL REFERENCES Users(Id), LinesJson TEXT NOT NULL,
 Version INTEGER NOT NULL CHECK(Version>=0), CHECK(OriginLocationId<>DestinationLocationId));
CREATE TABLE PhysicalCounts(Id TEXT PRIMARY KEY, OperationId TEXT NOT NULL UNIQUE, LocationId TEXT NOT NULL REFERENCES Locations(Id),
 BranchId TEXT NOT NULL REFERENCES Branches(Id), CreatedUtc TEXT NOT NULL, UserId TEXT NOT NULL REFERENCES Users(Id),
 Status TEXT NOT NULL, LinesJson TEXT NOT NULL, Version INTEGER NOT NULL CHECK(Version>=0));
CREATE TABLE InventoryOperations(OperationId TEXT PRIMARY KEY, Kind TEXT NOT NULL, UserId TEXT NOT NULL REFERENCES Users(Id),
 PayloadHash TEXT NOT NULL, ResultJson TEXT NOT NULL);
