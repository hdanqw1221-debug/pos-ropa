-- Cambio aditivo: conserva todos los registros creados con versión 1.
CREATE INDEX IX_Audit_OccurredUtc ON Audit(OccurredUtc DESC);
CREATE INDEX IX_Audit_OperationId ON Audit(OperationId);
CREATE INDEX IX_Documents_CreatedUtc ON Documents(CreatedUtc);
CREATE INDEX IX_Documents_UserId ON Documents(UserId);
CREATE INDEX IX_Barcodes_VariantId ON Barcodes(VariantId);
CREATE INDEX IX_Variants_ProductId ON Variants(ProductId);
