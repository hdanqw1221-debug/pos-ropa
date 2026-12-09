# Clientes y saldos

Una venta puede ser de mostrador, sin cliente, o asociarse a un registro activo. `CustomerRecord` conserva nombre y contacto opcional, preferencias y datos básicos de facturación. Las consultas y cambios requieren `clientes.administrar`; los roles de demostración administrador, supervisor y cajero tienen ese permiso. En **Operación de tienda → Gestión de clientes → Ficha e historial**, selecciona un cliente y pulsa **Consultar ficha e historial**. Puedes editar nombre, teléfono, correo, preferencias, razón social, identificación de facturación y estado activo, o pulsar **Nuevo cliente** para registrar otra ficha. Si cambias el selector de cliente, consulta la nueva ficha antes de guardar: el control impide aplicar los datos de una ficha a otra por accidente.

La ficha muestra ventas y devoluciones de la sucursal, saldos asociados y movimientos de puntos. `GetCustomerWorkspace` obtiene esta información en una lectura coherente y oculta costos sin autorización. Los saldos y puntos se comparten en el negocio; los documentos y apartados se limitan a la sucursal activa. Al cerrar o cambiar de sesión se borran de la pantalla los datos personales y borradores.

Los documentos conservan el ID del cliente y los datos financieros del momento. La base y respaldos contienen información personal; deben guardarse en las ubicaciones controladas por la tienda. Las exportaciones operativas habituales incluyen documento y SKU, sin agregar automáticamente teléfono, correo ni datos de facturación. El archivo de configuración y los registros no deben usarse para escribir números completos de tarjeta o credenciales de proveedor.

## Apartados

En **Gestión de clientes → Apartados y abonos**, selecciona el cliente, agrega una o varias variantes con sus cantidades al borrador y elige ubicación, fecha límite y anticipo inicial en efectivo. `CreateLayaway` exige cliente activo, fecha futura dentro del próximo año y turno abierto; el actor también necesita `ventas.cobrar`. El importe del anticipo puede ser cero y no puede superar el total. La pantalla interpreta la fecha límite hasta el final de ese día en la zona horaria de la tienda. Para recibir el primer anticipo por tarjeta manual o transferencia, crea la reserva con anticipo cero y registra después el abono por su medio real.

Al crear, se guarda una instantánea de precio, descuento e impuesto y se reserva la cantidad. Las prendas siguen físicamente presentes, pero ya no están disponibles para otros carritos. La reserva y el anticipo se confirman juntos; no se admite reservar por encima de las existencias disponibles.

`AddLayawayDeposit` agrega abonos de efectivo, tarjeta manual o transferencia mientras el apartado siga vigente y reservado. En la tabla, selecciona el apartado, indica importe, medio y comprobante externo y pulsa **Guardar abono**. Los abonos externos requieren referencia; no introduzcas números completos de tarjeta. Cada abono conserva operación, turno, hora y cantidad; `CashEntry` conserva además medio y documento. Se rechaza un abono superior al saldo restante. Un abono por el saldo completo conserva la reserva: no entrega automáticamente las prendas.

`CompleteLayaway` crea una sola venta por el total histórico. Aplica una vez los anticipos como medio `Deposit`, cobra únicamente el saldo y consume simultáneamente la reserva y la cantidad física. En **Gestión de clientes**, **Entregar y cobrar saldo exacto** es una acción independiente: selecciona el medio y comprobante del saldo pendiente, o entrega sin nuevo cobro cuando el apartado ya esté totalmente abonado. Si el saldo cambió en otra caja, el servicio rechaza una solicitud insuficiente y debes actualizar y revisar. La API admite la entrega totalmente abonada con una lista vacía de pagos nuevos. El formulario básico conservado en **Clientes y apartados** mantiene el comportamiento anterior de entregar al abonar exactamente el saldo.

```text
Apartado total                100,00
Anticipo en el turno A         20,00
Cobro final en el turno B      80,00
Venta reconocida al entregar  100,00
Salidas físicas                  una
```

El efectivo de A aumenta 20,00 y el de B aumenta 80,00. La entrega no vuelve a ingresar los 20,00 del anticipo. Cambiar el catálogo después de reservar no modifica la instantánea guardada. El servicio exige cliente, ubicación y cantidades originales y no admite descuentos nuevos al entregar.

`CancelLayaway` requiere motivo y `ventas.devolver`. En **Gestión de clientes**, la casilla **Devolver anticipo como crédito de tienda** permite escoger entre crédito y efectivo. Libera reservas y devuelve lo abonado según `asStoreCredit`. La devolución en efectivo exige fondo suficiente del turno actual; los medios de cobro originales permanecen en sus asientos para conciliación. El parámetro `expire=true` solo permite marcar vencido cuando la fecha límite ya pasó.

`ExpireDueLayaways` procesa los vencidos de la sucursal con permiso de devolución, libera reservas y transforma los anticipos en crédito de tienda con referencia al apartado. No retira efectivo de la caja en ese momento. La misma revisión se ejecuta dentro de una nueva venta o creación de apartado, para poder reutilizar existencias de reservas vencidas. Estos cambios se confirman con esa operación; si esta falla, también se revierten. No hay un temporizador independiente que libere reservas con el programa cerrado. El estado vencido y sus asientos impiden generar dos créditos al repetir el proceso.

