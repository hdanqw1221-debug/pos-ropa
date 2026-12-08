# Modelo de datos — migraciones 1 a 8

La fuente ejecutable es src/PosRopa.Infrastructure/Migrations.
SqlitePosStore.ApplyMigrations aplica SQL incrustado y verifica versiones continuas
y SHA256 de cada script aplicado. Rechaza versiones futuras y retrocesos. Una
ampliación requiere otra migración; no se modifica el SQL aplicado.

| Versión | Script | Aporte |
| --- | --- | --- |
| 1 | 001_Initial.sql | Comercio, ubicaciones, acceso, catálogo y auditoría |
| 2 | 002_AuditIndexes.sql | Índices de auditoría y referencias |
| 3 | 003_Catalog.sql | Versiones, revisión e importaciones |
| 4 | 004_Inventory.sql | Libro, saldos, costos, compras, traslados y conteos |
| 5 | 005_Commerce.sql | Documentos JSON y resultados de operaciones |
| 6 | 006_CommercePermissions.sql | Permisos de clientes y reportes |
| 7 | 007_TerminalAccess.sql | Asignación a terminales adicionales |
| 8 | 008_ImmutableDocuments.sql | Inmutabilidad financiera e índices JSON |

## Maestros y acceso

| Tablas | Datos y restricciones |
| --- | --- |
| Businesses | País, moneda, escala 0–4, zona horaria, demo e inactividad |
| Branches, Locations | Sucursal; ubicaciones Mostrador/Bodega únicas por sucursal |
| Registers, Terminals, AppState | Cajas, terminales y singleton de contexto original |
| Roles, Permissions, RolePermissions | Permisos comprobados dentro del caso de uso |
| Users | Usuario único, hash PBKDF2, estado, intentos, bloqueo, marca y versión |
| AllowedTerminalUsers | PK terminal/usuario y referencias foráneas |
| Audit | Actor, sucursal, caja, UTC, OperationId, acción, motivo y referencia |
| Settings | Etiquetas, impuestos, integración, impresora por terminal y respaldos |

El contexto de una instancia central se deriva de su terminal registrada y no
reescribe AppState. El servicio valida usuario y terminal. Los vínculos relacionales
usan claves foráneas y los GUID se guardan como texto estándar.

## Catálogo e inventario

| Tablas | Datos y restricciones |
| --- | --- |
| Products, Variants | Referencia/SKU únicos NOCASE, talla/color, versiones y precios menores |
| Barcodes | Código textual BINARY único; conserva ceros iniciales |
| CatalogState, CatalogImports | Revisión por triggers y resultado de importación |
| StockBalances | PK variante/ubicación/condición; cantidad, reservado, tránsito y versión |
| StockMovements | Deltas, costo, referencia, actor y UTC; UPDATE/DELETE prohibidos |
| InventoryCosts | Promedio por variante/sucursal en millonésimas de unidad menor |
| Suppliers | Nombre único NOCASE y contacto |
| PurchaseOrders | Proveedor, sucursal, actor, estado, líneas JSON, versión y OperationId |
| StockTransfers | Origen/destino diferentes, líneas JSON, estado y versión |
| PhysicalCounts | Cantidades/versiones esperadas, recuento, ubicación y versión |
| InventoryOperations | OperationId PK, actor, tipo, huella y resultado JSON |

Los saldos no pueden ser negativos; reservado ≤ cantidad. Solo Salable puede
tener reserva o tránsito. Disponible es cantidad vendible menos reservado;
tránsito no integra la cantidad física de destino. ApplyStockMovement confirma
saldo y asiento juntos. Un conteo con versión obsoleta no pisa movimientos nuevos.

## Documentos comerciales

CommerceState tiene PK (Kind,Id) y Payload con CHECK(json_valid(Payload)).
GetState<T>, ListState<T> y SaveState<T> son contratos internos; no hay API para
enviar un Kind, tipo CLR o SQL arbitrario.

| Kind | Modelo o función |
| --- | --- |
| sale, return | SaleRecord y ReturnRecord: instantáneas y compensaciones |
| shift, cash, count | Turno, movimientos por medio y conteos conservados |
| customer, layaway | Cliente, reserva, precio congelado, anticipos y entrega |
| balance, balance.entry, loyalty | Saldo actual y asientos de regalo/crédito/puntos |
| cart, cart-recovered | Carrito suspendido y marca de recuperación única |
| policy, price, promotion | Políticas, precios fechados y promociones |
| print, external | Intentos de impresión y efectos externos |
| integrated-payment, payment-compensation | Autorización y reversión |
| fiscal-dispatch, fiscal-correction, integration-retry | Despachos y reintentos explícitos |

La migración 8 prohíbe UPDATE/DELETE de sale, return, cash, count, balance.entry,
loyalty y fiscal-correction. Turnos, apartados, saldos y despachos sí evolucionan
mediante casos de uso. Los vínculos dentro del JSON no son claves foráneas SQLite:
el servicio valida existencia, pertenencia e invariantes bajo transacción.

OperationResults guarda Id PK, usuario, tipo, huella, resultado JSON y UTC.
Sus triggers impiden UPDATE/DELETE. Sequences asigna números dentro del bloqueo;
la venta usa una secuencia por sucursal. Documents, presente desde la migración 1,
es una tabla base que no constituye la fuente de las ventas actuales:
esas residen en CommerceState.

## Unidades e historia

Los campos *Minor son enteros de unidad menor. *Micros representa millonésimas de
unidad menor. Cantidades físicas son enteras; importes comerciales no usan double.
La venta conserva SKU, descripción, cantidad, precio, descuento, impuesto,
promoción, costo, actor, sucursal, caja, terminal, turno, moneda y escala.

Los eventos usan UTC. BusinessDate es la fecha local de apertura del turno. La
devolución usa su propio turno y tramos históricos acumulativos de la venta.
Modificar catálogo o reloj no recalcula un ticket. Las imágenes se identifican
por clave SHA256; el respaldo incluye esas imágenes y la base consistente.

El diario HTTP del cliente es independiente: solo contiene metadatos para resolver
incertidumbre y no almacena tickets ni copia operativa de la base.

## Consulta y capacidad

La migración 8 indexa Kind y fecha comercial JSON, además del OperationId de venta.
Algunas consultas ListState<T> deserializan un tipo completo antes de filtrar por
sucursal o período. Todavía no existe paginación SQL general ni proveedor PostgreSQL.
Un despliegue mayor debe contrastar su volumen con las mediciones y adaptar
consultas sin alterar los límites transaccionales.
