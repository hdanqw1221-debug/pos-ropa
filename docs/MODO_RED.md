# Modo central de red

PosRopa.Server ejecuta los mismos casos de uso que el escritorio. Mantiene SQLite
en su disco local y atiende terminales WPF por HTTP con autorización. Internet no
es necesario si funcionan LAN, servidor y certificado. Cuando el servidor no
responde, se bloquean los nuevos cobros centrales.

No se comparte SQLite por SMB/UNC ni se confirma una venta cliente para sincronizar
después. Este modo no incluye PostgreSQL ni replicación.

## Preparación

1. Configura tienda, moneda y administrador localmente, sin credenciales predefinidas.
   Crea un respaldo ZIP verificado antes de migrar.
2. Restaura en carpeta nueva del servidor y compara productos, tickets, stock,
   turnos, saldos y configuración antes de habilitar operadores.
3. Usa un proceso servidor para esa instalación. Base y WAL permanecen en disco
   local; se rechazan rutas UNC y unidades de red.
4. Registra cajas/terminales con PosService.RegisterTerminal desde administrador,
   o POST /api/terminals después de autenticar en la terminal original. Conserva
   los GUID devueltos y asigna sus usuarios.

La terminal original conserva sus operadores; las adicionales requieren asignación,
salvo administradores. Una terminal nueva recibe caja propia y usa sucursal
existente o crea otra. El servidor obtiene su contexto desde el registro persistido.

Desde la raíz:

~~~powershell
dotnet build src/PosRopa.Server/PosRopa.Server.csproj -c Release --artifacts-path artifacts/network-build
~~~

Configura el entorno del proceso o configuración protegida de la cuenta de servicio:

| Clave | Uso |
| --- | --- |
| PosServer__DatabasePath | Base existente configurada, por ejemplo C:\PosRopaDatos\data\posropa.db |
| PosServer__ImagesDirectory | Imágenes; por defecto ../images respecto de la carpeta de la base |
| ASPNETCORE_ENVIRONMENT | Production en la tienda |
| ASPNETCORE_URLS | Dirección HTTPS de escucha, por ejemplo https://0.0.0.0:7443 |
| Kestrel__Certificates__Default__Path | PFX con clave privada para el nombre que usan las cajas |
| Kestrel__Certificates__Default__Password | Secreto suministrado fuera del repositorio y comandos guardados |

Con el entorno configurado:

~~~powershell
dotnet artifacts/network-build/bin/PosRopa.Server/release/PosRopa.Server.dll
~~~

La cuenta del proceso necesita acceso a datos, imágenes, registros y destino de
respaldo. Limita el puerto a terminales autorizadas. El programa no registra un
servicio Windows ni instala certificados. Kestrel requiere un certificado para
HTTPS, según su [documentación oficial](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/kestrel/endpoints?view=aspnetcore-10.0).

La API comprueba HTTPS antes de leer credenciales. HTTP exige combinar Development,
PosServer__AllowLoopbackHttp=true, host y conexión remota de bucle local. Es una
excepción de ensayo en un equipo. Producción responde 426 por HTTP aunque esa
excepción esté configurada. No se confía en cabeceras de proxy reenviadas:
este perfil despliega TLS directamente en Kestrel.

## Abrir una terminal

~~~powershell
dotnet run --project src/PosRopa.Desktop/PosRopa.Desktop.csproj -c Release -- --server https://servidor-tienda:7443 --terminal GUID_DE_TERMINAL
~~~

RemoteWindow pide usuario y contraseña. PosHttpClient valida certificados, rechaza
URL con credenciales y no sigue redirecciones. La presentación recibe permisos
efectivos; el servidor autoriza otra vez cada caso. El cliente central ofrece
comercio e inventario. Respaldo y hardware central requieren configuración propia
y no aparecen como si ya estuvieran habilitados en esa terminal.

## Sesión y contrato

POST /api/login recibe username, password y terminalId. Devuelve token opaco,
vencimiento, perfil y sesión. Las rutas de datos requieren Authorization: Bearer.
El servidor conserva SHA256 del token, con máximo de ocho horas e inactividad
configurada. Reiniciar invalida los tokens. POST /api/logout revoca uno.
Hay límite de diez accesos por minuto/dirección y bloqueo persistido de cuenta.

[openapi.json](openapi.json) describe rutas y tipos generados desde la aplicación.
Incluye catálogo, inventario, compras, transferencias, venta/cotización, caja,
devoluciones, carritos, clientes, apartados, regalos, reportes y terminales.
No existe Setup, SQL remoto, selector de tipo ni descarga pública de la base.

Los importes *Minor son enteros de unidad menor: 100,00 con escala 2 es 10000.
Los enums usan enteros descritos por x-enumNames. Una venta de 100 con tarjeta 40
y efectivo recibido 80 lleva tarjeta aplicada 4000, efectivo aplicado 6000 y
recibido 8000. La cotización muestra total vigente antes de cobrar.

