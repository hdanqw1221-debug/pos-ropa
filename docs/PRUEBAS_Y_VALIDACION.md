# Pruebas y validación — 0.3.0

La validación automatizada utiliza datos ficticios y carpetas independientes; no usa la base del operador ni publica credenciales en los resultados. La compilación y los ensayos se ejecutaron el 8 de diciembre de 2026 en Windows x64 10.0.17763, SDK .NET 10.0.400 y runtime 10.0.11. El equipo expone cuatro procesadores y 8.494.841.856 bytes de memoria disponible al benchmark.

## Reproducir

Desde la raíz del repositorio:

~~~powershell
powershell -NoProfile -File scripts/verify.ps1 -IncludeUi -IncludeNetwork -IncludePerformance
~~~

El script restaura lockfiles, compila Release con advertencias como errores y ejecuta xUnit. Los indicadores opcionales agregan WPF local/avanzado, servidor HTTP real y benchmark. Los ejecutables WPF se abren ocultos. Los resultados detallados quedan en `artifacts/`; las capturas y resúmenes seleccionados se conservan en `docs/evidencia/`.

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
| Build completo | Cero errores/advertencias, ocho proyectos | Ejecución de `scripts/verify.ps1` |
| xUnit final | 196 aprobadas, 0 fallidas, 0 omitidas; 3 min 49 s | `artifacts/test-results/release-final.trx` |
| Revisión de impresión concurrente | 18 casos aprobados de DeliveryTests; también incluidos en el corte completo final | `artifacts/test-results/delivery-last-check.trx` |
| WPF local | 46 comprobaciones correctas | `artifacts/ui-final/resultado-ui.json` |
| WPF avanzado | 25 comprobaciones, 14 capturas, bindings sin errores | `artifacts/advanced-final-verify/resultado.json` |
| API central | 48 comprobaciones correctas | `artifacts/network-final/run-615219d1209745b48ce24fb4f980d278/resultado-red.json` |
| Cliente HTTP / diario | 13 pruebas incluidas en xUnit | `HttpClientTests.cs` y `RemoteJournalTests.cs` |
| WPF remoto | 5 comprobaciones, tres capturas | `artifacts/remote-ui-evidence/a33b8f4768e1497fb54f64e5e1e66ec8/resultado-ui-red.json` |
| Instalador | 16 comprobaciones y dos smokes WPF de 46 controles correctos | `artifacts/install-test-65276b3b5a464bbe874d2ff5f765e273/installer-results.json` |
| Catálogo de rendimiento | 10.000 variantes; 20 muestras por consulta | `artifacts/performance-final/rendimiento.json` |

Los ensayos incluyen cierre imprimible y sufijo de lector. Un número de comprobaciones WPF no equivale a un número de pruebas xUnit. El PDF también se abrió con un parser estricto y se comprobaron sus tres secciones en `artifacts/pdf-validation-final.json`.

## Cobertura y datos de control

| Área | Reglas ejercitadas |
| --- | --- |
| Base y seguridad | Configuración nueva/reapertura, migraciones, integridad/FK/checksums, permisos revalidados, hash/sal, bloqueo persistente, último administrador, auditoría y rollback. |
| Catálogo | Matriz, códigos exactos y ceros iniciales, archivos, CSV/XLSX con preview y lote atómico, cuatro simbologías y etiqueta digital decodificada a 203 DPI. |
| Inventario | Compra diez/recepción seis/pendientes cuatro; promedio diez a 20 y cinco a 32 = 24; tránsito, diferencias, daños, conteo obsoleto y reproducción desde movimientos. |
| Venta | Dos lecturas y cobro = dos unidades menos; mixto 100 = tarjeta 40 + recibido 80 − cambio 20; prorrateo 0,01, promociones, impuestos, historial, doble clic, reapertura y rollback. |
| Caja | Fondo 50 + cobros 100 − devolución 20 − retiro 30 = esperado 100; conteo 98 = diferencia −2; cierre contra venta concurrente y denominaciones. |
| Devolución y cambio | Límites por línea/medio, parciales con residuo histórico, stock vendible/dañado y cambio con aplicación de crédito atómica. |
| Clientes y saldos | Apartado 100 con 20 + 80, reservas, cancelación/vencimiento, saldos concurrentes, regalo, crédito y fidelización. |
| Reportes | Devoluciones, costo histórico, anticipos/regalos, cantidades/movimientos, compras; CSV/XLSX/PDF y ocultación de costos. |
| Periféricos | Fallo/resultado incierto después de confirmar, copia sin nuevo movimiento, original único, cajón separado y política automática idempotente. |
| Integraciones | Autorización con respuesta perdida, consulta previa al reintento, recuperación o compensación, cola fiscal rechazada y corrección. |
| Red | Dos terminales disputan última unidad; solo una venta. Respuesta perdida se consulta por mismo ID; permisos, sucursal, sesiones, validación HTTPS y bloqueo sin servidor. |
| Respaldo | SQLite WAL abierto, ZIP/manifiesto/hashes/imágenes, rechazo de alteraciones y recorrido de rutas, restauración sin sobrescribir y retención conservadora. |
| Instalación | Ejecutable autónomo instalado, actualización registrada y SHA256 de base/copia conservado; desinstalación retira solo binarios/registro del ensayo. |

Las transacciones usan SQLite real. El proveedor externo simulado tiene su propio diario durable. El ensayo HTTP arranca un servidor real sobre una base aislada, sin depender de internet. La desconexión se modela como pérdida de respuesta y errores de transporte; no se ensayó una LAN física.

Los doce escenarios V1–R1 están vinculados a código y evidencia en [trazabilidad](TRAZABILIDAD.md). Los datos versionados están en `samples/`; cada prueba prepara además su fixture independiente para que el orden de ejecución no cambie los resultados.

## Rendimiento medido

La herramienta crea 100 modelos × diez tallas × diez colores y mide 20 búsquedas y 20 resoluciones exactas. Preparación: 9.642,09 ms.

| Consulta | Mediana | P95 | Máximo |
| --- | --- | --- | --- |
| Código de barras | 96,67 ms | 140,91 ms | 143,88 ms |
| Búsqueda de catálogo | 139,90 ms | 154,20 ms | 227,49 ms |

Estas medidas incluyen el servicio de catálogo y carga de datos del corpus. No son un SLA ni una medición de latencia de una caja física o una red de producción.

## Límites de la evidencia

WPF renderiza XAML real y ejecuta formularios sin una persona operando periféricos. Las capturas permiten revisar distribución y contraste. No certifica teclas físicas, Win+L, suspensión, escalado ni varios monitores.

La prueba del instalador se realizó en este equipo, con AppId aislado. El paquete incluye runtime; falta probarlo en otro Windows limpio. Las versiones de paquete 0.3.0 y 0.3.1 del ensayo comparten payload; las migraciones de datos se prueban en xUnit.

No se conectaron impresora, escáner ni cajón físicos; falta calibrar papel/caracteres/corte y probar desconexión real. No hay proveedor fiscal o bancario certificado. Tampoco se agotó físicamente el disco ni se cortó la energía; los fallos transaccionales y mensajes de almacenamiento se prueban sin sustituir esas comprobaciones.

Los resultados de NuGet describen el índice de avisos disponible al consultar y no constituyen una garantía permanente. La lista concreta y el resumen están en `artifacts/dependency-audit-final.json` y `docs/evidencia/fase03-13-resumen.json`.
