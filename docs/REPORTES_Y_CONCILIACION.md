# Reportes y conciliación

`GetOperationsReport` construye el reporte a partir de documentos confirmados y sus instantáneas. Requiere `reportes.consultar`; costos y utilidad solo se incluyen con `costos.consultar`. El reporte corresponde a la sucursal activa y usa fecha operativa de turno, con ambos extremos del período incluidos. `ReportFilter` admite cajero, producto, variante, categoría, talla, color, ubicación y un intervalo de hasta diez años.

## Consultar y seguir el origen

En **Operación de tienda → Reportes detallados**, elige el período y los filtros.
Puedes agrupar ventas por día, cajero, producto, categoría, talla, color o SKU.
Las pestañas muestran agrupaciones, líneas, inventario, compras, cierres y detalle.
Selecciona una línea y pulsa **Abrir documento seleccionado**, o haz doble clic,
para ver sus líneas históricas y medios de pago. Consultar documentos requiere
permiso de reportes y no exige permiso de venta. Los costos permanecen ocultos
si no están autorizados.

Los filtros de prenda y ubicación afectan ventas y devoluciones. Cobros por medio,
anticipos, regalos y cierres conservan el alcance de período/cajero y sucursal:
no se atribuye artificialmente un anticipo o retiro de efectivo a una prenda.
Proveedor filtra compras e inventario; solo bajo mínimo se aplica al inventario.

`OperationsReport.Lines` detalla tipo, documento, fecha operativa, ID de origen, SKU, categoría, talla, color, cantidad, bruto sin impuesto, descuento de etiqueta, neto, impuesto, total y costo autorizado. Una devolución aparece con cantidades e importes negativos y referencia su propio documento; el número y SKU originales se obtienen del ticket enlazado. Los resultados operativos no toman precios o costos actuales del catálogo.

## Qué suma cada indicador

| Indicador | Definición |
|---|---|
| `SalesMinor` | Total con impuestos de ventas confirmadas del período. |
| `ReturnsMinor` | Total positivo de devoluciones realizadas en el período. |
| `NetMinor` | Neto de ventas sin impuesto menos neto histórico de devoluciones. |
| `TaxMinor` | Impuesto de ventas menos impuesto devuelto. |
| `GrossNetMinor` | Importe de etiqueta antes del descuento, sin impuesto, neto de devoluciones. |
| `DiscountsMinor` | Descuento de etiqueta de ventas menos descuento histórico de unidades devueltas. |
| `SoldUnits` / `ReturnedUnits` | Unidades vendidas y devueltas, presentadas como dos cantidades positivas. |
| `CostMinor` | Costo histórico de unidades vendidas menos costo de unidades devueltas, si está autorizado. |
| `GrossProfitMinor` | Neto sin impuesto menos costo histórico neto. |
| `TenderNet` | Flujo con signo por medio; incluye ventas, devoluciones, anticipos, movimientos manuales y emisiones de regalo. |
| `DepositsMinor` | Anticipos cobrados menos anticipos devueltos; no equivale a ventas entregadas. |
| `GiftIssuesMinor` | Emisiones de regalo menos sus anulaciones reembolsadas en el período; no equivale a ventas de prendas. |

Una venta y devolución pueden pertenecer a días o cajeros distintos: el filtro usa quien ejecutó cada documento. El fondo inicial se conserva en el turno y no se suma de nuevo como cobro. La emisión de un regalo entra como efectivo y crea una obligación de saldo; al canjearlo aparece el medio regalo, sin una segunda entrada de efectivo. La entrega de un apartado reconoce su venta completa y solo cobra lo que faltaba.

Con impuesto incluido, el descuento de etiqueta contiene su parte de impuesto: no se resta directamente de `GrossNetMinor` para reconstruir el neto sin impuesto. Se usan los netos e impuestos históricos ya asignados a cada línea, incluidos sus redondeos.

El costo operativo se calcula con micros históricos y se representa como `decimal` de unidad menor, lo que permite fracciones más precisas que un centavo. La utilidad no es un cálculo tributario ni utilidad neta contable: no incorpora todos los gastos, comisiones, retenciones o ajustes fiscales de una empresa.

## Ejemplo conciliado de prueba

Se venden dos prendas a 100,00 con costo histórico 20,00 cada una. Se devuelve una, se cobra un anticipo de 20,00 por otra prenda y se emite un regalo de 30,00. El reporte devuelve:

```text
Ventas                     200,00
Devoluciones               100,00
Neto sin impuesto          100,00
Costo histórico neto        20,00
Utilidad bruta              80,00
Anticipos netos             20,00
Emisiones de regalo         30,00
Flujo neto de efectivo     150,00
Unidades netas                  1
```

Modificar después el precio de catálogo a 999,00 no modifica esas cifras. El flujo de efectivo puede diferir del neto vendido porque incluye el anticipo y regalo, mientras una venta a crédito de tienda puede no recibir efectivo nuevo.

## Inventario, movimientos y rotación

`GetInventoryReport(InventoryReportFilter)` reconstruye cantidades desde el libro de movimientos de la sucursal activa. Requiere `reportes.consultar` o `inventario.ajustar`; los costos requieren además `costos.consultar`. Admite período, ubicación, producto, variante, categoría, talla, color, proveedor y solo existencias por debajo del mínimo. El servicio admite períodos de hasta diez años. Los filtros están disponibles en la ventana local y central de reportes detallados.

