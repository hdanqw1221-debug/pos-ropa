# Prompt para rediseñar Ventas, Cobro y Caja en POS Ropa

## Encargo

Trabaja directamente sobre el repositorio existente de **POS Ropa** y usa la captura adjunta como referencia del estado actual. Implementa una mejora funcional y visual del módulo **Ventas (POS)**, del flujo de **Cobro** y del módulo **Caja y arqueo**. Entrega código integrado, pruebas, capturas de las pantallas implementadas y documentación actualizada. Ejecuta las fases en orden y continúa hasta completar las que permita el entorno.

En la captura, Ventas presenta dos filas de pestañas con funciones de otras áreas, un formulario técnico de lector y variante, y una franja con datos del arqueo. El escaneo ocupa espacio, mientras el carrito y el botón de cobro quedan fuera del área visible. Usa estas observaciones para orientar el trabajo. Trata la diferencia de caja que aparece en la captura como un dato a investigar en el código y la base de prueba. La imagen por sí sola no permite determinar su origen.

## Fase 0 — Revisar la aplicación y sus datos

1. Identifica la vista que abre el menú Ventas, la vista de Caja, los componentes que controlan el escáner, los atajos y los servicios que confirman ventas, guardan pagos, descuentan stock e intentan imprimir. Localiza el cálculo del efectivo esperado y de la diferencia. Registra rutas y nombres reales.
2. Registra el flujo actual y toma capturas con datos ficticios. Reproduce el caso de un turno abierto sin conteo confirmado. Verifica si la diferencia visible viene de un valor inicial, del último arqueo, de una consulta que mezcla turnos, de una conversión monetaria o de un error de presentación. Corrige la causa que puedas reproducir.
3. Reutiliza la arquitectura, el tema, la base de datos, la autenticación, los permisos, los servicios y periféricos existentes. Si el proyecto implementa WPF y MVVM, usa sus vistas, recursos, enlaces y comandos con ese patrón. Conserva las rutas de entrada y el historial de datos. Crea migraciones versionadas para los cambios de estructura que hagan falta.
4. Distribuye las funciones entre tres recorridos. **Ventas** prepara el carrito. **Cobro** aplica los pagos y confirma la venta. **Caja y arqueo** administra el turno y el efectivo. Vincula las tres pantallas a los mismos casos de uso y registros.
5. Revisa los atajos existentes antes de cambiar su comportamiento. La captura muestra **F2** para el lector, **F5** para actualizar y **F8** para cobrar. Conserva esas teclas si el repositorio coincide. Deja **F8** disponible para abrir Cobro desde Ventas. La confirmación final exige una acción explícita en el panel de pago. Documenta la asignación efectiva.

**Cierre de fase.** Identifica el punto único de confirmación de venta, las tablas o registros que alimentan el arqueo y el origen de los datos que se muestran al abrir Ventas. Deja una prueba del problema de caja cuando pueda reproducirse.

## Fase 1 — Rediseñar la pantalla de Ventas (POS)

### Distribución de la pantalla

Usa una estructura de escritorio con menú lateral existente, zona de búsqueda y catálogo al centro y carrito fijo a la derecha. El encabezado y los controles principales quedan en el primer espacio visible. Usa el color de acento actual del sistema, buen contraste, superficies claras para datos y una jerarquía donde **Total** y **Cobrar** se reconozcan de un vistazo.

