# Inventario y compras

La versión 0.6.0 incorpora una entrada sencilla desde **Productos y stock**:
**+ Agregar producto** crea catálogo y stock juntos; **Ingresar existencias por
escáner** identifica la talla/color, muestra el saldo y suma unidades con costo y
motivo, conservando la versión del saldo. El valor inicial de ubicación coincide
con el despacho de Ventas. El diario local guarda la solicitud antes de escribir;
reabrir el formulario recupera el mismo ID. Consulta [la guía USB](PRODUCTOS_Y_EQUIPOS_USB.md).

La fase 03 incorpora existencias por variante, ubicación y condición, un libro de movimientos inmutable, compras parciales, devoluciones a proveedor, traslados y conteos físicos. SQLite confirma cada caso completo o revierte todos sus cambios. El inventario inicial del catálogo es cero: crear una variante o importar su costo inicial no incorpora prendas.

## Operación desde la aplicación

En **Inventario**, selecciona variante y ubicación, ingresa la cantidad con signo y un motivo. Una cantidad positiva incorpora prendas; una negativa las retira. El costo de ingreso se expresa en la moneda configurada. Cada ajuste conserva usuario, hora UTC, sucursal, ubicación, referencia y motivo. La opción de prendas no vendibles aplica el ajuste a la condición dañada; no convierte automáticamente prendas vendibles existentes en dañadas.

En **Compras e inventario → Proveedores**, crea o selecciona el proveedor. El formulario permite editar nombre, referencia, teléfono, correo y estado activo. Desactivarlo impide pedidos nuevos y conserva los pedidos históricos. Para crear otro proveedor, pulsa **Nuevo proveedor** antes de guardar.

En **Compras multilínea**, elige proveedor y agrega las variantes con cantidad, costo unitario y descuento del proveedor. Cada variante ocupa una línea; puedes quitarla antes de confirmar el pedido. **Crear pedido** registra todas las líneas juntas, sin incorporar existencias. Selecciona el documento y edita **Cantidad a operar** para cada línea: cero omite esa línea. Elige la ubicación e ingresa una referencia; **Recibir cantidades** confirma todas las cantidades positivas en una sola recepción parcial. Un pedido de diez unidades recibido por seis deja seis disponibles y cuatro pendientes. Recibir cinco adicionales se rechaza sin modificar existencias ni orden; recibir las cuatro pendientes completa el pedido.

Para devolver prendas al proveedor, selecciona el pedido, ingresa las cantidades por línea, la ubicación de salida y el motivo. **Devolver cantidades a proveedor** exige prendas vendibles disponibles y no permite devolver más de lo recibido menos lo devuelto previamente. **Cancelar pendiente del pedido** cierra las unidades aún no recibidas y conserva las recepciones y devoluciones anteriores. No elimina el documento ni retira las existencias recibidas. Las pantallas básicas de **Operación de tienda** siguen disponibles para pedidos rápidos de una variante.

En **Compras e inventario → Traslados multilínea**, selecciona origen y destino y agrega las variantes con sus cantidades. **Crear traslado sin despachar** conserva el documento sin mover prendas. Selecciónalo y pulsa **Despachar seleccionado**: las prendas dejan de estar disponibles en origen y aparecen en tránsito. Para recibir, registra **Recibir ahora** en todas las líneas y un motivo. El destino obtiene las unidades recibidas; cualquier faltante se registra como diferencia definitiva, sin una segunda entrega pendiente. **Cancelar traslado** permite cancelar un documento creado o despachado; si ya estaba despachado, devuelve íntegro el tránsito al origen. Un traslado recibido no admite cancelación.

En **Existencias y condiciones** puedes filtrar por ubicación, categoría exacta, talla, color y **Solo disponibilidad por debajo del mínimo**, registrar ajustes directos o saldos iniciales con motivo obligatorio y versión actual, y reclasificar prendas entre vendible, dañada y revisión mediante **Cambiar condición**. La pestaña **Movimientos (Kardex)** muestra el libro inmutable de entradas, salidas, reservas, tránsitos, conteos y devoluciones de la sucursal, filtrable por variante y ubicación cuando el usuario tiene permiso de costos. El resultado conserva reservas y tránsito; el filtro de mínimos considera únicamente prendas vendibles. Un cambio concurrente de los saldos exige actualizar antes de intentarlo de nuevo. Los saldos no vendibles que regresan a cero conservan su versión para permitir movimientos posteriores con control de concurrencia.

Los casos de uso admiten hasta 500 líneas distintas. **Gestión operativa → Conteos físicos** permite seleccionar ubicación, condición y variantes, iniciar una instantánea y aplicar todas las cantidades contadas con motivo. Si hubo movimientos, inicia un conteo nuevo.

