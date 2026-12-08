CREATE TABLE CommerceState (
    Kind TEXT NOT NULL, Id TEXT NOT NULL, Payload TEXT NOT NULL CHECK(json_valid(Payload)),
    PRIMARY KEY(Kind,Id)
);
CREATE TABLE OperationResults (
    Id TEXT PRIMARY KEY, UserId TEXT NOT NULL REFERENCES Users(Id), Kind TEXT NOT NULL,
    Fingerprint TEXT NOT NULL, ResultJson TEXT NOT NULL CHECK(json_valid(ResultJson)), OccurredUtc TEXT NOT NULL
);
CREATE INDEX IX_OperationResults_Date ON OperationResults(OccurredUtc);
