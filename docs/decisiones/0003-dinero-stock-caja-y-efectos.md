# ADR 0003 — Dinero, stock, caja y efectos externos

Estado: aceptado e implementado en 0.3.0.
Fecha inicial: 2026-12-07. Revisión: 2026-12-08.

## Contexto

Una venta combina dinero, inventario y caja. Un fallo a mitad del cobro o una
respuesta perdida no debe producir documentos parciales ni un segundo cobro.
Los equipos externos no participan de una transacción SQLite.

## Decisión

Los documentos guardan importes en unidades menores enteras según la escala de
moneda. MoneyMath usa decimal, redondeo AwayFromZero y reparto por mayor resto
con desempate estable. Se aplica descuento de línea, promoción y descuento global
antes del impuesto. SaleLine conserva precio, descuento, impuesto y costo histórico.

StockBalance separa vendible, reservado y tránsito. Disponible es vendible menos
reservado. StockMovement explica cada delta; el promedio móvil por variante y
sucursal conserva precisión de un millón de micros por unidad menor.

ConfirmSale confirma venta, pagos, stock, saldos, caja, auditoría y resultado
idempotente en una transacción IPosStore.Write. OperationResults guarda actor,
tipo y huella; un reintento devuelve el resultado autorizado original. ReturnSale
y ExchangeWithCredit registran documentos compensatorios sin editar la venta.

El esperado de caja es fondo inicial más movimientos netos de efectivo. Recibido,
cambio y aplicado son valores distintos. La fecha operativa es la fecha local de
apertura del turno, aunque cierre después de medianoche. CloseShift se serializa
con las ventas y conserva los conteos previos.

Impresión, cajón y terceros tienen intenciones durables y estados propios. Las
llamadas ocurren fuera de la transacción interna. Una respuesta incierta exige
consulta o copia explícita; reimprimir no pulsa el cajón. El servidor central
invoca estos mismos casos de uso y nunca comparte el archivo SQLite con clientes.

## Consecuencias y evidencia

Las operaciones financieras se serializan en el escritor SQLite; el alcance y
escalabilidad del servidor están en ADR0005. El éxito de la cola de impresión
solo confirma entrega al transporte. Las cifras históricas no dependen de precios
actuales. Los micros pueden representar fracciones menores al centavo.

Código: CommerceService.cs, MoneyMath en Domain/Commerce.cs, InventoryService.cs,
SqliteInventoryData.cs, PeripheralsService.cs e IntegrationService.cs.
Pruebas: CommerceTests, InventoryTests, IntegrationTests, DeliveryTests y
NetworkSmoke; escenarios V1–R1 enlazados en [trazabilidad](../TRAZABILIDAD.md).
