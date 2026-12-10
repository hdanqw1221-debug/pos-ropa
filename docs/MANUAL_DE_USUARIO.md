# Manual de usuario — 0.6.0

## Agregar productos y cargar existencias

En **Productos y stock**, **+ Agregar producto** reúne nombre, código, precio,
costo y unidades iniciales. **Ingresar existencias por escáner** suma unidades de
una prenda ya creada. La guía [productos y equipos USB](PRODUCTOS_Y_EQUIPOS_USB.md)
incluye el lector XPOS S37 y la impresora T150 de 58 mm conectados por USB.

## Actualizaciones, copias y producción local

La actualización conserva automáticamente usuarios, ventas y demás historial en
la carpeta de datos existente. Instala la nueva versión con el mismo usuario de
Windows y abre el mismo acceso directo; no vuelvas a importar cada vez.

**Importar datos y respaldos**, en el menú y en el primer inicio, permite recuperar
un ZIP o `.db` del mismo POS. Inspecciona el contenido, introduce las credenciales
del administrador del origen y elige una carpeta nueva. **Usar esta carpeta al
iniciar** conserva la elección para los próximos accesos y actualizaciones.
La tienda abierta y el archivo de origen permanecen intactos.

Para una caja sin datáfono, usa **Gestión operativa → Preparar producción** antes
de abrir el turno. Se crea una copia y se activa efectivo con tarjeta/integración
bancaria deshabilitadas; la transferencia manual es opcional. Consulta
[conservación de datos](ACTUALIZAR_SIN_PERDER_DATOS.md) y
[preparación de producción](PRODUCCION_LOCAL.md).

## Preparar la tienda

Abre Iniciar_POS.cmd o el acceso del instalador. Configura tienda, sucursal,
caja, moneda, decimales y zona horaria; elige administrador y contraseña propia.
No hay una cuenta de acceso predeterminada. Conserva un segundo administrador
autorizado para recuperación de acceso.

En Usuarios crea cuentas individuales. El cajero vende, gestiona clientes y
cuenta su caja. El supervisor autoriza descuentos, movimientos, devoluciones y
cambios. Inventario administra prendas y existencias. El administrador configura
políticas, respaldos, terminales e integraciones. Los permisos también se
comprueban al confirmar la operación.

## Conectar otra caja

Desde la aplicación local que administra los datos del servidor, abre **Gestión
operativa → Cajas y terminales**. Selecciona una sucursal existente o elige crear
otra; introduce los nombres de sucursal, caja y terminal y selecciona los usuarios
activos autorizados. Sin usuarios seleccionados, una terminal nueva solo permite
acceso a administradores. Registrar otra caja conserva la sesión y caja actuales.

Al confirmar, copia el **GUID de terminal** y el ejemplo de conexión mostrado.
En el otro equipo inicia el cliente con `--server "https://NOMBRE-DEL-SERVIDOR:7443"`
y `--terminal "GUID"`, usando el servidor y certificado ya preparados. Inicia
sesión con una cuenta autorizada para esa terminal. El registro se realiza desde
la administración local; la ventana remota usa el GUID para conectarse. Si el
registro queda pendiente, conserva sus datos y pulsa **Consultar y reintentar el
registro pendiente, mismo ID**. La preparación del servidor, certificado y red
se explica en [modo de red](MODO_RED.md).

## Prendas y existencias

En Catálogo crea un modelo y su matriz de tallas/colores, precio y costo inicial.
Cada variante tiene SKU y uno o más códigos. Puedes importar las plantillas de
samples con vista previa; la importación no cambia stock.

En Operación de tienda → Inventario elige variante y ubicación, registra una
cantidad con signo, costo de ingreso y motivo. El saldo distingue vendible,
reservado, no vendible y tránsito. Solo vendible menos reservado puede cobrarse.

En **Compras y stock** administra proveedores activos/inactivos, consulta y ajusta
existencias por condición o saldo inicial, revisa el historial de **Movimientos
(Kardex)** por variante y ubicación (con permiso de costos) y crea órdenes con
varias prendas, cantidad, costo y descuento. Selecciona la orden para recibir
por línea en Mostrador o Bodega. El acumulado no puede superar lo pedido; puedes
devolver al proveedor o cancelar el saldo pendiente con motivo. En la pestaña de
traslados crea varias líneas y confirma despacho, recepción o cancelación según
su estado. Al despachar se descuenta origen y se registra tránsito; al recibir se
incorpora el destino. Diferencias requieren motivo. También puedes consultar
mínimos y cambiar la condición de prendas con motivo.

