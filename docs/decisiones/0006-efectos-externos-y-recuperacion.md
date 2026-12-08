# ADR 0006 — Efectos externos y recuperación

Estado: implementado con simuladores y transportes declarados. Fecha: 2026-12-08.

Confirmar el negocio y entregar un efecto externo son estados distintos. La venta
no se revierte por fallo de impresora. Impresión, cajón, pago integrado y fiscalidad
persisten intención e intento antes de salir del proceso. Una respuesta perdida
mantiene conciliación y no permite repetir automáticamente cobro o pulso.

PrintTicket usa la instantánea y conserva copia, operador, hora y motivo. La copia
no cobra, no mueve stock ni abre cajón. El transporte acredita el nivel conocido:
simulación, cola Windows o envío TCP. Solo la comprobación física acredita papel
o apertura.

InitiateIntegratedSale persiste intención y clave antes de autorizar.
ReconcileIntegratedPayment consulta esa clave sin volver a autorizar.
ConfirmIntegratedSale aplica la aprobación en la transacción de venta. Un fallo
local conserva la aprobación para resolver o compensar. Fiscalidad conserva
despacho, corrección y respuesta sin atribuir validez fiscal supuesta al ticket.

El cliente HTTP conserva IDs y huellas en un diario durable sin contenido de
operación. Consulta una petición incierta y mantiene su ID. Después de reiniciar,
reconoce resultados confirmados y conserva desconocidos; no reconstruye otra venta.
La consulta se delimita por URI, usuario y terminal y no borra otros ámbitos.

Respaldo consistente, manifiesto y restauración en carpeta nueva permiten recuperar
datos. No prueban si un tercero autorizó o recibió un envío: esa conciliación usa
la referencia durable y el proveedor. Los proveedores reales, certificados de
despliegue y periféricos conservan sus requisitos de habilitación y prueba.
