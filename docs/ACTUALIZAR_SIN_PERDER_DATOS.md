# Actualizar y recuperar sin perder datos

La versión 0.5.0 mantiene la base separada del programa. Actualizar el instalador
no borra ni reinicia usuarios, ventas, caja, compras, existencias, clientes,
apartados, regalos o configuración. Las credenciales existentes siguen siendo
las mismas. La instalación no incorpora contraseñas predeterminadas.

## Actualización habitual en el mismo equipo

1. Resuelve cobros pendientes y termina las operaciones en curso. Crea una copia
   verificada desde **Gestión operativa → Respaldos y recuperación**.
2. Cierra el POS cuando termine esas operaciones. Ejecuta el instalador nuevo con
   el mismo usuario de Windows y conserva la ubicación de instalación.
3. Abre el mismo acceso directo. Inicia sesión con tu usuario y contraseña habituales.
   Comprueba el último ticket y el turno antes de continuar.

No importes la base de nuevo para actualizar. El instalador reemplaza el programa;
los datos permanecen normalmente en `%LOCALAPPDATA%\PosRopa\data\posropa.db`.
Si elegiste otra carpeta mediante **Usar esta carpeta al iniciar**, se conserva
la selección en `%LOCALAPPDATA%\PosRopa\startup.json`, también fuera del programa.
Un cambio de usuario de Windows o de equipo exige seleccionar o recuperar esa
carpeta porque cada perfil de Windows tiene su propia configuración.

La desinstalación tampoco elimina los datos. No copies una base SQLite que está
abierta mediante el Explorador: las transacciones recientes pueden estar en WAL.
El respaldo del POS crea una instantánea consistente.

## Importar una copia del mismo POS

Utiliza esta opción para recuperar un respaldo o cambiar de equipo.

1. En el menú principal abre **Importar datos y respaldos**. En una instalación
   nueva puedes pulsar **Importar base existente** antes de crear otra tienda.
2. Elige un respaldo ZIP de POS Ropa o un archivo `.db` / `.sqlite` compatible.
   Para una base suelta, indica su carpeta de imágenes si no está junto al origen.
   El ZIP del POS ya contiene las imágenes referenciadas.
3. Pulsa **Inspeccionar archivo**. Revisa la tienda, esquema y cantidades de
   usuarios, ventas, clientes, prendas, existencias y movimientos.
4. Selecciona una carpeta local nueva o completamente vacía. Introduce el usuario
   y contraseña de un administrador de la base de origen.
5. Confirma la recuperación. Si hay una tienda configurada abierta, se crea antes
   una copia de seguridad de esa tienda. El origen no se migra ni se modifica;
   solo se prepara y actualiza una copia compatible antes de publicarla.
6. Tras comprobar el resultado, pulsa **Usar esta carpeta al iniciar** si esa será
   la tienda habitual. **Abrir copia recuperada** inicia la copia con su propia
   carpeta; la instancia actual permanece abierta hasta que tú la cierres.
7. Inicia sesión con las credenciales de origen y comprueba tickets, usuarios,
   stock, saldos, imágenes, ubicación de despacho y configuración de periféricos.
   Continúa operando en una sola copia de los datos.

Si el origen cambia después de la inspección, la importación se detiene y pide
inspeccionarlo otra vez. Los archivos ajenos al POS, esquemas futuros, corrupción,
hashes incorrectos, contraseñas inválidas y destinos con contenido se rechazan.
Una base activa en una carpeta de red no se admite; transporta un respaldo ZIP.

Importar no fusiona dos bases ni importa ventas de otro sistema. Para agregar
productos utiliza **Catálogo → Archivos** y su vista previa CSV/Excel.

## Si aparece una tienda vacía o no se encuentra la carpeta

No vuelvas a cargar datos ni crees usuarios encima de una tienda que no reconoces.
Revisa el usuario de Windows y la carpeta seleccionada. Puedes abrir una carpeta
conocida mediante `PosRopa.exe --data-dir "C:\CarpetaDeLaTienda"`.
Si una ubicación guardada desaparece, el POS informa el problema y no crea una
base vacía para sustituirla. Recupera el acceso al disco o elige una copia válida.

Los ZIP no están cifrados: guárdalos bajo acceso restringido. Secretos DPAPI y el
diario externo de proveedores se conservan por separado cuando correspondan.
La caja local sin datáfono no utiliza un proveedor bancario integrado.