| Zona | Contenido y comportamiento |
| --- | --- |
| Menú lateral | Resalta Ventas y da acceso directo a Caja, Catálogo, Cambios, Clientes, Reportes y Configuración según los permisos existentes. Retira de la vista de venta las dos filas de pestañas generales. Usa las rutas del menú o accesos contextuales para las otras áreas. |
| Barra superior | «Nueva venta», sucursal, caja o terminal, operador y estado «Turno abierto», «Caja cerrada» o «Arqueo en curso». El acceso al turno lleva a Caja. Muestra la ubicación de despacho asignada a esa terminal y permite cambiarla solo con permiso y validación. Si falta una asignación válida, pide seleccionarla antes de cobrar. |
| Buscador principal | Campo destacado para escanear o buscar por SKU, referencia, nombre, talla o color. Coloca el atajo F2 junto al campo. Muestra el artículo encontrado o «Código desconocido» con acción de búsqueda manual. |
| Catálogo | Presenta resultados en cuadrícula compacta o lista según el tamaño de ventana. Cada resultado identifica prenda, precio y disponibilidad. Si el modelo tiene varias variantes, al elegirlo abre un selector compacto de talla y color con stock por combinación. Usa fotos del catálogo cuando existan y deja un marcador discreto en los demás casos. |
| Carrito | Panel persistente con cliente, prendas añadidas, talla, color, SKU cuando sea útil, cantidades editables, precio unitario, descuento aplicado e importe de línea. Incluye botones +, − y quitar línea, con etiquetas accesibles. |
| Resumen fijo del carrito | Cantidad de prendas, subtotal, descuentos, impuestos según el perfil existente y total. Presenta «Descuento», «Suspender venta» y un botón principal «Cobrar · F8». Las listas pueden desplazarse dentro de su panel. El total y el botón de cobro quedan fijos. |
| Estado inferior | Mensajes breves de resultado y modos como «Demo» o «Modo local» cuando correspondan. El estado de hardware refleja una conexión o prueba verificable. Si el lector HID aparece como teclado genérico y su conexión no se puede comprobar, usa «Lector configurado» o muestra el último escaneo reconocido. |

- Prueba la ventana maximizada en **1366 × 768** y **1920 × 1080** al 100 %. Verifica una ventana de **1280 × 720** y escalado de Windows al 125 %. En espacios ajustados, compacta el menú y el catálogo. Mantén visible el resumen y disponible el cobro sin desplazamiento de toda la vista. Dentro de la ventana, usa densidad suficiente para ver varias líneas sin sacrificar legibilidad.
- Quita de la vista principal los párrafos de instrucciones, el refresco como botón dominante y la selección manual permanente de variante y cantidad. Presenta ayuda breve cuando el usuario la necesite. Mueve sufijo, dispositivo y pruebas del lector a Configuración > Periféricos, conservando los valores ya guardados.
- En el estado vacío indica «Escanea o busca una prenda» y deshabilita el cobro. Si la caja está cerrada o el turno se está arqueando, muestra la causa y la acción que permiten los permisos. Al terminar con éxito, muestra el número de ticket y deja listo el siguiente escaneo.
- Formatea los importes según la moneda, cultura y precisión ya configuradas. Para una pantalla de ejemplo en Colombia, un importe entero se puede ver como **$ 199.700**. Conserva la precisión almacenada y muestra decimales cuando la configuración o el valor los requiera. Retira del encabezado de Ventas «Esperado» y «Diferencia» y preséntalos en el flujo correspondiente de Caja.

### Operación del carrito

