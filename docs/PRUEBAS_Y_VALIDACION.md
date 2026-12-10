# Pruebas y validación - 0.6.0

El 9 de diciembre de 2026 se ejecutó verify.ps1 con IncludeUi e IncludeNetwork:
305 pruebas aprobadas, cero fallidas u omitidas; ocho proyectos compilados sin
errores ni advertencias. La interfaz final se comprobó también en salidas aisladas
inventory-usb-final: 126 comprobaciones locales y 57 avanzadas, 22 capturas y
cero errores de binding. HTTP: 90; WPF remoto: 67. El instalador pasó 16 controles
de instalación, actualización 0.6.0 a 0.6.1 y desinstalación sin perder datos.

QuickProductTests comprueba transacción conjunta, rollback, identificadores,
permisos y comandos de 58 mm. QuickInventoryUiSmoke recorre el alta, ubicación
de despacho, escaneo Enter/Tab, prefijo, entrada y reintento de resultado perdido.
El control final de costos sin existencias se comprobó con seis pruebas dirigidas adicionales; rechaza costos que no se pueden valorar en inventario.
La prueba de referencia simulada reproduce un GUID que parecía un número de tarjeta y verifica que se conserva la protección frente a datos de tarjetas. El código final pasó además la suite Windows en GitHub.
Resultados y rutas exactas: [evidencia 0.6.0](evidencia/inventario-usb-0.6.0.json).

Las pruebas usan datos ficticios y colas simuladas. El selector enumera las colas
reales solo al pulsar Buscar; el ensayo de T150 inyecta nombres ficticios y no
envía bytes a un equipo. Pendiente validar el lector S37 y la T150 físicos con
sus controladores. No se declara certificación del fabricante.

## Evidencia conservada de 0.5.0

La validación automatizada utiliza datos ficticios y carpetas independientes; no usa la base del operador ni publica credenciales en los resultados. La compilación y los ensayos se ejecutaron el **9 de diciembre de 2026**, zona America/Bogota, en Windows x64 10.0.17763, SDK .NET 10.0.400 y runtime 10.0.11. El equipo expone cuatro procesadores y 8.494.841.856 bytes de memoria disponible al benchmark. La puesta en marcha comprobada corresponde a una caja local, efectivo y ticket comercial; los conectores bancarios/fiscales permanecen simulados.

## Reproducir

Desde la raíz del repositorio:

~~~powershell
powershell -NoProfile -File scripts/verify.ps1 -IncludeUi -IncludeNetwork -IncludePerformance
~~~

El script restaura lockfiles, compila Release con advertencias como errores y ejecuta xUnit. Los indicadores opcionales agregan WPF local/avanzado, servidor HTTP real, WPF remoto sobre los formularios completos y benchmark. Los ejecutables WPF se abren ocultos. Los resultados detallados quedan en `artifacts/`; las capturas y resúmenes seleccionados se conservan en `docs/evidencia/`.

~~~powershell
powershell -NoProfile -File scripts/build-installer.ps1 -PrepareToolsOnly
powershell -NoProfile -File scripts/build-installer.ps1
powershell -NoProfile -File scripts/test-installer.ps1
dotnet list PosRopa.sln package --vulnerable --include-transitive --format json
~~~

La preparación verifica el hash y firma del compilador Inno Setup descargado. La prueba instala con un AppId exclusivo en un directorio de ensayo, actualiza el paquete y desinstala solo esa instalación. Las bases, copias y resultados permanecen fuera de sus binarios.

## Resultados observados

