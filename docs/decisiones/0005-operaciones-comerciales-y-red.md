# ADR 0005 — Operaciones comerciales y servidor central

Estado: implementado en 0.3.0. Fecha: 2026-12-08.

Se conserva PosService como frontera de autorización y transacciones para escritorio
y servidor. ASP.NET Core ofrece rutas finitas con DTO tipados. Cada sesión obtiene
servicio y contexto de terminal registrado. El cliente no elige el rol efectivo
ni ejecuta SQL.

SQLite reside en el disco local del servicio. Las cajas centrales usan PosHttpClient;
no comparten el archivo ni confirman desconectadas. No se incorpora PostgreSQL ni
sincronización posterior. Serializar escritores y revalidar bajo transacción
resuelve competencia por stock, saldo y cierre en el volumen ensayado.

CommerceState almacena documentos JSON de tipos definidos. Inventario, maestros,
acceso e idempotencia conservan tablas específicas. Esta decisión reduce migraciones
de documentos en la primera implementación, a cambio de vínculos JSON validados
por el servicio y consultas que pueden cargar un tipo completo.

Venta, pagos, caja, stock, reserva/saldo, resultado y auditoría se confirman juntos.
La migración 8 impide modificar documentos financieros históricos. Turnos,
apartados e integraciones evolucionan conservando movimientos y compensaciones.

La aceptación incluye SQLite real, HTTP concurrente, respuesta perdida después
del commit y reinicio. Mayor volumen requiere medir y adaptar consultas; no se
atribuye capacidad ilimitada ni alta disponibilidad al servidor único.
