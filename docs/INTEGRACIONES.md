# Pagos integrados y salida fiscal

Esta entrega contiene interfaces, máquinas de estados, persistencia, recuperación y proveedores simulados. No contiene un adquirente bancario ni un emisor fiscal certificado. El ticket interno sigue identificado como documento sin validez fiscal. País, contrato, proveedor y credenciales reales deben definirse antes de habilitar un adaptador de producción.

## Archivos y contratos

| Archivo | Responsabilidad |
| --- | --- |
| `src/PosRopa.Domain/Integrations.cs` | Intenciones, compensaciones, revisiones fiscales y mensajes permitidos |
| `src/PosRopa.Application/IntegrationContracts.cs` | `IIntegratedPaymentProvider` e `IFiscalProvider` |
| `src/PosRopa.Application/IntegrationService.cs` | Autorización, aplicación local, conciliación, compensación y salida fiscal |
| `src/PosRopa.Infrastructure/SimulatedProviders.cs` | Proveedores ficticios con respuesta perdida o rechazo inyectables |
| `tests/PosRopa.Tests/IntegrationTests.cs` | Pruebas de recuperación, idempotencia, permisos y separación de efectos |

El servicio recibe los adaptadores opcionales al final de su constructor: `integratedPayments` y `fiscalProvider`. Cada adaptador declara `Name` e `IsSimulation`. Los simuladores solo pueden ejecutarse cuando `StoreProfile.IsDemo` es verdadero. No se selecciona silenciosamente un simulador cuando falta un proveedor.

## Pago integrado

1. Crear un `SaleRequest` con una operación de venta estable y exactamente un pago `IntegratedCard` positivo. No introducir una referencia manual para ese pago.
2. Llamar `InitiateIntegratedSale(paymentOperationId, request)` con otra clave estable. El servicio comprueba turno, precios, permisos, totales y existencia visible; persiste la intención y el intento antes de llamar al proveedor. Esta comprobación no reserva existencias durante la comunicación externa.
3. Si devuelve `Reconcile` o `Pending`, llamar `ReconcileIntegratedPayment(paymentOperationId)`. Esa operación consulta la misma clave; no solicita otra autorización. Repetir `InitiateIntegratedSale` tampoco vuelve a cobrar.
4. Una aprobación conocida permite `ConfirmIntegratedSale(paymentOperationId)`. Repite las reglas y el stock dentro de la transacción que confirma venta, pagos, salida, caja y marca `SaleId`. La referencia proviene del proveedor. Repetir la confirmación devuelve la misma venta.
5. Si falta stock o falla otra regla local, la transacción de venta revierte y la intención conserva la aprobación. Resolver la causa y repetir la aplicación, o ejecutar `CompensateIntegratedPayment(compensationOperationId, paymentOperationId, reason)` con permiso de administración de integraciones. La compensación se persiste antes de enviarse y bloquea la aplicación local concurrente.

La tabla lógica `integrated-payment` conserva petición y huella, actor, terminal, caja, moneda, importe, estado externo, intentos, referencia, venta aplicada y compensación. `ProviderApproved` conserva el hecho de aprobación aunque el estado pase a conciliación. `SaleId` demuestra aplicación local; una aprobación externa por sí sola no registra ingresos de venta ni mueve inventario.

La identidad de venta debe estar libre en los registros de comercio e inventario
antes de autorizar. Una vez persistida la intención, esa identidad queda reservada
para su aplicación integrada: otra venta manual, compra o ajuste no puede usarla.
La comprobación previa valida también todos los medios mixtos, el titular de un
crédito de cliente, datos de tarjeta en comprobantes manuales y dinero recibido
en un medio sin aplicación. Estos errores se rechazan antes de llamar al proveedor,
para no crear una aprobación externa por una solicitud local ya inválida.

Las listas y acciones de pago o emisión fiscal están limitadas a la sucursal activa. Un administrador puede conciliar otro operador de esa sucursal; para resolver un documento de otra sucursal debe usar su contexto de terminal autorizado.

| Estado | Interpretación |
| --- | --- |
| `Initiated` | Intención durable, aún sin intento de autorización |
| `Pending` | Intento iniciado o consulta sin resultado final |
| `Approved` | Aprobación externa conocida; comprobar `SaleId` para saber si se aplicó localmente |
| `Rejected` | Rechazo conocido; no hay venta local ni una segunda autorización automática |
| `Reconcile` | Respuesta perdida o aplicación local pendiente de resolver |
| `Compensated` | Reversión externa confirmada; no puede aplicarse a una venta |

