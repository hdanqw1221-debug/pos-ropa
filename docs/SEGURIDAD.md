# Seguridad — 0.5.0

## Acceso y contraseñas

El operador crea el administrador en el asistente. No hay credenciales fijas,
contraseñas en archivos de ejemplo ni recuperación mediante una clave universal.
Usuario se normaliza con Trim + ToLowerInvariant y admite ASCII de 3–40 caracteres
con letras, números, punto, guion y guion bajo. La contraseña no se recorta ni
normaliza: admite 12–128 caracteres, excepto cadenas solo de espacios.

`Pbkdf2PasswordHasher` usa PBKDF2-SHA256 con 600.000 iteraciones, sal aleatoria
individual de 32 bytes y hash de 32 bytes. El formato incluye algoritmo, versión
y coste. La verificación usa comparación de tiempo constante y falla de forma
controlada ante un formato corrupto. Usuarios inexistentes ejecutan una derivación
equivalente. Se limita el coste aceptado de un hash a 2.000.000 para no ejecutar
un coste arbitrario desde una credencial dañada. El aumento de coste con rehash
automático aún no está implementado; cualquier cambio debe versionar la política.

Cinco intentos fallidos bloquean la cuenta durante 15 minutos UTC. Contador y
fecha de bloqueo persisten entre reinicios y se actualizan bajo una transacción
de escritura. Intentar acceder durante el bloqueo no prolonga indefinidamente la
fecha. Después de expirar, una contraseña correcta reinicia el contador.
El mensaje no distingue usuario inexistente, inactivo, bloqueado o clave inválida.

## Autorización

| Rol | Acciones actuales |
| --- | --- |
| Administrador | Todos los permisos, incluidas configuración, restauración, auditoría e integraciones |
| Supervisor | Venta, descuentos, devoluciones/cambios, caja, inventario, clientes, reportes y costos; no administra usuarios ni integraciones |
| Cajero | Venta, clientes/apartados, consulta de catálogo sin costos y conteo/cierre de su turno |
| Inventario | Catálogo, archivos, etiquetas, costos, compras, inventario y conteos físicos |

Los nombres estables de todas las acciones están en `Domain/Access.cs` y la
asignación inicial en `001_Initial.sql` y `006_CommercePermissions.sql`. La prueba
`DatabaseRolePermissionsMatchTheDomainPolicy` evita divergencias entre ambas.
Esta versión no ofrece edición de permisos o rol de una cuenta existente.

`PosService.Require` consulta usuario activo, marca de seguridad y permiso dentro
de la unidad de trabajo. No acepta un rol suministrado por la pantalla. Desactivar
una cuenta o cambiar la contraseña invalida sesiones anteriores. El último
administrador activo no se puede desactivar, incluso con dos instancias concurrentes.

La sesión vive únicamente en memoria; reiniciar exige autenticación. Ctrl+L,
eventos de sesión/suspensión de Windows y la inactividad protegen la pantalla.
Los casos de uso comprueban inactividad aunque aún no haya ocurrido el tick WPF.
Los campos de contraseña se limpian al bloquear o completar flujos. La contraseña
se usa temporalmente como string en memoria del proceso; no se promete borrado
inmediato de las cadenas administradas ni protección frente a lectura de memoria.

## Secretos, base local y auditoría

`WindowsSecretStore` ofrece DPAPI `CurrentUser`: el texto se protege antes de
escribir y se valida el identificador de archivo. El adaptador está probado en
Windows; aún no hay conectores ni secretos reales que lo consuman. Copiar estos
archivos a otro usuario/equipo no garantiza poder descifrarlos; se deberán volver
a configurar las integraciones al migrar una instalación.

La base SQLite no está cifrada. La instalación se sitúa bajo el perfil local de
Windows y requiere una cuenta del sistema apropiada. Quien pueda editar la base
o ejecutar código con acceso a ella puede modificar roles y hashes; los permisos
de aplicación no sustituyen el control de archivos de Windows. `SqlitePosStore`
rechaza rutas UNC y unidades de red antes de crear o abrir la base operativa;
los destinos de respaldo permanecen independientes.

Alta, cambios de estado, configuración, contraseña, accesos y bloqueos manuales/
Windows registran actor, UTC, sucursal, caja, operación y referencia. El bloqueo
por inactividad se aplica en memoria; esta entrega no registra un evento persistente
por cada vencimiento automático. No se almacenan contraseñas, hashes ni secretos
en auditoría. La referencia de auditoría es un ID y no contiene el formulario.
La auditoría local no tiene una firma de integridad resistente a edición de archivos.

`DiagnosticLog` guarda tipo y stack de errores inesperados con UUID, sin mensaje
de excepción ni entradas. La interfaz muestra el UUID. No se introducen datos de
tarjeta ni credenciales bancarias en esta entrega.

## Protección de catálogo en fase 02

La consulta requiere permiso de venta o administración de catálogo. Los costos
son anulables en el DTO y nunca se completan para un cajero. Crear matriz, editar
costos, importar o exportar exige ambos permisos catalogo.administrar y
costos.consultar. Editar metadatos, archivar y preparar etiquetas requiere catálogo.

