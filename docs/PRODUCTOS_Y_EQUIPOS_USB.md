# Productos, existencias y equipos USB — 0.6.0

## Agregar una prenda

Abre **Productos y stock → + Agregar producto**. Escribe nombre, precio de venta,
costo y unidades iniciales. Escanea su etiqueta en **Código de barras**; F2 enfoca
ese campo. Si no tiene etiqueta, déjalo vacío: se genera un código interno
Code128 de doce dígitos. No necesitas inventar referencia ni SKU.

Confirma talla y color; los valores iniciales son Única y Sin color. La ubicación
predeterminada coincide con la salida de Ventas de esta terminal, y puedes
cambiarla. En **Más opciones** están categoría y perfil de impuesto: revisa el
impuesto aplicable antes de vender. Escribe importes sin separador de miles;
se admite coma o punto decimal.

**Guardar producto y existencias** confirma catálogo, código, stock, costo,
auditoría y resultado en una transacción. Cero unidades crea la prenda sin
movimientos de stock. Un código ya usado se rechaza; para reponer esa prenda
usa la entrada de existencias. Para varias tallas y colores del mismo modelo
continúa usando **Modelo y matriz**, con las combinaciones generadas juntas.

Al cerrar el formulario queda seleccionada la prenda recién guardada. En
**Etiquetas → Usar papel térmico de 58 mm (T150)** puedes preparar un formato de
58 × 40 mm, margen 5 mm y 203 DPI. Revisa la vista previa y configura ese tamaño
exacto en el controlador al imprimir. Es una salida en papel térmico; no acredita
que la impresora admita etiquetas adhesivas. Los códigos largos pueden necesitar
otro formato; nunca se encogen ni se recortan silenciosamente.

## Ingresar unidades por escáner

1. Pulsa **Ingresar existencias por escáner** y elige la ubicación.
2. Escanea el código en su campo; Enter o Tab, según la configuración del lector,
   consulta nombre, talla, color, disponible y reservado. También puedes usar
   **Buscar producto**. Leer un código no modifica el inventario.
3. Ingresa las unidades que llegan, el costo de esa entrada y un motivo o referencia.
4. Pulsa **Confirmar entrada de existencias**. Se suman las unidades y se actualiza
   el costo promedio; el saldo anterior no se reemplaza.

Cambiar código o ubicación exige buscar otra vez. Una variación concurrente del
saldo rechaza la entrada y pide consultar el saldo vigente. Para restar prendas,
registrar daños, pedidos de proveedor o conteos, usa **Compras e inventario**.

Si se pierde el resultado, **Consultar y reintentar la misma operación** conserva
identificador y contenido. La solicitud pendiente se guarda en la carpeta de datos
por usuario y sucursal, antes de escribir. Al volver a abrir el formulario se
recupera y se consulta el mismo ID, incluso si la primera entrada ya se confirmó.
Resuelve los pendientes antes de actualizar o recuperar una copia. El diario no
forma parte del ZIP de respaldo de base e imágenes; no lo borres manualmente.

El alta rápida local requiere permisos de catálogo, inventario y costos. El
servicio vuelve a comprobarlos en cada ejecución y reintento. Los módulos
avanzados y los formularios remotos conservan sus recorridos existentes.

## Lector XPOS / S37 conectado por USB

En **Gestión operativa → Impresora y lector HID**, pulsa **Preparar XPOS S37 USB**
y luego **Guardar lector HID**. El perfil usa teclado USB HID, Enter y ningún
prefijo. Configura el dispositivo en ese modo siguiendo su propio manual: el
botón prepara el POS, no reprograma el lector ni instala firmware.

Usa la caja de diagnóstico para leer un código conocido. Se deben conservar todos
los dígitos, incluidos los ceros iniciales, y resolver la talla/color correctos.
Si el lector termina con Tab, selecciona Tab y guarda. El prefijo configurado
también se respeta en el alta y la entrada rápida.

En Ventas y productos utiliza F2 para enfocar el campo de código. Sin un prefijo
verificable no escanees sobre campos de importes. Enter no confirma pagos ni
entradas de stock: siempre hay un botón explícito para guardar.

## Impresora T150 de 58 mm conectada por USB

1. Conecta la T150 y su alimentación. Instala el controlador que corresponde a la
   marca y revisión de tu equipo. Comprueba que aparece en **Impresoras y escáneres**
   de Windows; su nombre puede ser T150, POS-58 u otro definido por el controlador.
2. En **Gestión operativa → Impresora y lector HID**, pulsa **Buscar impresoras USB /
   Windows**, selecciona la cola correcta y pulsa **Preparar perfil T150 · 58 mm**.
   También está en **Operación de tienda → Impresión y cajón → Perfil y prueba**
   para el modo local.
3. El perfil prepara cola Windows RAW, papel 58 mm, 32 columnas, texto ibm850,
   tabla ESC/POS 2, cuatro líneas de avance y corte desactivado. **Guardar perfil**
   confirma esos valores. Seleccionar el perfil no imprime ni habilita el cajón.
4. Ejecuta una prueba y revisa ancho, acentos, importes, avance y lectura del código
   impreso con el S37. La codificación y tabla se pueden ajustar si el manual o la
   prueba de tu firmware requieren otros valores. Habilita impresión automática
   solo cuando esa salida sea correcta.

Este perfil requiere que la cola y el equipo acepten ESC/POS. No se instala un
controlador genérico ni se supone compatibilidad con otro modelo llamado T150.
Si salen órdenes como texto o no hay salida, comprueba controlador y protocolo
antes de repetir. La aceptación por la cola no prueba que haya salido papel.
El corte queda desactivado porque no se ha confirmado un cortador en esta unidad.
No se envían pulsos de cajón al probar, imprimir etiquetas o sacar copias.

Las colas enumeradas son las de este Windows. El selector USB no se ofrece en el
cliente remoto: una cola del servidor no es una impresora conectada al cliente.
No se detectó una T150 ni un S37 identificados por esos nombres en el equipo de
desarrollo durante esta revisión; la lectura y salida físicas quedan pendientes
en la caja de la tienda.

Referencias de implementación: [Microsoft WritePrinter](https://learn.microsoft.com/en-us/windows/win32/printdocs/writeprinter),
[Epson ESC !](https://download4.epson.biz/sec_pubs/pos/reference_en/escpos/esc_exclamation.html)
y [Epson GS !](https://download4.epson.biz/sec_pubs/pos/reference_en/escpos/gs_exclamation.html).
Describen las API y comandos empleados; no son una certificación del S37 o T150.
