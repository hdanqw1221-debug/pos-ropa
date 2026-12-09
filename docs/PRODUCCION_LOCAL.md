# Preparar una caja local sin datáfono

Alcance acordado: un equipo Windows, ventas en efectivo y ticket comercial.
La transferencia manual puede habilitarse si el comercio la utiliza; no se inicia
un cobro bancario. Los regalos, créditos y anticipos ya emitidos conservan su
historial. Esta preparación no borra usuarios ni ventas.

## Preparación desde la aplicación

1. Configura los datos reales de tienda, sucursal, caja, moneda, escala y zona
   horaria. Comprueba el catálogo, precios, impuestos configurados e inventario.
   Los ejemplos de demostración no se convierten en existencias reales por activar
   el perfil. Si necesitas una tienda vacía, créala en una carpeta independiente.
2. Asigna la ubicación de despacho en Ventas y crea usuarios individuales.
   Comprueba sus permisos y conserva un segundo administrador autorizado.
3. Cierra los turnos y resuelve autorizaciones externas pendientes, si las hay.
4. Abre **Gestión operativa → Preparar producción** y comprueba la ruta de la base.
   Selecciona una carpeta de respaldos y confirma que revisaste los datos.
5. Pulsa **Respaldar y activar caja comercial sin datáfono**. La aplicación crea
   primero un ZIP verificado, desmarca la demostración, deshabilita tarjetas e
   integración bancaria para nuevos cobros y programa copias cada 24 horas con
   retención de 30 copias, mientras el POS esté abierto.
6. Abre Ventas de nuevo. La ventana de Cobro presenta los medios habilitados.
   Si la impresora sigue simulada, la activación deshabilita impresión y cajón
   automáticos; configura y prueba el equipo antes de habilitarlos.

La pantalla de preparación distingue integridad de base, modo, medios de pago,
plan de respaldo y estado de impresora. Un estado configurado no certifica salida
física ni validez fiscal. La carpeta de respaldo debe tener acceso y espacio;
conserva otra copia fuera del equipo y ensaya la recuperación.

## Recorrido antes del primer turno real

En una carpeta de ensayo, comprueba escaneo de talla/color, cobro en efectivo con
cambio, impresión o consulta del ticket, devolución, ingreso/retiro y cierre.
Prueba el teclado y el prefijo/sufijo del lector con el equipo real. Enter no
confirma el cobro; F8 abre el diálogo y exige **Confirmar cobro**.

El conteo distingue cero confirmado de pendiente. Un movimiento posterior al
conteo exige reconteo antes del cierre. Una diferencia elevada requiere la
aprobación de un supervisor, identificando a quien contó y a quien autorizó.
Si se pierde una respuesta, utiliza **Resolver operación pendiente** con la misma
solicitud. No vuelvas a cobrar con otra operación para resolver incertidumbre.

## Actualizaciones y recuperación

Instala las siguientes versiones manteniendo el usuario de Windows y la carpeta
de datos. No es necesario importar en cada actualización. La opción visible
**Importar datos y respaldos** está destinada a recuperar o trasladar una copia;
consulta [la guía de conservación de datos](ACTUALIZAR_SIN_PERDER_DATOS.md).

La impresión térmica, lectura y apertura física del cajón se verifican en tu
instalación. El documento es un ticket comercial; los conectores bancarios y
fiscales incluidos son simuladores y no se habilitan como proveedores reales.