- El escaneo de un código inequívoco añade **una unidad de la variante exacta**. Repetirlo aumenta la cantidad de esa línea con las reglas de precio y stock del sistema. Conserva ceros iniciales. La búsqueda por nombre o referencia presenta coincidencias y deja elegir talla y color explícitamente. La selección manual utiliza el mismo caso de uso del escáner.
- Con el lector en modo teclado HID, habilita una zona o contexto de captura claro. El lector puede enviar Enter o un sufijo configurado. Evita que los caracteres o el sufijo modifiquen cantidades, importes o referencias, o activen «Confirmar cobro». Si el dispositivo comparte el flujo de entradas del teclado y no puede identificarse con fiabilidad, usa foco explícito para escanear o un prefijo configurado que se pueda verificar. Para un lector HID indistinguible del teclado, valida el prefijo u otro mecanismo soportado antes de ofrecer protección automática de importes. Haz que Enter por sí solo no confirme el pago. El flujo normal debe permitir escribir importes sin desmarcar una casilla en cada venta.
- Muestra stock vendible en la ubicación activa y avisa al superar lo disponible. Valida valores > 0 y bloquea egresos por encima del stock permitido. Si cambia el stock, el precio o la vigencia de la promoción mientras se cobra, conserva el carrito e indica qué debe revisar el operador antes de confirmar.
- Permite descuentos por línea y por venta con la política existente. Muestra su importe y solicita autorización de supervisor si supera el límite configurado. Guarda quién solicita, quién aprueba y el motivo. El servicio vuelve a validar descuentos y permisos al confirmar.
- Permite cliente de mostrador o cliente registrado. Suspender conserva el borrador con operador, fecha, ubicación y contenido. Recuperar muestra una lista con búsqueda, hora e importe y revalida disponibilidad y precios. Los carritos suspendidos siguen la política existente de existencias. Una reserva formal conserva su vínculo a Apartados.
- Vaciar o cancelar un carrito con artículos requiere confirmación. Cancelar un borrador no genera pagos, salida de inventario ni movimiento de efectivo. Si se abandona una vista con una venta en edición, el operador puede volver al carrito o suspenderlo sin perderlo de forma silenciosa.

**Cierre de fase.** Graba o captura una venta con teclado desde el escaneo hasta abrir Cobro. Verifica que el carrito y el total se vean desde el inicio y que las listas extensas no oculten las acciones principales.

## Fase 2 — Construir el flujo de Cobro

Abre un panel lateral amplio o un diálogo de pago desde «Cobrar · F8». Debe conservar visible la referencia al carrito y el total. Prevé estos estados.

| Paso | Contenido y reglas |
| --- | --- |
| Seleccionar medio | Botones «Efectivo», «Tarjeta», «Transferencia» y «Pago mixto». Presenta «Bono» o «Saldo a favor» cuando estén habilitados y vinculados al servicio real. |
| Efectivo | Campo «Recibido», importe aplicado, cambio y saldo pendiente. Permite «Importe exacto» y sugerencias de denominación cuando sean útiles. El efectivo recibido menos el cambio es el ingreso neto de caja correspondiente a la venta. |
| Tarjeta o transferencia | Importe y referencia o constancia según la política. Distingue registrar un pago hecho en un equipo externo de iniciar un cobro integrado. Reutiliza estados y conciliación del proveedor existente cuando aplique. |
| Mixto | Permite añadir y quitar asignaciones, mostrar por medio lo recibido o aplicado y mantener visible lo pendiente. El cambio solo sale del efectivo. Rechaza importes inválidos y controla que lo aplicado totalice lo adeudado. |
| Confirmación | Muestra «Confirmar cobro», habilitado cuando los medios registrados cubren el total, el turno está vigente y no hay operaciones externas inciertas que impidan confirmar. Volver a la venta conserva el carrito. Si existe un cargo externo iniciado, aplica el procedimiento de consulta o conciliación antes de descartarlo. |
| Resultado | Muestra número de ticket, total, medios, cambio y estado de impresión. Usa el formato de ticket existente con los datos históricos de la venta, incluida la variante de cada prenda. Ofrece «Nueva venta» y «Reimprimir» cuando proceda. Si el ticket se envió a la cola y se desconoce el resultado físico, muestra «Enviado a impresora». |

