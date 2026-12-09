# Respaldo y recuperación local

`DatabaseBackup`, en `src/PosRopa.Infrastructure/DatabaseBackup.cs`, crea respaldos consistentes mediante `Microsoft.Data.Sqlite.SqliteConnection.BackupDatabase`. La copia incluye transacciones confirmadas que aún estén en WAL. No se copian directamente la base activa ni sus archivos `-wal` y `-shm`.

## Actualizar sin perder usuarios y ventas

Una actualización del programa conserva la carpeta de datos existente. **No debes importar la base en cada actualización ni crear otra tienda**: instala la versión nueva y entra con tus cuentas habituales. Los ejecutables están separados de `data/posropa.db`, las imágenes y los respaldos. Las migraciones compatibles actualizan el esquema conservando los datos; no editan el archivo de origen de una recuperación.

Si ya elegiste otra carpeta mediante **Usar esta carpeta al iniciar**, los siguientes inicios normales siguen usando esa ubicación. La preferencia se guarda por usuario Windows en `%LOCALAPPDATA%/PosRopa/startup.json`, fuera del programa. Si esa carpeta deja de estar disponible, el POS informa el problema y no crea una tienda vacía como sustituto. Un inicio con `--data-dir` utiliza explícitamente la carpeta indicada.

## Importar la base existente del mismo POS

El apartado **Importar datos y respaldos**, visible en el menú y en Inicio para administradores con permisos de crear y restaurar respaldos, recupera una copia completa de **POS Ropa**. En la primera configuración también está disponible **Importar base existente**. No mezcla dos tiendas ni convierte bases de otros programas.

1. Selecciona un respaldo ZIP o una base `.db`/`.sqlite` compatible. Para trasladar una tienda que está funcionando, crea primero un respaldo ZIP consistente. La interfaz rechaza elegir como origen la propia base que está abierta; no copies su archivo activo a mano.
2. Pulsa **Inspeccionar archivo**. Se validan integridad, claves foráneas, migraciones y contenido. La vista previa muestra tienda, sucursal, versión del esquema, imágenes y cantidades de usuarios, ventas, clientes, variantes y movimientos, sin exponer sus datos personales. Si hace falta una migración, se aplica únicamente en una copia privada.
3. Para una base SQLite, las imágenes se buscan en la carpeta `images` junto a la instalación original; puedes elegir otra carpeta de imágenes. El ZIP ya las incluye. Una imagen referenciada ausente impide recuperar una copia incompleta.
4. Elige una carpeta local nueva o completamente vacía. Introduce las credenciales de **un administrador de la base de origen**; el administrador de una tienda diferente no sustituye ese acceso. La contraseña se comprueba sobre la copia privada, no se guarda en el formulario ni modifica el acceso del origen.
5. Pulsa **Recuperar copia en el destino** y confirma el origen y el destino mostrados. Si ya hay una tienda configurada y abierta, se crea antes un ZIP verificado en `safety-backups/antes-de-importar-<UTC>-<ID>.zip`. Se vuelven a comprobar permisos, huella y contenido del origen antes de publicar el destino. Si el origen cambió desde la vista previa, vuelve a inspeccionarlo.
6. La pantalla muestra la carpeta recuperada y el respaldo previo, si corresponde. **Abrir la copia recuperada** abre otra instancia con `--data-dir` y pide entrar con las cuentas existentes en esa copia. La instancia actual mantiene sus datos y permanece abierta.
7. Tras revisar la copia, pulsa **Usar esta carpeta al iniciar** si debe ser la base habitual. Esta es una elección independiente, con confirmación: los siguientes inicios normales y actualizaciones usarán la carpeta guardada. Importar o abrir una copia por sí solo no cambia esa preferencia.

La vista previa vence a los 30 minutos. Un destino con contenido nunca se sobrescribe. La fuente permanece intacta y los usuarios, tickets, saldos e identificadores originales se conservan. Los clientes remotos administran esta recuperación en el servidor donde reside la base; el formulario descrito corresponde a la aplicación local.

El formulario es una recuperación completa del mismo POS. La importación CSV/XLSX del catálogo, disponible en **Catálogo → Archivos**, carga prendas y variantes; no restaura usuarios, ventas ni toda la base.

## Contenido y creación

