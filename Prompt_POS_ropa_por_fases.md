# Prompt maestro para desarrollar un POS de escritorio para una tienda de ropa

## Instrucciones para el agente de desarrollo

Actúa como responsable de arquitectura, desarrollo, pruebas y documentación. Construye una aplicación POS de escritorio en español para una tienda de ropa. Trabaja dentro del repositorio y entrega código ejecutable, instalador, pruebas, base de datos con migraciones y documentación mantenida junto con el código. El recorrido principal es recibir mercancía, identificar una prenda por talla y color, venderla escaneando su código, cobrar, emitir el ticket, actualizar stock y cerrar el turno con arqueo.

Ejecuta las fases del 00 al 13 en orden. Si te indican una fase concreta, revisa primero las dependencias y continúa sobre lo ya implementado. En cada fase revisa el estado del repositorio, implementa, ejecuta las comprobaciones disponibles, corrige fallos, actualiza los documentos afectados y registra evidencia. Conserva cambios ajenos y reutiliza lo que ya funcione. Emplea datos ficticios para pruebas, demostraciones y ejemplos.

### Parámetros de partida

| Parámetro | Valor inicial o decisión configurable |
| --- | --- |
| Plataforma | Aplicación de escritorio para Windows |
| Tecnología | C#, WPF, .NET LTS y SQLite local para el modo de un equipo. Confirma versiones y compatibilidad con documentación oficial al fijar dependencias. |
| Idioma, moneda y fechas | Interfaz en español. País, moneda, unidades monetarias, formatos y zona horaria configurables. |
| Instalación inicial | Una tienda y una caja, con opción de crear más. Modo de red local con servicio central en la fase 11. |
| Hardware inicial | Escáner USB HID, impresora térmica compatible con ESC/POS de 58 o 80 mm y cajón conectado a la impresora cuando el equipo lo permita. |
| Cobro inicial | Efectivo, tarjeta registrada desde datáfono independiente, transferencia registrada, bonos y saldo a favor cuando estén habilitados. El cobro integrado depende del proveedor. |
| Fiscalidad | Ticket comercial en el modo inicial. Facturación electrónica y documentos fiscales mediante un perfil definido por país e integración verificada. |
| Existencias | Stock por variante y ubicación. Venta con stock disponible suficiente. Costo promedio ponderado móvil como valor inicial, con la política de contabilidad documentada. |

Si faltan marca de periféricos, país, proveedor, identidad comercial o datos definitivos, usa configuración editable y un perfil de demostración claramente identificado. Avanza con lo verificable. Solicita esos datos al configurar o certificar la integración que los requiera. Conserva un listado de funciones verificadas automáticamente, verificadas en Windows, verificadas con hardware real y pendientes de dependencias externas.

### Reglas que aplican a todas las fases

- Mantén las reglas de negocio en el dominio o en servicios de aplicación. La interfaz invoca casos de uso comunes y muestra errores específicos. Usa adaptadores para base de datos, escáner, impresión, cajón, pagos y facturación cuando corresponda.
- Representa el dinero con precisión decimal o en unidades menores enteras, con escala definida por moneda. Evita aritmética binaria de coma flotante para cálculos monetarios. Define el orden de descuentos e impuestos, el punto de redondeo y el reparto determinista del residuo. Usa cantidades enteras para prendas.
- Conserva SKU, descripción de variante, precios, descuentos, impuestos y costo histórico en el documento de venta con suficiente detalle para reconstruirlo. La información maestra puede cambiar después de emitirlo.
- Guarda identificadores estables, fecha y hora del evento, usuario, sucursal, caja y referencia de origen donde sean pertinentes. Usa un reloj común para registros, con presentación según la zona de la tienda. Define cómo se asigna el día comercial cuando un turno cruza medianoche.
- Ejecuta las escrituras relacionadas dentro de una transacción de base de datos. Haz idempotentes las operaciones de confirmación mediante un identificador persistente de operación y restricciones de unicidad. Usa movimientos compensatorios para devoluciones, anulaciones y correcciones autorizadas.
- Controla permisos en los casos de uso y en el servidor cuando exista. Registra actividades sensibles sin incluir contraseñas, tokens, datos completos de tarjeta ni información personal innecesaria.
- Separa las operaciones persistentes de los intentos de impresión y demás llamadas a equipos o terceros. Representa estados intermedios cuando el resultado de un efecto externo sea incierto. Reintenta de forma controlada y conserva trazabilidad.
- Al cerrar cada fase, actualiza `docs/ESTADO.md` con el alcance entregado, rutas relevantes, comandos ejecutados, resultados, incidencias y dependencias para comprobar lo que quede pendiente. Reproduce la evidencia en un entorno limpio cuando sea posible. Registra de manera explícita cualquier comprobación que el entorno no permita ejecutar.