## Tarjetas regalo y saldos a favor

`IssueGiftCard` exige cobro autorizado, turno abierto, importe positivo y motivo. El regalo se emite con un código aleatorio, saldo e historial; la emisión actual cobra en efectivo y se reporta como emisión de saldo, separada de ventas de prendas. El cliente es opcional. `FindBalance` busca el código exacto, después de quitar espacios exteriores.

Una devolución o cancelación puede crear `StoreCredit`, enlazado al documento original. Al vender, `TenderInput.BalanceId` identifica el regalo o crédito. El servicio exige tipo correcto, estado activo y saldo suficiente; se permite uso parcial. El débito se confirma con la venta, y una carrera entre dos cajas no puede gastar dos veces el saldo disponible. Un fallo posterior de stock revierte el débito.

`CancelBalance` exige `ventas.devolver`, motivo, turno propio y efectivo esperado suficiente. Anula un regalo que no haya tenido ningún consumo, devuelve su importe en efectivo, lleva el saldo a cero y lo desactiva. Un regalo parcialmente utilizado se rechaza con `gift_used`; un crédito de tienda puede reembolsar su remanente. El historial y asientos originales permanecen y un reintento exacto no repite el retiro.

`BalanceEntry` conserva saldo afectado, documento, operación, importe con signo, actor, hora y razón. En **Gestión de clientes → Regalos y crédito**, escribe el código exacto para consultar importe, estado e historial de movimientos; no se ofrece un listado público de códigos. La emisión puede asociarse al cliente seleccionado o dejarse al portador. El reembolso exige consultar primero el saldo; cambiar el código invalida esa selección y obliga a consultarlo de nuevo.

Los códigos de regalo y crédito funcionan como medios al portador en el flujo actual: no se impone coincidencia entre titular del saldo y cliente de la venta. La política de esta versión mantiene regalos sin vencimiento y recargas deshabilitadas; no hay una operación pública para habilitar recargas. Su cancelación no es una baja sin efecto financiero: reembolsa efectivo y requiere los controles descritos.

## Fidelización

En **Gestión de clientes → Ficha e historial**, la política vigente indica si se acumulan y canjean puntos, qué importe de compra genera un punto y cuánto crédito genera cada punto canjeado. Los usuarios con `configuracion.administrar` pueden editarla; el resto puede consultarla. La política inicial equivale a un punto por cada 100 unidades monetarias completas y a una unidad monetaria menor de crédito por punto. `SaveLoyaltyPolicy` valida importes positivos y confirma el cambio con auditoría e idempotencia. Desactivar la política detiene nuevas acumulaciones y canjes.

Las ventas guardan los puntos ganados según la política de ese momento. Las devoluciones revierten esos puntos históricos de forma proporcional al total histórico devuelto, utilizando acumulados para devolver todos los puntos al completar la devolución; cambiar o desactivar la política después de la venta no cambia ese reverso.

`RedeemLoyalty` requiere `ventas.descontar`, cantidad positiva y puntos suficientes. En la ficha del cliente, introduce los puntos y pulsa **Canjear por crédito de tienda**. Consume puntos y emite crédito; la pantalla devuelve el código del crédito y actualiza el historial. Los asientos de puntos y crédito se confirman juntos y un reintento exacto no duplica el canje. No hay una tabla de niveles.

## Permisos, historia y reintentos

Los cambios usan `OperationId`, tipo, usuario y huella de solicitud persistidos. Conservar el identificador y contenido permite repetir sin crear un cliente duplicado, segundo anticipo, regalo adicional o segunda entrega. La misma operación con datos diferentes se rechaza. La verificación ocurre después de los permisos actuales.

El costo de la instantánea de un apartado se oculta a usuarios sin `costos.consultar`, tanto al crear como en consultas y respuestas de operación. Los importes de precio y saldo siguen disponibles para el operador que los necesita. Clientes y saldos se comparten en el negocio; las consultas de apartados se limitan a las ubicaciones de la sucursal activa.

Los modelos están en `src/PosRopa.Domain/Commerce.cs` y los casos en `src/PosRopa.Application/CustomersService.cs` y `CustomerWorkspaceService.cs`. La pantalla `CustomerWorkspaceControl` usa contratos de `CustomerWorkspaceContracts.cs`; `PosCustomerWorkspaceAdapter` y `RemoteCustomerWorkspaceAdapter` llaman los mismos casos de uso en local o mediante HTTPS. No ejecutan SQL directamente. Cada escritura conserva su `OperationId` y contenido al reintentar, y bloquea cambiar un envío incierto antes de consultar el resultado.

`CommerceTests` verifica apartado 100/20/80 entre dos turnos, reserva y salida únicas, cancelación repetida, dos cajas gastando el mismo regalo, restitución de saldo cuando falla el stock, anulación de regalo sin consumo y liberación de apartados vencidos con crédito único. `CustomerWorkspaceControl.RunSmokeAsync` recorre los formularios reales de ficha completa y reactivación, abono total por transferencia sin entrega, entrega sin segundo cobro, regalo con historial, reembolso y canje autorizado cuando hay puntos. Se ejecuta únicamente con cliente y apartado ficticios provistos por el ensayo aislado; el estado consolidado de validación está en [PRUEBAS_Y_VALIDACION](PRUEBAS_Y_VALIDACION.md).