La API `Create(databasePath, imagesDirectory, destinationZip)` exige una base existente y un archivo ZIP nuevo. No sobrescribe archivos. El manifiesto registra versión de formato y esquema, UTC, longitud y SHA256 de cada archivo y conteo de filas por tabla. Incluye `data/posropa.db`, configuración almacenada en esa base y las imágenes referenciadas por el catálogo. Una imagen referenciada ausente impide publicar una copia incompleta. Las imágenes usan claves de contenido; no se admiten rutas externas ni vínculos del sistema de archivos.

SQLite proporciona una instantánea consistente de la base. Las imágenes del catálogo son archivos de contenido inmutable: se seleccionan a partir de las referencias de la instantánea. Se valida `integrity_check`, `foreign_key_check`, contenido del ZIP, hashes, esquema y conteos antes de publicar el archivo. El respaldo puede bloquear brevemente las escrituras durante la copia SQLite; debe ejecutarse fuera del hilo de la interfaz y cuando haya espacio suficiente para instantánea y ZIP temporales.

Una base SQLite íntegra por sí sola no es un respaldo POS válido. Crear,
inspeccionar y restaurar exigen migraciones POS consecutivas conocidas, nombres
y SHA256 de scripts coincidentes con los incrustados en la aplicación, y las
tablas obligatorias de esa versión. Se rechazan bases vacías o ajenas, esquemas
futuros, registros incompletos o alterados y tablas obligatorias ausentes. Las
versiones históricas conocidas se restauran sin migrar el origen; el programa
aplica la actualización compatible al abrir la copia recuperada.

El ZIP no está cifrado ni firmado. Contiene datos personales e información de acceso almacenada en la base. Guardarlo en una ubicación con acceso restringido y copiarlo a un segundo medio. Los hashes detectan corrupción, pero no autentican un archivo cuyo manifiesto también haya sido reemplazado. Los secretos DPAPI externos, instaladores y registros no se incluyen: los secretos deben volver a configurarse bajo el usuario Windows de destino.

El diario del proveedor simulado, `integrations/simulated-provider.db` dentro de la carpeta de datos, es una base independiente y **no se incluye en el ZIP**. Conserva por separado ese diario cuando una demostración tenga pagos o documentos externos pendientes; la restauración de la base POS no reconstruye el estado del proveedor. Para copiar ese diario como archivo, detener antes las instancias que lo utilizan y conservar sus archivos asociados que aún correspondan. En una integración real, el estado externo se consulta y concilia con el proveedor.

## Recuperación guiada en la interfaz local

En **Gestión → Respaldos y recuperación**, un operador autorizado puede crear una copia inmediata, guardar la programación y restaurar un ZIP en una carpeta nueva. La recuperación guiada hace lo siguiente:

1. Autoriza la restauración e inspecciona el ZIP elegido.
2. Autoriza y crea una copia consistente de la base activa en `safety-backups/antes-de-restaurar-<UTC>-<ID>.zip` dentro de la carpeta de datos actual.
3. Vuelve a comprobar la autorización de restauración y recupera el ZIP en el destino inexistente o vacío.
4. Muestra la carpeta recuperada y la copia previa. La carpeta activa sigue siendo la actual; cerrar las instancias del POS antes de iniciar con la recuperada.

La copia inmediata requiere `respaldos.crear`. La recuperación guiada requiere también `respaldos.restaurar` y permiso para crear la copia previa; el administrador inicial dispone de ellos. Las autorizaciones dejan registro de actor y acción. Si falla la inspección o la copia previa, la secuencia no restaura sobre el destino.

## Restauración sin sobrescritura y cambio de carpeta

1. Conservar la instalación y la copia de origen. Para cambiar la carpeta activa, cerrar antes las instancias del POS.
2. Ejecutar `Inspect(archivePath)` para comprobar el respaldo. Se rechazan archivos desconocidos, rutas relativas peligrosas, rutas absolutas, nombres duplicados, vínculos y discrepancias del manifiesto.
3. Ejecutar `RestoreOffline(archivePath, emptyDestinationDirectory)` indicando una carpeta inexistente o completamente vacía. La operación extrae y comprueba en una carpeta temporal del mismo volumen y publica por cambio de nombre. Nunca reemplaza la base activa ni un destino con contenido.
4. Iniciar una instancia con la nueva carpeta de datos. En la aplicación instalada:

```powershell
& "$env:LOCALAPPDATA\Programs\PosRopa\PosRopa.exe" --data-dir "C:\POSRecuperado"
```

