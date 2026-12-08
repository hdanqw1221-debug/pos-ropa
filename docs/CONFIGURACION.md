# Configuración — 0.3.0

El asistente crea StoreProfile; Configuración lo edita con
configuracion.administrar. Los identificadores permanecen estables. Los valores
CO, COP, dos decimales y America/Bogota son ejemplos editables, sin reglas fiscales
inferidas por país. Moneda y escala quedan fijas desde que existe catálogo o cualquier historial de caja.

| Ajuste | Inicial / unidad | Pantalla y persistencia |
| --- | --- | --- |
| Tienda, sucursal, caja, terminal | Nombres obligatorios | Configuración; Businesses, Branches, Registers, Terminals |
| Inactividad | 5 minutos, rango 1–120 | Configuración; bloqueo monotónico y revalidado por caso de uso |
| Perfil de demostración | Activado | Configuración; habilita únicamente simuladores identificados como tales |
| Etiquetas | 60×40 mm, margen 2 mm, 203 DPI | Catálogo → Etiquetas; Settings.catalog.labels.v1 |
| Plazo de devolución | 30 días UTC desde la venta | Gestión operativa → Políticas; CommercePolicy |
| Descuento manual máximo | 30 %, 3000 puntos base | Políticas; requiere ventas.descontar y se controla acumulado |
| Diferencia de cierre | 200 unidades menores | Políticas; superar límite exige caja.mover y motivo |
| Fiscal pendiente | Permitido, ticket interno | Políticas; desactivarlo bloquea cobro hasta disponer de perfil certificado |
| Impuestos | demo-sin-impuesto, exento | Políticas; lista commerce.taxes, porcentaje y modo Exento/Incluido/Añadido |
| Impresión automática | Desactivada | Políticas; trabajo durable independiente del cobro |
| Cajón automático por efectivo | Desactivado | Políticas; un intento por venta, sin repetición por copia o reintento |
| Precios con fechas | Importe en moneda; inicio incluido, fin excluido | Gestión → Precios; PricePeriod, sin intervalos superpuestos |
| Promociones | Prioridad; porcentaje o fijo; límites y compatibilidad | Gestión → Precios; PromotionRule, combos por SKU y cantidad |
| Impresora | Simulated, 80 mm, ibm850, tabla ESC/POS 2 | Gestión → Impresora; hardware.printer.GUID-DE-TERMINAL |
| Respaldo automático | Desactivado; intervalo 1–8760 horas; retención 1–3650 | Gestión → Respaldos; backup.plan y backup.next |

Los importes persistidos son enteros en unidades menores. Con escala dos, 100,00
se almacena como 10000. Tasas: 100 puntos base equivalen a 1 %. El costo de
inventario conserva seis decimales adicionales a la unidad menor. Los campos
monetarios de pantalla usan la moneda configurada y rechazan exceso de decimales.

El impuesto se vincula por TaxProfile de variante. Un perfil desconocido bloquea
la venta; no se presupone cero. El catálogo permite fijar ese perfil por variante.
Un apartado congela precios, descuentos e impuestos al crearse.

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

Las contraseñas se eligen en el asistente. No se introducen PAN, CVV ni claves de
proveedor en referencias. Para integraciones reales existe ISecretStore/DPAPI;
los simuladores no requieren credenciales externas.
