# Cambios y devoluciones

Una devolución es un documento compensatorio enlazado con la venta original. El servicio conserva el ticket y crea un consecutivo `D-...`; no elimina la venta ni vuelve a calcularla con los precios actuales. El actor necesita `ventas.devolver` y turno abierto del mismo operador y terminal. El plazo de demostración es 30 días desde la hora UTC de venta y se configura en `CommercePolicy.ReturnDays`.

## Devolución y cambios desde Historial

En **Historial y cambios** (`SalesHistoryControl`), busca por ticket (`V-...`), SKU, prenda o cliente; consulta o reimprime una copia con motivo (sin cobrar ni abrir cajón), registra una **Devolución** parcial/total o confirma un **Cambio de prenda / talla**. La ubicación debe coincidir con la original del ticket. Una prenda dañada ingresa al saldo dañado y una en revisión al saldo correspondiente con disponibilidad cero.

La pantalla admite efectivo, saldo a favor, tarjeta manual y transferencia. Para los dos últimos ingresa **Referencia de reversión de tarjeta / transferencia de reembolso**, correspondiente a una devolución externa ya realizada. El campo es obligatorio para esos medios; el servicio también comprueba que el acumulado no supere lo pagado originalmente con ese medio. El registro manual no envía dinero al banco ni revierte automáticamente una autorización. Las operaciones integradas tienen sus propios estados en [Integraciones](INTEGRACIONES.md). El comprobante se conserva en la solicitud idempotente y el mismo formulario se utiliza en modo local y central.

`FindSaleByNumber` permite buscar por número o GUID. `GetSale` y `ListSales` presentan documentos de la sucursal activa y aplican la restricción de costos. El operador puede seleccionar varias líneas a través de `ReturnRequest`; la pantalla básica trabaja con una variante por confirmación.

## Cantidades e importes históricos

Para cada línea se calcula cuánto se devolvió antes. La suma nueva no puede superar la cantidad vendida. El control se hace dentro de la transacción y cubre devoluciones parciales, reintentos y dos cajas devolviendo simultáneamente la misma unidad.

El neto y el impuesto se distribuyen por tramos acumulativos del documento original:

```text
acumulado(valor, unidades) = piso(valor × unidades / cantidad_vendida)
importe_de_esta_devolución = acumulado_con_devolución_nueva - acumulado_anterior
```

Al devolver la última unidad se usa exactamente el valor original. Así, las devoluciones parciales suman todo el neto y todo el impuesto históricos sin excederlos ni perder el último centavo. El descuento ya forma parte del neto histórico; no se aplica por segunda vez. La condición física no altera el reembolso que corresponda a esa línea.

Cada `ReturnLine` conserva cantidad, neto, impuesto, total y costo histórico de la venta. La reposición de inventario usa ese costo de entrada. Cambiar catálogo, costo, impuesto o precio después de vender no cambia el reembolso. La prueba de tres devoluciones parciales después de cambiar el precio a 999 confirma que se recupera exactamente el total original.

## Reembolsos

| Medio | Efecto y validación |
|---|---|
| Efectivo | Salida en el turno de devolución; exige efectivo esperado suficiente. |
| Tarjeta manual o transferencia | Movimiento externo negativo y referencia obligatoria; el acumulado por ese medio no puede superar lo pagado originalmente con él. |
| Saldo a favor | Crea `BalanceRecord` de tipo `StoreCredit` y su asiento; no retira efectivo en ese momento. |

Los reembolsos quedan limitados por las unidades e importes pendientes de devolver del ticket. El saldo a favor tiene código propio y referencia a la devolución; su aplicación posterior se valida y descuenta de forma transaccional. El código debe tratarse como un medio de pago, dado que el uso actual valida el saldo y su código, sin exigir que el cliente del carrito coincida con el titular registrado.

## Cambios y anulaciones

`Exchange` enlaza una devolución y una venta de reemplazo mediante `ExchangeId`. Ambos casos se ejecutan en una sola transacción: si no hay stock del reemplazo, también se revierten la devolución, el crédito y la reposición del producto original. Este contrato básico conserva dos flujos explícitos, reembolso completo y cobro del reemplazo; sus pagos deben sumar el total del nuevo ticket.

`ExchangeWithCredit` aplica el valor devuelto al nuevo ticket mediante un crédito enlazado y solo cobra la diferencia positiva. Si el reemplazo cuesta menos, deja el remanente en ese saldo a favor. Cambiar una prenda de 100,00 por otra de 150,00 cobra 50,00; cambiarla por otra de 60,00 conserva 40,00 de crédito. Reemplazo, devolución, crédito, diferencia, stock y documentos se confirman juntos con el mismo `ExchangeId`. El crédito sobrante no se convierte automáticamente en efectivo.

`VoidSale` solicita devolver todas las líneas vendidas, con motivo y medio de reembolso. Mantiene el ticket original y crea el documento compensatorio. Si una línea ya tuvo devolución parcial, la solicitud completa supera lo pendiente y se rechaza; en ese caso se debe devolver únicamente lo pendiente mediante `ReturnSale`. Una anulación no evita plazo, permisos, disponibilidad de efectivo o controles de cantidades.

Vaciar o quitar líneas de un carrito antes de confirmar no es una devolución y no genera movimientos. Una venta confirmada se corrige con documentos compensatorios; no se borra directamente en la base.

## Transacción y recuperación

`ReturnSale` conserva un `OperationId` estable, el usuario, tipo y huella de solicitud. Un reintento exacto devuelve la devolución original; contenido distinto con el mismo ID produce `operation_conflict`. Después de una respuesta perdida se consulta `GetOperationStatus` o se repite el mismo ID. Los permisos actuales se vuelven a comprobar.

Documento, consecutivo, reembolso o crédito, stock y reversión de puntos se confirman juntos. Si falla cualquier parte, no queda un reembolso sin reposición ni una devolución duplicada. La impresión posterior conserva su estado y referencia; imprimir una copia no genera otra devolución.

Los modelos están en `src/PosRopa.Domain/Commerce.cs`, los contratos en `CommerceContracts.cs` y los casos en `CommerceService.cs`; el cambio por diferencia está en `BackupContracts.cs`. `tests/PosRopa.Tests/CommerceTests.cs` prueba exactitud de parciales, reintento, competencia por la misma unidad, prendas dañadas, límite del reembolso manual y reversión completa de un cambio fallido. La ejecución comercial aprobó 39 de 39 casos y, junto con diez de `DeliveryTests`, 49 de 49; evidencia del 8 de diciembre de 2026 en `artifacts/test-results/commerce-delivery-final.trx`. `DeliveryTests` comprueba cambios por igual valor, valor superior e inferior, su reintento y la reversión cuando falta stock.