En Gestión operativa → Conteos prepara un conteo físico, introduce cantidades y
aplícalo con motivo. Si hubo movimientos desde la preparación, se rechaza el
conteo desactualizado y se debe preparar o reconciliar otro.

## Abrir turno y vender

En el menú lateral o en la pantalla de Inicio puedes abrir directamente **Ventas (POS)** (`SalesPosControl`), **Caja** (`CashRegisterControl`) o **Historial y cambios** (`SalesHistoryControl`). Si la caja está cerrada al entrar a Ventas, la insignia superior roja `Caja cerrada (Ir a Caja)` te lleva directo a abrir el turno con el fondo inicial en efectivo. El esperado y la diferencia de caja nunca se exponen en Ventas. Solo hay un turno abierto por caja.

En **Ventas (POS)** pulsa `F2` para enfocar búsqueda o lector HID: un código seguido de Enter/Tab (o su prefijo configurado) agrega una unidad y repetirlo suma cantidad; haz clic en cualquier tarjeta visual de prenda para elegir talla y color desde su selector compacto. Los botones `+` y `−` ajustan cantidades en el carrito fijo derecho. Pulsa **Descuento** para aplicar descuento global o ingresar credenciales de supervisor sin guardar contraseñas cuando tu rol o el porcentaje excedan la política. Suspender conserva el borrador sin reservar existencias.

Pulsa **Cobrar · F8** para abrir el diálogo dedicado de **Cobro** (`PaymentDialog`). En Cobro selecciona `Efectivo` (con `Importe exacto` y billetes rápidos), `Tarjeta` (datáfono externo con comprobante obligatorio), `Transferencia`, `Pago mixto` o `Bono / Saldo`, y pulsa **Confirmar cobro**. Ningún `Enter` accidental dentro de campos numéricos confirma pagos. Al confirmar verás número de ticket, medios aplicados, cambio, estado real de impresión y opciones separadas para reintentar o imprimir copia.

## Devolver o cambiar

En **Historial y cambios** (`SalesHistoryControl`) busca cualquier ticket por número `V-...`, SKU o cliente; consulta su detalle completo o reimprime una copia con motivo sin volver a cobrar ni abrir cajón. Para devolver unidades parciales o totales elige **Devolución**, ajusta cantidad pendiente, condición (`Vendible`, `Dañado`, `En revisión`), medio de reembolso y motivo. Para **Cambiar prenda / talla**, usa la acción directa de cambio para devolver la línea original y confirmar el reemplazo en una sola operación atómica con saldo a favor o cobro de diferencia. Los borradores sin confirmar en Ventas se limpian con `Vaciar` o `Nueva venta` sin generar documentos ni movimientos.

## Clientes, apartados y regalos

Registra el cliente antes de apartar. El apartado fija mercancía, fecha límite y
precio; reserva unidades sin retirarlas físicamente. Los abonos son anticipos,
no ventas de mercancía. Para un apartado de 100, un anticipo de 20 y entrega con
80 producen una venta de 100 y una sola salida de stock.

En **Gestión de clientes** edita contactos, preferencias y datos de facturación,
consulta su historial y administra apartados, regalos y puntos. **Registrar abono**
conserva la reserva aunque se complete el pago. **Entregar** confirma la salida
física; si ya está pagado, no cobra otra vez. Se admiten efectivo, tarjeta manual
y transferencia con referencia. Cancelar requiere autorización y motivo. El vencimiento libera la reserva y
convierte anticipos en crédito; también se procesa al confirmar ventas o crear
apartados. Los saldos vinculados a cliente requieren seleccionar ese titular.

La emisión de regalo registra un cobro y un saldo de portador. Su código permite
consumos parciales; entrégalo de forma privada. Solo puede anularse una emisión
sin consumos. El crédito de tienda restante puede reembolsarse con autorización
y efectivo suficiente. El historial permanece.

## Arqueo y cierre

