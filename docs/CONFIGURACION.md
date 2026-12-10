# Configuración — 0.6.0

Para la caja USB, **Impresora y lector HID** incluye **Preparar XPOS S37 USB**
y un selector de colas para **T150 · 58 mm**. La preparación carga valores; después
se guardan y prueban. El corte permanece apagado. No se instala un controlador
ni se modifica el firmware. Consulta [la guía de equipos USB](PRODUCTOS_Y_EQUIPOS_USB.md).

El asistente crea StoreProfile; Configuración lo edita con
configuracion.administrar. Los identificadores permanecen estables. Los valores
CO, COP, dos decimales y America/Bogota son ejemplos editables, sin reglas fiscales
inferidas por país. Moneda y escala quedan fijas desde que existe catálogo o cualquier historial de caja.

| Ajuste | Inicial / unidad | Pantalla y persistencia |
| --- | --- | --- |
| Tienda, sucursal, caja, terminal | Nombres obligatorios | Configuración; Businesses, Branches, Registers, Terminals |
| Cajas y terminales adicionales | Nueva caja y terminal por registro; usuarios activos autorizados | Gestión operativa → Cajas y terminales; Branches, Registers, Terminals, AllowedTerminalUsers |
| Inactividad | 5 minutos, rango 1–120 | Configuración; bloqueo monotónico y revalidado por caso de uso |
| Perfil de demostración | Activado | Configuración; habilita únicamente simuladores identificados como tales |
| Etiquetas | 60×40 mm, margen 2 mm, 203 DPI | Catálogo → Etiquetas; Settings.catalog.labels.v1 |
| Plazo de devolución | 30 días UTC desde la venta | Gestión operativa → Políticas; CommercePolicy |
| Descuento manual máximo | 30 %, 3000 puntos base | Políticas; requiere ventas.descontar y se controla acumulado |
| Diferencia de cierre | 200 unidades menores | Políticas; superar límite exige motivo y autorización con caja.mover + caja.cerrar; Aprobación de cierres revisa el conteo del cajero |
| Fiscal pendiente | Permitido, ticket interno | Políticas; desactivarlo bloquea cobro hasta disponer de perfil certificado |
| Impuestos | demo-sin-impuesto, exento | Políticas; lista commerce.taxes, porcentaje y modo Exento/Incluido/Añadido |
| Impresión automática | Desactivada | Políticas; trabajo durable independiente del cobro |
| Cajón automático por efectivo | Desactivado | Políticas; un intento por venta, sin repetición por copia o reintento |
| Fidelización | Habilitada; 100 unidades monetarias por punto; valor de canje de una unidad menor por punto | Gestión de clientes → Fidelización; tasas editables con permiso de configuración |
| Precios con fechas | Importe en moneda; inicio incluido, fin excluido | Gestión → Precios; PricePeriod, sin intervalos superpuestos |
| Promociones | Prioridad; porcentaje o fijo; límites y compatibilidad | Gestión → Precios; PromotionRule, combos por SKU y cantidad |
| Impresora | Simulated, 80 mm, ibm850, tabla ESC/POS 2 | Operación → Impresión y cajón; hardware.printer.GUID-DE-TERMINAL |
| Respaldo automático | Desactivado; intervalo 1–8760 horas; retención 1–3650 | Gestión → Respaldos; backup.plan y backup.next |
| Perfil local sin datáfono | Activación explícita, con copia previa y turnos cerrados | Gestión → Preparar producción; production.payment-methods.v1 |
| Carpeta de datos elegida | Tras confirmar Usar esta carpeta al iniciar | %LOCALAPPDATA%/PosRopa/startup.json; se conserva al actualizar |

El perfil local deshabilita tarjeta manual e integrada para nuevos cobros y permite
habilitar transferencia manual. Efectivo, regalos, anticipos y créditos internos
siguen sus reglas existentes. La activación no altera pagos ni documentos
anteriores y mantiene los parámetros de fidelización. Configura copias cada 24
horas con retención de 30; se ejecutan mientras el POS permanece abierto.

