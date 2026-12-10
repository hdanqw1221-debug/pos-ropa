# Estado de entrega - 0.6.0

Entrega: 9 de diciembre de 2026, America/Bogota. Se simplifica la carga local de
productos e inventario: alta con existencias iniciales en una sola transacción,
reposición por escáner, códigos internos y diario de operaciones pendientes.
La ubicación inicial coincide con el despacho de Ventas. No cambian el esquema 8,
los usuarios ni las ventas existentes; actualizar no requiere importar de nuevo.

Se incluyen preparación de lector XPOS/S37 USB HID y selección de cola Windows
para T150 USB de 58 mm, con corte apagado. No se instalaron controladores ni se
certificó hardware físico. Guía: [productos y equipos USB](PRODUCTOS_Y_EQUIPOS_USB.md).

Validación: **305 pruebas xUnit**, **126 comprobaciones WPF locales**, **57 avanzadas**
(22 capturas, cero errores de binding), **90 HTTP**, **67 WPF remotas** y
**16 del instalador**. Compilación de ocho proyectos sin errores ni advertencias.
El ensayo de paquete 0.6.0 a 0.6.1 conserva base y copias por SHA256; comparte
payload y utiliza AppId aislado. El instalador no tiene firma Authenticode.

Evidencia: [resumen 0.6.0](evidencia/inventario-usb-0.6.0.json),
[alta rápida](evidencia/producto-alta-rapida.png), [entrada por escáner](evidencia/inventario-entrada-por-escaner.png)
y [T150 USB](evidencia/t150-usb-configuracion.png).
Instalador: artifacts/release/PosRopa-0.6.0-win-x64-Setup.exe y
[GitHub v0.6.0](https://github.com/hdanqw1221-debug/pos-ropa/releases/tag/v0.6.0).
Queda comprobar controlador, escaneo, papel y acentos con los equipos de tienda.
No hubo cambios en las dependencias; la auditoría de paquetes de 0.5.0 se conserva.
El código final también pasó [la validación Windows de GitHub](https://github.com/hdanqw1221-debug/pos-ropa/actions/runs/48470689552).

## Corte anterior conservado: 0.5.0

Entrega: 9 de diciembre de 2026. Inicio del proyecto: 7 de diciembre de 2026. Zona horaria: America/Bogota.

La versión **0.5.0** conserva las fases 00–13 y completa los recorridos de Ventas, Cobro, Caja e Historial, la preparación de una caja local y la importación de una base existente del mismo POS. El alcance de puesta en marcha acordado es **un equipo Windows, cobro en efectivo y ticket comercial, sin datáfono**. La [preparación de producción local](PRODUCCION_LOCAL.md) crea un respaldo verificado antes de activar ese perfil y conserva usuarios, ventas y saldos. Los adaptadores bancarios/fiscales siguen siendo simuladores; la aceptación física en tienda y una integración certificada requieren sus equipos y proveedores concretos.

## Resultado por fase

| Fase | Entrega comprobable |
| --- | --- |
| 00 | Alcance, roles, recorrido, catálogo ficticio y matriz de requisitos; prompt conservado. |
| 01 | WPF, primera ejecución, acceso, permisos, auditoría, configuración y migraciones. |
| 02 | Modelos y variantes, matriz, CSV/XLSX con vista previa, códigos y etiquetas verificadas digitalmente. |
| 03 | Proveedores editables e inactivables, compras multilínea y recepciones parciales, devoluciones al proveedor, cancelaciones, traslados, conteos versionados, condiciones, alertas de mínimos, movimientos y promedio ponderado. |
| 04 | Ventas con catálogo y carrito fijo, Cobro separado con confirmación explícita, suspensión con descuentos y ubicación conservados, promociones, impuestos, pagos mixtos y venta atómica. El resultado incierto conserva ID, pagos y carrito protegido. |
| 05 | Enter/Tab configurable, prefijo HID verificable multicaracter y captura hasta el sufijo en Cobro; sin prefijo verificable se requiere foco explícito en Ventas. Impresión y cajón por terminal, ESC/POS Windows/TCP, tickets/cierres históricos, copias y estados inciertos. Hardware pendiente. |
| 06 | Apertura única, movimientos con reintento estable, arqueo ciego, denominaciones y cierre normal o supervisado con el último conteo y la revisión financiera vigentes. Una venta o movimiento posterior exige reconteo. |
| 07 | Devoluciones parciales con importes históricos, referencia de reversión manual, condiciones de stock, límites y cambios con crédito. |
| 08 | Clientes completos, historial, apartados, abonos separados de entrega, cancelación, vencimiento, regalos, crédito y fidelización configurable; saldos protegidos ante concurrencia. |
| 09 | Reportes detallados con filtros, siete agrupaciones, detalle de documentos y pagos, cierres, ventas, margen histórico, compras, movimientos, existencias y rotación; exportación CSV/XLSX/PDF de la consulta visible. |
| 10 | Adaptadores simulados durables, respuesta perdida, conciliación y compensación; cola fiscal y correcciones. |
| 11 | ASP.NET Core central, registro visual de cajas y terminales/sucursales, cliente HTTPS con formularios completos, operación incierta y bloqueo sin servidor. |
| 12 | Publicación autónoma win-x64, instalador `0.5.0`, actualización y desinstalación conservando datos, respaldos programados e importación guiada ZIP/SQLite del mismo POS a una carpeta nueva, con administrador del origen y selección explícita de carpeta para próximos inicios. |
| 13 | Manuales actualizados, contratos reales, XML de proyectos, decisiones, OpenAPI (`69` rutas / `127` esquemas) y evidencia de esta entrega. |

El repositorio inicial contenía únicamente el prompt. Ahora tiene ocho proyectos y ocho migraciones SQL. El motor central elegido es SQLite en disco local del servidor, protegido por el servicio y con rechazo explícito de rutas UNC/red; los clientes nunca abren una base compartida. Esta decisión se documenta en los ADR y no requiere PostgreSQL.

## Verificación de la entrega

| Comprobación | Resultado / evidencia |
| --- | --- |
| Restauración bloqueada y compilación Release | Ocho proyectos, cero errores y advertencias; `scripts/verify.ps1`, salidas aisladas en `artifacts/production-release`. |
| Suite xUnit completa final | **298 aprobadas, cero fallidas u omitidas**; `artifacts/test-results/final.trx`, 5 min 9 s. Incluye cierre con conteo vigente, cero confirmado vs pendiente, medios habilitados para nuevos cobros, importación y preferencia de carpeta, además de dinero, permisos, concurrencia, recuperación e HID. |
| Recorrido WPF local | **126 comprobaciones**; `artifacts/ui-final/resultado-ui.json`: incluye Ventas con carrito fijo y sin esperado/diferencia, ventana real de Cobro, Enter sin confirmación, prefijo HID y escritura manual, protección del carrito incierto, reintento de Caja, selección visible en Historial y acceso administrativo a importación. Conserva capturas a `1366×768`, `1920×1080`, `1280×720` y escala `125%`, y los recorridos completos de inventario, clientes, reportes y periféricos. |
| Configuración avanzada WPF | **48 comprobaciones**, 19 capturas y sin errores de binding; `artifacts/advanced-final-verify/resultado.json`: incluye preparación de producción local, respaldo previo, importación ZIP/SQLite, credenciales del origen, carpeta nueva y preferencia explícita de inicio. |
| Servicio HTTP real | **90 comprobaciones**; `artifacts/network-final/run-2f12ce241b4241359dd78a5c419bac4f/resultado-red.json`: incluye ubicación de despacho por terminal, movimientos `CashEntry`, devoluciones, última unidad, respuesta perdida, sucursales, permisos, Kardex HTTP, impresión/cajón, aprobación de cierres, exportaciones y límite de acceso. |
| Transporte y diario remoto | **13 casos** incluidos en la suite completa; sin duplicar operaciones inciertas. |
| Ventana remota WPF | **67 comprobaciones**, 8 capturas y sin errores de binding; `artifacts/remote-workspace-final/resultado.json`: comparte vistas `SalesPosControl`, `CashRegisterControl`, `SalesHistoryControl` y `OperationsControl`. |
| Instalador real aislado | **16 comprobaciones**: instalación, actualización 0.5.0→0.5.1 de paquete, dos recorridos WPF de 126 comprobaciones y desinstalación; conserva SHA256 de datos y copias. `artifacts/install-test-40ffcb0d59aa4a54882765103490069e/installer-results.json`. |
| Rendimiento | 10.000 variantes; código mediana 109,36 ms / P95 126,12 ms; búsqueda mediana 158,89 ms / P95 180,93 ms. `artifacts/performance-final/rendimiento.json`, medido el 9 de diciembre a las 16:09:42 America/Bogota. |
| Especificación HTTP | `docs/openapi.json`: 69 rutas, 127 esquemas y referencias comprobadas. |
| Auditoría de dependencias NuGet | Cero paquetes con vulnerabilidades devueltas en los ocho proyectos (`artifacts/dependency-audit-0.5.0.json`). |

Las comprobaciones incluyen operación comercial en efectivo con `IsDemo=false` y rechazo de proveedores simulados, cierres normales y supervisados con corte vigente y recuperación completa del mismo POS. El ensayo de instalador utiliza su propio AppId, directorio y registro; no modifica la instalación ni los datos normales del operador. La actualización de paquetes usa el mismo payload en dos versiones: la conservación de datos entre esquemas se comprueba por separado en la suite de migraciones.

Evidencia vigente: [resumen 0.5.0](evidencia/produccion-0.5.0.json), [Ventas](evidencia/pos-ventas-0.5.0.png), [Caja](evidencia/pos-caja-0.5.0.png), [preparar producción](evidencia/produccion-preparacion.png), [vista previa de importación](evidencia/importacion-base-vista-previa.png) y [recuperación completada](evidencia/importacion-base-completada.png). Las capturas anteriores de inventario, ventas, cierres, integración simulada y respaldos se conservan como historial.

Los resúmenes históricos [auditoría 0.4.0](evidencia/auditoria-0.4.0.json) y [corte 0.3.0 de fases 03–13](evidencia/fase03-13-resumen.json) describen sus entregas originales; las métricas vigentes son las de la tabla anterior.
Código publicado en el [repositorio privado](https://github.com/hdanqw1221-debug/pos-ropa), con rama main y workflow Windows para push/pull request.

Reproducción completa:

~~~powershell
powershell -NoProfile -File scripts/verify.ps1 -IncludeUi -IncludeNetwork -IncludePerformance
powershell -NoProfile -File scripts/build-installer.ps1 -PrepareToolsOnly
powershell -NoProfile -File scripts/build-installer.ps1
powershell -NoProfile -File scripts/test-installer.ps1
~~~

Para operar: ejecutar `Iniciar_POS.cmd`, o el instalador `artifacts/release/PosRopa-0.5.0-win-x64-Setup.exe`. La primera ejecución permite crear el administrador o importar una base del mismo POS con su administrador existente; no hay contraseñas predeterminadas. Una actualización conserva la carpeta y las cuentas: no exige importar de nuevo. Véanse [producción local](PRODUCCION_LOCAL.md), [actualizar sin perder datos](ACTUALIZAR_SIN_PERDER_DATOS.md), [recuperación](RESPALDO_Y_RECUPERACION.md), [instalación](INSTALACION_Y_ACTUALIZACION.md) y [validación](PRUEBAS_Y_VALIDACION.md).

## Decisiones y correcciones relevantes

La venta, el stock, los pagos, la caja, la auditoría y el resultado idempotente se confirman en una transacción. Impresión, cajón y terceros tienen intentos separados y estados persistentes. No se repite un cobro para resolver una impresión.

Se comprobaron y corrigieron la ocultación de costos, el acceso a resultados entre sucursales, el acceso de cajero a denominaciones, la exclusión mutua de `OperationId` entre inventario/ventas/pagos integrados, la preservación de fidelización al guardar políticas generales, la congelación de identidad del ticket al vender, la aprobación de cierres por supervisor con conteo y revisión vigentes, la validación estructural de respaldos y el rechazo de rutas UNC/red en SQLite. Los cálculos conservan descuentos, impuestos y costo histórico; los informes de cantidades reconstruyen movimientos, mientras la valoración de inventario usa explícitamente el promedio actual.

El cierre normal aplica ahora las mismas garantías de último conteo y revisión del libro que la aprobación supervisada. Si una venta se confirma después del conteo, el turno sigue abierto y exige reconteo; si el cierre se confirma primero, la venta se rechaza. Cobro conserva la solicitud exacta al perder la respuesta, Caja e Historial ofrecen resolver el intento pendiente y un filtro sin coincidencias no deja acciones sobre otro ticket. La importación valida y autentica una copia privada, conserva el origen y nunca sustituye una base abierta; elegir la carpeta de próximos inicios requiere una acción posterior explícita.

## Validación pendiente en tienda

- Windows limpio en otra máquina; los ensayos de instalación se ejecutaron aislados en este Windows, con runtime incluido. Instalador sin firma de producción.
- Lector USB real, calibración 58/80 mm, caracteres y corte de la impresora, papel agotado y pulso de cajón. Los adaptadores simulados y generación digital pasaron.
- Teclado físico, Win+L, suspensión/reanudación, pantallas con otras escalas y varios monitores.
- Despliegue HTTPS y dos equipos físicos en LAN, si se adopta el modo central. HTTP y WPF remotos se ensayaron en loopback; la caja local acordada no necesita un servidor LAN.
- Proveedor y país fiscal definitivos, credenciales sandbox y certificación bancaria/fiscal si se requiere esa integración. El perfil de esta entrega permite ticket comercial local y efectivo; sus simuladores se bloquean fuera de demostración.
- Disco físicamente lleno y cortes de energía reales. Se prueban fallos transaccionales, recuperación, errores de almacenamiento y respuestas perdidas, sin afirmar que equivalen a esas pruebas físicas.

No hay confirmaciones centrales desconectadas ni traslados entre sucursales; el traslado implementado es entre ubicaciones de una sucursal. Los regalos actuales no expiran ni permiten recargas. Algunas rutas administrativas globales (como el registro visual de cajas y terminales o respaldos del servidor) se administran desde la aplicación local del servidor; los manuales indican su alcance.

## Historial conservado

La entrega 0.1.0 cubrió fases 00–01: 31 pruebas y 11 comprobaciones WPF. La 0.2.0 añadió catálogo/importación/etiquetas: 71 pruebas y 22 comprobaciones WPF. La 0.3.0 integró las fases 00–13: 196 pruebas, 46 comprobaciones WPF local, 25 avanzadas, 48 HTTP y 5 remotas. Sus resúmenes y capturas siguen en `docs/evidencia/fase01-resumen.json`, `fase02-resumen.json` y `fase03-13-resumen.json`; describen esos cortes históricos.

La 0.4.0 auditó los módulos y añadió ventanas completas de compras, clientes, reportes y periféricos. Su resumen conserva 263 pruebas y 110 comprobaciones WPF locales; esos números pertenecen al corte anterior y no sustituyen la evidencia final de 0.5.0.

El prompt original no se modifica. SHA256: `1E2982BBDFA6D956AA6F9BBAF7A418D694875102AF81D6625745B44D87C79D7B`. El historial de cambios se encuentra en [CHANGELOG](../CHANGELOG.md).
