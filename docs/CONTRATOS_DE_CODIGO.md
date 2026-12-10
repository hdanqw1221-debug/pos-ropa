# Contratos implementados — 0.6.0

`CreateQuickProduct(QuickProductRequest)` es un caso local idempotente con ID
estable: crea producto/variante/código y existencia inicial en una única escritura.
Requiere catálogo, costos e inventario antes de recuperar cualquier resultado.
Valida ubicación en la sucursal, conserva ceros en el código y genera código
Code128 interno de doce dígitos si está vacío. Rechaza duplicados y revierte
catálogo si falla la entrada de stock. Devuelve `QuickProductResult`; no agrega
una ruta HTTP. Los formularios remotos existentes conservan su contrato.

`QuickInventoryJournal` conserva `QuickProductRequest` o `StockAdjustmentRequest`
antes de escribir; mutex por ruta, temporal vaciado y renombrado protegen el diario.
Su archivo se limita a datos/usuario/sucursal y no se sube a Git ni al ZIP de base
e imágenes. `PeripheralPresets.T150Usb58` prepara Windows RAW, 58 mm, ibm850/tabla2,
cuatro líneas y corte apagado. `UsbThermalSetupControl` enumera colas locales y
carga campos, sin guardar perfil, imprimir ni abrir cajón.

PosService es una clase parcial en src/PosRopa.Application. Require revalida
sesión, actividad, marca de seguridad, permiso persistido y acceso a terminal en
la misma unidad de trabajo. IPosStore.Write serializa escritores; cualquier
excepción revierte la unidad completa. El servicio central invoca estos mismos
métodos y no acepta un rol ni SQL enviado por el cliente.

## Contratos con efectos financieros

| Caso y archivo | Entrada / permiso | Resultado e invariantes | Errores y comprobación |
| --- | --- | --- | --- |
| ConfirmSale — CommerceService.cs | SaleRequest con OperationId estable, ubicación, cantidades enteras, pagos menores; ventas.cobrar | Venta, consecutivo, líneas históricas, pagos, caja, stock, aplicación de saldos y resultado se confirman juntos. Devuelve SaleRecord con costos ocultos cuando corresponde | shift_required, unavailable, stock_insufficient, payment_total, operation_conflict, forbidden; CommerceTests, DeliveryTests y NetworkSmoke |
| ApplyStockMovement — InventoryContracts.cs / SqliteInventoryData.cs | Asiento con ID único, operación, condición, deltas, costo micros y versión opcional; acceso desde caso autorizado | Libro inmutable y saldo juntos; cantidad/reserva/tránsito no negativos, reserva no supera vendible. El ID de asiento reconoce repetición idéntica; OperationId agrupa líneas | stock_changed, stock_insufficient y límites; InventoryTests, reconciliación del libro |
| AddLayawayDeposit — CustomersService.cs | Apartado vigente de sucursal, importe menor positivo, medio/ref.; clientes.administrar, ventas.cobrar y turno del operador | Anticipo y movimiento en turno actual; no venta ni salida física. Acumulado no supera saldo | deposit, shift_required, forbidden; CommerceTests.Layaway y CoreAuditTests |
| ReturnSale — CommerceService.cs | ReturnRequest, cantidades pendientes, condición, motivo y comprobante externo; ventas.devolver | Documento compensatorio, stock de condición y reembolso/crédito atómicos. Usa componentes históricos acumulativos; total parcial nunca excede original | return_quantity, return_window, cash_balance, refund_reference; CommerceTests de parciales/concurrencia y dañados |
| CloseShift — CommerceService.cs | ID estable, CashCount persistido y motivo; caja.cerrar | Esperado=fondo+flujo de efectivo; diferencia=contado-esperado. Serializado con ventas. Diferencia mayor al límite exige caja.mover. El cierre conserva fecha operativa original | shift_required, count, close_approval; CommerceTests de arqueo y cierre concurrente |
| OpenDrawer — PeripheralsService.cs | ID de intento y motivo; cajon.abrir | Persiste intento antes de ESC p y estado posterior. Repetir ID no genera otro pulso; la cola no prueba apertura física | drawer_attempted, drawer_missing; DeliveryTests y simulador/TCP InfrastructureOperationsTests |
| ReconcileIntegratedPayment — IntegrationService.cs | ID externo durable; ventas.cobrar y propietario, o gestor autorizado en la sucursal | Consulta la misma clave, nunca autoriza otra vez. Una aprobación sin venta puede aplicarse atómicamente o compensarse. Un resultado incierto conserva estado y referencia | payment_owner, payment_not_approved y estados de proveedor; IntegrationTests de respuesta perdida, reinicio y compensación |