## Fase 00 — Alcance y criterios de aceptación

**Objetivo.** Fijar los recorridos, las reglas de operación y el alcance comprobable antes de crear la estructura del programa.

**Implementa o entrega.**

- Inspecciona el repositorio y documenta qué componentes se reutilizan. Si está vacío, registra el esquema inicial de trabajo.
- Define los recorridos del cajero, supervisor, encargado de inventario y administrador. Incluye errores recuperables, permisos y estado final de cada operación.
- Mapea las pantallas de inicio de sesión, venta, caja, catálogo, compras, inventario, devoluciones, clientes, reportes y configuración. Identifica qué pantallas requieren teclado, escáner, búsqueda o una acción de supervisor.
- Define un catálogo de prueba de prendas con tallas, colores, códigos, precios y stock, dos cajeros y dos ubicaciones. Usa casos numéricos de la sección de aceptación final.
- Registra las decisiones sobre país, moneda, zona horaria, modelos de hardware, políticas de promociones y devoluciones, métodos de pago y operación de red. Usa valores iniciales configurables cuando falten datos.

**Aceptación.** Cada función pedida aparece en la matriz requisito, fase, prueba y documento asociado. Quedan definidos el recorrido básico de venta y las dependencias externas.

**Documenta.** Crea `docs/ALCANCE.md`, `docs/TRAZABILIDAD.md` y la primera entrada de `docs/ESTADO.md`.

## Fase 01 — Arquitectura, base de datos y acceso

**Objetivo.** Entregar una aplicación que arranque, autentique y persista datos, con una estructura extensible.

**Implementa.**

- Crea proyectos de escritorio, aplicación, dominio, infraestructura y pruebas con responsabilidades explícitas. Organiza por módulos cuando facilite localizar las operaciones.
- Implementa el asistente de primera ejecución con alta de administrador, tienda, sucursal, caja, moneda y zona horaria. Implementa inicio, bloqueo y cierre de sesión. Al bloquear Windows o vencer la inactividad, protege la sesión y conserva el estado comprometido del turno.
- Define permisos por acción para administrar catálogos, ver costos, vender, descontar, abrir el cajón, hacer devoluciones, ingresar o retirar efectivo, cerrar caja, ajustar inventario, respaldar y restaurar.
- Protege contraseñas con hash adecuado y sal individual. Almacena secretos de integración mediante mecanismos protegidos del sistema operativo. Usa datos ficticios en la configuración de ejemplo y guarda contraseñas iniciales fuera del código.
- Crea migraciones versionadas, claves primarias y foráneas, restricciones de unicidad e índices para SKU, código, fecha y documentos. Las migraciones deben preservar datos existentes y poder probarse desde una base nueva y desde la versión anterior.
- Modelo inicial ampliable por fases. Incluye comercio, sucursal, ubicación, terminal, caja, usuario, permiso, producto, variante, código de barras, documento, secuencia, auditoría y configuración. Agrega las entidades transaccionales en la fase que las use.
- Registra cambios sensibles con usuario, fecha, motivo y referencia. Cuando se requiera aprobación, identifica tanto a quien inicia como a quien autoriza. Guarda errores técnicos con identificador de operación y muestra mensajes recuperables en español.

**Aceptación.** Una base vacía permite configurar una tienda. El sistema abre de nuevo con los mismos datos. En la interfaz y al invocar el caso de uso, un cajero queda bloqueado al intentar una operación de administrador. La migración conserva una base de prueba de la versión anterior cuando la haya.

**Documenta.** Crea `README.md`, `docs/ARQUITECTURA.md`, `docs/MODELO_DATOS.md`, `docs/SEGURIDAD.md` y las primeras decisiones en `docs/decisiones/`.

## Fase 02 — Catálogo de ropa, importación y etiquetas

**Objetivo.** Administrar modelos y variantes escaneables sin ambigüedad.

**Implementa.**

- Gestiona productos, referencias, categorías, marcas, colecciones, temporadas, imágenes y estado activo o archivado. Administra tallas ordenadas, colores y variantes por matriz. Ejemplos de tallas válidas incluyen XS, M, 36, 40 y Única.
- Cada variante guarda SKU único, atributos, unidad, precio, costo inicial, perfil de impuesto y stock mínimo. Permite uno o varios códigos inequívocos por variante. Conserva los códigos como texto para preservar ceros iniciales, normaliza según su formato y valida la unicidad y el dígito verificador donde corresponda.
- Implementa la búsqueda por modelo, SKU, referencia, código, marca, talla y color. Muestra existencias por variante y sucursal cuando el módulo de inventario esté disponible. Permite archivar con conservación de referencias históricas.
- Importa y exporta catálogo desde CSV y Excel. Incluye plantillas con ejemplos, vista previa, errores por fila y columna, detección de duplicados y reglas explícitas para crear y actualizar. Usa SKU como clave para las actualizaciones autorizadas. Aplica el lote validado de forma transaccional y protege los códigos de barras como texto.
- Genera etiquetas para impresión individual y en lote con Code 128 para identificadores internos y EAN/UPC para códigos compatibles. Configura dimensiones, márgenes, densidad y campos que se mostrarán. Permite imprimir una etiqueta de prueba antes del lote.

