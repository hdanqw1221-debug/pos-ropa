# Manual de usuario — 0.3.0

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

## Prendas y existencias

En Catálogo crea un modelo y su matriz de tallas/colores, precio y costo inicial.
Cada variante tiene SKU y uno o más códigos. Puedes importar las plantillas de
samples con vista previa; la importación no cambia stock.

En Operación de tienda → Inventario elige variante y ubicación, registra una
cantidad con signo, costo de ingreso y motivo. El saldo distingue vendible,
reservado, no vendible y tránsito. Solo vendible menos reservado puede cobrarse.

En Compras registra proveedor, variante, pedido y costo. Selecciona la orden para
recibir una cantidad parcial en Mostrador o Bodega. El acumulado no puede superar
lo pedido. Un traslado descuenta origen al despachar y deja tránsito; al recibir
se incorpora el destino. Diferencias requieren motivo.

En Gestión operativa → Conteos prepara un conteo físico, introduce cantidades y
aplícalo con motivo. Si hubo movimientos desde la preparación, se rechaza el
conteo desactualizado y se debe preparar o reconciliar otro.

## Abrir turno y vender

En Caja abre el turno con el fondo real. Un turno se recupera al iniciar sesión
de nuevo con el mismo operador y terminal. Solo hay uno abierto por caja.

En Ventas pulsa F2: un código seguido de Enter agrega una unidad; repetirlo suma
cantidad. Un código desconocido conserva el carrito. También puedes buscar y
seleccionar una variante. El modo lector mantiene los campos de importes
protegidos; desmárcalo para introducir cantidades, descuentos y pagos.

Pulsa Recalcular total para ver precio vigente, promociones, descuento e impuesto.
Los descuentos manuales requieren supervisor. Introduce efectivo recibido y los
importes aplicados de tarjeta manual o transferencia, con su comprobante.
El cambio solo procede del efectivo. Ejemplo: total 100, tarjeta 40 y efectivo
recibido 80 → cambio 20, efectivo aplicado 60.

F8 o Confirmar cobra. Se confirman ticket, pagos, saldos y stock juntos. Si una
operación queda incierta, conserva su identificador y consulta su resultado; no
reconstruyas ese cobro con otro identificador. Un cambio de precio o falta de
stock se informa antes de confirmar. Suspender guarda el borrador sin reservar
unidades; recuperarlo revalida variantes y precios.

## Devolver o cambiar

En Devoluciones selecciona ticket, variante, cantidad, condición y motivo. La
ubicación es la original del ticket. El importe usa la venta histórica y no el
precio actual. No puede devolverse más de lo vendido. Una prenda dañada entra
en no vendible. Efectivo exige saldo de caja; el crédito de tienda queda vinculado
al documento original. Una reversión externa exige comprobante ya realizado.

Gestión operativa → Cambios y saldos permite cotizar y confirmar el cambio
enlazado. Aplica crédito de la devolución a la nueva prenda, cobra la diferencia
y conserva como crédito el sobrante. Si falla el reemplazo, se revierte toda la
operación local. En esa pantalla también se consultan/cancelan saldos y se
gestionan apartados vencidos.

## Clientes, apartados y regalos

Registra el cliente antes de apartar. El apartado fija mercancía, fecha límite y
precio; reserva unidades sin retirarlas físicamente. Los abonos son anticipos,
no ventas de mercancía. Para un apartado de 100, un anticipo de 20 y entrega con
80 producen una venta de 100 y una sola salida de stock.

El botón de abono entrega el apartado cuando cubre exactamente el saldo restante.
Cancelar requiere autorización y motivo. El vencimiento libera la reserva y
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

## Impresión, reportes y recuperación

En Gestión operativa configura y prueba la impresora. El perfil inicial simula.
Una cola aceptada o envío TCP no confirma papel impreso. Revisa papel, cola y
conexión antes de solicitar una copia desde Operación. Una copia no cobra, no
mueve stock y no abre el cajón. La apertura manual exige permiso y motivo.

Reportes muestra ventas, devoluciones, descuentos, impuestos, costos autorizados
y cobros separados de anticipos/regalos. La exportación incluye documentos de
origen, inventario y compras. Excel separa las secciones en hojas; CSV y PDF
incluyen encabezados de sección y moneda.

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