Estos formularios usan el mismo adaptador de aplicación en modo local y un cliente HTTP en modo central. Las consultas y escrituras se ejecutan fuera del hilo visual. Si se pierde la respuesta de una escritura, aparece **Consultar y reintentar operación pendiente**: conserva el identificador, las versiones y el contenido original. Resuelve esa operación antes de registrar otro cambio. Si la escritura se confirma y solo falla la recarga de saldos, la pantalla lo indica y pide actualizar, sin volver a registrar el movimiento.

## Qué significan los saldos

| Campo | Significado |
|---|---|
| `Quantity` | Prendas físicamente presentes en esa ubicación y condición. Excluye tránsito. |
| `Reserved` | Parte de las prendas vendibles comprometida por apartados. |
| `Available` | `Quantity - Reserved` para condición vendible; cero para dañada o revisión. |
| `Transit` | Prendas despachadas que aún pertenecen al origen y no se pueden vender. |
| `Version` | Número que cambia ante cualquier movimiento de ese saldo. |

Las condiciones son `Salable`, `Damaged` y `Review`. Reservas y tránsito solo corresponden a saldos `Salable`. Ninguna operación puede producir cantidades negativas, reservas negativas o reservas superiores a las existencias. Una venta normal consume disponibilidad; la entrega de un apartado consume simultáneamente las prendas físicas y su reserva.

Los traslados actuales se realizan dentro de la sucursal activa. Para mover entre sucursales se necesita ampliar el flujo de propiedad y recepción; no se comparte el archivo SQLite por red. Las cajas registradas de una misma sucursal consultan las mismas existencias a través del almacén central de la aplicación.

## Costo promedio

El promedio se mantiene por **variante y sucursal**, compartido entre sus ubicaciones. Su cantidad base incluye todas las condiciones físicas y el tránsito propio. Una transferencia interna no recalcula el promedio. Una salida por venta, pérdida o devolución a proveedor conserva el promedio restante. Cuando la cantidad llega a cero se conserva el último promedio; la siguiente entrada establece el costo de las nuevas unidades porque el peso de la cantidad anterior es cero.

El costo se guarda como entero de millonésimas de la unidad monetaria menor. Por ejemplo, con moneda de dos decimales, un costo de 20,00 se representa como `2_000_000_000` micros. Se admiten seis decimales adicionales a la escala monetaria. Las conversiones rechazan valores negativos, exceso de precisión y desbordamientos. El promedio redondea a un micro, con mitades alejadas de cero:

```text
promedio = redondear_a_micro(
  (cantidad_anterior × promedio_anterior + entrada × costo_de_entrada)
  / (cantidad_anterior + entrada))

10 prendas a 20,00 + 5 prendas a 32,00 = 15 prendas a promedio 24,00
```

Las recepciones de compra incorporan el costo neto después del descuento del proveedor. El descuento porcentual admite hasta cuatro decimales y el costo neto se redondea a un micro. La devolución de cliente usa el costo histórico de la venta para valorar la entrada y recalcular el promedio; cambiar el costo del catálogo no modifica el costo histórico de un ticket. Los ajustes positivos sin costo explícito y los sobrantes de conteo usan el promedio vigente.

Esta política es operativa y debe revisarse con la política contable de la empresa antes de usar sus resultados como contabilidad fiscal. El sistema conserva los importes y referencias necesarios para esa revisión.

## Compras y devoluciones a proveedor

`CreateSupplier` conserva nombre, referencia y contacto opcional. `UpdateSupplier` permite editar o desactivar el mismo identificador sin reemplazar las referencias históricas. `CreatePurchaseOrder` registra proveedor activo, cantidades y costo neto, sin crear existencias. `ReceivePurchase` acumula cantidades recibidas y cambia el estado a parcial o recibido; no admite recepciones superiores al pendiente ni líneas ajenas a la orden. Todos los movimientos y la actualización del pedido pertenecen a la misma transacción.

`ReturnPurchase` limita la devolución acumulada a lo recibido menos lo ya devuelto y exige disponibilidad física en la ubicación seleccionada. No reabre automáticamente cantidades pendientes del pedido: una devolución al proveedor es una salida nueva. `CancelPurchaseOrder` cierra lo pendiente y mantiene las unidades que ya se recibieron. Un pedido completamente recibido o cancelado no admite recepción adicional.

## Traslados, condiciones y conteos

Un traslado pasa de `Created` a `Dispatched` y después a `Received`. Puede cancelarse antes de recibir; al cancelar un traslado despachado, el tránsito regresa íntegro al origen. Un traslado recibido conserva su historia y no puede cancelarse. La recepción exige una cantidad para cada línea, entre cero y lo despachado, y un motivo. El documento conserva la cantidad despachada y la recibida para explicar cualquier diferencia.