Mutate almacena huella de contenido y resultado en OperationResults. Antes de
devolver un reintento valida actor, tipo, huella y sucursal del evento original.
GetOperationStatus aplica el mismo alcance y oculta costos sin permiso. Reutilizar
un ID con otros datos se rechaza. InventoryOnce aplica la regla equivalente a
InventoryOperations; la interfaz conserva también la versión original al reintentar.
Los dos almacenes rechazan que un identificador confirmado en uno se reutilice en
el otro. La intención de pago integrado reserva además el identificador de su
venta antes de llamar al proveedor: ninguna venta manual ni operación de
inventario puede apropiarse de esa identidad mientras se concilia la aprobación.
La reserva y su comprobación pertenecen a la transacción serializada.

## Otros casos y ubicación

| Módulo | Métodos reales | Alcance verificable |
| --- | --- | --- |
| Acceso — PosService.cs | Setup, Login, LockSession, UnlockSession, Logout, ChangePassword, CreateUser, SetUserActive | Hash fuera de bloqueo cuando procede; fallos de acceso se guardan antes de informar rechazo; último administrador protegido |
| Catálogo — CatalogService.cs, CatalogImportService.cs | CreateMatrix, SaveProduct, SaveVariant, SetCatalogActive, SearchCatalog, ResolveBarcode, PreviewCatalogImport, ApplyCatalogImport | Versión de edición y de lote; costos protegidos; preview sin escritura; lote y auditoría atómicos; CatalogTests |
| Inventario — InventoryService.cs | AdjustStock, GetInventoryLedger, Create/Receive/Return/CancelPurchaseOrder, Create/Dispatch/Receive/CancelStockTransfer, ChangeStockCondition, Create/ApplyPhysicalCount | Compras parciales, promedio por variante/sucursal, libro Kardex (`GET /api/inventory/ledger`), tránsito y conteo desactualizado rechazado; InventoryTests |
| Precios y autorización — CommerceService.cs | SavePricePeriod, SavePromotion, SaveCommercePolicy, QuoteSale, AuthorizeSupervisorDiscount | Períodos sin superposición, combos, prioridad, compatibilidad, límites y distribución de residuos; autorización de supervisor verificada en memoria sin persistir contraseñas; CommerceTests |
| Caja — CommerceService.cs, BackupContracts.cs | OpenShift, MoveCash, SubmitCashCount, SubmitDenominationCount, ListShifts, GetShiftCashEntries | Una apertura por caja, conteos ciegos ordenados por revisión/UTC/ID, movimientos firmados con operador y documento, fecha del turno |
| Cambios e historial — CommerceService.cs, BackupContracts.cs, AdvancedConfigurationService.cs | ListSales, ListReturns, ExchangeWithCredit, QuoteExchangeWithCredit | Historial de tickets/devoluciones de sucursal; devolución/crédito/reemplazo en una transacción; cobra diferencia y conserva sobrante; DeliveryTests y HTTP |
| Clientes — CustomersService.cs | SaveCustomer, CreateLayaway, AddLayawayDeposit, CompleteLayaway, CancelLayaway, ExpireDueLayaways, IssueGiftCard, FindBalance, CancelBalance, RedeemLoyalty | Reserva, pasivos, uso de saldo, anulación, puntos y reversión de puntos; CommerceTests y recorridos WPF |
| Ficha de cliente — CustomerWorkspaceService.cs | GetCustomerWorkspace, ListBalanceHistory, SaveLoyaltyPolicy | Documentos de sucursal con costos protegidos; saldos/puntos comunes; cambiar fidelización exige configuración.administrar y conserva las demás políticas/impuestos |
| Proveedores — InventoryMaintenanceService.cs | UpdateSupplier | Mantiene identidad y pedidos previos al editar/desactivar; impide nuevas compras a proveedor inactivo; operación idempotente y auditoría |
| Borradores — CustomersService.cs | SuspendCart, ListSuspendedCarts, RecoverSuspendedCart | Vinculados a actor y sucursal; sin reserva; recuperación única e idempotente, revalidada |
| Reportes — ReportsService.cs, InventoryReportsService.cs | GetOperationsReport, GetReportingOptions, GetReportDocument, GetClosedShiftReport, AuthorizeReportExport, GetInventoryReport, GetPurchaseReport, AuditExport | Filtros, detalle de documento y pagos, cierres históricos, costos autorizados, cantidades/rotación y proveedores; revalidación de costos antes de exportar CSV/XLSX/PDF; ReportAuditTests y DeliveryTests |
| Periféricos — PeripheralsService.cs, PrinterWorkspaceService.cs, AdvancedConfigurationService.cs | GetPrinterWorkspace, PrintTicket, PrintShiftClosure, PrintPrinterTest, PrintPrinterDiagnostic, OpenDrawer, ProcessAutomaticSaleEffects | Intención antes de envío; originales/copias y pulso separados por terminal. Diagnóstico y cierre histórico con intento durable; reintento sin segundo envío incierto. Falla externa conserva venta y turno; PrinterWorkspaceTests y ReceiptAuditTests |
| Aprobación de cierres — ShiftApprovalService.cs | GetPendingShiftClosures, ApproveAndCloseShift | Revisa último conteo del cajero y versión del libro de caja; exige supervisor con caja.mover + caja.cerrar, conserva cajero y aprobador y bloquea operaciones posteriores; ShiftApprovalTests |
| Integración — IntegrationService.cs | InitiateIntegratedSale, ConfirmIntegratedSale, CompensateIntegratedPayment, ProcessFiscalDocument, CorrectAndRetryFiscal, RetryIntegrationDelivery | Estado externo separado; outbox fiscal; simulador identificado; no PAN/CVV; IntegrationTests |
| Red — NetworkService.cs, PosHttpClient.cs, Server/Program.cs | ListTerminals, RegisterTerminal, EnsureTerminalAccess, GetOperationStatus y endpoints finitos | Permisos en servidor, terminal asignada, sucursal nueva o existente, HTTPS, bearer no persistido, diario de IDs pendientes; HTTP/journal tests y NetworkSmoke |
| Respaldo — BackupContracts.cs, DatabaseBackup.cs, BackupCoordinator.cs | SaveBackupPlan, AuthorizeBackup, Create, Inspect, RestoreOffline, RunIfDue | BackupDatabase con WAL; hashes/integridad; restore nuevo; concesión de programación y permiso del autorizador vigente |
| Operación comercial local — ProductionSettingsService.cs | GetOperatingPolicy, SaveOperatingPolicy, ConfigureLocalCommercialOperation, GetLocalProductionReadiness | Configuración exige configuracion.administrar; activar el perfil exige además respaldos.crear, turnos cerrados y autorizaciones externas resueltas. Conserva documentos y saldos; no certifica hardware ni fiscalidad |
| Importar este POS — DatabaseImportService.cs | Inspect(sourcePath, imagesDirectory?), Import(previewId, emptyDestinationDirectory, sourceUsername, sourcePassword) | Vista previa y recuperación completa de ZIP/.db/.sqlite compatibles; administrador del origen comprobado sobre copia; migración solo de copia; destino local nuevo/vacío, fuente intacta y cambio posterior a vista previa rechazado; DatabaseImportTests |
| Carpeta al iniciar — DataDirectoryPreferences.cs | Load(), Save(dataDirectory) | Preferencia por usuario Windows en startup.json, publicación atómica, base existente y local. Si la selección falta o el JSON es inválido se informa error sin abrir una tienda vacía sustituta; DataDirectoryPreferencesTests |