- Usa un identificador persistente para que pulsaciones repetidas, reintentos o respuestas tardías no dupliquen operaciones. Al confirmar, persiste venta, líneas, impuestos, descuentos, pagos y movimientos internos relacionados en una transacción apropiada. Registra precio, talla, color, impuestos y descuentos históricos. Ante un fallo previo a la confirmación, conserva el borrador y devuelve un mensaje accionable.
- Verifica existencias, turno, ubicación y permisos al escribir. Si el turno se cerró al mismo tiempo, la venta debe quedar incluida en el cierre si se confirmó primero, o detenerse con el mensaje de turno cerrado. Si dos cajas intentan vender la última unidad, una sola logra confirmarla.
- Si existe integración real con tarjeta, maneja pendientes, rechazos y resultados desconocidos con el identificador del proveedor. Consulta el estado antes de repetir un cobro. Si el pago se aprobó y el registro local falló, ofrece recuperación o conciliación con la operación original.
- Envía impresión y apertura del cajón después de confirmar la venta. El cajón abre según la política de efectivo y el perfil de equipos. Una venta íntegramente electrónica no debe activar la apertura automática. Una reimpresión no dispara el cajón. Registra errores de periféricos con acciones independientes de reintento. Cuando el resultado de una apertura sea incierto, muestra el estado y deja la acción manual a un operador autorizado.

**Cierre de fase.** Una venta de **$ 100.000** con tarjeta de **$ 40.000** y efectivo recibido de **$ 80.000** deja **$ 20.000** de cambio, **$ 60.000** de efectivo neto y **$ 40.000** de tarjeta. El servicio registra una sola venta y una sola afectación de inventario.

## Fase 3 — Hacer de Caja un módulo de turnos y arqueo

Crea una vista propia accesible desde el menú lateral y desde el estado de la caja en Ventas. Usa un encabezado de turno, acciones de operación, listado de movimientos, acceso al arqueo e historial. El cajero consulta su turno con los permisos vigentes. Los filtros de otras cajas, cajeros o cierres se muestran según el rol.

| Vista o acción | Requisitos |
| --- | --- |
| Apertura | Identifica sucursal, caja, terminal y operador. Captura fondo inicial y hora. Permite cero si la política lo admite. Una caja tiene como máximo el número de turnos abiertos permitido por sus reglas. Si el programa se reinicia, recupera el turno válido y su fondo. |
| Turno actual | Muestra inicio, operador, caja y acciones «Registrar ingreso», «Registrar retiro», «Iniciar arqueo» y accesos permitidos. Presenta los totales de medios electrónicos separados del efectivo. Aplica las restricciones de visibilidad del arqueo ciego. |
| Ingresos y retiros | Captura importe, motivo y referencia. Presenta una confirmación antes de aplicar. Un retiro, gasto o depósito disminuye el efectivo físico de esa caja según el tipo de movimiento. Identifica al operador y al supervisor si hubo autorización. |
| Movimientos | Tabla con hora, tipo, referencia, medio, importe con signo, operador y estado. Enlaza el documento de origen y filtra por turno. Incluye ventas en efectivo, devoluciones pagadas en efectivo, abonos, ingresos, retiros y compensaciones según los tipos existentes. |
| Conteo por denominación | Permite capturar unidades de billetes y monedas de la configuración del comercio, con cantidad por denominación y total contado. Distingue un conteo confirmado de cero de la ausencia de conteo. |
| Revisión y cierre | En arqueo ciego, el cajero ve lo esperado y la diferencia después de confirmar el conteo según la política. Muestra esperado, contado, diferencia, motivo, estado de aprobación y cierre. Mantén el total de tarjeta y transferencia fuera del efectivo contado. |
| Historial y correcciones | Filtra cierres por caja, fecha y operador, abre el detalle e imprime el comprobante. Conserva el cierre original y registra ajustes o compensaciones posteriores con motivo, autorización, referencia y auditoría. |

### Reglas de conciliación