**Aceptación.** Crear una matriz de dos tallas por dos colores produce cuatro variantes diferenciadas. Cada código resuelve una variante exacta y mantiene sus ceros iniciales. Un lote con errores no altera la base hasta ser corregido y confirmado. Una etiqueta generada se decodifica con una herramienta de prueba o con el escáner de mostrador cuando esté disponible.

**Documenta.** Actualiza el modelo de datos y crea `docs/CATALOGO_E_IMPORTACION.md` con formato de plantillas, reglas de actualización y calibración de etiquetas.

## Fase 03 — Inventario, compras y proveedores

**Objetivo.** Hacer que cualquier cambio de stock se pueda explicar y reconciliar por variante y ubicación.

**Implementa.**

- Mantén un historial de movimientos con tipo, cantidad, unidad, ubicación, referencia, fecha y autor. Registra saldos de apertura mediante movimientos identificables.
- Distingue existencias físicas vendibles, no vendibles, reservadas, disponibles y mercancía en tránsito. El disponible se calcula como vendible menos reservado. Presenta el tránsito por separado hasta la recepción.
- Gestiona proveedores, órdenes de compra, recepción completa o parcial, costos unitarios, descuentos de compra y devoluciones al proveedor. Registra entregas parciales acumuladas. Bloquea recepciones duplicadas y sobreentregas fuera de la política aprobada.
- Gestiona traslados con estados creado, despachado, recibido y cancelado cuando proceda. Al despachar, descuenta el origen y registra tránsito. Al recibir, incrementa el destino. Resuelve diferencias con movimientos auditados y según permisos.
- Permite conteos físicos, reconteos, ajustes con motivo, daños, pérdidas y cambios de estado de la prenda. Protege la operación frente a ventas o movimientos ocurridos durante el conteo mediante una versión de saldo o conciliación.
- Implementa alertas por mínimo y consultas de inventario por variante, sucursal, categoría, tallas y colores. Define valoración usando costo promedio ponderado móvil. Documenta la precisión, el tratamiento de devoluciones y el alcance del costo por ubicación o comercio.

**Aceptación.** Si una orden tiene diez prendas y se reciben seis, quedan seis disponibles y cuatro pendientes. Un traslado despachado aparece en tránsito y solo se hace vendible en el destino al recibirlo. La suma de movimientos reproduce el saldo. En el ejemplo de diez unidades a 20 y cinco a 32, el promedio ponderado queda en 24 antes de la venta.

**Documenta.** Crea `docs/INVENTARIO_Y_COMPRAS.md` con estados, fórmulas, ejemplos y consultas de conciliación.

## Fase 04 — Caja de venta y pagos registrados

**Objetivo.** Completar la primera venta de extremo a extremo con datos persistentes.

**Implementa.**

- Construye la pantalla de venta con búsqueda visible, carrito, cantidad, detalle de talla y color, precio, descuentos, impuestos, total y cambio. Incluye atajos, navegación con teclado, tamaños legibles y estados claros de carga y error.
- Permite seleccionar o escanear variantes, incrementar cantidades, quitar líneas, suspender y recuperar carritos. Los carritos suspendidos se vuelven a validar al recuperar o cobrar. Las reservas formales de stock se realizan en apartados.
- Implementa precios por variante y por vigencia, descuentos fijos o porcentuales por línea y por venta, y promociones por cantidad, categoría, fecha o combinación de productos. Define vigencia, prioridad, compatibilidad, límites y aprobación, e indica la promoción aplicada.
- Calcula impuestos parametrizados por producto, con soporte de precios con impuesto incluido o añadido según configuración. Distribuye descuentos de venta y residuos de redondeo entre líneas de forma consistente con el documento.
- Implementa cobro en efectivo, datáfono independiente y transferencia registrados, y pagos mixtos. Captura la referencia permitida y el importe aplicado. Distingue monto recibido, cambio y efectivo neto efectivamente aplicado. Valida que cada método cumpla sus reglas y que el total aplicado coincida con lo adeudado.
- Implementa una apertura básica con fondo inicial y exige una sesión de caja abierta para cobrar. La fase 06 amplía la gestión de turnos y arqueo. Confirma ventas, detalle, pagos, egresos de stock y movimientos financieros internos de forma atómica. Revalida stock dentro de la transacción y utiliza un identificador de operación para impedir ventas duplicadas.
- Genera la representación del ticket con secuencia única, comercio, caja, cajero, fecha, variante, precios, impuestos, descuentos, pagos, cambio y referencia escaneable para devoluciones.

