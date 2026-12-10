# Periféricos e impresión

La versión 0.6.0 agrega preparación de **XPOS S37 USB HID** y **T150 USB de 58 mm**.
El selector enumera colas del Windows local, prepara 58 mm y deja el corte
desactivado. El codificador fija fuente y tamaño normales antes de envolver texto
a 32 columnas. La selección no imprime ni certifica firmware; controlador,
acentos, lectura y salida física deben verificarse en el equipo instalado.
Pasos y límites: [productos y equipos USB](PRODUCTOS_Y_EQUIPOS_USB.md).

La implementación de transporte está en `src/PosRopa.Infrastructure/ReceiptPrinter.cs`; sus contratos públicos están en `src/PosRopa.Application/PeripheralContracts.cs`. No hay modelos físicos certificados en esta entrega. La simulación y una prueba TCP local comprueban construcción y entrega de bytes; no prueban papel, corte, lector ni cajón reales.

## Perfiles y prueba del equipo

`PrinterProfile` configura transporte `Simulated`, `WindowsRaw` o `Tcp`, nombre de cola Windows, papel de 58/80 mm, codificación, número de tabla ESC/POS, avance, corte y código de ticket opcional. El perfil inicial simula y no acciona hardware. TCP requiere un host sin esquema ni ruta, puerto 1–65535 y tiempo de espera de 100–30000 ms. El transporte Windows RAW usa una cola ya instalada que acepte ESC/POS; una impresora gráfica genérica no se vuelve compatible por elegir su nombre.

La codificación predeterminada es `ibm850` y la tabla ESC/POS 2. Ambas deben corresponder con el manual del modelo elegido. Se rechazan codificaciones multibyte y caracteres no representables. El ancho de texto básico es 32 columnas para 58 mm y 48 para 80 mm; el ancho físico imprimible y la fuente deben comprobarse en el equipo. El código Code128 usa juego C para números de longitud par y B para otros ASCII, con ancho mínimo calculado para 384/576 puntos. Un código demasiado largo produce un error anterior al envío.

Para habilitar un perfil real, ejecutar un ticket de prueba con acentos, importes, líneas largas, código escaneable, avance y corte. Registrar marca, modelo, firmware, controlador, conexión, configuración y resultado. La aplicación debe mostrar el resultado del intento sin interpretarlo como confirmación física.

## Estados y reintentos

`IReceiptPrinter.Print(contenido, perfil)` devuelve:

| Estado | Evidencia disponible | Acción operativa |
| --- | --- | --- |
| `Simulated` | No se enviaron bytes al equipo | Usar para demostración y pruebas |
| `SpoolAccepted` | La cola RAW Windows aceptó el trabajo completo | Revisar estado, papel y salida; puede quedar retenido en la cola |
| `Uncertain` | Envío TCP sin acuse físico, o fallo después de iniciar el trabajo | Revisar equipo y cola antes de ordenar una copia |

Si TCP no llega a conectarse, se informa `printer_connect` y no se inicia envío. Si falla durante el envío, puede existir salida parcial o completa. RAW conserva el identificador de trabajo cuando el resultado queda incierto. El tiempo de espera del perfil limita TCP; las API síncronas de la cola Windows dependen del controlador y no ofrecen aquí un plazo cancelable. Deben ejecutarse fuera del hilo visual.

PosService.PrintTicket persiste cada intento y resultado, imprime desde las líneas históricas y conserva la venta ante fallos. Repetir el mismo ID y contenido devuelve el estado vigente de un envío ya iniciado, sin enviar de nuevo. Esto permite recuperar una respuesta HTTP perdida. Solicitar otra salida tras un resultado incierto requiere copia, usuario y motivo; un fallo conocido anterior al envío admite reintento del mismo trabajo. El adaptador no confirma ventas ni modifica inventario, pagos o caja.

El documento de venta congela nombre del comercio, sucursal, caja, cajero y zona horaria cuando se confirma, dentro de la misma transacción de pagos y stock. El primer envío guarda además su cuerpo histórico en `ticket-representation`; originales y copias utilizan esa representación. Renombrar el comercio o la caja antes de la primera impresión no cambia la identidad de la venta. La fecha de venta se muestra en UTC y en la zona histórica de la tienda; el código Code128 conserva el número original. Los importes respetan los decimales de la moneda de esa venta y distinguen aplicado, recibido y cambio.

La copia lleva `COPIA`, motivo, identificador del intento, fecha de impresión y usuario que imprime, separados del cajero y la fecha originales de venta. Los documentos anteriores que no guardaron los nuevos nombres no pueden reconstruirlos con certeza: muestran `DOCUMENTO LEGADO`, la ausencia de nombre histórico y los IDs originales de sucursal, caja y cajero. No se sustituyen por los nombres actuales. Su representación queda conservada desde el primer envío después de actualizar; las operaciones y valores históricos existentes no se modifican.

