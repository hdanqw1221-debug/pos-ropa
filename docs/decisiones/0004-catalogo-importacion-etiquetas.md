# ADR 0004 — Catálogo, importación y etiquetas

Estado: implementada en fase 02. Fecha: 2026-12-07.

Los IDs de producto/variante se conservan ante edición y archivo. Referencia y SKU
se normalizan a ASCII mayúsculo y tienen unicidad independiente de mayúsculas en
SQLite; los códigos se mantienen como texto binario, con formato y verificador
cuando corresponda. El costo se devuelve como null sin el permiso correspondiente.
No se inventan existencias antes del módulo de inventario.

La migración 003 agrega versiones de maestro, orden de talla, índices, revisión
de catálogo mediante triggers y resultados de importaciones. No cambia los scripts
001/002. Las escrituras de producto, variante o código incrementan la revisión en
la misma transacción. Una vista previa guarda un plan privado y la revisión, moneda,
actor y marca de sesión; confirmar rechaza una vista obsoleta y no vuelve a leer
el archivo. El token persistido permite devolver el mismo resultado al repetir.

CSV se interpreta como UTF-8/RFC4180 con TextFieldParser. ClosedXML 0.105.1 maneja
XLSX sin instalar Excel; las fórmulas se rechazan al importar y se escriben valores
de texto al exportar. No se deducen ceros iniciales que ya se perdieron en Excel.
Los importes se validan con decimal y se convierten sin redondeo silencioso a long.
La moneda y escala quedan protegidas cuando existe catálogo.

Las imágenes se copian por contenido a almacenamiento local. El cambio de referencia
de imagen es transaccional; copiar el archivo es un efecto previo y puede dejar
un archivo sin referencia si la transacción falla. No se borran archivos compartidos
por contenido como compensación.

ZXing.Net 0.16.11 genera Code128, EAN13, EAN8 y UPC-A. WPF renderiza PNG con DPI,
campos y barras separados, y usa el mismo bitmap para imprimir una página por etiqueta.
No se comprime el código para encajarlo. La decodificación automática prueba datos
y geometría digital, mientras que la lectura de la impresión exige calibración
con el modelo real. Se conserva esta distinción en ESTADO y en el manual de catálogo.

Código: `CatalogService.cs`, `CatalogImportService.cs`, `SqliteCatalogData.cs`,
`CatalogFileCodec.cs`, `CatalogImageStore.cs`, `ZxingBarcodeRenderer.cs`,
`CatalogControl.xaml.cs` y `WpfLabelRenderer.cs`.
