INSERT INTO Permissions(Name) VALUES('clientes.administrar'),('reportes.consultar');
INSERT INTO RolePermissions(Role,Permission)
SELECT r.Name,p.Name FROM Roles r CROSS JOIN Permissions p WHERE
 (r.Name='Administrator' AND p.Name IN ('clientes.administrar','reportes.consultar')) OR
 (r.Name='Supervisor' AND p.Name IN ('clientes.administrar','reportes.consultar')) OR
 (r.Name='Cashier' AND p.Name='clientes.administrar');