## Importación completa y actualización

`DatabaseImportService` implementa `IDisposable`. `Inspect` devuelve
`DatabaseImportPreview`: ID, tipo/ruta de origen, esquema original y compatible,
tienda, sucursal, moneda, cantidad de imágenes, conteos de tablas y entidades,
huella SHA256, advertencias y vencimiento. La vista previa dura treinta minutos
y pertenece a la misma instancia del servicio. No devuelve contraseñas,
identidades de clientes, importes ni registros individuales.

Una base `.db`/`.sqlite` se obtiene con `BackupDatabase`, incluyendo las
transacciones confirmadas en WAL. Las imágenes referenciadas se buscan en la
carpeta indicada o en `images` junto a `data`; se comprueba su clave de contenido.
Un ZIP se fija en una copia privada y se procesa mediante la validación de
`DatabaseBackup`: manifiesto, archivos, límites, hashes, integridad, referencias,
conteos y migraciones consecutivas conocidas. Una base ajena, futura, corrupta
o alterada no se importa. No se admiten volcados SQL ni combinaciones entre
tiendas. SQLite de origen en red se rechaza; puede usarse un ZIP consistente.

`Import` vuelve a tomar una instantánea del origen y compara su huella con la
vista previa antes de publicar. `import_changed` exige examinar otra vez;
`import_preview` indica una vista inexistente, consumida o vencida. La cuenta
del origen debe autenticarse y ser administradora; los intentos se realizan
exclusivamente en la copia. En una tienda configurada, `DatabaseImportControl`
exige también administrador actual con `respaldos.crear` y
`respaldos.restaurar`, y crea un respaldo previo de la tienda abierta. La primera
ejecución permite recuperar mediante la cuenta administradora del origen.