**Aceptación.** Una venta confirmada aparece en el historial y persiste tras reiniciar. Un doble clic produce una venta y un solo descuento de stock. Un fallo antes de confirmar revierte todas las escrituras internas. Un descuento fuera del permiso requiere supervisor. Una venta de 100 pagada con 40 por tarjeta y con 80 entregados en efectivo registra 20 de cambio y 60 en caja.

**Documenta.** Crea `docs/REGLAS_DE_VENTA.md` con fórmulas, ejemplos, estados, límites transaccionales y relación entre venta, stock y caja.

## Fase 05 — Escáner, impresora y cajón físico

**Objetivo.** Operar el POS con los periféricos del mostrador y manejar fallos de forma recuperable.

**Implementa.**

- Integra el escáner USB HID como entrada de teclado con sufijo configurable, habitualmente Enter. Captura los escaneos en la pantalla de venta en un estado apropiado, protege los campos de importe y permite buscar artículos manualmente. Incluye ventanas de diagnóstico para ver el código recibido y probar su resolución.
- Configura impresoras térmicas compatibles mediante la cola de Windows para USB, o conexión TCP local cuando el modelo lo permita. Usa el perfil del equipo para ancho, caracteres en español, codificación, alimentación, corte y código de barras. Permite impresión de prueba en 58 y 80 mm.
- Configura el cajón mediante el comando o controlador admitido por la impresora compatible. Habilita la apertura automática según el tipo de movimiento de efectivo y la política de tienda. La apertura manual requiere permiso y auditoría. Separa la orden de apertura de los trabajos de reimpresión.
- Registra la emisión, el intento de impresión y su resultado conocido. Cuando la cola solo confirme la recepción del trabajo, muestra ese estado. Ante un fallo, conserva la venta confirmada, presenta opciones de reintento y evita una nueva cobranza o un segundo movimiento de stock.
- Imprime originales, copias marcadas, cierres y etiquetas. La reimpresión usa la representación histórica y registra autor, fecha y motivo cuando corresponda.
- Implementa adaptadores simulados para probar flujos sin hardware y adaptadores reales según los perfiles soportados. Documenta los modelos, interfaces, tamaños y funciones realmente verificados.

**Aceptación.** Escanear dos veces la misma etiqueta agrega dos prendas de la variante correcta. Un código desconocido ofrece una salida útil. Al desconectar la impresora después del cobro, la venta se conserva. Reimprimir no abre el cajón. El reporte diferencia pruebas del adaptador, pruebas en Windows y pruebas físicas.

**Documenta.** Crea `docs/PERIFERICOS.md` con conexión, configuración, capacidades, pasos de prueba, mensajes de fallo y recuperación.

## Fase 06 — Apertura, arqueo, cierre y conciliación de caja

**Objetivo.** Conciliar el dinero físico por caja, cajero y turno con trazabilidad.

**Implementa.**

- Abre un turno con cajero, terminal, hora y fondo inicial. Controla que solo exista una sesión vigente por caja según la política elegida. Permite retomar un turno abierto tras cerrar o reiniciar el programa.
- Registra movimientos de efectivo originados por ventas, reembolsos, abonos, retiros, gastos, ingresos y depósitos. Cada movimiento tiene signo, operador, motivo y referencia. El fondo inicial se registra como saldo de apertura para evitar contarlo dos veces.
- Implementa arqueo ciego y conteo por denominación. El formulario captura unidades de billetes y monedas, calcula el total contado y revela el efectivo esperado al confirmar el primer conteo. Si se permite reconteo, conserva las observaciones y la trazabilidad.
- Calcula efectivo esperado como fondo inicial más la suma de movimientos netos de efectivo del turno. Calcula diferencia como contado menos esperado. Presenta pagos electrónicos y otros medios en secciones independientes.
- Cuando una diferencia supera el umbral configurado, exige motivo y autorización. Genera comprobante y resumen de cierre. Cierra la sesión de forma coherente frente a ventas simultáneas y bloquea nuevas operaciones ligadas al turno cerrado.
- Mantén la evidencia de cierres. Corrige un error posterior mediante un ajuste o procedimiento autorizado que preserve el cierre previo. Registra las operaciones externas pendientes de conciliar en un flujo de seguimiento.

