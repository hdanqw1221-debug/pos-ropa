# Herramientas avanzadas de operación

El control `AdvancedOperationsControl` ofrece formularios para configuración comercial, conteos, impresora, respaldos y conciliación. Las pestañas se muestran según los permisos del operador y cada acción vuelve a comprobarlos en el servicio.

## Política, impuestos y precios

En **Política e impuestos**, indicar plazo de devolución, descuento manual máximo y límite de diferencia de caja. Cada perfil de impuesto tiene nombre, porcentaje y tratamiento exento, incluido o añadido. El nombre debe coincidir con el perfil de las variantes. Los cambios no modifican los importes históricos de ventas ya confirmadas.

La opción que permite emisión fiscal pendiente conserva el ticket interno mientras se procesa la salida fiscal. Desactivarla bloquea nuevos cobros en esta entrega, porque no hay un proveedor certificado de emisión previa.

Las opciones de impresión y apertura automática se aplican después de confirmar la venta. El cajón solo se acciona cuando hay efectivo, con el perfil de esta terminal. Un resultado incierto exige revisión; reimprimir no repite el pulso.

En **Precios y promociones**, seleccionar un registro para editarlo o usar Nuevo para crear otro. Las fechas usan la zona horaria del comercio y la fecha final es exclusiva. Los períodos de una variante no pueden superponerse. Las promociones permiten categoría, cantidad mínima, porcentaje o importe fijo, prioridad, tope, aplicaciones máximas y acumulación compatible. El combo opcional se escribe con una línea `SKU=cantidad` por variante y exige al menos dos variantes. Desactivar una promoción conserva su registro.

## Conteos físicos y arqueo

En **Conteos físicos**, elegir ubicación, condición y variantes; iniciar el conteo y después introducir todas las cantidades observadas. Aplicarlo exige un motivo. Un movimiento posterior al inicio invalida esa instantánea y requiere un conteo nuevo. Dañado y revisión permanecen fuera de la disponibilidad para venta.

En **Arqueo por denominaciones**, introducir valor y número de billetes o monedas. Registrar el conteo revela esperado y diferencia. Registrar otro conserva el anterior, incluso si las cantidades coinciden. Para cerrar, seleccionar el turno y usar su último conteo; una diferencia que exceda la política exige autorización de supervisor en el servicio.

## Impresora y respaldo

En **Impresora**, elegir simulación, cola RAW Windows o TCP, ancho, codificación, tabla, avance y corte. Guardar e imprimir prueba produce un intento auditado, sin venta ni movimiento de inventario y sin pulso de cajón. La aceptación de una cola no confirma salida física. Véase `PERIFERICOS.md`.

En **Respaldos y recuperación**, configurar destino, intervalo en horas y retención. La programación opera mientras el programa está abierto; no instala una tarea de Windows. Crear copia ahora permite elegir un ZIP nuevo y exige validación completa antes de publicarlo.

Para restaurar, seleccionar un ZIP y una carpeta nueva o vacía. La herramienta valida el archivo, conserva una copia del estado actual en `safety-backups` y restaura hacia el nuevo destino. No cambia la carpeta activa ni sobrescribe archivos. Cerrar la aplicación antes de iniciar con los datos recuperados. El respaldo de un servidor central se realiza en el servidor, no copiando archivos desde un cliente remoto. Véase `RESPALDO_Y_RECUPERACION.md`.

## Pagos y salida fiscal

En **Pagos y emisión fiscal**, el formulario de autorización cobra una variante y cantidad mediante el proveedor integrado configurado. Los simuladores requieren instalación en modo demo. Después de autorizar, seleccionar el pago y consultar su estado; aplicar la venta únicamente cuando esté aprobado. Una respuesta incierta se consulta con la misma clave. El formulario conserva los identificadores y bloquea cambiar de variante mientras quede una intención sin resolver.

Si el pago se aprobó pero no puede aplicarse por existencias, resolver el stock y repetir aplicación o compensarlo con permiso de integraciones. No iniciar otro cobro para resolver una respuesta perdida. Preparar nueva operación permite repetir una compra equivalente después de cerrar la anterior.

La sección fiscal permite procesar o consultar la salida de un ticket, corregir datos de un rechazo y consultar el resultado. El botón de reintento solo procede tras confirmación autoritativa de que la clave no existe; conserva la clave del proveedor. Las respuestas del simulador carecen de validez bancaria y fiscal. Véase `INTEGRACIONES.md`.

## Cambios y saldos

En **Cambios y saldos**, seleccionar el ticket y la línea original, cantidad y condición recibida; después, variante, cantidad y ubicación del reemplazo. Consultar diferencia muestra el tramo histórico devuelto, precio actual del reemplazo, importe pendiente y crédito sobrante. Registrar el medio y efectivo recibido o comprobante de la diferencia, añadir motivo y confirmar el cambio completo. Una modificación de precios, devoluciones previas o existencias se vuelve a comprobar al confirmar; si falla, no se aplica ninguna parte del cambio.

El mismo panel consulta un código de regalo o crédito y permite cancelarlo con reembolso en efectivo, siempre que el caso de uso lo admita y la caja tenga fondos. Para apartados, puede elegirse cancelar con crédito o devolución en efectivo. Procesar vencidos libera las reservas y convierte anticipos en crédito de tienda, sin borrar el historial ni volver a reconocer una venta.

## Ensayo de formularios

```powershell
powershell -NoProfile -File scripts/verify-advanced-ui.ps1
```

El proyecto `tests/PosRopa.AdvancedUiSmoke` forma parte de la solución. Su ejecutable recibe carpeta de evidencia y raíz del repositorio. Usa datos aislados y proveedores simulados, escribe `resultado.json`, `bindings.log` y capturas PNG en `artifacts/advanced-final`; no abre una ventana visible ni inicia el arranque de producción.