Una compensación solo cubre un cobro todavía no aplicado a una venta. La devolución de una venta integrada ya aplicada no implementa aún reversión automática ante el adquirente: debe seguir el procedimiento autorizado de devolución comercial y comprobantes disponibles. No se debe presentar esa operación como un reembolso bancario automático.

## Recuperación de una interrupción anterior al envío

Cuando una consulta autoritativa devuelve el código `not_found`, un administrador puede llamar `RetryIntegrationDelivery(retryOperationId, targetId, fiscal, reason)`. El reintento conserva exactamente la clave externa original y su petición. Tiene además su propia clave de acción para evitar doble clic. No está permitido antes de consultar, después de aprobación o durante compensación.

Un adaptador real solo puede mapear `not_found` si el proveedor garantiza que la operación no existe. Un timeout, error de red, respuesta ambigua o réplica atrasada nunca son evidencia suficiente. La autorización y reversión del proveedor deben ser idempotentes incluso cuando el servicio efectúa este reintento explícito.

## Salida fiscal

La venta local crea un `ExternalOperation` fiscal pendiente en su misma transacción. `ProcessFiscalDocument(saleId)` procesa esa salida después: persiste el intento antes de enviar y consulta la misma clave cuando ya existe un intento. Un rechazo fiscal conserva la venta y sus movimientos; no produce una anulación silenciosa.

`CorrectAndRetryFiscal(correctionOperationId, saleId, billingReference, reason)` exige rechazo conocido y permiso de integraciones. Guarda actor, motivo y revisión; crea otra clave para el envío corregido sin modificar las líneas, importes ni fecha de la venta. Repetir la corrección con su misma clave no crea otra revisión. `ListFiscalOperations()` muestra los pendientes, rechazos y resultados conocidos.

`CommercePolicy.AllowFiscalPending` define si se puede confirmar una venta con salida fiscal pendiente. Si es falso, esta entrega bloquea el cobro con `fiscal_profile_required`: no hay un perfil certificado que permita garantizar emisión previa. La simulación fiscal aprobada significa únicamente que el doble de prueba aceptó el documento.

## Proveedores simulados y datos permitidos

`SimulatedIntegratedPaymentProvider(journalPath)` y `SimulatedFiscalProvider(journalPath)` pueden compartir una base externa de demostración. Con una ruta persistente, una instancia nueva consulta autorizaciones y resultados previos. Sin ruta, su mundo simulado existe solo en memoria. El diario está separado de la base de ventas para representar que restaurar una copia local no revierte un cobro externo; después de una recuperación se debe conciliar.

Los contratos de pago reciben clave, importe y moneda. No tienen campos para PAN, CVV o credenciales. Se rechazan referencias con formatos no permitidos o secuencias de 13–19 dígitos; tampoco se persisten mensajes arbitrarios de excepciones del proveedor. Los resultados admiten referencias opacas y códigos técnicos acotados. Los datos fiscales incluyen las líneas históricas necesarias y referencia de facturación; omiten costos y datos de tarjeta.

Las credenciales de un adaptador real deben obtenerse desde el almacenamiento de secretos, fuera de registros, exportaciones y parámetros visibles. Habilitar producción requiere documentación oficial del proveedor, sandbox, contratos de idempotencia y consulta, estados y códigos verificados, tratamiento de reversión, tiempos de espera y conciliación. El perfil fiscal necesita además reglas legales verificadas del país, numeración autorizada y procedimiento de corrección; ninguno se presume aquí.

## Verificación reproducible

```powershell
dotnet test tests/PosRopa.Tests/PosRopa.Tests.csproj --configuration Release --filter FullyQualifiedName~IntegrationTests
```

Se comprueban autorización con respuesta perdida y reinicio, una sola venta al repetir, aprobación antes de fallo local de stock, aplicación posterior sin otro cobro, reversión incierta y consulta, rechazo fiscal conservando venta, corrección por revisión, consulta fiscal sin duplicar envío, restricción de simuladores a demo, política fiscal estricta, permisos, petición cambiada, dos intenciones para una venta y rechazo de una referencia que contiene un número de tarjeta. La conexión real a terminal, adquirente, autoridad fiscal y sus certificaciones quedan pendientes.

`CoreAuditTests` añade colisiones de identificador entre módulos, reserva de la
identidad de venta integrada y rechazo de crédito ajeno o datos privados antes
de la autorización. Sus proveedores siguen siendo simulados y no certifican
un adquirente real.
