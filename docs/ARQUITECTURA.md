# Arquitectura 0.3.0

El escritorio local y el servidor central ejecutan los mismos casos de uso. En
ambos modos SQLite reside en el disco del equipo que ejecuta PosService. Las
terminales centrales utilizan HTTP y no comparten el archivo de datos.

| Proyecto | Responsabilidad real |
| --- | --- |
| PosRopa.Domain | Dinero, inventario, documentos, roles, políticas y estados |
| PosRopa.Application | PosService parcial, permisos, validaciones y transacciones |
| PosRopa.Infrastructure | SQLite, contraseñas, archivos, impresión, respaldos y cliente HTTP |
| PosRopa.Desktop | WPF, composición local/central, catálogo y formularios |
| PosRopa.Server | ASP.NET Core, sesiones remotas y rutas finitas hacia PosService |
| PosRopa.Tests | Reglas, SQLite, concurrencia, simuladores y transporte |
| PosRopa.NetworkSmoke | Ensayo con Kestrel real y varias terminales HTTP |

~~~mermaid
flowchart LR
    L[MainWindow local] --> LA[PosOperationsUiAdapter]
    LA --> S[PosService]
    R[RemoteWindow central] --> RA[RemoteOperationsUiAdapter]
    RA --> H[PosHttpClient]
    H --> API[API ASP.NET Core]
    API --> S
    S --> U[IPosStore Read / Write]
    U --> DB[(SQLite en disco local)]
    S --> E[Contratos de periféricos y proveedores]
~~~

## Casos de uso y presentación

PosService.cs gestiona configuración, credenciales y sesión. Sus archivos parciales
CatalogService, CatalogImportService, InventoryService, CommerceService,
CustomersService, ReportsService, PeripheralsService, IntegrationService,
NetworkService y AdvancedConfigurationService comparten sesión y unidad de trabajo.

MainWindow y CatalogControl combinan XAML y código. OperationsControl,
AdvancedOperationsControl y RemoteWindow construyen formularios WPF mediante código.
No se afirma una implementación MVVM. IOperationsUiAdapter traduce datos visuales;
el adaptador local llama al servicio y el remoto a PosHttpClient. Ocultar un botón
no concede ni sustituye permisos. La ventana remota recarga su instantánea en
segundo plano antes de refrescar los controles.

## Atomicidad e idempotencia

IPosStore.Read usa una transacción diferida. Write obtiene el bloqueo mediante
BeginTransaction(deferred: false), comprueba usuario, terminal y permiso, y devuelve
el resultado después de Commit. Las excepciones revierten ese caso de uso. Cada
conexión activa claves foráneas; se usa WAL y espera de bloqueo limitada.

La venta confirma instantánea, pagos, caja, stock, reserva/saldo, resultado
idempotente y auditoría en una transacción. Cotizar y suspender un carrito no
reservan stock. Devolver o anular produce compensaciones. Los triggers de la
migración 8 impiden actualizar o borrar documentos financieros confirmados.

OperationResults e InventoryOperations conservan clave, actor, huella y resultado.
Repetir una petición conserva su resultado; reutilizar la clave con otro contenido
produce conflicto. Las versiones de saldo, compra, traslado y conteo protegen
revisiones concurrentes. StockMovements es el libro inmutable y StockBalances su
saldo materializado.

Los importes operativos usan enteros de unidad menor; la entrada visual usa
decimal y escala explícita. El costo promedio usa millonésimas de unidad menor.
MoneyMath.Allocate reparte residuos por mayor resto y posición estable. La venta
conserva descripción, precio, descuentos, impuestos y costo históricos. La fecha
comercial corresponde a la apertura del turno.

## Acceso y contexto central

PBKDF2 se verifica fuera del bloqueo de escritura; después se relee la cuenta
bajo transacción para conservar contadores y bloqueo. Require comprueba
inactividad monotónica, cuenta activa, SecurityStamp, permiso persistido y acceso
a terminal. Ningún rol enviado por una pantalla determina la autorización.

SqlitePosStore(databasePath, terminalId) cambia el contexto leído de terminal,
caja y sucursal sin modificar AppState. La terminal original conserva operadores;
las adicionales requieren asignación, salvo administradores. Los casos de uso
filtran documentos e inventario según la sucursal efectiva.

El servidor crea un PosService por sesión, conserva solo el hash del token opaco
y serializa peticiones de esa sesión. Tokens e inactividad viven en memoria;
los resultados comerciales son durables. Reiniciar exige autenticar de nuevo
y permite consultar operaciones anteriores.

## Efectos externos y recuperación

Impresora, cajón, autorización de pago y fiscalidad tienen intención e intentos
persistidos independientes. Un resultado desconocido exige consulta o revisión.
Reimprimir una copia no cobra, no mueve stock ni dispara el cajón. La cola Windows
y TCP acreditan su nivel de entrega sin demostrar papel ni apertura física.

RemoteOperationJournal guarda antes del envío servidor, usuario, terminal,
OperationId, ruta, huella y fecha, sin contenido de venta ni credenciales. Un mutex
y reemplazo de archivo protegen actualizaciones concurrentes. Al reconectar se
consulta el resultado; un ID desconocido permanece pendiente. No se reconstruye
automáticamente un cobro tras reiniciar ni se introduce una base cliente de respaldo.

DatabaseBackup usa la API de copia SQLite y un ZIP con imágenes y manifiesto.
La restauración valida en una carpeta nueva. BackupCoordinator comprueba que
siga autorizado quien configuró el plan; CentralBackupWorker lo revisa cada minuto
y cancela su espera al detener el servidor.

## Límites

CommerceState almacena documentos JSON tipados. Algunas consultas cargan un tipo
completo antes de filtrar; no se afirma capacidad ilimitada ni equivalencia con
un modelo PostgreSQL normalizado. No hay proveedor PostgreSQL, sincronización
desconectada ni disponibilidad automática entre servidores.

El despliegue requiere certificado HTTPS, permisos del sistema y cuenta de servicio.
Los adaptadores bancarios/fiscales reales y periféricos físicos requieren validación
específica. Véanse [MODO_RED.md](MODO_RED.md), [MODELO_DATOS.md](MODELO_DATOS.md),
[INTEGRACIONES.md](INTEGRACIONES.md) y [PERIFERICOS.md](PERIFERICOS.md).
