# Instalación y actualización

El instalador de escritorio se genera con `scripts/build-installer.ps1` y el guion `installer/PosRopa.iss`. El paquete es para Windows x64, por usuario, e incluye el runtime .NET y Windows Desktop 10.0.11. La aplicación instalada se ejecuta directamente mediante `PosRopa.exe`; no necesita el SDK de desarrollo ni descargar paquetes al cobrar sin conexión.

## Construir el paquete

El equipo de construcción necesita Windows x64, PowerShell, el SDK fijado en `global.json` y conexión para restaurar dependencias y obtener el compilador la primera vez. Desde la raíz:

```powershell
powershell -NoProfile -File scripts/build-installer.ps1 -PrepareToolsOnly
powershell -NoProfile -File scripts/build-installer.ps1
```

El primer comando descarga Inno Setup 6.7.3 desde su [publicación oficial](https://github.com/jrsoftware/issrc/releases/tag/is-6_7_3), valida SHA256 y firma Authenticode de Pyrsys B.V., y lo instala por usuario en `artifacts/tools/InnoSetup`. El instalador de esa herramienta se ejecuta en modo silencioso, sin reinicio y con destino explícito. No instala POS Ropa en el perfil habitual durante la construcción.

```text
SHA256 Inno Setup 6.7.3:
9C73C3BAE7ED48D44112A0F48E66742C00090BDB5BEF71D9D3C056C66E97B732
```

El segundo comando publica la aplicación completa sin recorte de ensamblados a `artifacts/release/app-0.5.0`, usando objetos de construcción aislados en `artifacts/build-installer`. Antes de publicar limpia solamente el payload autorizado dentro de `artifacts/release`, para no conservar ensamblados retirados. Si está en uso, detiene la publicación sin cerrar el POS. El compilador incorpora ejecutables, bibliotecas, documentación y plantillas de `samples`.

La versión se toma de `Directory.Build.props`. Para la versión 0.5.0 el resultado es `artifacts/release/PosRopa-0.5.0-win-x64-Setup.exe`, acompañado por un JSON con versión, runtime, fuente del compilador, fecha UTC y SHA256 del paquete y ejecutable. Se puede fijar `-Version` y reutilizar un payload ya construido con `-SkipPublish`; `-AppId` se reserva para paquetes aislados de ensayo. Los [parámetros oficiales de ISCC](https://jrsoftware.org/inno-setup/documentation/topic_compilercmdline.htm) documentan la compilación del guion.

El procedimiento y dependencias están fijados para repetir la construcción. No se afirma que dos empaquetados tengan bytes idénticos: metadatos y fechas del instalador pueden cambiar. El instalador generado actualmente no tiene firma Authenticode de POS Ropa; el JSON publica una huella de integridad, y no reemplaza un certificado del editor.

## Instalar y abrir

Ejecuta el paquete como el usuario que utilizará el POS. La instalación utiliza `PrivilegesRequired=lowest`, por lo que no solicita elevación, conforme a la [documentación de Inno Setup](https://jrsoftware.org/inno-setup/documentation/topic_setup_privilegesrequired.htm). El destino predeterminado es:

```text
%LOCALAPPDATA%\Programs\PosRopa
```

El acceso directo del menú Inicio ejecuta `PosRopa.exe`. El acceso de escritorio es opcional. Al abrir por primera vez, configura la tienda y crea el administrador: el paquete no incorpora una contraseña compartida. La opción de abrir al finalizar es voluntaria y se omite en instalación silenciosa.

Los datos se guardan en una ubicación independiente:

| Contenido | Ruta predeterminada |
|---|---|
| Base SQLite | `%LOCALAPPDATA%\PosRopa\data\posropa.db` |
| Imágenes | `%LOCALAPPDATA%\PosRopa\images` |
| Registros técnicos | `%LOCALAPPDATA%\PosRopa\logs` |
| Binarios y manuales | `%LOCALAPPDATA%\Programs\PosRopa` |
| Respaldos | Destino que configure el administrador; conservar también una copia fuera del equipo. |

Para una instalación aislada manual, inicia el ejecutable con `--data-dir "C:\Ruta\DatosDeEnsayo"`. El modo `--smoke-test` siempre crea su propia carpeta de datos de demostración dentro de la evidencia, incluso si se proporcionó `--data-dir`; protege la instalación del operador frente a una ejecución accidental del ensayo.

El guion establece Windows 10 de compilación 17763 como mínimo de instalación y arquitectura x64 compatible. Esto delimita el paquete, no certifica todas las ediciones de Windows que cumplan ese número. La matriz de evidencia debe indicar el sistema que efectivamente se ensayó.

## Actualizar y recuperar

No es necesario importar la base para actualizar: conserva el usuario Windows,
instala la nueva versión y abre el mismo acceso directo. La base y
`%LOCALAPPDATA%\PosRopa\startup.json` permanecen fuera de los binarios. Si elegiste
otra carpeta desde **Importar datos y respaldos → Usar esta carpeta al iniciar**,
los siguientes accesos la respetan. La recuperación completa y el cambio de equipo
se explican en [Actualizar sin perder datos](ACTUALIZAR_SIN_PERDER_DATOS.md).

Antes de actualizar, crea un respaldo verificable desde **Operación** o el procedimiento de [Respaldo y recuperación](RESPALDO_Y_RECUPERACION.md), y cierra las instancias de esta instalación. Ejecuta la nueva versión con el mismo AppId y destino. El instalador no cierra automáticamente aplicaciones ni reinicia el equipo; si hay archivos bloqueados, resuelve ese bloqueo y repite sin eliminar datos.

Los binarios se reemplazan dentro del directorio de programa. La base e imágenes están fuera de él y se conservan. Al abrir, `SqlitePosStore.Migrate` aplica migraciones conocidas en una transacción y comprueba las huellas de las ya aplicadas; rechaza versiones futuras, migraciones alteradas y retrocesos. Conservar una copia del instalador previo no permite abrir una base más nueva con ese programa: para volver se necesita una restauración probada del respaldo compatible en otra carpeta.

La política comercial y datos de conexión deben revisarse después de actualizar. Una actualización del cliente de red no instala automáticamente el servidor central; el despliegue de red se describe en [Modo red](MODO_RED.md).

## Desinstalar

Desinstala desde la lista de aplicaciones del mismo usuario o ejecuta `unins000.exe` en el directorio de programa. El guion no contiene reglas para eliminar base, imágenes, registros ni respaldos. Desinstalar conserva `%LOCALAPPDATA%\PosRopa`; reinstalar puede continuar con esos datos si la versión del programa es compatible. La eliminación definitiva de datos es una operación independiente y explícita de la empresa.

No ejecutes el desinstalador de una prueba sobre la instalación habitual ni borres su registro manualmente. Inno Setup identifica actualizaciones y registro de desinstalación por [AppId](https://jrsoftware.org/inno-setup/documentation/topic_setup_appid.htm), por eso los ensayos usan un AppId distinto además de otro directorio.

## Ensayo reproducible del instalador

Con el payload final ya publicado:

```powershell
powershell -NoProfile -File scripts/test-installer.ps1
```

El script crea `artifacts/install-test-<GUID>` y un AppId exclusivo. Compila paquetes de prueba a partir de la versión de `Directory.Build.props` (`0.5.0` y `0.5.1`) con el mismo payload para ensayar el cambio de versión del instalador, sin instalar en el destino habitual. Instala silenciosamente, comprueba ejecutable y registro propios, ejecuta el ensayo WPF de la aplicación instalada y guarda una copia de su base ya cerrada. Después actualiza, comprueba que base y copia conservan SHA256, ejecuta otro ensayo WPF y desinstala. Al terminar comprueba que el ejecutable y registro propios desaparecieron y que los datos se conservaron.

La evidencia queda en `installer-results.json`, `install.log`, `update.log`, `uninstall.log` y las dos carpetas de ensayo WPF. El script no borra la evidencia ni mata la aplicación que el operador tenga abierta en otra ruta. Un fallo conserva las rutas y explica qué instalación de prueba quedó pendiente de desinstalar.

La prueba demuestra instalación por usuario, ejecución del runtime incluido, actualización del registro y conservación de datos al actualizar y desinstalar. Usa dos versiones de paquete con el mismo payload; la migración entre esquemas reales se verifica aparte en la suite de integración. Todavía se requiere un ensayo en una máquina Windows limpia sin SDK, así como lector, impresora y cajón físicos. Ejecutar el paquete completo en el equipo de desarrollo no sustituye esas pruebas.

El 9 de diciembre de 2026 el ensayo aislado de la versión `0.5.0` aprobó **16 verificaciones** de instalación, actualización y desinstalación, además de dos ejecuciones WPF de **126 comprobaciones** aprobadas de la aplicación instalada. La evidencia está en `artifacts/install-test-40ffcb0d59aa4a54882765103490069e/installer-results.json` y las subcarpetas `smoke-initial` y `smoke-updated`. Se verificó la retención por SHA256 de la base propia, su copia y el resultado del primer ensayo después de actualizar y desinstalar. La instalación de prueba y su registro quedaron retirados, conservando los datos y registros del ensayo.

## Fuentes de las opciones silenciosas

`/VERYSILENT`, `/SUPPRESSMSGBOXES`, `/NORESTART`, `/NOICONS`, `/DIR`, `/LOG` y opciones para evitar cerrar aplicaciones siguen la [referencia oficial de instalación](https://jrsoftware.org/inno-setup/documentation/topic_setupcmdline.htm). `CloseApplications=no` evita que el paquete cierre procesos durante una instalación silenciosa, según la [documentación oficial del cierre de aplicaciones](https://jrsoftware.org/inno-setup/documentation/topic_setup_closeapplications.htm).