Las migraciones se aplican en la copia preparada, usando
`SqlitePosStore(..., pooling: false)` para liberar únicamente sus conexiones.
El destino se comprueba de nuevo al publicar por cambio de nombre en el mismo
volumen: nunca reemplaza una base abierta ni una carpeta con contenido. El
resultado contiene `Directory`, `DatabasePath`, `SourceSchemaVersion` y
`SchemaVersion`; la copia registra `base.importada`. Conserva usuarios, ventas,
caja, existencias, clientes, saldos, configuración e identificadores de reintento.
Los diarios independientes de proveedor y los secretos externos siguen fuera
del respaldo. Importar no activa el perfil comercial ni cambia la carpeta de
la instancia abierta.

Actualizar el programa normalmente conserva su carpeta de datos y aplica las
migraciones compatibles al abrirla; no requiere importar. `DataDirectoryLauncher`
abre una copia en otra instancia con `ProcessStartInfo.ArgumentList` y
`--data-dir`. Guardar expresamente la preferencia es una acción separada para
los próximos inicios. El arranque local normal usa `startup.json` si existe;
`--data-dir` tiene prioridad y los ensayos no usan esta preferencia. Los errores
de preferencia son `data_directory_setting` y `data_directory_missing`.

## Medios de pago y preparación local

`OperatingPolicy(ManualCardEnabled, TransferEnabled, IntegratedCardEnabled)` se
guarda en `Settings` bajo `production.payment-methods.v1`. Si todavía no existe,
los tres valores predeterminados son `true`, conservando el comportamiento de
instalaciones anteriores. `PosRuntimeState.PaymentPolicy` y
`UiOperationsSnapshot.PaymentPolicy` incorporan esta configuración; la consulta
de estado operativo también la transporta a los clientes centrales.

