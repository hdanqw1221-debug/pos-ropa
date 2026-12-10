# Catálogo, importación y etiquetas — fase 02

Desde 0.6.0, **Productos y stock → + Agregar producto** permite guardar una prenda
con código escaneado o interno, precio, costo y existencias iniciales en una sola
confirmación. **Ingresar existencias por escáner** repone una prenda existente.
La matriz y edición completa siguen disponibles para modelos con varias tallas.
Véase [productos y equipos USB](PRODUCTOS_Y_EQUIPOS_USB.md), incluido el formato
de etiqueta sobre papel de 58 mm. Estos casos conservan los permisos de costos.

## Modelos y variantes

En Catálogo puedes buscar por nombre, referencia, categoría, marca, colección,
temporada, SKU, talla, color o código. La búsqueda ignora mayúsculas y tildes.
Resolver código exige coincidencia exacta de texto y devuelve una única variante
activa. Los códigos distinguen mayúsculas cuando son Code128. Incluir archivados permite consultar registros que no están disponibles para resolución de venta. Cuando la sesión tiene permiso de venta, catálogo o inventario, la tabla muestra la columna **Disponible** de la sucursal y al seleccionar una variante detalla su disponibilidad por ubicación.

Para un modelo nuevo pulsa Nuevo modelo y completa referencia, nombre y metadatos.
Las referencias y SKU usan letras ASCII, números, punto, guion y guion bajo, se
normalizan a mayúsculas y deben comenzar con letra o número. El resto del nombre
y atributos admite tildes y Unicode, sin controles ni saltos de línea.

En la matriz escribe tallas y colores separados por coma, precio, costo inicial,
mínimo y perfil de impuesto. Crear modelo y matriz guarda todo o nada. Dos tallas
por dos colores crean cuatro variantes; cada una obtiene un SKU y código Code128
basados en referencia, talla y color. Los acentos y separadores se normalizan para
el SKU generado; una colisión se informa y no se guarda una parte de la matriz.
Se permiten 1–20 tallas y 1–20 colores por matriz. El orden de tallas introducido se
guarda en `SizeOrder`; puedes modificar el orden por variante en Editar variante.

Para ampliar un modelo, selecciona una de sus variantes y usa Agregar matriz al
modelo seleccionado. Las combinaciones ya existentes se rechazan, conservando
el catálogo. Guarda antes los cambios de nombre o metadatos del modelo.

Editar variante permite cambiar SKU, talla, orden, color, unidad, precio, costo,
mínimo, impuesto y todos sus códigos. La operación conserva los identificadores.
Guardar datos del modelo actualiza referencia, nombre, categoría, marca, colección
y temporada para todas sus variantes. No cambia automáticamente los SKU existentes.
Si otra instancia cambió el registro, se debe actualizar la pantalla antes de guardar.

Elegir imagen copia PNG o JPEG de hasta 10 MB a la carpeta local `images/`, con
nombre SHA256 de su contenido. No se persiste una ruta externa. Si se borra el
archivo original, la copia sigue disponible. Una imagen dañada no se muestra y se
puede reemplazar. El almacenamiento valida firma y tamaño; la vista WPF decodifica
la imagen. Una copia de imagen sin referencia tras un fallo de escritura puede
quedar en disco; no se borra automáticamente una imagen compartida por contenido.

Archivar modelo oculta todas sus variantes activas de la consulta habitual;
archivar variante solo afecta a esa combinación. Los registros, códigos e IDs no
se borran. Reactivar un modelo conserva el estado independiente de sus variantes.

Los precios y costos se convierten con decimal a unidades menores enteras según
la moneda de la tienda. Un exceso de decimales, negativo o desbordamiento se
rechaza, sin redondeo silencioso. No se puede cambiar moneda o escala si ya existe
catálogo. El perfil de impuesto vincula las reglas configuradas para calcular el cobro;
revisa su configuración antes de vender.
Las existencias por ubicación pertenecen a fase 03 y no se presentan como cero.

## Códigos