| Ensayo | Resultado | Evidencia |
| --- | --- | --- |
| Build completo | Cero errores/advertencias, ocho proyectos | `scripts/verify.ps1`; salidas en `artifacts/production-release` |
| xUnit final | 298 aprobadas, 0 fallidas, 0 omitidas; 5 min 9 s | `artifacts/test-results/final.trx` |
| WPF local | 126 comprobaciones correctas (incl. multi-resolución 1366×768, 1920×1080, 1280×720 y 125% DPI) | `artifacts/ui-final/resultado-ui.json` |
| WPF avanzado | 48 comprobaciones, 19 capturas, bindings sin errores | `artifacts/advanced-final-verify/resultado.json` |
| API central | 90 comprobaciones correctas | `artifacts/network-final/run-2f12ce241b4241359dd78a5c419bac4f/resultado-red.json` |
| Cliente HTTP / diario | 13 pruebas incluidas en xUnit | `HttpClientTests.cs` y `RemoteJournalTests.cs` |
| WPF remoto | 67 comprobaciones, 8 capturas, bindings sin errores | `artifacts/remote-workspace-final/resultado.json` |
| Instalador | 16 comprobaciones y dos smokes WPF de 126 comprobaciones correctas | `artifacts/install-test-40ffcb0d59aa4a54882765103490069e/installer-results.json` |
| Catálogo de rendimiento | 10.000 variantes; 20 muestras por consulta | `artifacts/performance-final/rendimiento.json` |
| OpenAPI y dependencias | 69 rutas, 127 esquemas, 0 referencias rotas; 0 vulnerabilidades NuGet | `docs/openapi.json` y `artifacts/dependency-audit-0.5.0.json` |

Los ensayos incluyen la apertura de la ventana real de Cobro, protección del carrito incierto, reintentos de Caja, filtros de Historial, cierre con conteo vigente y captura HID con prefijo multicaracter. El recorrido avanzado prepara producción local, verifica el respaldo previo e importa ZIP y SQLite en carpetas nuevas autenticando al administrador del origen. Se conservan las pruebas de compras, clientes, reportes, impresión, caja y servidor. El número de comprobaciones WPF se registra por separado del número de pruebas xUnit.

## Cobertura y datos de control

| Área | Reglas ejercitadas |
| --- | --- |
| Base y seguridad | Configuración nueva/reapertura, migraciones, integridad/FK/checksums, rechazo de rutas UNC/red, permisos revalidados, hash/sal, bloqueo persistente, último administrador, auditoría, exclusión mutua de `OperationId` y rollback. |
| Catálogo | Matriz, códigos exactos y ceros iniciales, archivos, CSV/XLSX con preview y lote atómico, cuatro simbologías y etiqueta digital decodificada a 203 DPI. |
| Inventario | Proveedores editables/inactivables, compra diez/recepción seis/pendientes cuatro, cancelación y devolución al proveedor, promedio diez a 20 y cinco a 32 = 24, tránsito, diferencias, daños, conteo obsoleto y reproducción desde movimientos. |
| Venta y Cobro | Dos lecturas y cobro = dos unidades menos; mixto 100 = tarjeta 40 + recibido 80 − cambio 20; descuentos y ubicación conservados al recuperar, prorrateo 0,01, promociones, impuestos, Enter sin confirmación y cierre de ventana bloqueado durante el envío. Una respuesta perdida conserva ID, pagos y carrito protegido. |
| Caja | Fondo 50 + cobros 100 − devolución 20 − retiro 30 = esperado 100; conteo 98 = diferencia −2; cero confirmado distinto de ausencia de conteo. Cierre normal y supervisado exigen último conteo y revisión vigentes; cualquier venta o movimiento posterior exige reconteo. Reintento visual conserva la solicitud y el ID. |
| Historial, devolución y cambio | Filtro sin coincidencias limpia detalle y acciones; cambio de sesión elimina datos anteriores. Límites por línea/medio, referencia de reversión manual, parciales con residuo histórico, stock vendible/dañado, crédito atómico y solicitud pendiente conservada. |
| Clientes y saldos | Ficha completa, apartado 100 con 20 + 80 sin entrega automática, reservas, cancelación/vencimiento, saldos concurrentes, regalo y reverso, crédito y fidelización configurable. |
| Reportes | Filtros, siete agrupaciones, detalle de documentos/pagos, cierres, devoluciones, costo histórico, anticipos/regalos, cantidades/movimientos, compras; CSV/XLSX/PDF y revalidación de permisos de costos. |
| Periféricos | Fallo/resultado incierto después de confirmar, copia sin nuevo movimiento, original único, ticket con metadatos congelados, diagnóstico por terminal y cajón separado. Prefijo verificable multicaracter consume lectura y Enter/Tab en Cobro; escritura manual posterior sigue disponible. Prefijo vacío o numérico requiere foco explícito en Ventas. |
| Integraciones | Autorización con respuesta perdida, consulta previa al reintento, recuperación o compensación, reserva exclusiva de `OperationId`, cola fiscal rechazada y corrección. |
| Red | Registro de cajas/terminales por sucursal; dos terminales disputan última unidad; solo una venta. Respuesta perdida se consulta por mismo ID; permisos, sucursal, sesiones, validación HTTPS, formularios remotos y bloqueo sin servidor. |
| Respaldo | SQLite WAL abierto, ZIP/manifiesto/hashes/imágenes, verificación de estructura y checksums de migraciones, rechazo de alteraciones y recorrido de rutas, restauración sin sobrescribir y retención conservadora. |
| Importación y carpeta activa | Vista previa ZIP/SQLite del mismo POS, usuarios/ventas/clientes/imágenes conservados, migración solo sobre copia privada, administrador del origen obligatorio, origen cambiado rechazado y destino ocupado protegido. Importar no modifica el inicio habitual; la selección posterior de carpeta persiste explícitamente y una ruta inaccesible no crea otra tienda vacía. |
| Producción local | Activación con turnos cerrados y sin autorizaciones externas pendientes, respaldo previo verificado, efectivo habilitado y medios externos deshabilitados en nuevos cobros. Conserva fidelización e historial y desactiva efectos automáticos si la impresora sigue simulada. `IsDemo=false` permite venta comercial y bloquea proveedores simulados. |
| Instalación | Ejecutable autónomo `0.5.0` instalado, actualización `0.5.0 → 0.5.1` registrada y SHA256 de base/copia conservado; desinstalación retira solo binarios/registro del ensayo. |