| HTTP | Significado |
| --- | --- |
| 400 | Formato o validación |
| 401 | Sesión ausente, bloqueada o vencida |
| 403 | Permiso, usuario, terminal o ámbito no autorizado |
| 409 | Conflicto de operación, versión, stock, saldo o política |
| 426 / 429 | HTTPS obligatorio / límite de peticiones |
| 500 / 503 | Consultar la operación antes de repetir una escritura |

El error incluye código y mensaje; un incidente inesperado añade UUID. No devuelve
pila, SQL, contraseña ni hash de acceso. Los registros de hosting no incluyen
cuerpos ni cabeceras de autorización.

## Respuesta perdida y reinicio

Antes del envío, la terminal escribe metadatos en
%LOCALAPPDATA%\PosRopa\network-pending-<terminal>.json: URI, GUID de usuario,
terminal, operación, ruta, SHA256 y fecha. No guarda carrito, datos personales,
tarjeta, contraseña ni token. Un mutex, temporal sincronizado y renombrado protegen
actualizaciones concurrentes.

Timeout, lectura fallida o 5xx conservan incertidumbre y muestran OperationId.
En la sesión se mantiene la petición congelada; antes de repetir se consulta
GET /api/operations/{id}, conservando ID y contenido. Cambiar el borrador mientras
esa operación siga incierta queda bloqueado. Un 401 al reintentar tampoco elimina
una incertidumbre anterior.

Tras autenticar de nuevo se consultan pendientes de esa URI, usuario y terminal.
Un resultado confirmado se reconoce y muestra su referencia; uno desconocido
permanece pendiente. Consultar operaciones pendientes repite la revisión.
No se reconstruye ni reenvía un cobro automáticamente desde metadatos. Si sigue
desconocido, conserva el ID y revisa el servidor antes de introducir otra venta
para el mismo cobro.

## Respaldo y migración

CentralBackupWorker revisa cada minuto el plan persistido. BackupCoordinator
valida al administrador autorizante y obtiene una concesión transaccional.
Después de crear y verificar ZIP aplica retención. Los fallos quedan correlacionados
en server-logs junto a la carpeta de la base.

Para cambiar de equipo: detener nuevos cobros, resolver incertidumbres, respaldar,
restaurar en carpeta nueva, migrar y comparar conteos e importes. Ensaya dos
terminales antes de abrir. Conserva el equipo anterior detenido y el ZIP como
punto de regreso; no fusiones bases que recibieron escrituras divergentes.

## Verificación

Las rutas de mantenimiento también están disponibles mediante el cliente tipado:
editar/desactivar proveedor, cancelar pendiente de compra, cancelar traslado y
cambiar condición de stock. La ficha del cliente reúne documentos de la sucursal,
apartados, saldos y puntos; los dos últimos se comparten en el negocio. Consultar
un saldo por código exacto permite ver su historia, sin listar todos los códigos.
Cancelar saldo, canjear puntos, revisar vencimientos y configurar la fidelización
usan las mismas autorizaciones y claves de operación que la aplicación local.

Los reportes ofrecen opciones de filtro, detalle de documento y cierres de caja.
El servicio comprueba de nuevo el permiso de costos antes de autorizar una
exportación. El contrato completo se genera desde las rutas y DTO reales en
openapi.json, incluyendo las listas y campos monetarios de estos recorridos.

~~~powershell
dotnet run --project tests/PosRopa.NetworkSmoke/PosRopa.NetworkSmoke.csproj -c Release --artifacts-path artifacts/network-build -- --server-dll artifacts/network-build/bin/PosRopa.Server/release/PosRopa.Server.dll
dotnet test tests/PosRopa.Tests/PosRopa.Tests.csproj -c Release --filter "FullyQualifiedName~HttpClientTests|FullyQualifiedName~RemoteJournalTests"
~~~

El ensayo crea datos y credenciales aleatorias, inicia sus procesos y no guarda
contraseñas. Verifica última unidad, saldo compartido, respuesta perdida, ID,
apartado, devolución, caja, reinicio y aislamiento. Emite resultado-red.json y
registros en una carpeta nueva de artifacts/network-smoke.

El proyecto `tests/PosRopa.AdvancedUiSmoke` también ofrece `--remote --server-dll`:
recorre las pantallas WPF contra un servidor real de ensayo. Usa una base ficticia,
diarios de operación aislados y captura formularios de compras multilínea,
clientes, reportes, impresión y autorizaciones. El modo normal del mismo programa
conserva la prueba de configuración avanzada local. Ambos se ejecutan en Windows;
la revisión de bindings y las capturas quedan junto al resultado JSON.

La evidencia usa HTTP de bucle local. Quedan por validar certificado real, cajas,
LAN de destino, apagado del equipo y periféricos. No se presenta esta prueba como
un despliegue HTTPS certificado de la tienda.