Se admiten 1–10 códigos por variante, únicos en todo el catálogo incluso si están
archivados. El formato de la celda es `Formato:código`, separando varios con `;`:

```text
Code128:001000000001;Ean13:4006381333931;UpcA:036000291452
```

| Formato | Regla |
| --- | --- |
| Code128 | 1–64 caracteres ASCII visibles sin espacios; puede ser alfanumérico |
| Ean13 | 13 dígitos con verificador válido |
| Ean8 | 8 dígitos con verificador válido |
| UpcA | 12 dígitos con verificador válido |

Los ceros no se eliminan. Los espacios alrededor de un código no se recortan y se
rechazan. Si un Code128 contiene `:`, utiliza el prefijo explícito, por ejemplo
`Code128:ABC:123`. La exportación incluye siempre el formato. Un código sin prefijo
usa `formato` de su fila cuando esa columna existe, o Code128 por defecto. No se
asigna por sí solo un código UPC-E ni se convierte a otra simbología.

## Plantillas y archivos

Se entregan `samples/plantilla-catalogo.csv` y `samples/plantilla-catalogo.xlsx` con
seis variantes ficticias. Guardar plantilla en la aplicación produce ambos formatos.
El archivo de fase 00 `samples/catalogo-demo.csv` conserva cantidades para escenarios
de inventario; no es la plantilla importable de fase 02. Esta fase no importa stock.

CSV usa UTF-8, cabecera, coma delimitadora y comillas dobles. Una comilla interna
se duplica. Excel usa una sola hoja `.xlsx`, sin macros, fórmulas ni hojas auxiliares.
Máximo 10 MB y 5000 filas; XLSX expandido máximo 50 MB / 5000 entradas ZIP.
En Excel, referencia, SKU y código deben ser celdas de texto. Un código numérico
o con notación científica se rechaza porque podría haber perdido ceros. Las
plantillas y exportaciones escriben texto en todas sus celdas.

| Columna | Obligatoria | Regla |
| --- | --- | --- |
| producto | Sí | Nombre del modelo, hasta 120 caracteres |
| referencia | Sí | Clave de modelo única, hasta 40 caracteres |
| talla, color | Sí | Hasta 20 / 40 caracteres; combinación única por modelo |
| sku | Sí | Clave única para crear o actualizar, hasta 64 caracteres |
| codigo | Sí | Uno o varios códigos tipados separados por `;` |
| precio, costo | Sí | Punto decimal, sin separador de miles; escala de la tienda |
| categoria, marca, coleccion, temporada | No | Hasta 80 caracteres; vacío limpia el metadato en actualización |
| orden_talla | No | Entero 0–1000; omitido usa 0 |
| stock_minimo | No | Entero 0–1000000; omitido usa 0; no representa existencias |
| unidad | No | Hasta 20 caracteres; omitida usa prenda |
| impuesto | No | Hasta 60 caracteres; omitido usa demo-sin-impuesto |
| activo | No | Estado de variante: 1/0, true/false, si/no; omitido usa 1 |
| modelo_activo | No | Mismo estado en todas las filas de la referencia; omitido conserva el existente, o activo para modelo nuevo |
| imagen | No | Clave SHA256.png/jpg ya cargada; vacío limpia la referencia a imagen |
| formato | No | Formato por defecto si codigo no lleva prefijo |

No se admiten columnas desconocidas o repetidas. Las filas de la misma referencia
deben tener metadatos y estado de modelo consistentes. No se puede mover un SKU
existente a otro modelo. No se intercambian combinaciones talla/color ya ocupadas
por otra variante dentro de un lote; hay que resolver esas combinaciones antes.

La exportación incluye modelos y variantes archivados, ambos estados, códigos y
costos. No exporta contraseñas, IDs de acceso, existencias ni imágenes binarias.
Para trasladar imágenes deben conservarse también los archivos de `images/`.
CSV preserva texto en el archivo; al abrirlo con Excel usa su asistente con las
columnas de código como texto. XLSX ya las declara como texto. Si hay textos que
Excel interpretaría como fórmula al abrir CSV, se solicita usar XLSX; no se cambia
silenciosamente el dato. En XLSX se escriben como texto literal.

