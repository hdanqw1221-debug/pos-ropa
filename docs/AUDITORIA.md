# Auditoría y ventanas completadas — 0.4.0

Auditoría del 8 de diciembre de 2026 sobre la entrega 0.3.0. Se revisaron la
especificación original, las pantallas WPF, los casos de uso, el cliente y servidor,
las transacciones, los permisos y la recuperación de datos. Los cambios conservan
las ocho migraciones y el archivo original del proyecto.

## Ventanas completadas

| Ventana en Operación de tienda | Funciones disponibles |
| --- | --- |
| Compras y stock | Proveedores editables, activación, pedidos con varias prendas y descuentos, recepción por línea, devolución al proveedor, cancelación de pendientes, traslados por estados, ajustes directos con versión, historial de movimientos (Kardex), condiciones de prendas y filtros de mínimos. |
| Gestión de clientes | Datos de contacto, preferencias y facturación, activación, historial, apartados, abonos separados de entrega, cancelación, regalos y fidelización configurable. |
| Reportes detallados | Filtros por período, cajero, ubicación y prenda, siete agrupaciones, detalle de documentos y pagos, inventario, compras, cierres y exportación CSV/XLSX/PDF de la consulta visible. |
| Impresión y cajón | Perfil por terminal, pruebas de acentos/código, originales y copias de ticket y cierre, apertura con motivo, estados e historial de intentos. |
| Ventas y devoluciones | Disponibilidad visible por ubicación, ajustes rápidos `+1`/`−1`, efectivo exacto con cambio estimado, acceso rápido a copia de ticket, descuento fijo o porcentual por línea/global, suspensión que conserva descuentos y referencia de reembolso a tarjeta/transferencia. |
| Aprobación de cierres | Revisión del conteo de un cajero por un supervisor, motivo y cierre autorizado con identidad de ambos y protección frente a movimientos posteriores. |

En **Gestión operativa → Cajas y terminales** se registran cajas y sucursales con
sus usuarios activos autorizados. La pantalla entrega el identificador para
conectar el cliente al servidor por HTTPS. Esta administración se realiza desde
la aplicación local que prepara la base del servidor.

Las cuatro ventanas usan adaptadores locales y HTTP con los mismos casos de uso.
Los botones respetan permisos; el servidor vuelve a comprobarlos antes de actuar.
El equipo de impresión del modo central debe ser accesible desde el servidor:
cola Windows compatible compartida o impresora TCP. El cliente central no envía
directamente a un USB conectado solamente al equipo cliente.

## Hallazgos corregidos

| Hallazgo y consecuencia | Corrección y comprobación |
| --- | --- |
| Varias operaciones existían en servicios pero faltaba su recorrido completo en WPF. | Nuevas ventanas y formularios multilínea, con recorridos funcionales contra SQLite y HTTP reales. |
| Un OperationId podía reutilizarse entre inventario y operaciones comerciales. | Exclusión entre registros de operaciones y reserva de IDs de ventas con autorización integrada; `CoreAuditTests` y HTTP. |
| El guardado general podía reemplazar las tasas de fidelización editadas en otra ventana. | Guardado parcial dentro de una transacción, preservando las tasas vigentes; pruebas de política e historial. |
| Los abonos y cambios de condición necesitaban reforzar permisos o versiones de filas ausentes. | Revalidación por acción, control de versión cero para nuevos saldos y pruebas de concurrencia/rollback. |
| Una cotización reconstruida al reintentar podía diferir de la solicitud inicial. | Petición financiera congelada en el adaptador, ID estable y consulta de resultados inciertos. |
| Los descuentos no tenían edición y suspensión completas en pantalla. | Importe o porcentaje por nivel, validación de modalidad y conservación del borrador; recorrido WPF con devolución parcial. |
| Renombrar comercio o caja antes de imprimir podía cambiar la identidad del ticket. | Metadatos congelados al vender y representación durable de impresión; `ReceiptAuditTests`. Los documentos legados indican qué dato histórico falta. |
| Repetir una solicitud de impresión/cajón podía perder la respuesta de estado o intentar otro envío. | Retorno del estado persistido y protección contra reenvíos; originales, copias e intentos se conservan separados. |
| Faltaban filtros, agrupación, detalle y autorización de exportación de informes. | Ventana detallada, cifras históricas, cinco secciones exportables y revalidación de permisos; `ReportAuditTests`. |
| Un archivo SQLite ajeno o con esquema incompleto podía parecer un respaldo íntegro. | Verificación de estructura, esquema, secuencia y hashes de migraciones, además de integridad SQLite y manifiesto; `BackupAuditTests`. |
| El cajero no podía cerrar una diferencia elevada y faltaba la acción de aprobación por supervisor. | Ventana y caso de uso específicos, con último conteo, revisión financiera vigente, autorizador y motivo conservados; pruebas locales, HTTP y WPF. |
| El escritorio permitía abrir SQLite en una ruta compartida aunque el modo central exige disco local. | Guardia común que rechaza UNC y unidades de red antes de crear o abrir la base; los destinos de respaldo permanecen independientes; `DatabasePathAuditTests`. |
| La edición de proveedores y entradas nulas/incompletas requerían validaciones adicionales. | Validaciones del caso de uso y pruebas de errores recuperables antes de escribir. |

Los flujos monetarios de un período no se reparten artificialmente entre prendas.
La pantalla y las exportaciones distinguen descuentos de etiqueta de descuentos
sin impuesto. La valoración de existencias sigue usando el promedio actual,
identificado como tal; los márgenes de ventas usan costos históricos.

## Evidencia y aceptación

Los resultados finales, cantidades y rutas de evidencia están en
[Estado de entrega](ESTADO.md) y [Pruebas y validación](PRUEBAS_Y_VALIDACION.md).
El resumen versionado se conserva en `docs/evidencia/auditoria-0.4.0.json`.
Los ensayos usan datos ficticios y directorios separados; no modifican la base
del operador. El instalador se comprueba con un AppId exclusivo.

## Dependencias externas pendientes

La salida física del lector, papel/corte/acentos de la impresora, pulso del cajón,
certificado HTTPS de la LAN y operación en dos equipos físicos deben validarse en
la instalación real. Los conectores bancarios y fiscales son simuladores y
necesitan proveedor, credenciales y certificación propios. La entrega no incluye
firma comercial del instalador ni certificación fiscal.

Los regalos actuales no expiran ni permiten recargas; su historial y consumo
parcial permanecen disponibles. La recarga solo se ofrecerá si el comercio la
habilita con sus reglas. No se confirman cobros centrales sin conexión ni se
traslada stock entre sucursales: los traslados son entre ubicaciones de una misma
sucursal. Estas condiciones no se presentan como funciones implementadas.
