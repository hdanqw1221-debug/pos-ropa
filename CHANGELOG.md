# Historial

## 0.6.0 — 2026-12-09

- **Productos y stock**: alta de una prenda con código escaneado o generado y existencias iniciales en una sola transacción; referencia y SKU automáticos.
- Entrada de unidades por escáner, cantidad, costo y motivo; ubicación inicial alineada con el despacho de Ventas y protección por versión del saldo.
- Diario local con solicitud e ID persistentes para recuperar entradas inciertas sin duplicar existencias, incluso al reabrir el formulario.
- Preparación de lector **XPOS S37 USB HID**, Enter/Tab y prefijo; cola Windows para **T150 USB de 58 mm**, corte apagado, fuente normal y formato de etiqueta de papel térmico.
- Guía de operación y configuración USB, pruebas de atomicidad, permisos, reintentos y recorrido WPF. Pendiente comprobar los equipos físicos y su controlador.
- Las nuevas referencias del simulador separan los bloques del GUID con letras para evitar falsos números de tarjeta; se conserva la protección PAN y no se reescriben referencias históricas.

## 0.5.0 — 2026-12-09

Preparación para una caja local con efectivo y ticket comercial, sin datáfono.

- Ventana **Importar datos y respaldos** desde el menú y el primer inicio: vista previa de ZIP/SQLite compatibles, administrador de origen, copia previa y recuperación en una carpeta nueva.
- Ubicación de datos persistente entre accesos y actualizaciones; una ubicación ausente no se sustituye por una tienda vacía.
- **Preparar producción** crea respaldo verificado, activa el perfil comercial, programa copias y deshabilita tarjetas/cobro integrado para nuevas ventas; transferencia manual opcional.
- El cierre normal exige el último conteo y un corte financiero vigente, igual que la aprobación supervisada.
- Cobro incierto conserva la petición e identificador al volver al carrito; se bloquean cambios hasta resolverlo y no se cierra el diálogo durante el envío.
- Recuperación de borradores conserva descuentos por línea y ubicación; historial y caja protegen selección, sesión y reintentos.
- Corrección del control visual compartido que impedía abrir Cobro; prefijo HID verificable consumido por caracteres y reintento de impresión con solicitud original.
- Instalación y recuperación conservan usuarios, ventas, stock, saldos y claves de operación. No se modifican migraciones existentes.

Una actualización normal reutiliza la base existente sin importarla de nuevo.
Procedimiento en [Actualizar sin perder datos](docs/ACTUALIZAR_SIN_PERDER_DATOS.md).

## 0.4.0 — 2026-12-09

Auditoría funcional, separación operativa de POS/Cobro/Caja/Historial y finalización de las ventanas de operación.

- Rediseño de **Ventas (POS)** (`SalesPosControl`): barra superior limpia sin exposición de `Esperado`/`Diferencia`, insignia directa de estado del turno hacia Caja, ubicación de salida por terminal editable solo con permiso, cuadrícula visual de prendas con foto/placeholder, selector de talla y color, totales fijos e inmutabilidad ante `Enter` en campos numéricos (`Cobrar · F8` solo abre cobro).
- Diálogo dedicado de **Cobro** (`PaymentDialog`): métodos separados (Efectivo con billetes rápidos y cambio en vivo, Tarjeta manual, Transferencia, Pago mixto y Bono/Saldo), confirmación explícita con idempotencia y vista posventa con estado real de impresión, reintento y copias independientes.
- Módulo **Caja y arqueo** (`CashRegisterControl`) e **Historial de ventas y cambios** (`SalesHistoryControl`) integrados tanto en ventana local como en terminal central remota (`RemoteWindow`).
- Autorización de supervisor para descuentos por credenciales verificadas en memoria (`AuthorizeSupervisorDiscount`) sin persistir contraseñas, movimientos por turno (`GetShiftCashEntries`), ubicación de despacho por terminal y configuración HID completa (`Suffix`, `Prefix`, `DeviceName` y diagnóstico) trasladada a **Gestión operativa → Impresora y lector HID**.

- Compras de varias prendas, proveedores editables, recepciones parciales, devoluciones al proveedor, cancelaciones y traslados completos desde WPF local y central.
- Gestión de clientes, historial, abonos sin entrega automática, entrega explícita, regalos y fidelización configurable, con permisos y datos personales protegidos.
- Descuentos fijos o porcentuales por línea y globales, conservados al suspender/recuperar; referencia de reversión manual desde devoluciones.
- Reportes con filtros, siete agrupaciones, detalle de documentos y pagos, cierres y cinco hojas exportables; revalidación de permisos antes de exportar.
- Ventana de impresora y cajón por terminal, con perfiles, pruebas, originales/copias, comprobantes de cierre e historial de intentos; acceso HTTP a periféricos alojados en el servidor.
- Registro visual de cajas, terminales y usuarios autorizados, con identificador para conexión HTTPS.
- Aprobación de cierres por supervisor, con conteo original, revisión financiera y autorizador conservados; rechazo de bases SQLite ubicadas en recursos compartidos.
- Identidad comercial y cajero congelados en la venta; representación conservada para reimprimir y advertencia explícita en documentos legados.
- Identificadores exclusivos entre inventario, ventas y autorizaciones integradas; validación de entradas, permisos y estados obsoletos.
- Guardado de políticas generales que preserva fidelización, reversiones con puntos históricos y respaldos que verifican estructura, versión y checksums de migraciones.