`ChangeStockCondition` retira de una condición y agrega a otra en una sola transacción. Requiere las versiones de ambos saldos, cantidad positiva y motivo. Las prendas dañadas o en revisión conservan su existencia física y costo, pero su disponibilidad para venta es cero.

`CreatePhysicalCount` guarda cantidades y versiones de las variantes seleccionadas. `ApplyPhysicalCount` exige exactamente esas líneas, cantidades contadas no negativas y motivo. Verifica todas las versiones antes de aplicar diferencias. Cualquier movimiento posterior al inicio, incluso una reserva o dos movimientos que restituyan la cantidad original, obliga a iniciar un conteo nuevo. El documento anterior permanece como evidencia; no se sobrescribe con el reconteo. Tampoco se puede reducir el físico por debajo de las reservas vigentes.

## Permisos, reintentos y trazabilidad

Los cambios requieren `inventario.ajustar`. Los casos que ingresan o devuelven costos requieren además `costos.consultar`. Un cajero autorizado para vender puede consultar disponibilidad y ubicaciones, pero sus vistas no contienen costos y no puede ejecutar ajustes. Las consultas detalladas del libro requieren permiso de inventario y de costos.

Cada solicitud de cambio tiene un `OperationId` que se debe conservar al reintentar. La base guarda tipo, usuario, huella SHA256 de la solicitud y resultado. Repetir exactamente la solicitud devuelve el resultado confirmado; reutilizar el identificador con otro contenido, caso o usuario produce `operation_reused`. El control se aplica después de comprobar los permisos actuales. La recepción repetida tras reiniciar no duplica prendas.

Cada asiento tiene además un `Id` propio. `OperationId` puede agrupar varios asientos, por ejemplo el retiro del tránsito y el ingreso al destino. Los asientos no se actualizan ni eliminan: dos disparadores SQLite rechazan esas acciones. Las correcciones se registran mediante movimientos nuevos con motivo. El saldo materializado y su versión cambian en la misma transacción que el asiento.

Los ajustes y conteos usan versiones para detectar lecturas antiguas. Las escrituras SQLite toman la transacción de escritura antes de consultar y modificar saldos; dos solicitudes que compiten por la última unidad no pueden consumirla ambas. Un fallo en una segunda línea revierte también la primera, el promedio y el documento.

## Archivos y verificación

| Archivo | Responsabilidad |
|---|---|
| `src/PosRopa.Domain/Inventory.cs` | Condiciones, saldos, asientos, documentos y cálculo preciso del costo. |
| `src/PosRopa.Application/InventoryContracts.cs` | Contratos de persistencia y solicitudes. |
| `src/PosRopa.Application/InventoryService.cs` | Autorización, validación, idempotencia, ajustes, compras, traslados y conteos. |
| `src/PosRopa.Application/InventoryMaintenanceService.cs` | Edición y desactivación de proveedores con auditoría e idempotencia. |
| `src/PosRopa.Desktop/InventoryWorkspaceControl.cs` | Formularios multilínea, proveedores, devoluciones, cancelaciones, ajustes, Kardex, condiciones y mínimos. |
| `src/PosRopa.Desktop/InventoryWorkspaceContracts.cs` | Contrato de presentación común y solicitudes capturadas antes de ejecutar. |
| `src/PosRopa.Desktop/PosInventoryWorkspaceAdapter.cs` / `RemoteInventoryWorkspaceAdapter.cs` | Mismos formularios sobre los casos locales o el servidor HTTP. |
| `src/PosRopa.Infrastructure/SqliteInventoryData.cs` | Persistencia transaccional y actualización del libro y saldos. |
| `src/PosRopa.Infrastructure/Migrations/004_Inventory.sql` | Tablas, claves, restricciones e inmutabilidad del libro. |
| `tests/PosRopa.Tests/InventoryTests.cs` | Veintitrés casos de integración y precisión. |

La ejecución de inventario del 7 de diciembre de 2026 pasó **23 de 23 casos**, sin omisiones, en 31 segundos. Su resultado está en `artifacts/test-results/inventory.trx`. Incluye promedio 24, recepción seis de diez, protección ante sobrerrecepción, reversión multilínea, devoluciones al proveedor, tránsito, diferencias y cancelación, reservas, condiciones no vendibles, conteos obsoletos, última unidad concurrente e idempotencia después de reinicio.

```powershell
dotnet test tests/PosRopa.Tests/PosRopa.Tests.csproj --configuration Release --artifacts-path artifacts/build --filter FullyQualifiedName~InventoryTests --logger "trx;LogFileName=inventory.trx" --results-directory artifacts/test-results
```

Estas pruebas usan bases temporales aisladas y la implementación real de SQLite. No prueban periféricos físicos, contabilidad certificada ni transferencias entre sucursales.
