# Caja y arqueo

Cada venta o reembolso requiere un turno abierto del mismo operador y terminal. `OpenShift` impide abrir dos turnos simultáneos de una caja. Si el programa se reinicia, el turno permanece en la base; el mismo operador puede continuar al autenticarse. La fecha operativa se fija al abrir y se mantiene aunque la hora local pase de medianoche.

## Abrir, mover efectivo y cerrar

En **Caja y arqueo** (`CashRegisterControl`), abre el turno con el fondo inicial real. La pantalla de Ventas muestra solo la insignia de estado (`Turno abierto`, `Arqueo en curso` o `Caja cerrada`) sin exponer esperado ni diferencia. En Caja se separan el efectivo esperado de los medios electrónicos (`Tarjeta`, `Transferencia`, `Saldos/Regalos`, `Anticipos`). El fondo inicial se conserva en `ShiftRecord.OpeningMinor` y se suma una sola vez al esperado. Los ingresos y retiros manuales requieren importe, motivo obligatorio y confirmación previa antes de enviarse; negativo significa salida. `caja.mover` autoriza esos movimientos y permite consultar los asientos detallados (`GetShiftCashEntries`) por turno con operador y número de documento.

Antes de confirmar un conteo, `ListShifts` no expone esperado ni diferencia y la vista indica `Pendiente de conteo`, diferenciándolo de un conteo confirmado de `$ 0`. Ingresa las cantidades físicas por denominación sin ver el esperado y guarda el conteo ciego. Al marcar revisión en la pestaña de cierre, se compara esperado vs contado ordenando los conteos por `Revision`, `OccurredUtc` e `Id`. Cada conteo adicional agrega nueva evidencia; si supera `CloseDifferenceLimitMinor`, el supervisor aprueba el cierre desde **Autorizaciones de cierre**.

La pantalla básica **Confirmar conteo y cerrar turno** ejecuta ambos pasos de forma consecutiva y conserva el ID de la operación. La API permite confirmar un conteo, revisar su resultado y luego cerrar con `CloseShift`. Si el cierre requiere autorización y se rechaza, el conteo ya confirmado permanece para la revisión del supervisor en **Aprobación de cierres**.

## Cálculo y controles

```text
esperado = fondo inicial + suma de movimientos de efectivo con signo
diferencia = contado - esperado

Fondo inicial       50,00
Ventas efectivo    100,00
Reembolsos         -20,00
Retiro manual      -30,00
Esperado           100,00
Contado             98,00
Diferencia          -2,00
```

Los pagos con tarjeta, transferencia, regalo o crédito se conservan por separado y no aumentan el efectivo esperado. Para ventas mixtas cuenta el efectivo neto aplicado, después del cambio. Los anticipos y emisiones de regalos pagados en efectivo sí aumentan el efectivo del turno que los recibió, aunque todavía no sean una venta de prendas.

`CloseShift` usa el esperado vigente dentro de su transacción. Una diferencia exige motivo. Cuando su valor absoluto supera `CommercePolicy.CloseDifferenceLimitMinor`, el actor debe tener además `caja.mover`; el valor de demostración es 200 unidades menores, equivalente a 2,00 con escala dos. Un cajero sin esa autorización recibe `close_approval`. Una diferencia exactamente igual al límite no lo supera.

## Aprobación de un cierre de cajero

Cuando un cajero recibe `close_approval`, su turno y conteo permanecen guardados. Debe cerrar o proteger su sesión; un supervisor autorizado inicia sesión en **la misma caja** y abre **Operación de tienda → Aprobación de cierres**. No necesita abrir otro turno ni cambiar el rol del cajero. Pulsa **Consultar conteos pendientes**, revisa contado, esperado y diferencia, selecciona el conteo, introduce un motivo y pulsa **Autorizar y cerrar turno seleccionado**.

`GetPendingShiftClosures` y `ApproveAndCloseShift` requieren ambos permisos `caja.cerrar` y `caja.mover`. Se limitan a la caja y sucursal del contexto autenticado, incluso para administradores. La aprobación exige un turno abierto, el último conteo de su cajero original y la misma revisión financiera que se presentó al supervisor. Un reconteo sustituye al anterior; una venta, devolución o movimiento financiero posterior obliga al cajero a registrar un conteo nuevo. La revisión es monotónica y no depende de que dos eventos tengan horas distintas. Los conteos legados sin revisión también requieren nueva evidencia.

La transacción guarda `ApprovedByUserId`, `ApprovalCountId` y `ApprovalReason` en el cierre y registra la autorización en auditoría. `ShiftRecord.UserId` sigue siendo el cajero y `CashCount.UserId` identifica a quien contó; la aprobación no reemplaza esas identidades ni concede permisos al cajero. Un reintento exacto con el mismo `OperationId`, conteo, revisión y motivo devuelve el mismo cierre. Otra petición sobre un turno ya cerrado se rechaza. Si una venta compite con la aprobación, queda confirmada antes y exige reconteo, o se rechaza porque el turno ya se cerró.

