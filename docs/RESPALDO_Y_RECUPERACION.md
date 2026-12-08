# Respaldo y recuperación local

`DatabaseBackup`, en `src/PosRopa.Infrastructure/DatabaseBackup.cs`, crea respaldos consistentes mediante `Microsoft.Data.Sqlite.SqliteConnection.BackupDatabase`. La copia incluye transacciones confirmadas que aún estén en WAL. No se copian directamente la base activa ni sus archivos `-wal` y `-shm`.

## Contenido y creación

La API `Create(databasePath, imagesDirectory, destinationZip)` exige una base existente y un archivo ZIP nuevo. No sobrescribe archivos. El manifiesto registra versión de formato y esquema, UTC, longitud y SHA256 de cada archivo y conteo de filas por tabla. Incluye `data/posropa.db`, configuración almacenada en esa base y las imágenes referenciadas por el catálogo. Una imagen referenciada ausente impide publicar una copia incompleta. Las imágenes usan claves de contenido; no se admiten rutas externas ni vínculos del sistema de archivos.

SQLite proporciona una instantánea consistente de la base. Las imágenes del catálogo son archivos de contenido inmutable: se seleccionan a partir de las referencias de la instantánea. Se valida `integrity_check`, `foreign_key_check`, contenido del ZIP, hashes, esquema y conteos antes de publicar el archivo. El respaldo puede bloquear brevemente las escrituras durante la copia SQLite; debe ejecutarse fuera del hilo de la interfaz y cuando haya espacio suficiente para instantánea y ZIP temporales.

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

La validación realizada no certifica un dispositivo externo, continuidad con el equipo apagado, recuperación de un proveedor real ni una copia PostgreSQL. Ensayar periódicamente una recuperación en una carpeta aislada y comprobar los documentos importantes de la tienda antes de necesitarla.

Referencia primaria: [Microsoft.Data.Sqlite: Online backup](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/backup).