Los importes persistidos son enteros en unidades menores. Con escala dos, 100,00
se almacena como 10000. Tasas: 100 puntos base equivalen a 1 %. El costo de
inventario conserva seis decimales adicionales a la unidad menor. Los campos
monetarios de pantalla usan la moneda configurada y rechazan exceso de decimales.

El impuesto se vincula por TaxProfile de variante. Un perfil desconocido bloquea
la venta; no se presupone cero. El catálogo permite fijar ese perfil por variante.
Un apartado congela precios, descuentos e impuestos al crearse.

Guardar las políticas generales conserva los parámetros de fidelización vigentes.
Cambiar las tasas o desactivar la acumulación no cambia los puntos históricos que
se revierten al devolver una venta anterior. El canje crea crédito trazable y no
equivale a una entrada de efectivo.

| Ruta / opción | Uso |
| --- | --- |
| %LOCALAPPDATA%/PosRopa/data/posropa.db | Base local habitual, con WAL |
| %LOCALAPPDATA%/PosRopa/images | Imágenes inmutables identificadas por SHA256 |
| %LOCALAPPDATA%/PosRopa/logs | Diagnósticos sin contraseñas ni cuerpos de peticiones |
| integrations/simulated-provider.db | Diario separado del proveedor ficticio; no es una conexión bancaria |
| --data-dir carpeta | Instalación local separada |
| --server URL --terminal GUID | Cliente central por HTTPS, sin base de cobro local |
| --smoke-test carpeta | Recorrido aislado con datos y credenciales aleatorias |
| --benchmark carpeta | Corpus aislado de 10000 variantes y mediciones |
| global.json y packages.lock.json | Herramientas y dependencias fijadas |

El servidor utiliza PosServer:DatabasePath, certificados de Kestrel y rutas
HTTPS. HTTP se permite solamente en Development, con autorización explícita y
ambos extremos en bucle local. Ver MODO_RED.md y openapi.json. No se comparten
archivos SQLite por SMB. Las terminales adicionales requieren usuarios asignados.

El registro de cajas se administra desde **Gestión operativa → Cajas y terminales**,
en la aplicación local que utiliza los datos del servidor. Requiere
`configuracion.administrar`; seleccionar usuarios requiere además
`usuarios.administrar`. Elige una sucursal existente o crea otra, introduce los
nombres de caja y terminal, y selecciona las cuentas activas autorizadas. Una
terminal nueva sin usuarios asignados permite acceso únicamente a administradores.
El registro conserva un identificador de operación y devuelve el GUID de la
terminal. Si falla la respuesta, usa el mismo registro pendiente.

La pantalla muestra el GUID y un ejemplo de conexión del cliente con
`--server "https://NOMBRE-DEL-SERVIDOR:7443" --terminal "GUID"`. Sustituye el nombre
por el servidor cuyo certificado y acceso estén configurados. Registrar una caja
no cambia la terminal de la sesión actual ni prepara por sí solo HTTPS. La
administración de este registro es local; el cliente remoto se conecta después
mediante su GUID. Consulta [modo de red](MODO_RED.md).

**Operación de tienda → Impresión y cajón** utiliza el perfil guardado para esa
terminal. En modo central, la cola Windows y el destino TCP se resuelven desde el
servidor; un USB conectado solo al cliente no queda habilitado automáticamente.
Los originales, copias, pruebas y aperturas manuales tienen intentos independientes
del cobro. El historial distingue envío aceptado, fallo previo al envío y resultado
incierto; un reintento conserva el identificador y el contenido original.

Las contraseñas se eligen en el asistente. No se introducen PAN, CVV ni claves de
proveedor en referencias. Para integraciones reales existe ISecretStore/DPAPI;
los simuladores no requieren credenciales externas.