Cada fila corresponde a una variante, ubicación y condición. Presenta apertura anterior al primer día, cierre hasta el último día, reservas, tránsito, disponible vendible, mínimo, entradas, salidas, unidades vendidas netas y rotación. Disponible es cierre menos reservado para la condición vendible; las demás condiciones no ofrecen unidades disponibles para venta. La rotación es unidades vendidas netas divididas por el promedio de apertura y cierre; si el promedio no es positivo, se muestra sin base. Es una razón del período elegido, sin anualizar ni ponderar cada día.

Las fechas de inventario se calculan desde el UTC del movimiento en la zona horaria de la tienda. Pueden diferir de la fecha operativa de un turno que continúa después de medianoche. El libro del período conserva ID de movimiento y operación, UTC, variante, ubicación, condición, cambios de cantidad/reserva/tránsito, tipo, motivo, documento y actor. Sin permiso de costos, los costos de las filas quedan restringidos y los micros del libro se entregan como cero.

**Las cantidades son históricas; la valoración utiliza el costo promedio actual al generar el reporte.** `CurrentAverageCostMinor` es el promedio vigente de la variante en la sucursal y `ClosingValueAtCurrentCostMinor` lo multiplica por cierre más tránsito propio. `GeneratedUtc` identifica cuándo se consultó ese costo. Una compra posterior puede cambiar la valoración de un período pasado, aunque sus cantidades permanezcan iguales. Este resultado no es una valoración histórica a la fecha de cierre.

El filtro de proveedor selecciona variantes presentes en órdenes de ese proveedor en la sucursal; no rastrea la procedencia de cada unidad física. El filtro de mínimo afecta las filas de existencias y no convierte el libro completo del período en una lista exclusiva de alertas. Para ajustes, condiciones y movimientos, consultar [Inventario y compras](INVENTARIO_Y_COMPRAS.md).

## Compras por proveedor

`GetPurchaseReport` presenta proveedor, orden, fecha UTC de creación, estado, SKU, cantidad pedida, recibida, devuelta, pendiente y costo unitario neto autorizado. Filtra la sucursal activa, proveedor, categoría, talla y color. El período selecciona la fecha local de creación de la orden; recibido, devuelto y pendiente corresponden a su estado acumulado actual, aunque una recepción haya ocurrido fuera del período. No representa exclusivamente recepciones ocurridas entre las dos fechas. El filtro de ubicación no se aplica a la orden, porque la ubicación se elige al recibir.

## Exportación

En **Reportes detallados**, la exportación permite elegir `.csv`, `.xlsx` o `.pdf`.
Se exporta la misma instantánea que se consultó, con su agrupación, filtros y
costos autorizados. Antes de escribir se revalidan reportes y permiso de costos;
un cambio de rol impide exportar costos que ya no estén autorizados. XLSX contiene
**Operación**, **Inventario**, **Compras**, **Cierres** y **Agrupado**. CSV y PDF
incluyen las mismas secciones. El inventario conserva el libro de movimientos y
la fecha del costo promedio vigente. El encabezado registra los filtros y el
alcance de los flujos de caja. `AuditExport` registra el actor y la referencia
después de escribir correctamente el archivo.

`OperationsReportExporter.Write` conserva compatibilidad con los informes simples
de una o tres secciones. La ventana detallada agrega cierres y agrupación. El
cliente remoto consulta los casos de uso autorizados y revalida la exportación
mediante el servidor; su alcance se describe en [Modo de red](MODO_RED.md).

CSV usa UTF-8 con BOM y celdas entre comillas; protege el comienzo de fórmulas en textos. XLSX escribe celdas como valores literales. PDF produce un documento paginado sencillo, con fuente estándar y texto Latin-1; los alfabetos fuera de esa codificación no tienen cobertura tipográfica completa. Las cantidades e importes exportados no se obtienen de fórmulas ejecutables del libro.

Los importes operativos de salida se presentan con los decimales de la moneda. Los costos de inventario y compras se exportan con seis decimales adicionales y la rotación con seis decimales. El costo interno puede contener fracciones de unidad menor; esa precisión se mantiene en los contratos aunque su presentación monetaria redondee. Para una conciliación precisa se compara el valor interno agregado con los asientos y sus micros, no se recalcula el promedio desde valores de pantalla redondeados.

## Alcance y límites actuales

Las agrupaciones muestran márgenes históricos autorizados y suman exactamente
las líneas filtradas. Los cierres incluyen exclusivamente turnos cerrados de la
sucursal, sin revelar el esperado de un arqueo abierto. No hay conciliación
automática de comprobantes bancarios. Los estados externos pendientes se consultan
en integraciones y no se convierten en pagos recibidos para cuadrar un reporte.

La implementación está en `src/PosRopa.Application/ReportsService.cs`, `InventoryReportsService.cs` y `src/PosRopa.Infrastructure/OperationsReportExporter.cs`. Las pruebas comerciales verifican conciliación de ventas, devoluciones, costo histórico, anticipos, regalos y permisos; las de inventario y exportación cubren sus contratos específicos. Los resultados y límites de la validación vigente se mantienen en [Pruebas y validación](PRUEBAS_Y_VALIDACION.md) y [Estado de entrega](ESTADO.md).