Los intentos nuevos de ticket y cierre conservan también `RequestReason`, el motivo exacto de la petición, separado del texto normalizado que se muestra. Al reintentar un fallo conocido antes del envío se reutiliza ese campo, el ID y los demás valores originales; así un original de cierre con motivo vacío o una petición de copia con espacios conserva su huella idempotente. Un intento legado sin el motivo exacto no autoriza a adivinarlo: revisar la solicitud original o emitir una copia explícita después de comprobar el equipo.

## Comprobante de cierre

`PrintShiftClosure(operationId, shiftId, copy, reason)` imprime únicamente turnos cerrados de la sucursal activa. Requiere `caja.cerrar`; otro operador necesita además autorización de movimientos de caja. En **Herramientas avanzadas → Arqueo por denominaciones**, seleccionar el turno cerrado e imprimir su comprobante o una copia con motivo.

El cierre normal o supervisado guarda una representación histórica en `shift-closure` dentro de su propia transacción: cabecera, fecha operativa, apertura y cierre UTC, operador, fondo, movimientos netos de efectivo, esperado, contado, diferencia, otros medios y arqueo. Cuando hay autorización, incluye el supervisor, el conteo original y su motivo. Cambiar la configuración incluso antes de la primera impresión no modifica esos datos. Cada intento `shift-print` conserva contenido, autor de impresión, UTC, motivo, estado e intentos. Las copias usan la representación guardada y llevan `COPIA DE CIERRE`. Un cierre legado sin representación la genera al preparar su primera impresión, con aviso de cabecera disponible en ese momento.

El intento se confirma antes de enviar bytes. Repetir la misma operación devuelve el resultado persistido sin repetir un envío iniciado o incierto. Un fallo conocido anterior al envío admite reintentar ese trabajo; después de un original enviado se exige una copia explícita. Imprimir cierres no vuelve a cerrar el turno, modificar sus importes, registrar pagos, mover stock ni abrir el cajón. La cola o simulación no sustituyen una comprobación física.

## Cajón independiente

`IDrawerController.Pulse(perfil, pulso)` envía exclusivamente `ESC p`. Permite pin 2 o 5 y duraciones pares entre 2 y 510 ms. El cableado, voltaje y asignación del conector deben comprobarse contra el manual de la impresora y el cajón. El servicio aplica el permiso y la auditoría antes del pulso.

Imprimir o reimprimir no genera pulsos implícitos. La política opcional AutoOpenDrawerOnCash prepara una acción separada para una venta con efectivo. Se consume una vez antes de enviar y se omite si el turno se cerró o pasaron dos minutos. Un reintento del cobro o una copia no repite el pulso. El texto del recibo rechaza caracteres de control, incluidos ESC y NUL, para que un nombre o descripción no inyecte órdenes de cajón. SimulatedReceiptPrinter permite inyectar un resultado incierto con FailNext y expone contadores separados de impresión y cajón.

El perfil se guarda por terminal desde Gestión operativa → Impresora. Hay prueba de acentos y código sin venta ni cajón. AutoPrintTickets es independiente de AutoOpenDrawerOnCash; ambos están desactivados inicialmente. El modo lector de Ventas protege importes mientras está activo, F2 enfoca el lector y Enter suma una unidad. Hay cotización y búsqueda manual. La prueba digital no certifica sufijo, velocidad, foco ni lectura física de un HID real.

## Impresión y cajón desde local o servidor

En **Operación de tienda → Impresión y cajón** están los perfiles y diagnósticos, tickets, cierres, apertura manual e historial. El usuario ve las acciones permitidas: configurar y probar exige `configuracion.administrar`; tickets requieren `ventas.cobrar`; cierres requieren `caja.cerrar`; abrir el cajón requiere `cajon.abrir`, sin depender del permiso de venta. Una apertura repetida con el mismo ID devuelve su estado persistido sin otro pulso.

`GetPrinterWorkspace` muestra documentos de la sucursal, un máximo de 200 intentos recientes por historial y el perfil de la terminal. Los intentos ajenos solo son visibles con autorización de movimientos de caja. Diagnósticos y aperturas manuales se limitan además a la terminal exacta y al actor o supervisor autorizado. Los efectos automáticos se vinculan a la terminal y actor de su venta. No se enumeran costos mediante esta consulta.

