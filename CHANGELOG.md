# Historial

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