Las vistas previas privadas se asocian a actor y marca de seguridad; el bloqueo y
la salida invalidan los planes pendientes. Confirmar vuelve a autorizar dentro de
la transacción y comprueba revisión y moneda. Un token confirmado solo devuelve
su resultado a su actor autorizado. No se guardan archivos completos ni sus filas
en auditoría; se registra token y cantidades.

XLSX no admite fórmulas ni identificadores numéricos, y se limita el tamaño antes
de abrirlo. La exportación XLSX usa strings sin fórmulas; el CSV con texto que
podría ejecutar una fórmula al abrirse en Excel exige utilizar XLSX. Las imágenes
se referencian mediante claves locales validadas y nunca mediante rutas de una celda.

## Recuperación de acceso

Si una cuenta está bloqueada por intentos, espera 15 minutos. Un administrador
activo puede reactivar una cuenta desactivada con motivo. La activación no cambia
su contraseña ni borra un bloqueo de intentos vigente. Quien conoce su contraseña
puede cambiarla en Mi contraseña.

Para una instalación operativa conviene crear un segundo administrador custodiado
por otra persona autorizada. Si una persona pierde su contraseña, un administrador
puede crearle otra cuenta y desactivar la anterior, conservando sus documentos.
No existe todavía un caso de uso para restablecer contraseñas ajenas.

Si se pierden todas las credenciales de administrador, esta versión no ofrece
un desbloqueo automático. Conserva la carpeta completa de datos y solicita una
recuperación supervisada; no borres ni edites la base para reiniciar el asistente.
La restauración guiada está disponible con respaldos.restaurar desde una sesión
autorizada y crea una carpeta nueva, con copia previa de la instalación actual.
Restaurar no elimina la necesidad de conocer una credencial de esa copia. Si se
pierden todas las credenciales, no se incorpora una contraseña universal ni se
borra la base: conserva archivos y respaldos para recuperación supervisada.

## Operación comercial y modo central

Los permisos se vuelven a consultar dentro de la transacción. Venta, pagos,
inventario, caja, saldos y resultado idempotente se confirman juntos. Los costos se ocultan en catálogo, cotizaciones, tickets de aplicación, apartados,
reportes, detalles de documento y resultados recuperados; la exportación de
informes con costos revalida el permiso en el servicio y en el servidor antes
de generar el archivo. La aprobación de cierres (`ApproveAndCloseShift`) exige
`caja.mover` y `caja.cerrar`, valida caja/sucursal y que el conteo pertenezca
al cajero dueño del turno y conserve la revisión actual del libro de caja. Una
clave de operación ajena o de otra sucursal se rechaza aunque el mismo
administrador tenga acceso a ambas terminales; además, las reservas de `OperationId`
entre inventario, ventas y pagos integrados son mutuamente excluyentes.

Las terminales adicionales requieren asignación de usuario; el administrador
puede prepararlas. El servidor expone casos de uso finitos y exige HTTPS. Los
bearer aleatorios se conservan solo en memoria y sus claves se indexan por hash;
caducan por inactividad y tiempo absoluto. Reiniciar el servidor exige nuevo
inicio de sesión. El cliente no ignora errores de certificado ni realiza cobros
contra una copia local al perder el servidor.

El diario de incertidumbres del cliente contiene IDs, ruta, huella y alcance
servidor/usuario/terminal. No contiene la petición, contraseña ni bearer. Una
respuesta 401 posterior no elimina una escritura incierta anterior. Consultar
sin resultado no autoriza a emitir otro identificador de cobro.

No se almacenan PAN/CVV. Las referencias manuales de tarjeta rechazan secuencias
con apariencia de PAN válido; los adaptadores integrados validan sus referencias
y no aceptan datos de tarjeta. Los simuladores se bloquean fuera del perfil demo.

Los ZIP de respaldo contienen datos personales y hashes de acceso, sin cifrado.
Su destino necesita permisos adecuados del sistema. Se verifican estructura,
hashes, integridad y claves foráneas; una restauración nunca sustituye una base
abierta. Los planes automáticos solo se ejecutan mientras su autorizador siga
activo y conserve permisos de respaldo y configuración.

La importación 0.5.0 comprueba la cuenta administradora de la base de origen
sobre una copia privada. En una tienda ya configurada exige además un
administrador actual con permisos de respaldo y restauración, revalidados al
actuar. No modifica usuarios ni contraseñas del origen; publica únicamente en una
carpeta nueva o vacía. La huella de la vista previa impide confirmar un archivo
que haya cambiado después de inspeccionarlo. No mezcla tiendas ni admite SQL de
otro programa. Las credenciales introducidas no se incluyen en logs o preferencias.

`startup.json` solo contiene la carpeta local elegida explícitamente; no contiene
contraseñas ni tokens. Una ubicación ausente o inválida detiene el inicio normal
sin sustituirla por una base vacía. El perfil sin datáfono se revalida en el caso
de uso de cada nuevo cobro y no elimina el historial de medios anteriores.

Ventas, devoluciones, caja, conteos e historiales monetarios tienen protección
de inmutabilidad mediante triggers. Esto protege errores de aplicación, sin
afirmar resistencia frente a un administrador del sistema que edite archivos.

La documentación de la API criptográfica utilizada está en
[PBKDF2 de .NET](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.rfc2898derivebytes.pbkdf2?view=net-10.0).