Sin cambios en las ocho migraciones existentes. Evidencia y dependencias externas
en [la auditoría](docs/AUDITORIA.md) y [el estado de entrega](docs/ESTADO.md).

## 0.3.0 — 2026-12-08

Integración de fases 03–13 sobre las fases 00–02, conservando migraciones anteriores.

- Inventario por condición, reserva y tránsito; promedio ponderado con precisión adicional; compras parciales y conteos con versión.
- Venta transaccional con secuencias, históricos, impuestos, promociones por cantidad/categoría/combo y descuentos prorrateados.
- Pagos mixtos, turno, movimientos de caja, conteo ciego por denominaciones y cierre; fecha operativa conservada.
- Devoluciones parciales, cambios mediante crédito enlazado, clientes, apartados, regalos y puntos.
- Reportes de ventas/costos/caja, inventario/rotación y compras; CSV, Excel y PDF con origen y permisos.
- ESC/POS simulado, RAW Windows y TCP; trabajo durable, copias y apertura del cajón independientes.
- Puertos y simuladores persistentes de pagos/fiscal; respuesta perdida, consulta, compensación y outbox.
- Servidor central ASP.NET Core con SQLite local al servidor, cliente WPF por HTTPS, terminales asignadas y diario de incertidumbre.
- Respaldos consistentes con WAL, programación, retención, restauración nueva, instalador autocontenido y ensayo de actualización/desinstalación.
- Migraciones 004–008; documentos financieros inmutables y aislamiento de resultados por actor/sucursal.
- Manuales operativos y técnicos, XML de contratos, recorridos WPF/HTTP y corpus medido de rendimiento.
- Lector Enter/Tab persistente, comprobante histórico de cierre y originales protegidos frente a intentos simultáneos.
- Repositorio privado en GitHub, guía AGENTS.md y verificación automática Windows por push/pull request.

La evidencia definitiva se registra en docs/ESTADO.md. Hardware físico, certificado
de LAN y proveedores bancario/fiscal reales requieren validación de la instalación.

## 0.2.0 — 2026-12-07

Fase 02: catálogo de ropa, archivos y etiquetas.

- Modelos con categoría, marca, colección, temporada, imagen local y archivo sin borrar IDs.
- Matriz de tallas/colores, SKU único, orden, precios/costos exactos, mínimo e impuesto descriptivo.
- Códigos múltiples de texto; Code128, EAN13, EAN8 y UPC-A con validación; búsqueda y resolución exacta.
- Costos ocultos al cajero y permisos comprobados en todos los casos de uso.
- Importación CSV/XLSX con plantilla, vista previa, errores por fila/columna y confirmación atómica.
- Actualización por SKU explícita, rechazo de vistas obsoletas y resultado persistido para reintentos.
- Exportación de ambos estados activo/archivado; protección de identificadores de texto en Excel.
- Etiquetas PNG y cola de Windows, formato persistente, copias y lote; decodificación digital probada.
- Migración 003_Catalog, preservando datos y checksums anteriores; moneda/escala protegidas al existir catálogo.
- Verificación: 71 pruebas aprobadas, 22 comprobaciones WPF y compilación sin advertencias.

Pendiente: calibración física de etiquetas y fases 03–13. Aún no se guardan
existencias, compras, ventas ni turnos monetarios.

## 0.1.0 — 2026-12-07

Primera entrega de las fases 00 y 01.

- Alcance, 80 requisitos de fases 00–13, reglas transversales, 12 escenarios de
  aceptación y catálogo ficticio de variantes, cajeros y ubicaciones.
- Solución .NET por capas y aplicación WPF en español.
- Asistente transaccional con administrador sin contraseña predeterminada.
- Acceso, bloqueo manual/Windows/inactividad, salida y cambio de contraseña propia.
- Usuarios por rol, activación/desactivación con motivo y protección del último admin.
- Configuración editable, diagnóstico SQLite y auditoría por actor y operación.
- PBKDF2 con sal individual, bloqueo persistente tras cinco fallos y adaptador DPAPI.
- Migración 1: esquema maestro, acceso y auditoría. Migración 2: índices aditivos.
- 31 pruebas automáticas y ensayo WPF aislado con capturas.

Pendientes: catálogo operativo y fases 02–13, validación manual de eventos reales
de Windows, periféricos físicos, proveedores de pagos/fiscalidad, servidor de red,
instalador y restauración guiada. Los módulos comerciales no están implementados.