## Revisar y confirmar

En Archivos elige Solo crear SKU nuevos o Crear y actualizar por SKU. La segunda
opción autoriza reemplazar los campos de las variantes y los metadatos de los
modelos incluidos. No se realiza una mezcla por celdas no vacías: exporta primero
el catálogo para conservar los valores que no deseas cambiar.

Elegir archivo y validar muestra fila, acción, SKU, producto, precio, costo y
códigos. La tabla de errores identifica fila y columna. Previsualizar ejemplo
carga la plantilla ficticia sin escribir datos. Confirmar solo se habilita para
un lote sin errores. Corrige el archivo y previsualízalo de nuevo cuando sea necesario.

La confirmación valida sesión, permisos, moneda y revisión del catálogo dentro de
la transacción. Si algo cambió desde la vista previa, exige volver a validar y no
sobrescribe cambios ajenos. El plan revisado se mantiene en memoria; no se vuelve
a leer un archivo que pudo cambiar después. La vista previa vence a los 30 minutos
o al bloquear/cerrar sesión. Solo se mantiene la última vista previa preparada.

Productos, variantes, códigos, revisión, resultado del lote y auditoría se guardan
en una misma transacción. Un fallo revierte todos esos efectos. El token y su
resultado quedan persistidos: repetir una confirmación completada devuelve sus
cantidades y no vuelve a crear ni actualizar registros. El acceso al resultado
requiere el mismo actor y sus permisos vigentes.

## Etiquetas

Selecciona una variante y abre Etiquetas. Elige código para la prueba individual,
ancho, alto, margen, DPI y campos. Ver etiqueta y Guardar prueba PNG usan el mismo
renderizador que la impresión. Guardar formato conserva estos ajustes en SQLite.
La opción de copias aplica al lote; usa Ctrl/Mayús en el listado para seleccionar
varias variantes. El lote utiliza el primer código de cada variante, ordenado por
texto; puedes imprimir individualmente otro código desde el selector.

| Parámetro | Rango / inicial |
| --- | --- |
| Ancho / alto | 30–120 / 20–100 mm; inicial 60 × 40 mm |
| Margen | 1–10 mm; inicial 2 mm; además hay espacio libre propio de la simbología |
| Densidad | 203 o 300 DPI; inicial 203 |
| Campos | Modelo, SKU, talla/color, precio y texto del código |
| Copias | 1–50 por variante, máximo 500 etiquetas en el lote |

Las barras se generan con ZXing.Net a píxeles enteros, sin comprimirlas para hacerlas
caber. Un código demasiado largo exige mayor ancho. Si los campos dejan menos de
8 mm para barras, se solicita mayor alto o menos campos. El nombre puede truncarse
con puntos suspensivos; el código no se trunca ni se escala para ocultar un error.
El PNG lleva DPI físico y fondo blanco. El precio usa moneda y escala de la tienda.

Imprimir prueba abre el controlador de Windows para una etiqueta. Selecciona papel
con las dimensiones exactas y sin ajuste a página. Se comprueban tamaño y área
imprimible informados por el controlador antes de enviar el documento. Imprimir
lote usa el mismo formato. La cancelación se diferencia de la entrega a la cola;
una entrega a cola no acredita salida física.

Verificación automática: las cuatro simbologías se decodifican con ZXing y el
ensayo WPF decodifica una etiqueta completa PNG. Pendiente: imprimir a 203/300 DPI,
medir el tamaño real y escanear cada formato con el equipo de la tienda. No hay
modelos de impresora ni escáner certificados en esta entrega.

Dependencias verificadas: [ClosedXML](https://www.nuget.org/packages/ClosedXML/0.105.1)
y [ZXing.Net](https://www.nuget.org/packages/ZXing.Net/0.16.11), fijadas en el proyecto
y lockfiles. La [documentación de ClosedXML](https://docs.closedxml.io/en/latest/)
y el [repositorio de ZXing.Net](https://github.com/micjahn/ZXing.Net) describen sus APIs.