**Aceptación.** Con fondo de 50, cobros netos de 100, reembolso de 20 y retiro de 30, el esperado es 100. Un conteo de 98 registra un faltante de 2. Los pagos por tarjeta quedan fuera del cálculo del efectivo. Una venta y un cierre concurrentes producen un estado consistente y una única respuesta válida para cada operación.

**Documenta.** Crea `docs/CAJA_Y_ARQUEO.md` con las fórmulas, ejemplos, ciclo de sesión, aprobaciones y recuperación de turno.

## Fase 07 — Cambios, devoluciones y anulaciones

**Objetivo.** Resolver devoluciones de ropa sin perder el detalle financiero ni de inventario original.

**Implementa.**

- Busca tickets por código, número, fecha o cliente autorizado. Aplica ventanas y restricciones de devolución configurables y registra excepciones aprobadas.
- Controla el máximo retornable por línea como cantidad vendida menos devoluciones confirmadas. Calcula importes con precios y descuentos históricos. Distribuye impuestos y redondeos de modo que la suma de devoluciones parciales pueda igualar la parte original sin excederla.
- Admite devolución parcial o total mediante efectivo, reversión del pago original cuando proceda o saldo a favor. Aplica la política por medio de pago, conserva referencias y controla el importe ya reembolsado. Si hay respuesta incierta de un proveedor, usa conciliación antes de volver a emitir el reembolso.
- Permite cambiar talla, color o producto. Registra la prenda devuelta, la nueva entrega y el cobro o devolución de la diferencia. Valida existencias de la variante nueva y conserva los documentos enlazados.
- Distingue artículos aptos para venta, dañados o en revisión. Repón en el stock que corresponda. Registra condición y motivo.
- Permite cancelar un carrito previo al cobro. Para ventas confirmadas, genera documento de reversión con motivo, aprobación y referencias en caja e inventario.

**Aceptación.** Un cambio de talla repone solo la variante apta, descuenta la nueva y registra la diferencia. Una segunda devolución de una unidad ya retornada queda bloqueada, incluso cuando dos cajas intentan procesarla al mismo tiempo. Una devolución dañada no incrementa el stock vendible.

**Documenta.** Crea `docs/CAMBIOS_Y_DEVOLUCIONES.md` con fórmulas de prorrateo, política, estados y efectos por método de pago.

## Fase 08 — Clientes, apartados, bonos y fidelización

**Objetivo.** Registrar compromisos con clientes y administrar saldos sin duplicar ingresos o stock.

**Implementa.**

- Permite ventas de mostrador y clientes registrados. Para clientes, guarda los datos necesarios, historial sujeto a permisos, preferencias y datos de facturación cuando proceda. Controla quién ve, exporta o modifica la información.
- Implementa apartados con cliente, variantes, cantidades, fecha límite, política de precio, abonos, saldo pendiente y estado. Reserva unidades dentro de una transacción y libera las unidades en cancelación o vencimiento conforme a la política.
- Al finalizar el apartado, aplica los abonos a la venta y cobra únicamente el saldo. Consume la reserva y registra el egreso de inventario en una sola transacción, con el identificador persistente de la operación. El efectivo entra al registro del turno donde se recibió. Define devoluciones o saldos a favor para apartados cancelados y registra el movimiento correspondiente.
- Implementa emisión, recarga cuando el comercio la habilite, consumo parcial, reversión y consulta de bonos o tarjetas regalo. Usa un historial de saldo y bloquea el uso doble concurrente. Define las políticas de vencimiento configurables de acuerdo con la operación aprobada.
- Permite crédito de tienda originado en devoluciones con trazabilidad de emisión, uso y cancelación. Añade puntos de fidelidad configurables, con historial de ganancias, canjes y reversos asociados a la devolución.

**Aceptación.** Un apartado de 100 con abono de 20 registra 20 en caja al recibirlo y 80 al completarlo en efectivo. La venta queda por 100, la unidad sale una sola vez y el abono se aplica una sola vez. Dos intentos de consumir el mismo saldo quedan limitados por el saldo real.

**Documenta.** Crea `docs/CLIENTES_Y_SALDOS.md` con diferencias entre apartados, bonos, puntos, saldo a favor y cobros, sus estados y sus efectos en caja.

## Fase 09 — Reportes, exportación y control administrativo

**Objetivo.** Entregar cifras que se puedan conciliar con los documentos de origen.

**Implementa.**

