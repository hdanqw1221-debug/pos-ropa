# Reglas de venta

`PosService.ConfirmSale` confirma ticket, líneas históricas, pagos, salida de inventario, aplicación de saldos y movimientos financieros en una sola transacción. Requiere sesión vigente con `ventas.cobrar`, un turno abierto del mismo operador y terminal, y una ubicación de la sucursal. La impresión y los servicios externos conservan estados separados para que un fallo posterior no vuelva a cobrar.

## Cobrar desde Ventas

Abre el turno en **Caja** y vuelve a **Ventas**. Escanea el código y Enter o selecciona la variante y cantidad. Repetir un código aumenta la cantidad de esa variante; no crea líneas distintas para la misma variante. F2 lleva al lector y F8 solicita confirmar. Revisa ubicación, cantidades, descuento autorizado, cliente opcional y pagos antes de cobrar. El servicio recalcula precios e inventario al confirmar; una cotización anterior no garantiza precio ni reserva stock.

La pantalla admite efectivo, tarjeta manual, transferencia y códigos de regalo o saldo a favor. Tarjeta manual y transferencia registran un comprobante externo ya obtenido; no llaman a un banco. Conserva la referencia del comprobante. El ticket confirmado puede consultarse en la lista y reimprimirse desde **Operación**.

`CommercePolicy.AutoPrintTickets` puede preparar y enviar automáticamente el original después de confirmar; `AutoOpenDrawerOnCash` prepara un pulso independiente cuando la venta recibió efectivo. Ambos valores están desactivados inicialmente. `ProcessAutomaticSaleEffects` despacha esos efectos con intentos persistidos, separados de cobro e inventario. Un resultado incierto de impresora conserva la venta; repetir el cobro con su mismo ID no vuelve a imprimir ni a pulsar el cajón. Una copia explícita tampoco abre el cajón. El pulso automático se omite y queda para revisión si el turno ya cerró o pasaron más de dos minutos desde la venta. El perfil debe probarse con el equipo real antes de habilitar esos valores.

## Importes, precios y descuentos

Las solicitudes comerciales expresan importes con enteros `long` en unidades monetarias menores. Con escala de dos decimales, `10000` representa 100,00. Las cantidades de prendas son enteras. Los cálculos intermedios usan `decimal`; `MoneyMath.Round` redondea a la unidad menor con mitades alejadas de cero. La interfaz convierte con la escala configurada y rechaza decimales adicionales en los cobros.

Los precios vigentes de `PricePeriod` se seleccionan en el intervalo UTC `[FromUtc, ToUtc)`. No se permiten períodos superpuestos para la misma variante. Fuera de una vigencia se usa el precio del catálogo. Los apartados conservan su instantánea de precio, descuento e impuesto.

`CartLine` admite descuento fijo o porcentaje en puntos básicos: 100 puntos básicos equivalen a 1 %. La solicitud admite también descuento global fijo o porcentual, usando una sola modalidad en cada nivel. El servicio comprueba `ventas.descontar` para descuentos manuales y el límite de `CommercePolicy.MaximumDiscountBasisPoints`, incluso cuando se combinan descuentos de línea y globales. El valor de demostración es 30 %. Un administrador puede editar la política; no existe una contraseña de supervisor incorporada ni una aprobación implícita por ocultar un botón.

Las promociones se activan por fecha UTC y permiten categoría con cantidad mínima o un combo explícito de variantes y cantidades. Se evalúan por prioridad descendente y, en empate, por ID estable. El combo solo aplica si están todas sus partes, y limita su repetición mediante `MaximumApplications`. La regla admite porcentaje o importe fijo y un tope `MaximumDiscountMinor`. Los importes se distribuyen de forma proporcional y con residuo determinista entre las líneas elegibles.

`Stackable` permite acumular reglas compatibles; una promoción no acumulable bloquea otras sobre las líneas a las que aplicó. Los nombres aplicados quedan en cada línea del ticket. El límite de descuento manual se comprueba por separado, sin ocultarlo dentro de un descuento automático. Los descuentos manuales se calculan después de promociones. La configuración avanzada presenta las reglas disponibles; los contratos `PromotionRule` y `PromotionPart` expresan los combos completos.

El descuento global se distribuye proporcionalmente al valor restante de cada línea. Primero se asigna la parte entera; las unidades menores sobrantes se asignan al mayor resto y, si hay empate, al orden original de las líneas. Tres líneas iguales y un descuento global de 0,01 reciben 0,01, 0 y 0. El resultado suma exactamente el descuento solicitado.

## Impuestos

`SaveCommercePolicy` guarda los perfiles `TaxRule`. Cada variante debe usar un perfil configurado o `demo-sin-impuesto`. Un perfil desconocido bloquea la venta. Los modos implementados son:

