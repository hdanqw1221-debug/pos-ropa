# Estado de entrega — 0.3.0

Entrega: 8 de diciembre de 2026. Inicio del proyecto: 7 de diciembre de 2026. Zona horaria: America/Bogota.

Las fases 00–13 tienen implementación, documentación y evidencia reproducible. La versión incluye el POS local, servicio central, instalador Windows y adaptadores simulados. La aceptación física en tienda y los conectores bancarios/fiscales definitivos requieren equipos y proveedores concretos; no se declaran certificados.

## Resultado por fase

| Fase | Entrega comprobable |
| --- | --- |
| 00 | Alcance, roles, recorrido, catálogo ficticio y matriz de requisitos; prompt conservado. |
| 01 | WPF, primera ejecución, acceso, permisos, auditoría, configuración y migraciones. |
| 02 | Modelos y variantes, matriz, CSV/XLSX con vista previa, códigos y etiquetas verificadas digitalmente. |
| 03 | Proveedores, compras y recepciones parciales, devoluciones, traslados, conteos versionados, movimientos y promedio ponderado. |
| 04 | Carrito y lector, suspensión, promociones, impuestos, pagos mixtos, turno y venta atómica con identificador persistente. |
| 05 | Lector Enter/Tab configurable, impresión ESC/POS por cola Windows/TCP, tickets y cierres históricos, copias, estados inciertos y cajón separado del cobro. Hardware pendiente. |
| 06 | Apertura única, movimientos, arqueo ciego, denominaciones, diferencias autorizadas y cierre concurrente. |
| 07 | Devoluciones parciales con importes históricos, condiciones de stock, límites y cambios con crédito. |
| 08 | Clientes, apartados, abonos, vencimiento, regalos, crédito y fidelización; saldos protegidos ante concurrencia. |
| 09 | Ventas, descuentos, devoluciones, margen histórico, compras, movimientos, existencias y rotación; exportación CSV/XLSX/PDF. |
| 10 | Adaptadores simulados durables, respuesta perdida, conciliación y compensación; cola fiscal y correcciones. |
| 11 | ASP.NET Core central, terminales/sucursales, cliente HTTPS, operación incierta y bloqueo sin servidor. |
| 12 | Publicación autónoma win-x64, instalador, actualización y desinstalación, respaldos consistentes, programación y restauración guiada. |
| 13 | Manuales, contratos reales, XML de proyectos, decisiones, OpenAPI, trazabilidad y evidencia de esta versión. |

El repositorio inicial contenía únicamente el prompt. Ahora tiene ocho proyectos y ocho migraciones SQL. El motor central elegido es SQLite en disco local del servidor, protegido por el servicio; los clientes nunca abren una base compartida. Esta decisión se documenta en los ADR y no requiere PostgreSQL.

## Verificación de la entrega

| Comprobación | Resultado / evidencia |
| --- | --- |
| Restauración bloqueada y compilación Release | Ocho proyectos, cero errores y advertencias; `scripts/verify.ps1`. |
| Suite xUnit completa final | **196 aprobadas, cero fallidas u omitidas**; `artifacts/test-results/release-final.trx`, 3 min 49 s. Incluye la protección de originales concurrentes. |
| Recorrido WPF local | **46 comprobaciones**; `artifacts/ui-final/resultado-ui.json`: incluye compra parcial, lector Enter/Tab y cobro, venta mixta, devolución, apartado, exportaciones, cierre y restauración. |
| Configuración avanzada WPF | **25 comprobaciones**, 14 capturas y sin errores de binding; `artifacts/advanced-final-verify/resultado.json`. |
| Servicio HTTP real | **48 comprobaciones**; `artifacts/network-final/run-615219d1209745b48ce24fb4f980d278/resultado-red.json`: última unidad, respuesta perdida, sucursales, permisos, exportaciones y límite de acceso. |
| Transporte y diario remoto | **13 casos** incluidos en la suite completa; sin duplicar operaciones inciertas. |
| Ventana remota WPF | **5 comprobaciones**, tres capturas; `artifacts/remote-ui-evidence/a33b8f4768e1497fb54f64e5e1e66ec8/resultado-ui-red.json`. |
| Instalador real aislado | **16 comprobaciones**: instalación, actualización 0.3.0→0.3.1 de paquete, dos recorridos WPF de 46 controles y desinstalación; conserva SHA256 de datos y copias. `artifacts/install-test-65276b3b5a464bbe874d2ff5f765e273/installer-results.json`. |
| Rendimiento | 10.000 variantes; código mediana 96,67 ms / P95 140,91 ms; búsqueda mediana 139,90 ms / P95 154,20 ms. `artifacts/performance-final/rendimiento.json`. |
| Especificación HTTP | `docs/openapi.json`: 40 rutas, 86 esquemas y referencias comprobadas. |