- **Efectivo esperado** = fondo inicial + suma de movimientos confirmados de efectivo del turno con su signo. Si el fondo ya existe como movimiento de apertura, normaliza la consulta para contarlo una vez. Si el modelo guarda pagos y movimientos de caja derivados de esos pagos, el informe toma la fuente contable definida y cuenta cada efecto una vez.
- **Diferencia** = efectivo contado confirmado − efectivo esperado para el corte del arqueo. El valor negativo es faltante y el positivo es sobrante. Antes de confirmar el conteo, muestra «Pendiente de conteo» en Caja y representa el importe como ausente. Elimina cualquier valor que provenga de un arqueo anterior o de otra terminal.
- Filtra por identificador de turno, sucursal y caja según el modelo. Define el corte por turno y preserva la fecha comercial existente en turnos que crucen medianoche. Una devolución hecha en otro turno afecta el efectivo del turno donde se pagó, con referencia al ticket original.
- Define un corte coherente al iniciar el cierre. Si se bloquean nuevas operaciones durante el arqueo, muestra ese estado en Ventas. Si el sistema admite conteo preliminar con operaciones abiertas, revalida el corte y exige actualizar el conteo cuando cambien los movimientos. Usa permisos y transacciones para impedir el cierre inconsistente.
- Si hay diferencias, pide motivo según la política y autorización cuando supere el umbral configurado. Conserva reconteos, identidad y confirmación del operador, aprobación y comprobante final. Un fallo al imprimir un cierre permite reimprimir el comprobante del cierre ya confirmado.
- La apertura manual del cajón se acciona desde Caja o desde el acceso autorizado. Requiere permiso, motivo y auditoría. El pulso del cajón por sí solo no genera un movimiento de dinero.

**Cierre de fase.** Fondo de **$ 50.000**, cobros netos de **$ 100.000**, reembolso efectivo de **$ 20.000** y retiro de **$ 30.000** producen **$ 100.000** de esperado. Un conteo de **$ 98.000** produce **−$ 2.000**, identificado como faltante. Una venta por tarjeta en ese turno no cambia ese resultado.

## Fase 4 — Historial de ventas, cambios y situaciones de mostrador

- Añade un acceso a ventas recientes y a búsqueda por número de ticket, código, fecha y caja. En el detalle muestra prendas, descuentos, medios, ticket y vínculos a reimpresiones y devoluciones. Conserva controles de acceso a clientes y costos.
- Desde el ticket, permite iniciar devolución o cambio usando el servicio existente. Indica cantidad vendida y retornable. Recalcula reembolso con precios, impuestos y descuentos históricos y controla acumulados. Una prenda apta repone la variante correcta. Una dañada se registra según el estado de inventario correspondiente.
- En un cambio por talla o color, muestra la prenda que sale y la que ingresa, su disponibilidad, la diferencia y el medio de cobro o devolución. Persiste documentos y movimientos vinculados. Si un reembolso es electrónico y queda incierto, resuélvelo en conciliación.
- La cancelación de un borrador y la reversión de una venta confirmada tienen flujos propios. La segunda requiere permisos, razón, referencia y movimientos compensatorios. Mantén localizables los comprobantes históricos.
- Si existe una opción que todavía carece de lógica o integración, ocúltala o muéstrala deshabilitada con el estado real. Durante el trabajo implementa los recorridos del alcance y registra cualquier dependencia de hardware, credenciales o datos que impida verificarlos.

**Cierre de fase.** Desde un ticket emitido tras el rediseño, reimprime, cambia una talla y concilia el efecto en el stock y el turno. También verifica un ticket creado antes de la actualización.

## Fase 5 — Pruebas y entrega

Crea pruebas de regresión para las operaciones modificadas y usa datos ficticios para las capturas. En escritorio, verifica teclado, clic y atajos. En integración, verifica las escrituras y sus reintentos.