Registra ingresos o retiros con importe firmado y motivo. Tarjetas y
transferencias se muestran separadas y no incrementan el efectivo esperado.
En Gestión operativa → Denominaciones introduce cantidades de billetes/monedas
y confirma el conteo ciego. Después se muestra esperado y diferencia; otro conteo
conserva el anterior. También existe el cierre por total en Caja.

El esperado es fondo más cobros netos de efectivo menos reembolsos y retiros.
Una diferencia exige motivo; superar el límite configurado exige supervisor.
Cerrar conserva fecha operativa de apertura incluso después de medianoche.
No se aceptan nuevos cobros en el turno cerrado.

Si el cajero registra el conteo y el cierre solicita autorización, ese conteo
permanece guardado. Inicia sesión como supervisor autorizado en la **misma caja**
y abre **Aprobación de cierres**. Pulsa **Consultar conteos pendientes**, revisa
cajero, fecha comercial, contado, esperado y diferencia, e ingresa el motivo de
autorización. **Autorizar y cerrar turno seleccionado** conserva al cajero que
contó y al supervisor que autoriza como personas identificadas por separado;
el supervisor no necesita abrir otro turno para cerrar el del cajero.

Si hubo movimientos después del conteo o aparece **Requiere nuevo conteo**, vuelve
con el cajero para contar nuevamente antes de autorizar. Un reconteo posterior
invalida la selección anterior. La autorización conserva su identificador para
consultar o repetir la misma solicitud si se pierde la respuesta del servidor.

## Impresión, reportes y recuperación

En **Impresión y cajón** configura y prueba la impresora de la terminal, selecciona
un ticket o cierre y consulta sus intentos. El perfil inicial simula.
Una cola aceptada o envío TCP no confirma papel impreso. Revisa papel, cola y
conexión antes de solicitar una copia desde Operación. Una copia no cobra, no
mueve stock y no abre el cajón. La apertura manual exige permiso y motivo.

La pantalla permite perfiles de 58/80 mm, cola RAW Windows o impresora TCP,
codificación, tabla de caracteres, avance y corte. En modo central, esa cola o
dirección corresponden al **servidor**, que debe tener acceso al equipo; esta
ventana no conecta directamente el USB de otra caja. La configuración y la
prueba exigen permiso de configuración; imprimir tickets, cierres y abrir cajón
conservan sus permisos independientes.

Ingresa un motivo para originales o copias de ticket y para las copias del cierre.
En **Historial de intentos** revisa estado, fecha UTC, intentos y detalle.
**Ready** y **Failed** permiten reintentar el trabajo seleccionado con su misma
solicitud. Un trabajo enviado, aceptado o incierto no se vuelve a enviar al
consultar; para otra salida utiliza una copia explícita. Si se pierde la respuesta
del servidor, el botón del intento pendiente conserva su identificador y datos.
Los intentos legados que no guardaron la solicitud exacta no se reconstruyen para
reintentar automáticamente. Revisa el equipo y su estado antes de otra salida.

**Reportes detallados** permite filtrar prendas, cajero, ubicación y proveedor,
agrupar por siete dimensiones y abrir documentos con sus pagos. Exporta la consulta
visible a CSV, Excel o PDF con ventas, inventario, compras, cierres y agrupación.
Los cobros, anticipos y regalos conservan su alcance por período/cajero, como indica
la pantalla. Los costos y márgenes requieren permiso vigente al exportar.

Gestión operativa → Respaldos crea ZIP verificado, configura programación y
restaura en una carpeta nueva, con copia previa del estado actual. La pantalla
muestra la ruta restaurada para abrirla con --data-dir después de cerrar. Consulta
RESPALDO_Y_RECUPERACION.md antes de cambiar la instalación activa.

Ctrl+L, bloqueo de Windows o inactividad protegen la sesión. Si aparece un
identificador de diagnóstico, consérvalo junto con la operación. Si falta espacio
o acceso a la base, corrige la unidad/carpeta y consulta el resultado antes de
reintentar. En modo central, la pérdida del servidor bloquea confirmaciones;
Consultar pendientes recupera las operaciones del mismo usuario y terminal.

Las validaciones bancarias, fiscales y físicas reales se registran por separado
en ESTADO.md y PERIFERICOS.md. Ningún simulador emite un comprobante fiscal válido.