| Modo | Cálculo sobre el valor después de descuentos |
|---|---|
| `Exempt` | Neto igual al precio y tributo cero. |
| `Included` | Neto = redondear(valor × 10000 / (10000 + puntos básicos)); impuesto = valor − neto. |
| `Added` | Impuesto = redondear(valor × puntos básicos / 10000); total = neto + impuesto. |

En la prueba operativa de 19 %, 100,00 con impuesto incluido produce neto 84,03 e impuesto 15,97. Si el impuesto se agrega, produce neto 100,00, impuesto 19,00 y total 119,00. Son ejemplos de configuración y cálculo; no certifican un régimen tributario. La selección del país y proveedor fiscal se documenta en [Integraciones](INTEGRACIONES.md).

## Pagos y cambio

`TenderInput.AppliedMinor` es lo que cubre de la deuda; `ReceivedMinor` es lo entregado en efectivo. Solo el efectivo admite recibir más y devolver cambio. En medios no efectivos se acepta recibido cero o igual al aplicado. La suma de importes aplicados debe coincidir exactamente con lo pendiente. El anticipo de un apartado solo se incorpora desde su documento original; no se puede inventar un pago `Deposit` en un carrito.

```text
Venta:                 100,00
Tarjeta aplicada:        40,00
Efectivo aplicado:       60,00
Efectivo recibido:       80,00
Cambio:                 20,00
Entrada neta de efectivo:60,00
```

`PaymentLine` conserva aplicado, recibido, cambio y referencia. La caja registra 60,00, y el medio tarjeta registra 40,00 por separado. Un regalo o crédito requiere saldo activo suficiente; su débito pertenece a la misma transacción que la venta. Si después falla el stock, se restituye también el saldo.

## Historia, concurrencia y respuesta perdida

La venta conserva número secuencial por sucursal, IDs de negocio, caja, terminal, turno y usuario; fecha UTC y fecha operativa del turno; SKU, descripción de variante, categoría, precio, cantidades, descuentos, impuesto y costo histórico. Cambiar el catálogo no reescribe un ticket confirmado. Las vistas de cajero ocultan el costo, incluidas cotización, apartados y consulta del resultado de una operación.

El cliente genera un `OperationId` antes de confirmar y lo conserva si la respuesta se pierde. `Mutate` comprueba permisos actuales dentro de la transacción, busca un resultado confirmado y compara usuario, tipo y huella SHA256. Repetir la misma solicitud devuelve el mismo ticket. Reutilizar el ID con otra solicitud genera `operation_conflict`. `GetOperationStatus` devuelve exclusivamente resultados del usuario que los originó y redacta costos si perdió ese permiso. En red, ante resultado desconocido se consulta o repite el mismo ID; no se crea una operación distinta para intentar resolver la incertidumbre.

SQLite obtiene la transacción de escritura antes de releer disponibilidad y saldos. Dos cajas registradas que compiten por la última unidad solo pueden confirmar una venta. Si falla una segunda línea, se revierten también la primera salida, los pagos, el consecutivo y el resultado de operación.

En **Ventas**, **Suspender este carrito** conserva una propuesta del operador sin reservar inventario. **Recuperar seleccionado** utiliza `RecoverSuspendedCart`: comprueba operador, sucursal y cotización actual, devuelve el borrador y marca su recuperación en la base. El carrito deja de aparecer entre pendientes, sin borrar su historia. Un reintento con el mismo ID devuelve la recuperación original; una segunda recuperación con otra operación se rechaza con `cart_recovered`. Se vuelve a cotizar y confirmar al cobrar; el precio y disponibilidad pueden haber cambiado y la recuperación no crea una reserva.

## Código y evidencia

Los cálculos y casos están en `src/PosRopa.Application/CommerceService.cs`, solicitudes en `CommerceContracts.cs`, modelos y distribución en `src/PosRopa.Domain/Commerce.cs`, y persistencia en `SqliteCommerceData.cs` con migraciones 005 y 006. Las pruebas comerciales en `tests/PosRopa.Tests/CommerceTests.cs` pasaron **39 de 39 casos**, sin omisiones, incluidos combos, límites, acumulación, vencimiento, recuperación e intentos automáticos. La ejecución conjunta con los diez casos de `DeliveryTests` pasó **49 de 49** el 8 de diciembre de 2026; resultado `artifacts/test-results/commerce-delivery-final.trx`.

```powershell
dotnet test tests/PosRopa.Tests/PosRopa.Tests.csproj --configuration Release --artifacts-path artifacts/build --filter FullyQualifiedName~CommerceTests --logger "trx;LogFileName=commerce.trx" --results-directory artifacts/test-results
```
