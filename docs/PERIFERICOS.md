# Periféricos e impresión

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

PosService.PrintTicket persiste cada intento y resultado, imprime desde las líneas históricas y conserva la venta ante fallos. Un resultado incierto no se repite con el mismo ID. Solicitar otra salida requiere copia, usuario y motivo. El adaptador no confirma ventas ni modifica inventario, pagos o caja.

## Comprobante de cierre

`PrintShiftClosure(operationId, shiftId, copy, reason)` imprime únicamente turnos cerrados de la sucursal activa. Requiere `caja.cerrar`; otro operador necesita además autorización de movimientos de caja. En **Herramientas avanzadas → Arqueo por denominaciones**, seleccionar el turno cerrado e imprimir su comprobante o una copia con motivo.

La primera preparación guarda una representación histórica en `shift-closure`: fecha operativa, apertura y cierre UTC, operador, fondo, movimientos netos de efectivo, esperado, contado, diferencia, otros medios y arqueo. Cada intento `shift-print` conserva contenido, autor, UTC, motivo, estado e intentos. Las copias usan la representación guardada y llevan `COPIA DE CIERRE`, aunque después cambie la configuración del comercio.

El intento se confirma antes de enviar bytes. Repetir la misma operación devuelve el resultado persistido sin repetir un envío iniciado o incierto. Un fallo conocido anterior al envío admite reintentar ese trabajo; después de un original enviado se exige una copia explícita. Imprimir cierres no vuelve a cerrar el turno, modificar sus importes, registrar pagos, mover stock ni abrir el cajón. La cola o simulación no sustituyen una comprobación física.

## Cajón independiente

`IDrawerController.Pulse(perfil, pulso)` envía exclusivamente `ESC p`. Permite pin 2 o 5 y duraciones pares entre 2 y 510 ms. El cableado, voltaje y asignación del conector deben comprobarse contra el manual de la impresora y el cajón. El servicio aplica el permiso y la auditoría antes del pulso.

Imprimir o reimprimir no genera pulsos implícitos. La política opcional AutoOpenDrawerOnCash prepara una acción separada para una venta con efectivo. Se consume una vez antes de enviar y se omite si el turno se cerró o pasaron dos minutos. Un reintento del cobro o una copia no repite el pulso. El texto del recibo rechaza caracteres de control, incluidos ESC y NUL, para que un nombre o descripción no inyecte órdenes de cajón. SimulatedReceiptPrinter permite inyectar un resultado incierto con FailNext y expone contadores separados de impresión y cajón.

El perfil se guarda por terminal desde Gestión operativa → Impresora. Hay prueba de acentos y código sin venta ni cajón. AutoPrintTickets es independiente de AutoOpenDrawerOnCash; ambos están desactivados inicialmente. El modo lector de Ventas protege importes mientras está activo, F2 enfoca el lector y Enter suma una unidad. Hay cotización y búsqueda manual. La prueba digital no certifica sufijo, velocidad, foco ni lectura física de un HID real.

## Verificación reproducible

Desde la raíz del repositorio:

```powershell
dotnet test tests/PosRopa.Tests/PosRopa.Tests.csproj --configuration Release --filter FullyQualifiedName~InfrastructureOperationsTests
```

Las pruebas revisan estructura ESC/POS, ausencia de pulso al imprimir, rechazo de comandos inyectados, perfil inválido, fallo simulado y recepción por un servidor TCP local. Quedan pendientes las pruebas de cola real, falta de papel, atasco, corte, lectura de código impreso y pulso físico. El sufijo Enter y el foco de un lector HID pertenecen al flujo de la pantalla, no a este adaptador de salida.

Las pruebas de cierre verifican 50 + 100 − 20 − 30 = 100 esperado y 98 contado, tarjeta separada, snapshot y copia histórica, intento durable, respuesta incierta sin segundo envío, fallo anterior al envío, permisos y ausencia de cambios en caja/stock/cajón. El arnés `PosRopa.AdvancedUiSmoke` comprueba los botones de original y copia sin hardware.

## Sufijo del lector HID

La pantalla operativa permite seleccionar **Enter** o **Tab** como sufijo del lector; Enter es el predeterminado. La preferencia se conserva por cuenta Windows en `%LOCALAPPDATA%/PosRopa/scanner-ui.json`, tanto en modo local como central. Tab con código agrega la prenda; Tab vacío conserva la navegación entre campos. El modo lector mantiene protegidos los campos de importes y cantidades. La validación física del lector y su configuración de sufijo sigue pendiente.

Referencias primarias: [Microsoft WritePrinter](https://learn.microsoft.com/en-us/windows/win32/printdocs/writeprinter) y [Epson GS k / Code128](https://download4.epson.biz/sec_pubs/pos/reference_en/escpos/gs_lk.html).
