-- Se preservan las migraciones anteriores y sus checksums.
ALTER TABLE Products ADD COLUMN Version INTEGER NOT NULL DEFAULT 0 CHECK(Version>=0);
ALTER TABLE Variants ADD COLUMN Version INTEGER NOT NULL DEFAULT 0 CHECK(Version>=0);
ALTER TABLE Variants ADD COLUMN SizeOrder INTEGER NOT NULL DEFAULT 0 CHECK(SizeOrder BETWEEN 0 AND 1000);
CREATE UNIQUE INDEX UX_Products_Reference_NoCase ON Products(Reference COLLATE NOCASE);
CREATE UNIQUE INDEX UX_Variants_Sku_NoCase ON Variants(Sku COLLATE NOCASE);
CREATE UNIQUE INDEX UX_Variants_Attributes_NoCase ON Variants(ProductId,Size COLLATE NOCASE,Color COLLATE NOCASE);
CREATE TABLE CatalogState(Id INTEGER PRIMARY KEY CHECK(Id=1),Revision INTEGER NOT NULL CHECK(Revision>=0));
INSERT INTO CatalogState VALUES(1,0);
CREATE TABLE CatalogImports(
 Token TEXT PRIMARY KEY, UserId TEXT NOT NULL REFERENCES Users(Id), CreatedUtc TEXT NOT NULL,
 CreatedCount INTEGER NOT NULL CHECK(CreatedCount>=0), UpdatedCount INTEGER NOT NULL CHECK(UpdatedCount>=0)
);
CREATE TRIGGER Catalog_Product_Insert AFTER INSERT ON Products BEGIN UPDATE CatalogState SET Revision=Revision+1 WHERE Id=1; END;
CREATE TRIGGER Catalog_Product_Update AFTER UPDATE ON Products BEGIN UPDATE CatalogState SET Revision=Revision+1 WHERE Id=1; END;
CREATE TRIGGER Catalog_Product_Delete AFTER DELETE ON Products BEGIN UPDATE CatalogState SET Revision=Revision+1 WHERE Id=1; END;
CREATE TRIGGER Catalog_Variant_Insert AFTER INSERT ON Variants BEGIN UPDATE CatalogState SET Revision=Revision+1 WHERE Id=1; END;
CREATE TRIGGER Catalog_Variant_Update AFTER UPDATE ON Variants BEGIN UPDATE CatalogState SET Revision=Revision+1 WHERE Id=1; END;
CREATE TRIGGER Catalog_Variant_Delete AFTER DELETE ON Variants BEGIN UPDATE CatalogState SET Revision=Revision+1 WHERE Id=1; END;
CREATE TRIGGER Catalog_Barcode_Insert AFTER INSERT ON Barcodes BEGIN UPDATE CatalogState SET Revision=Revision+1 WHERE Id=1; END;
CREATE TRIGGER Catalog_Barcode_Update AFTER UPDATE ON Barcodes BEGIN UPDATE CatalogState SET Revision=Revision+1 WHERE Id=1; END;
CREATE TRIGGER Catalog_Barcode_Delete AFTER DELETE ON Barcodes BEGIN UPDATE CatalogState SET Revision=Revision+1 WHERE Id=1; END;