| Caso | Resultado exigido |
| --- | --- |
| V01. Ventana de mostrador | En 1366 × 768 se ven el buscador, el carrito, el total y «Cobrar» sin bajar la pantalla. Un catálogo largo y un carrito largo mantienen visibles las acciones fijas. |
| V02. Variante y escaneo | Escanear dos veces la camiseta negra M añade dos unidades de ese SKU. La talla L del mismo modelo conserva su stock. Un código desconocido permite búsqueda manual. |
| V03. Escáner dentro de Cobro | En el perfil de lector soportado, con foco en «Recibido», un escaneo y su sufijo no cambian el importe ni confirman. El teclado sí permite registrar y corregir el valor. |
| V04. Suspensión y recuperación | Suspender y volver a abrir conserva productos y revalida precios y existencias. F5 mantiene el carrito. |
| V05. Permisos | Un cajero sin autorización no aplica un descuento que exceda su límite, no registra retiros restringidos y no abre el cajón manualmente. |
| V06. Totales visibles | Dos camisetas de $ 49.900 y un jean de $ 109.900 dan subtotal de $ 209.700. Con un descuento de $ 10.000 e impuestos incluidos en el precio, el total muestra $ 199.700. |
| P01. Pago mixto | Para $ 100.000, tarjeta de $ 40.000 y efectivo recibido de $ 80.000, quedan $ 20.000 de cambio, $ 60.000 de efectivo neto y una venta cerrada por $ 100.000. |
| P02. Confirmación duplicada | Doble clic o reintento produce un ticket, un conjunto de pagos y un movimiento de stock por línea. |
| P03. Fallo de dispositivo | Fallar la impresión después del cobro conserva la venta. Reimprimir no repite el cobro, no descuenta stock y no abre el cajón. |
| C01. Arqueo pendiente | Un turno abierto sin conteo muestra «Pendiente de conteo». No aparece una diferencia numérica en Ventas ni se reutiliza la de un turno anterior. |
| C02. Conciliación en efectivo | Fondo 50.000, venta neta en efectivo 100.000, devolución en efectivo 20.000, retiro 30.000 y conteo 98.000 producen esperado de 100.000 y faltante de 2.000. Agregar tarjeta al turno no modifica los importes del efectivo. |
| C03. Conteo confirmado en cero | Cero contado genera una diferencia real si hay esperado positivo, con las aprobaciones aplicables. Es un estado distinto de «Pendiente de conteo». |
| C04. Reinicio y simultaneidad | La caja recupera su turno tras reiniciar. Una venta y un cierre concurrentes producen un corte coherente. Dos cajas que compiten por la última prenda no la venden dos veces. |
| D01. Cambio de talla | Devuelve la variante correcta al estado que corresponda, descuenta la nueva variante y registra la diferencia de precio según el medio usado. El historial vincula las operaciones. |
| A01. Actualización | Abre datos anteriores con una copia de prueba. Verifica tickets, turnos y movimientos existentes, y registra una venta y un arqueo nuevos. |

### Documentación que debe quedar en el repositorio

- Actualiza el README y la guía de operación con las tres pantallas, el recorrido de una venta, el cobro mixto, la configuración del lector y el cierre de caja. Incorpora atajos reales, permisos, mensajes de error y pasos para resolverlos.
- Documenta el código de confirmación de venta, cálculo monetario, movimientos derivados, apertura del cajón y cálculo de arqueo. Identifica archivos, clases y métodos reales. Si es C#, usa comentarios XML en los contratos públicos relevantes. Explica entradas, salidas, efectos persistentes, idempotencia, concurrencia y errores recuperables.
- Actualiza las reglas existentes de venta y caja con los ejemplos numéricos anteriores. Describe la fuente de los movimientos, el alcance por turno, la diferencia entre cero y un conteo pendiente y cómo se conservan cierres previos.
- Registra cambios de atajos, migraciones, procedimientos de actualización, comandos de pruebas y resultados. Incluye evidencia de las pantallas **Ventas**, **Cobro** y **Caja**, con resoluciones verificadas. Diferencia los simuladores, pruebas en Windows y verificaciones con hardware real.
- Entrega un resumen con las rutas modificadas, qué problema originaba la diferencia en Caja si fue reproducible, qué pruebas pasaron y qué requiere verificación física. Si el entorno no permite abrir la app de escritorio, registra esa limitación y ejecuta las demás pruebas que sí estén disponibles.