- Reporta ventas brutas y netas, unidades, devoluciones, descuentos, impuestos, utilidad bruta, ventas por variante, forma de pago, sucursal, cajero y período.
- Reporta compras, existencias, movimientos, valoración, rotación y stock mínimo. Permite filtros por proveedor, producto, talla, color, ubicación y fecha.
- Reporta aperturas, arqueos, diferencias, efectivo y medios electrónicos por turno. Distingue fecha comercial, reembolsos y estados pendientes de conciliación.
- Define ventas netas sin impuesto para el cálculo de utilidad bruta. Calcula costo de lo vendido con el costo histórico en la línea de venta y usa la misma base al revertir esa línea mediante devolución.
- Permite abrir el detalle que explica un total según permisos. Exporta CSV o Excel para reportes de datos y PDF para resúmenes y arqueos. Muestra filtros, moneda y fecha en lo exportado. Procura que el resultado descargado reproduzca los totales de la pantalla.
- Protege las exportaciones y oculta costos y datos personales sin permiso. Conserva la auditoría de exportaciones sensibles.

**Aceptación.** Con la misma sucursal y período, el total de cada informe se reproduce mediante sus documentos de respaldo. Se verifica el tratamiento de ventas anuladas, devoluciones, cambio de día comercial y cobros en caja que corresponden a apartados o bonos.

**Documenta.** Crea `docs/REPORTES_Y_CONCILIACION.md` con definiciones, origen de cada métrica, filtros, fórmulas y ejemplos reproducibles.

## Fase 10 — Pagos integrados y facturación electrónica

**Objetivo.** Incorporar servicios externos mediante adaptadores compatibles con el flujo local.

**Implementa.**

- Una vez definido el proveedor de pagos, integra su API o SDK oficial. Verifica la documentación y usa credenciales de prueba. Conserva el registro manual de datáfono como opción independiente y con permisos adecuados.
- Modela los estados iniciada, pendiente, aprobada, rechazada, compensada y por conciliar según el proveedor. Usa claves de idempotencia cuando el proveedor las admita. Si se cae la conexión después de enviar una solicitud, consulta el estado antes de repetir. Si el cobro confirma y el POS se cierra antes de registrar la venta, recupera la operación desde el identificador persistido y presenta la ruta de cierre o compensación.
- Almacenamiento de pagos limitado a referencias permitidas, importes y estado. Deja el manejo de credenciales de tarjeta al datáfono o proveedor certificado.
- Cuando estén definidos país y proveedor fiscal, implementa reglas vigentes verificadas con documentación oficial, configuración de numeración y datos requeridos. Modela emisión, pendiente, rechazo, aceptación y documentos de corrección según el perfil aplicable.
- Implementa una cola persistente de envío para documentos que puedan quedar pendientes y un flujo de conciliación. El perfil fiscal determina cuándo puede completarse una venta si el servicio externo está caído. Mantén identificados los tickets comerciales y los documentos fiscales.
- Con proveedores aún sin definir, entrega interfaces, flujos de estado, adaptadores simulados y pruebas. Deja el conector físico o fiscal identificado con sus requisitos de habilitación y validación.

**Aceptación.** En simulación y en el entorno de pruebas disponible, una respuesta perdida después de autorizar no produce un segundo cobro. Un documento rechazado muestra el estado y el procedimiento de corrección. La aplicación conserva su modo local con las funciones que correspondan a la configuración fiscal elegida.

**Documenta.** Crea `docs/INTEGRACIONES.md` con estados, permisos, variables, privacidad, procedimientos de conciliación y evidencia por proveedor.

## Fase 11 — Varias cajas y sucursales

**Objetivo.** Permitir terminales concurrentes bajo una única fuente autorizada de datos.

**Implementa.**

- Mantén el modo de una caja con SQLite local. En modo de varias terminales, usa un servicio central, por ejemplo ASP.NET Core con PostgreSQL, accesible por una red configurada. El cliente invoca los mismos casos de uso y el servicio central controla permisos, stock y contabilidad operativa.
- Registra terminales por sucursal y caja. Asocia turnos, usuarios autorizados, stock y documentos. Usa secuencias y restricciones únicas adecuadas al alcance de cada documento.
- Haz transaccional la asignación de stock y la confirmación de ventas concurrentes. Protege también saldos, cambios, devoluciones, abonos y cierres frente a accesos simultáneos.
- Mantén la operación de red local cuando falte internet y el servidor siga accesible. Ante pérdida del servidor, muestra el estado y bloquea la confirmación de operaciones transaccionales del modo central. Al reconectar, consulta el resultado de operaciones inciertas antes de reintentar.
- Entrega un procedimiento de migración desde la base local hacia la instalación central. Incluye copia previa, ensayo, validación de cantidades y montos, preparación de terminales y recuperación documentada. Protege las comunicaciones y usa accesos con privilegios mínimos.

**Aceptación.** Dos cajas en red local trabajan con stock común. Ante dos intentos de vender la última unidad se confirma una sola venta. La pérdida de conexión durante una respuesta queda resuelta sin venta duplicada. Una migración de prueba preserva los recuentos y montos reconciliados.

