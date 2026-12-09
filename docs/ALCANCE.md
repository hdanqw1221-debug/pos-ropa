# Alcance y aceptación

## Punto de partida y entregas

El 2026-12-07 el directorio contenía exclusivamente el prompt maestro. Se conserva
sin cambios. La entrega 0.4.0 consolida y audita las fases 00–13 completas; el
estado de cada módulo, sus pruebas y las validaciones físicas pendientes están en
ESTADO.md, AUDITORIA.md y la matriz.

El producto objetivo es una aplicación Windows, C# y WPF sobre .NET 10 LTS con
SQLite local. La operación de varias cajas requiere el servicio central de fase 11;
no se abrirá un archivo SQLite compartido por red. No hay hardware ni proveedores
de cobro o facturación identificados.

## Perfil inicial editable

| Parámetro | Decisión inicial |
| --- | --- |
| Identidad | Tienda Demo; sucursal Principal; caja Caja 01; terminal Terminal 01 |
| País, moneda, escala | CO, COP, 2 decimales; solo demostración, editable en el asistente |
| Zona | America/Bogota; eventos UTC y presentación en la zona elegida |
| Ubicaciones | Mostrador vendible y Bodega; stock por variante y ubicación desde fase 03 |
| Fecha comercial | Fecha local de apertura del turno, aunque cierre después de medianoche |
| Dinero | Decimal en dominio; unidades menores enteras en documentos monetarios |
| Redondeo | AwayFromZero por moneda, residuo a mayor resto y desempate por orden estable |
| Descuentos | Línea primero, global después, impuesto al final; aprobación fuera del permiso |
| Promociones | No acumulables por defecto; vigencia, prioridad y combinación explícitas en fase 04 |
| Devoluciones | Propuesta demo: 30 días, ticket original, autorización y estado de la prenda |
| Pagos | Efectivo, tarjeta y transferencia registradas; sin integración bancaria inicial |
| Fiscalidad | Ticket comercial de demostración; no se afirma validez fiscal |
| Periféricos | HID con sufijo configurable; ESC/POS 58/80 mm por perfil, pendientes de modelo y prueba física |
| Acceso | Administrador elegido por el operador, sin contraseña predeterminada; bloqueo 5 minutos |
| Integraciones | País fiscal, proveedor, contratos, credenciales de prueba y hardware pendientes |

Los valores no sustituyen una definición del comercio. No se incorporan datos
personales reales, credenciales, marcas de hardware supuestas ni reglas fiscales
sin evidencia. El asistente permite elegir país, moneda, escala, zona e identidad.

## Roles y recorridos

| Actor | Recorrido y permisos | Error recuperable y resultado final |
| --- | --- | --- |
| Cajero | Iniciar sesión; abrir turno, escanear/buscar, cobrar, recuperar ticket y contar caja en sus fases | Código desconocido conserva carrito; stock insuficiente impide cobro; error de impresión conserva venta; termina con ticket y saldo conciliables |
| Supervisor | Autorizar descuentos/excepciones, devoluciones, retiros, ajustes y cierre | Credencial inválida o permiso insuficiente no modifica datos; autorización registra solicitante y aprobador |
| Inventario | Catálogo, recepción, traslados, conteos y ajustes por motivo | Duplicado/sobreentrega o saldo modificado exige corregir o recontar; termina con movimientos conciliables |
| Administrador | Primera configuración, usuarios, configuración, permisos y diagnóstico; respaldos en fase 12 | Validación conserva formulario; duplicado no crea usuario; no se puede desactivar al último administrador |

En fase 01 todos pueden cambiar su propia contraseña y bloquear/cerrar su sesión.
Solo administración gestiona cuentas, configuración y consulta auditoría. El
cajero no puede invocar estos casos de uso directamente. Supervisor e inventario
reciben permisos comerciales para sus fases, sin convertirlos en administradores.

