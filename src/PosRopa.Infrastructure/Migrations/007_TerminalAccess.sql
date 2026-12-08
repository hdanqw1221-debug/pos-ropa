CREATE TABLE AllowedTerminalUsers (
    TerminalId TEXT NOT NULL REFERENCES Terminals(Id), UserId TEXT NOT NULL REFERENCES Users(Id),
    PRIMARY KEY(TerminalId,UserId)
);
