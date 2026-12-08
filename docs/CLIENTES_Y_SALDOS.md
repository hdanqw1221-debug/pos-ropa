# Clientes y saldos

Una venta puede ser de mostrador, sin cliente, o asociarse a un registro activo. `CustomerRecord` conserva nombre y contacto opcional, preferencias y datos básicos de facturación. Las consultas y cambios requieren `clientes.administrar`; los roles de demostración administrador, supervisor y cajero tienen ese permiso. La pantalla básica registra nombre y contacto, mientras `SaveCustomer` admite los campos completos.

Los documentos conservan el ID del cliente y los datos financieros del momento. La base y respaldos contienen información personal; deben guardarse en las ubicaciones controladas por la tienda. Las exportaciones operativas habituales incluyen documento y SKU, sin agregar automáticamente teléfono, correo ni datos de facturación. El archivo de configuración y los registros no deben usarse para escribir números completos de tarjeta o credenciales de proveedor.

## Apartados

En **Clientes y saldos**, registra el cliente, selecciona variante, ubicación, cantidad, fecha límite y anticipo. `CreateLayaway` exige cliente activo, fecha futura dentro del próximo año y turno abierto; el actor también necesita `ventas.cobrar`. El importe del anticipo puede ser cero y no puede superar el total. La pantalla interpreta la fecha límite hasta el final de ese día en la zona horaria de la tienda.

Al crear, se guarda una instantánea de precio, descuento e impuesto y se reserva la cantidad. Las prendas siguen físicamente presentes, pero ya no están disponibles para otros carritos. La reserva y el anticipo se confirman juntos; no se admite reservar por encima de las existencias disponibles.

`AddLayawayDeposit` agrega abonos de efectivo, tarjeta manual o transferencia mientras el apartado siga vigente y reservado. Los abonos externos requieren referencia. Cada abono conserva operación, turno, hora y cantidad; `CashEntry` conserva además medio y documento. Se rechaza un abono superior al saldo restante.

`CompleteLayaway` crea una sola venta por el total histórico. Aplica una vez los anticipos como medio `Deposit`, cobra únicamente el saldo y consume simultáneamente la reserva y la cantidad física. La pantalla básica entrega al registrar un abono igual al saldo pendiente; un abono menor se conserva como anticipo. La API permite completar un apartado ya totalmente abonado con una lista vacía de pagos nuevos.

```text
Apartado total                100,00
Anticipo en el turno A         20,00
Cobro final en el turno B      80,00
Venta reconocida al entregar  100,00
Salidas físicas                  una
```

El efectivo de A aumenta 20,00 y el de B aumenta 80,00. La entrega no vuelve a ingresar los 20,00 del anticipo. Cambiar el catálogo después de reservar no modifica la instantánea guardada. El servicio exige cliente, ubicación y cantidades originales y no admite descuentos nuevos al entregar.

`CancelLayaway` requiere motivo y `ventas.devolver`. Libera reservas y devuelve lo abonado mediante efectivo o saldo a favor, según `asStoreCredit`. La devolución en efectivo exige fondo suficiente del turno actual; los medios de cobro originales permanecen en sus asientos para conciliación. El parámetro `expire=true` solo permite marcar vencido cuando la fecha límite ya pasó.

`ExpireDueLayaways` procesa los vencidos de la sucursal con permiso de devolución, libera reservas y transforma los anticipos en crédito de tienda con referencia al apartado. No retira efectivo de la caja en ese momento. La misma revisión se ejecuta dentro de una nueva venta o creación de apartado, para poder reutilizar existencias de reservas vencidas. Estos cambios se confirman con esa operación; si esta falla, también se revierten. No hay un temporizador independiente que libere reservas con el programa cerrado. El estado vencido y sus asientos impiden generar dos créditos al repetir el proceso.

## Tarjetas regalo y saldos a favor

`IssueGiftCard` exige cobro autorizado, turno abierto, importe positivo y motivo. El regalo se emite con un código aleatorio, saldo e historial; la emisión actual cobra en efectivo y se reporta como emisión de saldo, separada de ventas de prendas. El cliente es opcional. `FindBalance` busca el código exacto, después de quitar espacios exteriores.

Una devolución o cancelación puede crear `StoreCredit`, enlazado al documento original. Al vender, `TenderInput.BalanceId` identifica el regalo o crédito. El servicio exige tipo correcto, estado activo y saldo suficiente; se permite uso parcial. El débito se confirma con la venta, y una carrera entre dos cajas no puede gastar dos veces el saldo disponible. Un fallo posterior de stock revierte el débito.

`CancelBalance` exige `ventas.devolver`, motivo, turno propio y efectivo esperado suficiente. Anula un regalo que no haya tenido ningún consumo, devuelve su importe en efectivo, lleva el saldo a cero y lo desactiva. Un regalo parcialmente utilizado se rechaza con `gift_used`; un crédito de tienda puede reembolsar su remanente. El historial y asientos originales permanecen y un reintento exacto no repite el retiro.

`BalanceEntry` conserva saldo afectado, documento, operación, importe con signo, actor, hora y razón. Los códigos de regalo y crédito funcionan como medios al portador en el flujo actual: no se impone coincidencia entre titular del saldo y cliente de la venta. No hay todavía operación pública para recarga o vencimiento configurable de regalos. Su cancelación no es una baja sin efecto financiero: reembolsa efectivo y requiere los controles descritos.

## Fidelización

Las ventas con cliente acumulan un punto por cada 100 unidades monetarias completas de total vendido, según la escala de moneda; la regla actual está fija en el caso de uso. Las devoluciones revierten puntos proporcionalmente al total histórico devuelto, utilizando acumulados para devolver todos los puntos al completar la devolución.

`RedeemLoyalty` requiere `ventas.descontar`, cantidad positiva y puntos suficientes. Consume puntos y emite crédito de tienda: en la regla actual un punto equivale a una unidad monetaria menor. Los asientos de puntos y crédito se confirman juntos y un reintento exacto no duplica el canje. Todavía no se configura una tabla de niveles o una tasa distinta desde la pantalla básica.

## Permisos, historia y reintentos

Los cambios usan `OperationId`, tipo, usuario y huella de solicitud persistidos. Conservar el identificador y contenido permite repetir sin crear un cliente duplicado, segundo anticipo, regalo adicional o segunda entrega. La misma operación con datos diferentes se rechaza. La verificación ocurre después de los permisos actuales.

El costo de la instantánea de un apartado se oculta a usuarios sin `costos.consultar`, tanto al crear como en consultas y respuestas de operación. Los importes de precio y saldo siguen disponibles para el operador que los necesita. Clientes y saldos se comparten en el negocio; las consultas de apartados se limitan a las ubicaciones de la sucursal activa.

Los modelos están en `src/PosRopa.Domain/Commerce.cs` y los casos en `src/PosRopa.Application/CustomersService.cs`. `CommerceTests` verifica apartado 100/20/80 entre dos turnos, reserva y salida únicas, cancelación repetida, dos cajas gastando el mismo regalo, restitución de saldo cuando falla el stock, anulación de regalo sin consumo y liberación de apartados vencidos con crédito único. La ejecución comercial aprobó 39 casos sin omisiones y, junto con diez de `DeliveryTests`, 49 de 49; evidencia del 8 de diciembre de 2026 en `artifacts/test-results/commerce-delivery-final.trx`.