Recorrido básico objetivo: recibir mercancía → elegir variante por talla/color →
abrir caja → escanear → validar stock/precio → cobrar → confirmar venta, stock y
caja atómicamente → emitir ticket → intentar impresión → arqueo y cierre.
Los efectos físicos ocurren después de la confirmación y conservan su propio estado.

## Mapa de pantallas

| Pantalla | Entrada principal | Control adicional | Fase |
| --- | --- | --- | --- |
| Configuración inicial | Teclado; identidad, moneda, zona y administrador | Solo base sin configurar; transacción única | 01 |
| Acceso y bloqueo | Teclado, Enter, contraseña enmascarada | Cinco fallos bloquean 15 minutos; Windows/inactividad bloquean sesión | 01 |
| Inicio | Teclado y navegación lateral | Resumen real de configuración, alcance y accesos | 01 |
| Usuarios | Teclado y listado | Administración; contraseña elegida, último administrador protegido | 01 |
| Configuración y auditoría | Teclado, filtros de consulta | Administración; acciones auditadas | 01 |
| Venta | Escáner, búsqueda, teclado, carrito, cobro | Turno abierto, stock, permiso y aprobación de descuentos | 04 |
| Caja | Teclado, denominaciones y motivo | Cajero autorizado; supervisor para diferencias | 04/06 |
| Catálogo | Búsqueda/matriz/CSV/Excel/etiquetas | Administración de catálogo; costos por permiso | 02 |
| Compras e inventario | Búsqueda, escáner, recepción y conteo | Inventario; ajuste con motivo y versión de saldo | 03 |
| Devoluciones | Escáner de ticket y selección de línea | Supervisor, cantidad retornable e importe histórico | 07 |
| Clientes y apartados | Búsqueda y teclado | Acceso a datos personales y saldos controlado | 08 |
| Reportes | Filtros y búsqueda de documentos | Costos/exportaciones por permiso | 09 |
| Periféricos, integraciones y red | Diagnóstico y configuración | Administración y evidencia externa | 05/10/11 |
| Respaldo y restauración | Asistente y selección de destino | Administración, integridad y copia previa | 12 |

## Datos de aceptación

`samples/catalogo-demo.csv` define seis variantes con códigos internos Code128
de texto (no se presentan como EAN). Camiseta M/L × Negro/Blanco produce cuatro
variantes. Los códigos comienzan con cero. Mostrador y Bodega tienen saldos
independientes. Los precios bajos expresan unidades de los escenarios, no precios
de mercado. El catálogo tiene plantilla CSV/XLSX y se importa sin cantidades;
las existencias se registran mediante movimientos de apertura o recepciones.

Se definen `cajero.ana` y `cajero.luis`, nombres ficticios Ana Demo y Luis Demo,
rol Cajero, a crear desde Usuarios con contraseñas elegidas por el operador. No se
guardan sus contraseñas en el repositorio. Administrador y supervisor son cuentas
separadas para ejercer permisos comerciales sensibles.

V1: dos camisetas de 50 suman 100. V2: tarjeta 40 + efectivo recibido 80 produce
cambio 20 y efectivo neto 60. V4 usa tres líneas iguales y descuento 0,01.
C1: 50 + 100 − 20 − 30 = esperado 100; contado 98 da diferencia −2.
Compras: 10 × 20 + 5 × 32 = 360 / 15 = costo 24. A1: 20 + 80 = venta 100.
I1 usa una única unidad de pantalón disponible. D1 requiere una venta con impuesto
y descuento y devoluciones parciales reconciliadas; no se asume tasa fiscal real.

## Cierre verificable

Cada viñeta del prompt tiene identificador en `TRAZABILIDAD.md`, fase, prueba y
documento destino. `ESTADO.md` diferencia pruebas automáticas, Windows, hardware y
dependencias externas. La base se valida con reapertura, permisos, hash, bloqueo,
concurrencia y migraciones. Los escenarios comerciales V1–R1 tienen pruebas
automáticas enlazadas en la matriz; la validación de hardware real sigue pendiente.
