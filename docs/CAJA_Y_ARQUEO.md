# Caja y arqueo

Cada venta o reembolso requiere un turno abierto del mismo operador y terminal. `OpenShift` impide abrir dos turnos simultáneos de una caja. Si el programa se reinicia, el turno permanece en la base; el mismo operador puede continuar al autenticarse. La fecha operativa se fija al abrir y se mantiene aunque la hora local pase de medianoche.

## Abrir, mover efectivo y cerrar

En **Caja**, ingresa el fondo inicial y abre el turno. El fondo no se agrega como una segunda entrada de efectivo: se conserva en `ShiftRecord.OpeningMinor` y se suma una sola vez al esperado. Los ingresos y retiros manuales requieren importe con signo y motivo; negativo significa salida. `caja.mover` autoriza esos movimientos y también permite supervisar otros turnos en la consulta.

Antes de contar, `ListShifts` no presenta esperado ni diferencia. Ingresa el efectivo contado sin consultar el esperado y confirma. `SubmitCashCount` guarda una evidencia independiente con hora, operador, total, denominaciones y motivo. A partir del primer conteo confirmado se revela el esperado y su diferencia. Un nuevo conteo agrega otra evidencia; no borra los anteriores.

La pantalla básica **Confirmar conteo y cerrar turno** ejecuta ambos pasos de forma consecutiva y conserva el ID de la operación. La API permite confirmar un conteo, revisar su resultado y luego cerrar con `CloseShift`. Si el cierre requiere autorización y se rechaza, el conteo ya confirmado permanece para la revisión del supervisor.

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

No se permite un retiro o reembolso en efectivo que deje el esperado negativo. Cada movimiento conserva documento, operación, turno, fecha UTC, fecha operativa, actor, categoría y referencia. Los reembolsos con medios externos registran su flujo financiero, pero requieren que el comprobante externo exista según el caso de devolución.

## Cierre concurrente y correcciones

El cobro y cierre toman la misma transacción de escritura antes de comprobar el turno. Si la venta se confirma primero, su efectivo forma parte del esperado del cierre. Si el cierre se confirma primero, el cobro posterior recibe `shift_required`. El cierre conserva su esperado y contado históricos; no se recalcula al consultar movimientos posteriores.

Un turno cerrado no se reabre ni se edita desde los casos comerciales. Una corrección debe documentarse en un nuevo turno autorizado con motivo y referencia a la diferencia original. Los casos actuales no ofrecen un ajuste firmado sobre un cierre antiguo ni transferencia de un turno abierto a otro operador; debe autenticarse su operador o resolver su cierre mediante un procedimiento autorizado de la empresa.

## Reintentos y contratos

`OpenShift`, `MoveCash`, `SubmitCashCount` y `CloseShift` son idempotentes mediante `OperationId`, usuario, tipo y huella de la solicitud. Conservar ID y contenido evita abrir otro turno, duplicar un retiro o registrar dos cierres tras una respuesta perdida. Una solicitud cambiada con el mismo ID se rechaza. Los permisos se comprueban antes de devolver un resultado antiguo.

Los importes son enteros de unidad menor. `SubmitDenominationCount` admite hasta 50 denominaciones positivas distintas, con cantidades enteras no negativas, calcula el total con multiplicación comprobada y conserva la composición como JSON. **Herramientas avanzadas → Arqueo por denominaciones** permite registrar billetes y monedas, confirmar el conteo ciego y cerrar con el último conteo seleccionado. `SubmitCashCount` permite además registrar un total y texto libre; el formulario básico usa ese contrato y no presume que el texto sea un desglose validado.

Después de cerrar, seleccionar el turno y usar **Imprimir comprobante del cierre seleccionado**. `PrintShiftClosure` guarda una representación histórica de sus importes y arqueo antes del envío; el comprobante separa efectivo y otros medios. **Imprimir copia del cierre con motivo** conserva esa representación y agrega marca de copia, autor, UTC y motivo. Repetir el ID de un envío iniciado no vuelve a imprimir; una salida incierta exige revisar el equipo antes de otra copia. Ni imprimir ni reimprimir modifican el turno o abren el cajón. El transporte y sus límites se documentan en `PERIFERICOS.md`; las pruebas simuladas no equivalen a papel impreso.

Las implementaciones se encuentran en `src/PosRopa.Application/CommerceService.cs` y el conteo por denominaciones en `BackupContracts.cs`; `ShiftRecord`, `CashEntry` y `CashCount` están en `src/PosRopa.Domain/Commerce.cs`. `CommerceTests` verifica el ejemplo 50 + 100 − 20 − 30, separación de tarjeta, conteo ciego, persistencia y carrera entre venta y cierre. La ejecución comercial registrada aprobó 39 casos sin omisiones; con los diez de `DeliveryTests` aprobó 49 de 49. Evidencia del 8 de diciembre de 2026: `artifacts/test-results/commerce-delivery-final.trx`. `DeliveryTests` verifica la composición y revelado del conteo por denominaciones.
