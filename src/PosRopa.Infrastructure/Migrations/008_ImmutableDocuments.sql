CREATE TRIGGER Commerce_Immutable_Update BEFORE UPDATE ON CommerceState
WHEN OLD.Kind IN ('sale','return','cash','count','balance.entry','loyalty','fiscal-correction')
BEGIN SELECT RAISE(ABORT,'immutable_document'); END;
CREATE TRIGGER Commerce_Immutable_Delete BEFORE DELETE ON CommerceState
WHEN OLD.Kind IN ('sale','return','cash','count','balance.entry','loyalty','fiscal-correction')
BEGIN SELECT RAISE(ABORT,'immutable_document'); END;
CREATE TRIGGER Operations_Immutable_Update BEFORE UPDATE ON OperationResults
BEGIN SELECT RAISE(ABORT,'immutable_operation'); END;
CREATE TRIGGER Operations_Immutable_Delete BEFORE DELETE ON OperationResults
BEGIN SELECT RAISE(ABORT,'immutable_operation'); END;
CREATE INDEX IX_Commerce_Kind_Date ON CommerceState(Kind,json_extract(Payload,'$.BusinessDate'));
CREATE INDEX IX_Commerce_Sale_Operation ON CommerceState(json_extract(Payload,'$.OperationId')) WHERE Kind='sale';