Las comprobaciones incluyen cierre imprimible y sufijo del lector. El ensayo de instalador utiliza su propio AppId, directorio y registro; no modifica la instalación ni los datos normales del operador. La actualización de paquetes usa el mismo payload en dos versiones: la conservación de datos entre esquemas se comprueba por separado en la suite de migraciones.

Capturas seleccionadas: [inventario](evidencia/fase03-inventario.png), [venta](evidencia/fase04-venta.png), [cierre](evidencia/fase06-cierre-impreso.png), [integración simulada](evidencia/fase10-integracion-simulada.png) y [respaldos](evidencia/fase12-respaldos.png).

Resumen versionado: [evidencia de fases 03–13](evidencia/fase03-13-resumen.json).
Código publicado en el [repositorio privado](https://github.com/hdanqw1221-debug/pos-ropa), con rama main y workflow Windows para push/pull request.

Reproducción completa:

~~~powershell
powershell -NoProfile -File scripts/verify.ps1 -IncludeUi -IncludeNetwork -IncludePerformance
powershell -NoProfile -File scripts/build-installer.ps1 -PrepareToolsOnly
powershell -NoProfile -File scripts/build-installer.ps1
powershell -NoProfile -File scripts/test-installer.ps1
~~~

Para operar: ejecutar `Iniciar_POS.cmd`, o el instalador `artifacts/release/PosRopa-0.3.0-win-x64-Setup.exe`. La primera ejecución solicita crear el administrador; no hay contraseñas predeterminadas. Véanse [instalación](INSTALACION_Y_ACTUALIZACION.md), [manual](MANUAL_DE_USUARIO.md) y [validación](PRUEBAS_Y_VALIDACION.md).

## Decisiones y correcciones relevantes

La venta, el stock, los pagos, la caja, la auditoría y el resultado idempotente se confirman en una transacción. Impresión, cajón y terceros tienen intentos separados y estados persistentes. No se repite un cobro para resolver una impresión.

Se comprobaron y corrigieron la ocultación de costos, el acceso a resultados entre sucursales, el acceso de cajero a denominaciones y los reintentos de originales de impresión. Los cálculos conservan descuentos, impuestos y costo histórico; los informes de cantidades reconstruyen movimientos, mientras la valoración de inventario usa explícitamente el promedio actual.

## Validación pendiente en tienda

- Windows limpio en otra máquina; los ensayos de instalación se ejecutaron aislados en este Windows, con runtime incluido. Instalador sin firma de producción.
- Lector USB real, calibración 58/80 mm, caracteres y corte de la impresora, papel agotado y pulso de cajón. Los adaptadores simulados y generación digital pasaron.
- Teclado físico, Win+L, suspensión/reanudación, pantallas con otras escalas y varios monitores.
- Despliegue HTTPS y dos equipos físicos en LAN, certificado y recuperación operativa del servidor. HTTP y WPF remotos se ensayaron en loopback.
- Proveedor y país fiscal definitivos, credenciales sandbox, certificación bancaria/fiscal y reglas vigentes. El perfil actual es comercial de demostración.
- Disco físicamente lleno y cortes de energía reales. Se prueban fallos transaccionales, recuperación, errores de almacenamiento y respuestas perdidas, sin afirmar que equivalen a esas pruebas físicas.

No hay confirmaciones centrales desconectadas ni traslados entre sucursales; el traslado implementado es entre ubicaciones de una sucursal. Los servicios remotos y algunas funciones especializadas tienen una interfaz más reducida que el API común; los manuales indican su alcance.

## Historial conservado

La entrega 0.1.0 cubrió fases 00–01: 31 pruebas y 11 comprobaciones WPF. La 0.2.0 añadió catálogo/importación/etiquetas: 71 pruebas y 22 comprobaciones WPF. Sus resúmenes y capturas siguen en `docs/evidencia/fase01-resumen.json` y `fase02-resumen.json`; describen esos cortes históricos.

El prompt original no se modifica. SHA256: `1E2982BBDFA6D956AA6F9BBAF7A418D694875102AF81D6625745B44D87C79D7B`. El historial de cambios se encuentra en [CHANGELOG](../CHANGELOG.md).