Desde el código fuente:

```powershell
dotnet run --project src/PosRopa.Desktop/PosRopa.Desktop.csproj --configuration Release -- --data-dir "C:\POSRecuperado"
```

5. Comprobar usuarios, configuración, catálogo e imágenes; después, ventas, turnos, documentos y existencias que haya en esa copia. Conservar los conteos del manifiesto como evidencia. Volver a configurar los periféricos y secretos externos necesarios.

La restauración admite hasta 8 GB expandidos y 10.000 imágenes; cada imagen tiene un límite de 10 MB. No hay una operación para reemplazar en caliente una base abierta. La aplicación aplica las migraciones compatibles al abrir la carpeta recuperada; conservar el ZIP y usar una versión compatible con su esquema. Los clientes remotos deben solicitar el mantenimiento al operador del servidor, donde están la base y las imágenes.

## Retención y programación

`SaveBackupPlan` guarda activación, directorio, intervalo entre 1 y 8760 horas y retención entre 1 y 3650 copias. Requiere `respaldos.crear` y `configuracion.administrar`; registra quién autorizó el plan. Al guardarlo, la siguiente ejecución queda pendiente desde ese momento. La interfaz local permite editar esos campos.

`BackupCoordinator` comprueba el vencimiento cada minuto mientras la aplicación de escritorio está abierta en modo normal. El servidor ejecuta la misma comprobación en `CentralBackupWorker` mientras su proceso está activo. El plan exige que su autorizador siga activo y conserve permisos de respaldo y configuración. Una concesión transaccional adelanta el próximo vencimiento antes de crear la copia, evitando que dos coordinadores que comparten esa base tomen el mismo vencimiento.

Tras crear y verificar el ZIP, aplica retención y audita el resultado bajo el autorizador del plan. Ante un fallo, registra el error y deja el próximo intento para quince minutos después. El proceso debe seguir abierto para realizarlo. No se instala una tarea de Windows ni se enciende el equipo: con aplicación o servidor detenidos no hay ejecución automática; al volver a abrir, el coordinador comprueba si existe un vencimiento pendiente. No es un horario exacto ni un servicio de respaldo independiente.

`ApplyRetention(directory, keepCount)` ordena copias verificadas por UTC del manifiesto. Solo elimina respaldos válidos que exceden la cantidad elegida; ignora ZIP ajenos, corruptos o incompletos y devuelve sus rutas. La retención se aplica al directorio elegido, por lo que debe reservarse para el conjunto de copias cuya conservación se desea administrar. Mantener siempre al menos una copia, crear la nueva antes de aplicar retención y conservar otra copia fuera de ese directorio.

Antes de programar una ubicación de red, verificar acceso bajo la cuenta Windows que ejecuta la aplicación o servidor y espacio libre. No usar un archivo SQLite compartido como sustituto de la base central.

## Pruebas y límites

```powershell
dotnet test tests/PosRopa.Tests/PosRopa.Tests.csproj --configuration Release --filter FullyQualifiedName~InfrastructureOperationsTests
```

Las pruebas de infraestructura crean una base WAL con conexión abierta, respaldan y restauran datos confirmados e imágenes, rechazan alteración de payload y rutas `../`, impiden sobrescrituras y comprueban retención sin borrar ZIP ajenos. Las pruebas de entrega cubren autorización y vencimiento de la programación; el ensayo de interfaz ejercita respaldo y recuperación aislados. Los resultados vigentes se mantienen en [Pruebas y validación](PRUEBAS_Y_VALIDACION.md) y [Estado de entrega](ESTADO.md).

Las pruebas de importación del mismo POS comprueban SQLite con WAL abierto, ZIP, imágenes, esquemas históricos, rechazo de archivos ajenos, origen modificado, destino ocupado y autenticación de un administrador del origen sobre una copia. El recorrido WPF añade vista previa, contraseña incorrecta sin publicar el destino, respaldo de la tienda abierta, primer inicio y preferencia explícita de carpeta usando exclusivamente directorios ficticios de ensayo.

La validación realizada no certifica un dispositivo externo, continuidad con el equipo apagado, recuperación de un proveedor real ni una copia PostgreSQL. Ensayar periódicamente una recuperación en una carpeta aislada y comprobar los documentos importantes de la tienda antes de necesitarla.

Referencia primaria: [Microsoft.Data.Sqlite: Online backup](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/backup).