**Documenta.** Crea `docs/MODO_RED.md`. Si se exponen endpoints, incluye la especificación OpenAPI correspondiente y ejemplos de autenticación, errores, estados e idempotencia.

## Fase 12 — Instalador, respaldos y pruebas de entrega

**Objetivo.** Generar una versión operable por personal de tienda y recuperable ante fallos.

**Implementa.**

- Produce un instalador de Windows con pasos reproducibles. Separa binarios, configuración, registros y datos. Documenta arquitectura y versiones de Windows probadas, dependencias, actualización, desinstalación, firma si está disponible y conservación de la base de datos.
- Implementa respaldos automáticos y manuales, con destino y retención configurables. Para SQLite utiliza un procedimiento que genere una copia consistente incluso con la base en uso. Para red, incluye respaldo del servidor acorde al motor elegido.
- Verifica la integridad de las copias y ofrece una restauración guiada y autorizada. Genera una copia del estado anterior a la restauración cuando sea posible. Prueba restaurar sobre una instalación limpia y valida productos, ventas, turnos, inventario y configuración.
- Ejecuta pruebas de instalación, actualización con datos existentes, desinstalación, operación sin internet, teclado y escáner, impresión, cajón, conteo, permisos, importación y reportes.
- Prueba caídas durante cobro, cierre inesperado del programa, impresora sin papel, pérdida de red, simultaneidad, almacenamiento lleno y recuperación desde copia. Comprueba que los mensajes describan cómo continuar y que los registros permitan localizar el incidente.
- Usa pruebas unitarias para cálculos y políticas. Usa pruebas de integración para migraciones, transacciones, concurrencia e idempotencia. Usa pruebas de recorrido para venta, devolución, apartado y arqueo. Registra parámetros de rendimiento con un catálogo de prueba representativo, equipo, corpus, tiempos medidos y pasos para repetir.

**Aceptación.** Un equipo Windows limpio instala y abre el programa siguiendo la guía. Una actualización preserva datos. La restauración reproduce las cifras y los documentos del escenario de control. La suite disponible deja resultados y la revisión física indica qué se probó en cada equipo.

**Documenta.** Crea `docs/INSTALACION_Y_ACTUALIZACION.md`, `docs/RESPALDO_Y_RECUPERACION.md` y `docs/PRUEBAS_Y_VALIDACION.md`. Actualiza el manual de periféricos con lo observado durante las pruebas.

## Fase 13 — Documentación del código y cierre de entrega

**Objetivo.** Entregar una versión que otro desarrollador pueda compilar, comprender, modificar y operar. Esta fase revisa documentación que se ha escrito desde la fase 00.

**Documentación dentro del código.**

- Usa nombres coherentes y comentarios en español o en el idioma ya establecido por el repositorio. Documenta con XML de C# los contratos públicos relevantes y las operaciones con efectos de stock, dinero o periféricos.
- Incluye `summary` para el propósito, `param` para parámetros con reglas, `returns` para estados o valores relevantes, `exception` cuando forma parte del contrato y `remarks` para invariantes, límites transaccionales, idempotencia o particularidades de un proveedor. Usa ejemplos en métodos cuyo uso lo justifique.
- Explica decisiones que no se deducen del código a simple vista. Casos prioritarios son redondeo y prorrateo, cálculo del efectivo, concurrencia de stock, reintentos de cobros, respuesta incierta y límites del comando de apertura del cajón.
- Genera el archivo de documentación XML en los proyectos cuyos contratos se documenten. Vincula el documento técnico con las rutas, clases y métodos reales. Revisa los ejemplos frente a la API actual cada vez que se cambien contratos.

**Archivos que debe incluir el repositorio.**

