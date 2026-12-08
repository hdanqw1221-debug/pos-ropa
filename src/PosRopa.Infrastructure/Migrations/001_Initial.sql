CREATE TABLE Businesses (
 Id TEXT PRIMARY KEY, Name TEXT NOT NULL CHECK(length(Name) BETWEEN 1 AND 100),
 CountryCode TEXT NOT NULL CHECK(length(CountryCode)=2),
 CurrencyCode TEXT NOT NULL CHECK(length(CurrencyCode)=3),
 CurrencyScale INTEGER NOT NULL CHECK(CurrencyScale BETWEEN 0 AND 4),
 TimeZoneId TEXT NOT NULL, IsDemo INTEGER NOT NULL CHECK(IsDemo IN (0,1)),
 InactivityMinutes INTEGER NOT NULL CHECK(InactivityMinutes BETWEEN 1 AND 120)
);
CREATE TABLE Branches (Id TEXT PRIMARY KEY, BusinessId TEXT NOT NULL REFERENCES Businesses(Id), Name TEXT NOT NULL);
CREATE TABLE Locations (
 Id TEXT PRIMARY KEY, BranchId TEXT NOT NULL REFERENCES Branches(Id), Name TEXT NOT NULL,
 Kind TEXT NOT NULL CHECK(Kind IN ('Mostrador','Bodega')), UNIQUE(BranchId,Name)
);
CREATE TABLE Registers (Id TEXT PRIMARY KEY, BranchId TEXT NOT NULL REFERENCES Branches(Id), Name TEXT NOT NULL, UNIQUE(BranchId,Name));
CREATE TABLE Terminals (Id TEXT PRIMARY KEY, RegisterId TEXT NOT NULL REFERENCES Registers(Id), Name TEXT NOT NULL UNIQUE);
CREATE TABLE AppState (
 Id INTEGER PRIMARY KEY CHECK(Id=1), BusinessId TEXT NOT NULL UNIQUE REFERENCES Businesses(Id),
 BranchId TEXT NOT NULL REFERENCES Branches(Id), RegisterId TEXT NOT NULL REFERENCES Registers(Id),
 TerminalId TEXT NOT NULL REFERENCES Terminals(Id)
);
CREATE TABLE Roles (Name TEXT PRIMARY KEY);
INSERT INTO Roles(Name) VALUES ('Administrator'),('Supervisor'),('Cashier'),('Inventory');
CREATE TABLE Permissions (Name TEXT PRIMARY KEY);
INSERT INTO Permissions(Name) VALUES
 ('usuarios.administrar'),('configuracion.administrar'),('auditoria.consultar'),
 ('catalogo.administrar'),('costos.consultar'),('ventas.cobrar'),('ventas.descontar'),
 ('cajon.abrir'),('ventas.devolver'),('caja.mover'),('caja.cerrar'),('inventario.ajustar'),
 ('respaldos.crear'),('respaldos.restaurar'),('integraciones.administrar');
CREATE TABLE RolePermissions (
 Role TEXT NOT NULL REFERENCES Roles(Name), Permission TEXT NOT NULL REFERENCES Permissions(Name),
 PRIMARY KEY(Role,Permission)
);
INSERT INTO RolePermissions SELECT 'Administrator',Name FROM Permissions;
INSERT INTO RolePermissions VALUES
 ('Supervisor','costos.consultar'),('Supervisor','ventas.cobrar'),('Supervisor','ventas.descontar'),
 ('Supervisor','cajon.abrir'),('Supervisor','ventas.devolver'),('Supervisor','caja.mover'),
 ('Supervisor','caja.cerrar'),('Supervisor','inventario.ajustar'),
 ('Cashier','ventas.cobrar'),('Cashier','caja.cerrar'),
 ('Inventory','catalogo.administrar'),('Inventory','costos.consultar'),('Inventory','inventario.ajustar');
CREATE TABLE Users (
 Id TEXT PRIMARY KEY, Username TEXT NOT NULL UNIQUE CHECK(length(Username) BETWEEN 3 AND 40),
 DisplayName TEXT NOT NULL, Role TEXT NOT NULL REFERENCES Roles(Name),
 Active INTEGER NOT NULL CHECK(Active IN (0,1)), PasswordHash TEXT NOT NULL,
 FailedAttempts INTEGER NOT NULL DEFAULT 0 CHECK(FailedAttempts >= 0), LockoutUntilUtc TEXT,
 SecurityStamp TEXT NOT NULL, Version INTEGER NOT NULL DEFAULT 0 CHECK(Version >= 0)
);
CREATE TABLE Products (
 Id TEXT PRIMARY KEY, Reference TEXT NOT NULL UNIQUE, Name TEXT NOT NULL,
 Category TEXT NOT NULL DEFAULT '', Brand TEXT NOT NULL DEFAULT '', Collection TEXT NOT NULL DEFAULT '',
 Season TEXT NOT NULL DEFAULT '', ImagePath TEXT, Active INTEGER NOT NULL DEFAULT 1 CHECK(Active IN (0,1))
);
CREATE TABLE Variants (
 Id TEXT PRIMARY KEY, ProductId TEXT NOT NULL REFERENCES Products(Id), Sku TEXT NOT NULL UNIQUE,
 Size TEXT NOT NULL, Color TEXT NOT NULL, Unit TEXT NOT NULL DEFAULT 'prenda',
 PriceMinor INTEGER NOT NULL CHECK(PriceMinor >= 0), InitialCostMinor INTEGER NOT NULL CHECK(InitialCostMinor >= 0),
 MinimumStock INTEGER NOT NULL DEFAULT 0 CHECK(MinimumStock >= 0), TaxProfile TEXT NOT NULL DEFAULT 'demo-sin-impuesto',
 Active INTEGER NOT NULL DEFAULT 1 CHECK(Active IN (0,1)), UNIQUE(ProductId,Size,Color)
);
CREATE TABLE Barcodes (
 Code TEXT PRIMARY KEY COLLATE BINARY, VariantId TEXT NOT NULL REFERENCES Variants(Id), Format TEXT NOT NULL
);
CREATE TABLE Documents (
 Id TEXT PRIMARY KEY, OperationId TEXT NOT NULL UNIQUE, Kind TEXT NOT NULL,
 Number TEXT NOT NULL, Status TEXT NOT NULL, CreatedUtc TEXT NOT NULL,
 UserId TEXT NOT NULL REFERENCES Users(Id), BranchId TEXT NOT NULL REFERENCES Branches(Id),
 RegisterId TEXT NOT NULL REFERENCES Registers(Id), UNIQUE(Kind,BranchId,Number)
);
CREATE TABLE Sequences (
 Kind TEXT NOT NULL, ScopeId TEXT NOT NULL, NextValue INTEGER NOT NULL CHECK(NextValue > 0),
 PRIMARY KEY(Kind,ScopeId)
);
CREATE TABLE Audit (
 Id TEXT PRIMARY KEY, OperationId TEXT NOT NULL, OccurredUtc TEXT NOT NULL,
 UserId TEXT REFERENCES Users(Id), BranchId TEXT REFERENCES Branches(Id),
 RegisterId TEXT REFERENCES Registers(Id), Action TEXT NOT NULL, Reason TEXT NOT NULL, Reference TEXT
);
CREATE TABLE Settings (Key TEXT PRIMARY KEY, Value TEXT NOT NULL);