Las transacciones usan SQLite real. El proveedor externo simulado tiene su propio diario durable. El ensayo HTTP arranca un servidor real sobre una base aislada, sin depender de internet. La desconexión se modela como pérdida de respuesta y errores de transporte; no se ensayó una LAN física.

Los doce escenarios V1–R1 están vinculados a código y evidencia en [trazabilidad](TRAZABILIDAD.md). Los datos versionados están en `samples/`; cada prueba prepara además su fixture independiente para que el orden de ejecución no cambie los resultados.

## Rendimiento medido

La herramienta crea 100 modelos × diez tallas × diez colores y mide 20 búsquedas y 20 resoluciones exactas. Preparación: 10.687,56 ms. Medición final: 9 de diciembre de 2026 a las 16:09:42 America/Bogota (`21:09:42 UTC`).

| Consulta | Mediana | P95 | Máximo |
| --- | --- | --- | --- |
| Código de barras | 109,36 ms | 126,12 ms | 143,03 ms |
| Búsqueda de catálogo | 158,89 ms | 180,93 ms | 370,68 ms |

Estas medidas incluyen el servicio de catálogo y carga de datos del corpus. No son un SLA ni una medición de latencia de una caja física o una red de producción.

## Límites de la evidencia

WPF renderiza XAML real y ejecuta formularios sin una persona operando periféricos. Las capturas permiten revisar distribución y contraste. No certifica teclas físicas, Win+L, suspensión, escalado ni varios monitores.

La prueba del instalador se realizó en este equipo, con AppId aislado. El paquete incluye runtime; falta probarlo en otro Windows limpio. Las versiones de paquete 0.5.0 y 0.5.1 del ensayo comparten payload; las migraciones y la importación conservando datos se prueban por separado en xUnit y WPF avanzado.

No se conectaron impresora, escáner ni cajón físicos; falta calibrar papel/caracteres/corte y probar desconexión real. La protección de prefijo reconoce una secuencia configurada; no detecta la identidad USB ni distingue dispositivos por velocidad. No hay proveedor fiscal o bancario certificado: el perfil acordado usa ticket comercial local y efectivo. Tampoco se agotó físicamente el disco ni se cortó la energía; los fallos transaccionales y mensajes de almacenamiento se prueban sin sustituir esas comprobaciones.

Los resultados de NuGet describen el índice de avisos disponible al consultar y no constituyen una garantía permanente. La lista de esta entrega está en `artifacts/dependency-audit-0.5.0.json`; `docs/evidencia/auditoria-0.4.0.json` conserva únicamente el corte histórico anterior.
