# Contratos implementados — 0.3.0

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
| AddLayawayDeposit — CustomersService.cs | Apartado vigente de sucursal, importe menor positivo, medio/ref.; clientes.administrar y turno del operador | Anticipo y movimiento en turno actual; no venta ni salida física. Acumulado no supera saldo | deposit, shift_required, forbidden; CommerceTests.Layaway y NetworkSmoke 20+80 |
| ReturnSale — CommerceService.cs | ReturnRequest, cantidades pendientes, condición, motivo y comprobante externo; ventas.devolver | Documento compensatorio, stock de condición y reembolso/crédito atómicos. Usa componentes históricos acumulativos; total parcial nunca excede original | return_quantity, return_window, cash_balance, refund_reference; CommerceTests de parciales/concurrencia y dañados |
| CloseShift — CommerceService.cs | ID estable, CashCount persistido y motivo; caja.cerrar | Esperado=fondo+flujo de efectivo; diferencia=contado-esperado. Serializado con ventas. Diferencia mayor al límite exige caja.mover. El cierre conserva fecha operativa original | shift_required, count, close_approval; CommerceTests de arqueo y cierre concurrente |
| OpenDrawer — PeripheralsService.cs | ID de intento y motivo; cajon.abrir | Persiste intento antes de ESC p y estado posterior. Repetir ID no genera otro pulso; la cola no prueba apertura física | drawer_attempted, drawer_missing; DeliveryTests y simulador/TCP InfrastructureOperationsTests |
| ReconcileIntegratedPayment — IntegrationService.cs | ID externo durable; ventas.cobrar y propietario, o gestor autorizado en la sucursal | Consulta la misma clave, nunca autoriza otra vez. Una aprobación sin venta puede aplicarse atómicamente o compensarse. Un resultado incierto conserva estado y referencia | payment_owner, payment_not_approved y estados de proveedor; IntegrationTests de respuesta perdida, reinicio y compensación |

Mutate almacena huella de contenido y resultado en OperationResults. Antes de
devolver un reintento valida actor, tipo, huella y sucursal del evento original.
GetOperationStatus aplica el mismo alcance y oculta costos sin permiso. Reutilizar
un ID con otros datos se rechaza. InventoryOnce aplica la regla equivalente a
InventoryOperations; la interfaz conserva también la versión original al reintentar.

## Otros casos y ubicación

| Módulo | Métodos reales | Alcance verificable |
| --- | --- | --- |
| Acceso — PosService.cs | Setup, Login, LockSession, UnlockSession, Logout, ChangePassword, CreateUser, SetUserActive | Hash fuera de bloqueo cuando procede; fallos de acceso se guardan antes de informar rechazo; último administrador protegido |
| Catálogo — CatalogService.cs, CatalogImportService.cs | CreateMatrix, SaveProduct, SaveVariant, SetCatalogActive, SearchCatalog, ResolveBarcode, PreviewCatalogImport, ApplyCatalogImport | Versión de edición y de lote; costos protegidos; preview sin escritura; lote y auditoría atómicos; CatalogTests |
| Inventario — InventoryService.cs | AdjustStock, Create/Receive/Return/CancelPurchaseOrder, Create/Dispatch/Receive/CancelStockTransfer, ChangeStockCondition, Create/ApplyPhysicalCount | Compras parciales, promedio por variante/sucursal, tránsito y conteo desactualizado rechazado; InventoryTests |
| Precios — CommerceService.cs | SavePricePeriod, SavePromotion, SaveCommercePolicy, QuoteSale | Períodos sin superposición, combos, prioridad, compatibilidad, límites y distribución de residuos; CommerceTests |
| Caja — CommerceService.cs, BackupContracts.cs | OpenShift, MoveCash, SubmitCashCount, SubmitDenominationCount, ListShifts | Una apertura por caja, conteos ciegos e historial, fecha del turno; total de denominaciones validado |
| Cambios — BackupContracts.cs, AdvancedConfigurationService.cs | ExchangeWithCredit, QuoteExchangeWithCredit | Devolución/crédito/reemplazo en una transacción; cobra solo diferencia y conserva sobrante; DeliveryTests y AdvancedUiSmoke |
| Clientes — CustomersService.cs | SaveCustomer, CreateLayaway, AddLayawayDeposit, CompleteLayaway, CancelLayaway, ExpireDueLayaways, IssueGiftCard, FindBalance, CancelBalance, RedeemLoyalty | Reserva, pasivos, uso de saldo, anulación, puntos y reversión de puntos; CommerceTests y recorridos WPF |
| Borradores — CustomersService.cs | SuspendCart, ListSuspendedCarts, RecoverSuspendedCart | Vinculados a actor y sucursal; sin reserva; recuperación única e idempotente, revalidada |
| Reportes — ReportsService.cs, InventoryReportsService.cs | GetOperationsReport, GetInventoryReport, GetPurchaseReport, AuditExport | Fechas, documentos originales, costos autorizados, cantidades/rotación y proveedores; DeliveryTests y exportador CSV/XLSX/PDF |
| Periféricos — PeripheralsService.cs, AdvancedConfigurationService.cs | PrintTicket, PrintShiftClosure, PrintPrinterTest, ProcessAutomaticSaleEffects | Intención antes de envío; originales/copias y pulso separados. Cierre histórico autorizado con intento durable, copias marcadas y motivo; reintento sin segundo envío incierto. Falla externa conserva venta y turno |
| Integración — IntegrationService.cs | InitiateIntegratedSale, ConfirmIntegratedSale, CompensateIntegratedPayment, ProcessFiscalDocument, CorrectAndRetryFiscal, RetryIntegrationDelivery | Estado externo separado; outbox fiscal; simulador identificado; no PAN/CVV; IntegrationTests |
| Red — NetworkService.cs, PosHttpClient.cs, Server/Program.cs | RegisterTerminal, EnsureTerminalAccess, GetOperationStatus y endpoints finitos | Permisos en servidor, terminal asignada, HTTPS, bearer no persistido, diario de IDs pendientes; HTTP/journal tests y NetworkSmoke |
| Respaldo — BackupContracts.cs, DatabaseBackup.cs, BackupCoordinator.cs | SaveBackupPlan, AuthorizeBackup, Create, Inspect, RestoreOffline, RunIfDue | BackupDatabase con WAL; hashes/integridad; restore nuevo; concesión de programación y permiso del autorizador vigente |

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

## Efectos externos

El commit local termina antes del envío a impresora o cajón. La aprobación
bancaria se persiste separada antes de aplicarla a venta local. Si la respuesta
se pierde, primero se consulta la misma clave. Una consulta que aún no encuentra
resultado no autoriza a reconstruir otro cobro con otro ID.

El diario de red guarda solo clave, ruta, huella y alcance, sin cuerpos,
credenciales ni datos de tarjeta. Los simuladores de proveedor usan otro SQLite
para representar un estado externo durable; no se incluyen en el respaldo del
comercio. El comportamiento real exige un adaptador y certificación del proveedor.
