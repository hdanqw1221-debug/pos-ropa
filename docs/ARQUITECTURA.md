# Arquitectura 0.5.0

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
| PosRopa.AdvancedUiSmoke | Recorridos WPF sin ventana visible para configuración local, formularios remotos y bindings |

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
CatalogService, CatalogImportService, InventoryService, InventoryMaintenanceService,
InventoryReportsService, CommerceService, CustomersService, CustomerWorkspaceService,
ReportsService, PeripheralsService, PrinterWorkspaceService, ShiftApprovalService,
IntegrationService, NetworkService y AdvancedConfigurationService comparten sesión
y unidad de trabajo.

ProductionSettingsService añade la política de medios de pago y preparación de
la operación comercial local. Los controles SalesPosControl, PaymentDialog,
CashRegisterControl y SalesHistoryControl separan carrito, cobro, arqueo e
historial. ProductionReadinessControl y DatabaseImportControl son herramientas
administrativas locales; no sustituyen los permisos de los casos de uso.

MainWindow y CatalogControl combinan XAML y código. OperationsControl,
InventoryWorkspaceControl, CustomerWorkspaceControl, ReportingWorkspaceControl,
PrinterWorkspaceControl, ShiftApprovalControl, TerminalManagementControl,
AdvancedOperationsControl y RemoteWindow construyen formularios WPF mediante código.
No se afirma una implementación MVVM. Los adaptadores locales invocan `PosService` y
los remotos invocan `PosHttpClient` (apoyado en `PosHttpOperations`,
`PosHttpPrinterWorkspace` y `PosHttpReportingWorkspace`) con los mismos contratos de
uso. Ocultar un botón no concede ni sustituye permisos. La ventana remota recarga su
instantánea en segundo plano antes de refrescar los controles.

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

SqlitePosStore(databasePath, terminalId, pooling) cambia el contexto leído de terminal,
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

`SqlitePosStore` rechaza rutas UNC y unidades de red antes de crear o abrir la
base operativa (los destinos de respaldo permanecen independientes). El archivo
central reside únicamente en disco local del servidor.

DatabaseBackup usa la API de copia SQLite y un ZIP con imágenes y manifiesto.
La restauración valida en una carpeta nueva. BackupCoordinator comprueba que
siga autorizado quien configuró el plan; CentralBackupWorker lo revisa cada minuto
y cancela su espera al detener el servidor.

## Datos fuera del programa y selección de carpeta

Los binarios y los datos tienen ciclos independientes. El directorio local
predeterminado es `%LOCALAPPDATA%/PosRopa`, con `data/posropa.db`, `images`,
respaldos y registros separados del ejecutable. Una actualización del programa
abre esa misma base y aplica las migraciones compatibles; no obliga a exportar
e importar ni crea otro comercio para sustituir el existente.

`DataDirectoryPreferences` recuerda una elección explícita en
`%LOCALAPPDATA%/PosRopa/startup.json`, por usuario Windows. Exige una base local
existente y publica el JSON mediante reemplazo atómico. En el arranque local
normal, la preferencia tiene prioridad sobre la carpeta predeterminada;
`--data-dir` tiene prioridad sobre ambas. Los ensayos y el modo central no
utilizan esa preferencia para abrir una base local. Si falta la base elegida o
la preferencia es inválida, se informa el error antes de crear otra base.

`DataDirectoryLauncher` abre una instancia distinta usando argumentos
estructurados. Abrir una copia y elegirla para próximos inicios son acciones
separadas. La instancia actual conserva su carpeta y no cierra el POS del
operador al abrir una recuperación.

## Recuperación completa del mismo POS

`DatabaseImportService` admite un respaldo ZIP de este POS o una base SQLite
compatible con sus migraciones. No fusiona ventas ni convierte otros sistemas.
La vista previa usa una copia privada: para SQLite se obtiene una instantánea
mediante `BackupDatabase`; para ZIP se fija el archivo antes de verificarlo.
Se reutilizan las comprobaciones de `DatabaseBackup`, incluidos hashes de
imágenes, esquema, integridad y referencias. El origen permanece intacto.

La confirmación toma otra instantánea y compara su huella con la examinada;
un cambio requiere nueva vista previa. Se autentica un administrador del
origen sobre la copia y las migraciones se aplican solo allí. Las conexiones
de la copia usan `pooling: false`; no se vacían las conexiones del operador.
Una carpeta temporal del mismo volumen permite publicar por cambio de nombre
después de verificar de nuevo que el destino está vacío. El destino debe ser
local, directo y nuevo o completamente vacío; nunca se sobrescribe la base
activa. Las bases SQLite compartidas en red se rechazan como origen vivo;
puede recuperarse un ZIP consistente.

En una instalación configurada, la interfaz revalida al administrador actual y
sus permisos de crear/restaurar respaldos, y crea una copia previa antes de
importar. En primera ejecución se exige la cuenta administradora del origen.
Usuarios, documentos, saldos e identidades de reintento se conservan. Se registra
la recuperación en la copia; abrirla requiere iniciar sesión con sus cuentas.
Los secretos externos y el diario independiente de proveedor no se reconstruyen.

## Perfil comercial local

`OperatingPolicy` reside en Settings y controla nuevos cobros con tarjeta
manual, transferencia o tarjeta integrada; los saldos internos permanecen
separados. Su ausencia conserva los valores anteriores. La política viaja con
el estado operativo local/HTTP y el caso de uso vuelve a validarla antes de
confirmar efectos, incluso si una pantalla tenía una consulta anterior.

`ConfigureLocalCommercialOperation` exige configuración y respaldo autorizados,
turnos cerrados y autorizaciones externas pendientes resueltas. La interfaz crea
una copia verificada antes de cambiar el perfil. Activa `IsDemo = false`,
deshabilita el cobro integrado y mantiene usuarios, documentos y saldos. Los
simuladores bancarios/fiscales rechazan su uso fuera de demostración. El estado
de preparación diferencia configuración guardada, respaldo programado y pruebas
físicas pendientes; no declara certificación de equipos ni obligaciones fiscales.

## Límites

CommerceState almacena documentos JSON tipados. Algunas consultas cargan un tipo
completo antes de filtrar; no se afirma capacidad ilimitada ni equivalencia con
un modelo PostgreSQL normalizado. No hay proveedor PostgreSQL, sincronización
desconectada ni disponibilidad automática entre servidores.

El despliegue requiere certificado HTTPS, permisos del sistema y cuenta de servicio.
Los adaptadores bancarios/fiscales reales y periféricos físicos requieren validación
específica. Véanse [MODO_RED.md](MODO_RED.md), [MODELO_DATOS.md](MODELO_DATOS.md),
[INTEGRACIONES.md](INTEGRACIONES.md) y [PERIFERICOS.md](PERIFERICOS.md).
