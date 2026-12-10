# POS Ropa

POS de escritorio en español para Windows, WPF / .NET 10 y SQLite. Versión
**0.6.0**: alta rápida de productos con stock, entrada por escáner USB, perfil térmico de 58 mm, recuperación de datos, compras, ventas, caja, devoluciones,
cambios, clientes, apartados, regalos, reportes y operación mediante servidor central.
Los permisos se comprueban en los casos de uso. Los cobros, saldos y movimientos de
stock se confirman juntos y conservan un identificador para recuperar reintentos.

[Repositorio privado](https://github.com/hdanqw1221-debug/pos-ropa) ·
[Descargar instalador](https://github.com/hdanqw1221-debug/pos-ropa/releases/tag/v0.6.0)

El país, la moneda y las políticas iniciales son de demostración. Los adaptadores
bancarios y fiscales incluidos son simuladores; su activación en un comercio real
requiere proveedor y validación propios. El [estado de entrega](docs/ESTADO.md)
distingue pruebas automáticas, instalación y comprobaciones físicas pendientes.

## Abrir el programa

Haz doble clic en **Iniciar_POS.cmd**. El lanzador usa la publicación disponible
en artifacts/release/app-0.6.0; si falta, compila en una carpeta de desarrollo aislada.
El instalador reproducible se genera con:

~~~powershell
powershell -NoProfile -File scripts/build-installer.ps1
~~~

Resultado: artifacts/release/PosRopa-0.6.0-win-x64-Setup.exe. Instala por usuario,
incluye el runtime y conserva los datos al actualizar o desinstalar. Consulta
[instalación y actualización](docs/INSTALACION_Y_ACTUALIZACION.md).

En el primer inicio, crea la tienda y tu administrador con contraseña de 12–128
caracteres. No hay credenciales predeterminadas. Mostrador y Bodega se crean sin
stock. La base habitual está en %LOCALAPPDATA%/PosRopa/data/posropa.db, las
imágenes en images y los errores técnicos en logs, fuera de los binarios.

## Actualizar sin perder usuarios ni ventas

Instala la nueva versión sobre la instalación anterior y abre el mismo acceso
directo con el mismo usuario de Windows. La base queda fuera de los binarios:
**no necesitas importarla en cada actualización**. Antes de actualizar, crea una
copia ZIP verificada y termina las operaciones pendientes.

**Importar datos y respaldos**, en el menú y en el primer inicio, permite recuperar
un ZIP o una base `.db` de este mismo POS en una carpeta nueva. Muestra el contenido,
exige el administrador del origen y conserva usuarios, ventas, stock y saldos.
**Usar esta carpeta al iniciar** guarda la ubicación para los siguientes accesos y
actualizaciones. Nunca reemplaza una base abierta ni mezcla tiendas.

En **Gestión operativa → Preparar producción** puedes respaldar y activar el perfil
de una caja local, efectivo y ticket comercial sin datáfono. La transferencia es
opcional; tarjetas e integración bancaria quedan deshabilitadas para nuevos cobros.
No se borran datos existentes. Consulta [actualización y recuperación](docs/ACTUALIZAR_SIN_PERDER_DATOS.md)
y [preparación de la caja](docs/PRODUCCION_LOCAL.md).

## Primer recorrido

Para una sola prenda usa **Productos y stock → + Agregar producto**: nombre,
precio, costo, código escaneado o generado y unidades iniciales se guardan juntos.
**Ingresar existencias por escáner** permite sumar unidades de una prenda existente.
La configuración incluye **Preparar XPOS S37 USB** y un selector de cola para
**T150 USB de 58 mm**, con prueba y corte desactivado. Consulta la
[guía sencilla de productos y equipos USB](docs/PRODUCTOS_Y_EQUIPOS_USB.md).

1. En **Catálogo → Archivos**, previsualiza y confirma la plantilla de seis
   variantes, o crea tu matriz de tallas y colores.
2. En **Operación de tienda → Inventario**, registra la existencia inicial con
   cantidad, costo y motivo. **Compras y stock** permite administrar proveedores,
   pedidos de varias prendas, recepciones parciales, devoluciones y traslados.
3. En **Caja**, abre un turno con su fondo inicial (el esperado y la diferencia no se
   filtran en la barra superior de Ventas). En **Ventas (POS)** (`SalesPosControl`),
   usa F2 para enfocar búsqueda/escáner, F5 para actualizar o haz clic en una prenda
   para elegir talla y color; pulsa **Cobrar · F8** para abrir el diálogo de cobro
   dedicado (`PaymentDialog`) donde se elige efectivo, tarjeta manual, transferencia,
   bono/saldo o pago mixto y se confirma explícitamente.
4. Los pagos distinguen importe aplicado, efectivo recibido y cambio. Una venta
   de 100 con tarjeta 40 y efectivo recibido 80 registra cambio 20 y efectivo neto 60.
   Los descuentos por encima de rol o tope admiten modal de autorización de supervisor
   sin persistir contraseñas.
5. Usa **Historial y cambios** (`SalesHistoryControl`) para buscar tickets, reimprimir
   copias sin cobrar ni abrir cajón, registrar devoluciones históricas parciales/totales
   o ejecutar cambios de talla/color atómicos. Usa **Gestión de clientes** y **Reportes detallados**
   para apartados, regalos y exportaciones.
6. En **Caja y arqueo** (`CashRegisterControl`), separa medios electrónicos de efectivo,
   registra ingresos/retiros con confirmación, realiza el conteo ciego por denominación
   (distinguiendo `0` confirmado de `Pendiente de conteo`) y gestiona cierres o copias.
   **Gestión operativa → Impresora y lector HID** configura impresora térmica, prefijo/sufijo
   HID y diagnóstico sin mezclar controles técnicos en Ventas.

Ctrl+L protege la sesión. Los usuarios tienen permisos por rol y no reciben costos
sin autorización. Los carritos suspendidos no reservan existencias; los apartados sí.

## Compilar y comprobar

Requiere Windows x64 y SDK .NET 10.0.400 o un parche compatible con global.json.
NuGet se utiliza al restaurar dependencias. El modo local publicado funciona sin
internet. El entorno probado y las limitaciones están en [validación](docs/PRUEBAS_Y_VALIDACION.md).

~~~powershell
dotnet restore PosRopa.sln --locked-mode --artifacts-path artifacts/dev
dotnet build PosRopa.sln -c Release --no-restore --artifacts-path artifacts/dev
dotnet test tests/PosRopa.Tests -c Release --no-build --artifacts-path artifacts/dev
powershell -NoProfile -File scripts/verify.ps1 -IncludeUi -IncludeNetwork -IncludePerformance
~~~

La verificación genera TRX y evidencias aisladas en artifacts. Nunca usa la
base de la tienda ni registra las contraseñas aleatorias de los ensayos.

~~~powershell
dotnet run --project src/PosRopa.Desktop -c Release --artifacts-path artifacts/dev -- --data-dir "C:\Ruta\POS Demo"
~~~

El modo central usa un servidor ASP.NET Core y SQLite en el disco local del
servidor. Cada cliente habla por HTTPS y no abre una copia local para cobrar al
perder conexión. Se conserva la operación pendiente y se consulta al reconectar.

~~~powershell
.\artifacts\release\app\PosRopa.exe --server "https://servidor-tienda:7443" --terminal "GUID-DE-TERMINAL-REGISTRADA"
~~~

Preparación del servidor, certificados, registro de terminales, migración ensayada,
OpenAPI y recuperación: [modo de red](docs/MODO_RED.md).

## Manuales y contratos

El repositorio puede editarse desde GitHub o desde un entorno de desarrollo en
la nube. El archivo AGENTS.md explica las reglas del proyecto. Cada push y pull
request ejecuta `.github/workflows/windows-ci.yml` en Windows para compilar WPF
y comprobar la suite; un entorno Linux no ejecuta la aplicación de escritorio.
Los resultados TRX se descargan desde la ejecución de Actions. Los datos de tienda,
credenciales, respaldos y binarios de desarrollo quedan fuera de Git.

- [Manual de usuario](docs/MANUAL_DE_USUARIO.md), [configuración](docs/CONFIGURACION.md),
  [seguridad](docs/SEGURIDAD.md) y [respaldos](docs/RESPALDO_Y_RECUPERACION.md).
- [Catálogo](docs/CATALOGO_E_IMPORTACION.md), [inventario y compras](docs/INVENTARIO_Y_COMPRAS.md),
  [venta](docs/REGLAS_DE_VENTA.md), [periféricos](docs/PERIFERICOS.md),
  [caja](docs/CAJA_Y_ARQUEO.md), [cambios y devoluciones](docs/CAMBIOS_Y_DEVOLUCIONES.md),
  [clientes y saldos](docs/CLIENTES_Y_SALDOS.md), [reportes](docs/REPORTES_Y_CONCILIACION.md)
  e [integraciones](docs/INTEGRACIONES.md).
- [Arquitectura](docs/ARQUITECTURA.md), [modelo de datos](docs/MODELO_DATOS.md),
  [contratos](docs/CONTRATOS_DE_CODIGO.md), [decisiones](docs/decisiones/),
  [trazabilidad](docs/TRAZABILIDAD.md), [estado](docs/ESTADO.md) e [historial](CHANGELOG.md).
- [Auditoría y ventanas completadas](docs/AUDITORIA.md), con correcciones y evidencia.

Se conserva sin cambios Prompt_POS_ropa_por_fases.md como especificación original.