La política se revalida al confirmar una venta nueva, iniciar una autorización
integrada o registrar un abono de apartado. Un medio deshabilitado genera
`tender_disabled` sin efectos financieros; las devoluciones y la recuperación
idempotente de una venta ya confirmada conservan sus importes históricos.
Deshabilitar un medio no convierte pagos anteriores ni cancela saldos internos.

`ConfigureLocalCommercialOperation` impide habilitar cobro integrado, exige que
no haya turnos abiertos de la sucursal ni autorizaciones sin venta pendientes
de resolver, y cambia `IsDemo` a `false` sin borrar datos. La interfaz crea antes
un respaldo verificado, deshabilita tarjeta manual e integrada, permite elegir
transferencias con referencia y programa copias cada veinticuatro horas con
treinta copias de retención. Si la impresora sigue simulada, se desactivan sus
efectos automáticos. La configuración conserva el resto de políticas comerciales.

Los proveedores simulados rechazan su uso fuera de demostración mediante
`simulation_disabled`. `GetLocalProductionReadiness` muestra comprobaciones y
pendientes; no es una certificación fiscal, bancaria ni física. Importación,
preferencias y activación de este perfil se administran desde el escritorio
local, sin convertirlas en operaciones de mantenimiento remoto.

## Dinero, históricos y concurrencia

MoneyMath.Allocate usa enteros y decimal: asigna partes enteras, ordena residuos
descendentes y desempata por posición persistida. El orden de cálculo es promoción,
descuento de línea, descuento global e impuesto. Los límites manuales se verifican
combinados, sin confundir descuento automático con autorización manual.

Las devoluciones utilizan diferencia de asignaciones acumuladas por cantidad,
con residuo final exacto. El costo se extrae del promedio vigente al vender y no
se sustituye por el costo del catálogo al informar utilidad o devolver mercancía.
Los asientos financieros y ventas confirmadas tienen además triggers de
inmutabilidad en 008_ImmutableDocuments.sql.

BEGIN IMMEDIATE y restricciones protegen escritores locales y solicitudes del
servidor. El archivo central reside únicamente en disco del servidor. La
concurrencia se prueba con conexiones y terminales distintas; no se confunde
idempotencia con deshabilitar un botón.

GetInventory conserva saldos vacíos de condiciones que ya tuvieron movimientos:
su Version sigue siendo necesaria para una conversión posterior. Suspender y
recuperar un carrito conserva descuentos fijos y porcentuales de línea y globales;
la recuperación vuelve a aplicar precios, límites y permisos vigentes. Los campos
nuevos con valor cero se omiten al serializar el borrador para conservar las huellas
de reintentos anteriores. Los carritos nunca reservan stock.

La fidelización tiene gasto mínimo por punto, valor de canje y activación propios.
Se expresan en unidades menores enteras. SaveLoyaltyPolicy cambia solo esos tres
parámetros; SaveGeneralCommercePolicy conserva su valor vigente al guardar impuestos
y opciones generales, mediante una combinación dentro de la transacción. Los puntos
históricos ganados y su reversión permanecen inmutables.
Un programa desactivado no gana puntos y bloquea nuevos canjes, pero una devolución
sigue revirtiendo los puntos originales, incluso si ya fueron canjeados. Una
deuda de puntos se conserva para compensarla con ganancias posteriores.

## Efectos externos

El commit local termina antes del envío a impresora o cajón. La aprobación
bancaria se persiste separada antes de aplicarla a venta local. Si la respuesta
se pierde, primero se consulta la misma clave. Una consulta que aún no encuentra
resultado no autoriza a reconstruir otro cobro con otro ID.

El diario de red guarda solo clave, ruta, huella y alcance, sin cuerpos,
credenciales ni datos de tarjeta. Los simuladores de proveedor usan otro SQLite
para representar un estado externo durable; no se incluyen en el respaldo del
comercio. El comportamiento real exige un adaptador y certificación del proveedor.