| Archivo | Contenido verificable |
| --- | --- |
| `README.md` | Qué hace el POS, requisitos, instalación para desarrollo, arranque, configuración, comandos de compilación y pruebas, guía rápida y enlaces a los manuales. |
| `docs/ARQUITECTURA.md` | Proyectos y dependencias reales, responsabilidades, adaptadores, diagramas breves de venta e integración, límites de transacción y flujos de error. |
| `docs/MODELO_DATOS.md` | Diagrama entidad-relación, significado de campos críticos, tipos, cardinalidades, claves, índices, restricciones, secuencias, historial y reglas de migración. |
| `docs/CONTRATOS_DE_CODIGO.md` | Mapa de los servicios o casos de uso implementados, ubicación, entradas, salidas, permisos, errores, efectos, idempotencia y prueba asociada. Usa los nombres reales de clases y métodos. |
| `docs/decisiones/` | Registros de decisiones técnicas con contexto, decisión, consecuencias y vínculo con el código. Incluye dinero, stock, caja, modo local, modo de red y efectos externos. |
| `docs/SEGURIDAD.md` | Roles y permisos, auditoría, datos sensibles, gestión de secretos y recuperación del acceso administrador. |
| `docs/CONFIGURACION.md` | Parámetros, ejemplos ficticios, valores iniciales, unidades, obligatoriedad y ubicación de cada ajuste. |
| `docs/MANUAL_DE_USUARIO.md` | Instrucciones para cajero, supervisor e inventario. Incluye venta, devolución, apartado, arqueo, impresión, errores frecuentes y recuperación. |
| `docs/INSTALACION_Y_ACTUALIZACION.md` | Compilación, publicación, instalador, configuración inicial, actualización y reversión de una instalación. |
| `docs/RESPALDO_Y_RECUPERACION.md` | Copia manual y programada, verificación, restauración y comprobaciones posteriores. |
| `docs/PRUEBAS_Y_VALIDACION.md` | Comandos, datos de prueba, entorno, resultados, evidencia de instalación y hardware, y limitaciones observadas. |
| `docs/TRAZABILIDAD.md` y `docs/ESTADO.md` | Matriz que vincula alcance, fase, implementación y prueba, y estado real de cada entrega. |
| Manuales de las fases 02 a 11 | Catálogo, compras, venta, periféricos, arqueo, devoluciones, clientes, reportes, integraciones y operación en red. |
| `CHANGELOG.md` | Versión entregada, funcionalidades, migraciones, cambios operativos e incidencias abiertas. |

Para cada contrato importante, documenta nombre y ubicación, propósito, precondiciones, parámetros y unidades, permiso requerido, resultado, efectos persistentes, errores recuperables, comportamiento ante reintentos, uso concurrente y prueba que demuestra la regla. Aplica esta ficha a confirmar venta, descontar stock, aplicar un abono, devolver una prenda, cerrar caja, abrir el cajón y conciliar pagos.

**Aceptación.** Otro desarrollador puede clonar, compilar y ejecutar las pruebas siguiendo el README. Puede localizar en el repositorio dónde se confirma una venta y rastrear desde ese método los movimientos de inventario y caja. Un operador puede preparar periféricos y completar un arqueo usando el manual. Verifica que comandos, rutas, nombres de clases y ejemplos coincidan con el código que se entrega.

## Guion transversal de aceptación final

Usa un conjunto de datos versionado y deja instrucciones para repetir estos casos.

| Caso | Acción | Resultado esperado |
| --- | --- | --- |
| V1 | Escanear dos veces una camiseta M negra y cobrar | Dos unidades en la línea y dos unidades menos de esa variante. |
| V2 | Confirmar venta de 100 con tarjeta de 40 y efectivo recibido de 80 | Cambio de 20, tarjeta de 40 y 60 de efectivo neto en el turno. |
| V3 | Simular doble clic y reinicio después de confirmar | Un ticket, un conjunto de pagos y un único egreso de stock. |
| V4 | Aplicar descuento global de 0,01 a tres líneas de igual base | El descuento se asigna de forma determinista y la suma de líneas coincide con el total. |
| C1 | Abrir con 50, registrar 100 en cobros netos, devolver 20, retirar 30 y contar 98 | Esperado de 100 y diferencia de −2. |
| C2 | Pulsar cierre mientras se intenta confirmar una venta en la misma caja | Venta incluida en el cierre o venta rechazada por turno cerrado, según el orden confirmado por la base. |
| I1 | Intentar vender la última prenda simultáneamente desde dos terminales | Solo una venta se confirma y el stock final es cero. |
| D1 | Devolver por partes un ticket con descuento e impuesto | Las cantidades e importes devueltos quedan limitados al original, con redondeo reconciliado. |
| A1 | Apartar por 100, recibir 20 de abono y completar con 80 | Stock comprometido y luego entregado una vez. Los turnos registran 20 y 80 en las fechas respectivas. |
| H1 | Interrumpir impresión después de confirmar y reimprimir | Se recupera el ticket sin nuevo cobro, egreso de stock ni apertura del cajón. |
| P1 | Perder la respuesta de una autorización externa y volver a consultar | La operación queda conciliada y solo hay un cobro aprobado. |
| R1 | Vender sin internet en modo local, respaldar y restaurar | Se recuperan ticket, stock, turno y arqueo con los importes originales. |

## Entrega final

Entrega el repositorio con código, migraciones y pruebas, el instalador generado cuando el entorno lo permita, los datos de demostración, la configuración de ejemplo, las plantillas de importación y toda la documentación. Indica cómo reproducir compilación, pruebas, instalación y respaldo. Adjunta un resumen por fase con la evidencia comprobada y los requisitos concretos pendientes de validación en tienda. Comienza por la fase 00 y avanza de forma autónoma con los parámetros disponibles.