En modo central se utilizan `GET /api/shifts/pending-approval` y `POST /api/shifts/{id}/approve-close`; el comando conserva operación, conteo, `ExpectedLedgerVersion` y motivo. El servidor aplica los mismos controles que la pantalla local. Los errores `count_stale` y `count_superseded` indican que hay que consultar y registrar/revisar un conteo vigente; `shift_closed` exige consultar el cierre existente.

No se permite un retiro o reembolso en efectivo que deje el esperado negativo. Cada movimiento conserva documento, operación, turno, fecha UTC, fecha operativa, actor, categoría y referencia. Los reembolsos con medios externos registran su flujo financiero, pero requieren que el comprobante externo exista según el caso de devolución.

## Cierre concurrente y correcciones

Desde 0.5.0, el cierre normal también exige el último conteo del cajero y su
revisión financiera vigente. Un movimiento o una venta posterior al conteo,
incluida una electrónica sin cambio de efectivo físico, exige un reconteo. Un
administrador no puede omitir este control. Si la venta concurrente se confirma
primero, el cierre con conteo anterior se rechaza; si el cierre se confirma
primero, el nuevo cobro se rechaza por turno cerrado.

El cobro y cierre toman la misma transacción de escritura antes de comprobar el turno. Una venta confirmada después del conteo exige contar de nuevo antes de cerrar; si el cierre se confirma primero, el cobro posterior recibe `shift_required`. El cierre conserva su esperado y contado históricos; no se recalcula al consultar movimientos posteriores.

Un turno cerrado no se reabre ni se edita desde los casos comerciales. Una corrección debe documentarse en un nuevo turno autorizado con motivo y referencia a la diferencia original. No se transfiere la propiedad de un turno abierto a otro operador. El cierre supervisado descrito permite resolver una diferencia conservando al cajero original y al autorizador; no altera un cierre anterior.

## Reintentos y contratos

`OpenShift`, `MoveCash`, `SubmitCashCount` y `CloseShift` son idempotentes mediante `OperationId`, usuario, tipo y huella de la solicitud. Conservar ID y contenido evita abrir otro turno, duplicar un retiro o registrar dos cierres tras una respuesta perdida. Una solicitud cambiada con el mismo ID se rechaza. Los permisos se comprueban antes de devolver un resultado antiguo.

Los importes son enteros de unidad menor. `SubmitDenominationCount` admite hasta 50 denominaciones positivas distintas, con cantidades enteras no negativas, calcula el total con multiplicación comprobada y conserva la composición como JSON. **Herramientas avanzadas → Arqueo por denominaciones** permite registrar billetes y monedas, confirmar el conteo ciego y cerrar con el último conteo seleccionado. `SubmitCashCount` permite además registrar un total y texto libre; el formulario básico usa ese contrato y no presume que el texto sea un desglose validado.

Una composición ausente, con elementos nulos o cuyo total exceda el rango entero
se rechaza como validación para el operador, antes de guardar el conteo o su
identificador. La caja conserva el estado anterior; no se trunca el total.

El cierre normal y el aprobado guardan su representación histórica dentro de la misma transacción que cierra el turno. Después de cerrar, seleccionar el turno y usar **Imprimir comprobante del cierre seleccionado**. Renombrar el comercio o la caja antes de la primera impresión conserva la cabecera del momento del cierre. El comprobante separa efectivo y otros medios e identifica al cajero, conteo y autorizador cuando corresponde. **Imprimir copia del cierre con motivo** conserva esa representación y agrega marca de copia, autor de impresión, UTC y motivo. Repetir el ID de un envío iniciado no vuelve a imprimir; una salida incierta exige revisar el equipo antes de otra copia. Ni imprimir ni reimprimir modifican el turno o abren el cajón. Un cierre legado sin representación la prepara al imprimir por primera vez y lo indica expresamente. El transporte y sus límites se documentan en `PERIFERICOS.md`; las pruebas simuladas no equivalen a papel impreso.

Las implementaciones se encuentran en `src/PosRopa.Application/CommerceService.cs`, `ShiftApprovalService.cs` y el conteo por denominaciones en `BackupContracts.cs`; `ShiftRecord`, `CashEntry` y `CashCount` están en `src/PosRopa.Domain/Commerce.cs`. `CommerceTests` verifica el ejemplo 50 + 100 − 20 − 30, separación de tarjeta, conteo ciego, persistencia y carrera entre venta y cierre. `ShiftApprovalTests` cubre aprobación de una diferencia rechazada al cajero, identidades separadas, permisos, caja/sucursal, reconteos con UTC idéntico, movimientos posteriores, versión, concurrencia y reintento exacto. `ReceiptAuditTests` y `ShiftApprovalTests` comprueban la cabecera congelada antes de la primera impresión. El recorrido WPF usa los botones reales de aprobación. Los resultados consolidados vigentes están en [Pruebas y validación](PRUEBAS_Y_VALIDACION.md).