`PrintPrinterDiagnostic` guarda el intento antes de enviar y nunca abre el cajón. `PrintPrinterTest`, usado por la pantalla avanzada anterior, invoca el mismo caso de uso. Repetir el ID por cualquiera de las dos entradas conserva un único envío. Un resultado incierto queda por conciliar; revisar físicamente antes de iniciar otra prueba.

En modo central, el adaptador usa `/api/printer`, `/api/printer/profile`, `/api/printer/test`, `/api/printer/ticket`, `/api/printer/closure` y `/api/printer/drawer`, con permisos comprobados de nuevo en el servicio. La cola RAW pertenece a Windows del **servidor** y TCP debe ser accesible desde ese proceso. Una impresora USB conectada únicamente al cliente no se convierte en cola del servidor: debe instalarse o compartirse y validarse bajo la cuenta que ejecuta el servidor, o utilizar el transporte TCP del equipo. La interfaz conserva el ID y contenido del intento incierto y permite consultar o repetir exactamente esa solicitud, sin cobrar de nuevo.

## Verificación reproducible

Desde la raíz del repositorio:

```powershell
dotnet test tests/PosRopa.Tests/PosRopa.Tests.csproj --configuration Release --filter FullyQualifiedName~InfrastructureOperationsTests
```

Las pruebas revisan estructura ESC/POS, ausencia de pulso al imprimir, rechazo de comandos inyectados, perfil inválido, fallo simulado y recepción por un servidor TCP local. Quedan pendientes las pruebas de cola real, falta de papel, atasco, corte, lectura de código impreso y pulso físico. El sufijo Enter y el foco de un lector HID pertenecen al flujo de la pantalla, no a este adaptador de salida.

`ReceiptAuditTests` verifica nombres cambiados antes de la primera impresión, cajero original separado del responsable de la copia, zona y código históricos, conservación del cuerpo tras otros cambios de configuración, compatibilidad con JSON legado sin metadatos, motivo de copia, reconstrucción exacta de motivos al reintentar y escalas de moneda 0, 2 y 4. Para repetirla, usa el filtro `FullyQualifiedName~ReceiptAuditTests`. No realiza envíos a una impresora real.

`PrinterWorkspaceTests` comprueba el diagnóstico idempotente y su alias, incertidumbre sin segundo envío, permisos de cajero, apertura con permiso independiente de venta, perfiles separados por terminal, protección de sucursal e historial ajeno, límite de 200 intentos y alcance de diagnósticos y aperturas por terminal y actor.

Las pruebas de cierre verifican 50 + 100 − 20 − 30 = 100 esperado y 98 contado, tarjeta separada, snapshot y copia histórica, intento durable, respuesta incierta sin segundo envío, fallo anterior al envío, permisos y ausencia de cambios en caja/stock/cajón. El arnés `PosRopa.AdvancedUiSmoke` comprueba los botones de original y copia sin hardware.

## Sufijo, prefijo y diagnóstico del lector HID

En Cobro, la captura automática requiere un prefijo verificable que empiece por
un carácter ajeno a un importe, por ejemplo `##` o `POS:`. `ScannerPrefixGuard`
reconoce los caracteres del prefijo y consume la trama hasta Enter/Tab; no usa
velocidad ni afirma distinguir un lector de un teclado. La escritura manual
normal permanece disponible. Un prefijo vacío, numérico o que empiece por signo,
separador monetario o espacio requiere foco explícito en Ventas mediante F2 y
no ofrece esa protección automática en campos de pago. Enter nunca confirma
un cobro. `ScannerPrefixGuardTests` y el diálogo WPF real ejercitan esta regla.

La pantalla **Gestión operativa → Impresora y lector HID** permite configurar el sufijo (**Enter** o **Tab**, Enter predeterminado), un **prefijo opcional** de captura, el **nombre descriptivo del dispositivo** y una caja de diagnóstico para probar lecturas activas. La preferencia se conserva por cuenta Windows en `%LOCALAPPDATA%/PosRopa/scanner-ui.json`, tanto en modo local como central. Tab con código agrega la prenda en el buscador de **Ventas (POS)** (`F2`); si se configura un prefijo verificable como se describe arriba, el flujo protege los campos de importes durante esa trama. Sin ese prefijo, utiliza el foco explícito de Ventas y no escanees sobre campos de pago. La barra inferior de Ventas muestra únicamente el resumen de estado en solo lectura. La validación física del lector real sigue pendiente.

Referencias primarias: [Microsoft WritePrinter](https://learn.microsoft.com/en-us/windows/win32/printdocs/writeprinter) y [Epson GS k / Code128](https://download4.epson.biz/sec_pubs/pos/reference_en/escpos/gs_lk.html).
