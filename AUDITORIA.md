# Auditoría de AC Pure Setup 1.2.1

Revisión manual del código C# y WPF, de los paquetes, del perfil de BRUNO, de las operaciones de restauración y del ejecutable Windows x64. Se probó con datos temporales y se leyó la referencia de Steam en solo lectura. La revisión se limita a esta versión y a los flujos descritos.

## Hallazgos y correcciones

| ID | Prioridad | Hallazgo y cambio aplicado |
| --- | --- | --- |
| A01 | Media | El ZIP de CSP se validaba al crear la vista previa y se volvía a abrir al preparar los archivos. En 1.2.1 se exige la misma huella antes de la extracción inicial y al aplicar el plan. Cada lectura usa el archivo cuyo contenido se verificó. Se comprueba el tamaño antes de calcular la huella. Pure también comprueba tamaño y huella antes de interpretar el ZIP. `Core/Packages.cs:19`, `Core/Transactions.cs:132`, `Core/LocalPure.cs:93`. |
| A02 | Media | Un manifiesto de respaldo dañado podía interrumpir la lista de restauración. La lectura ahora valida el esquema, los destinos permitidos, las huellas y los duplicados. Un respaldo inválido queda fuera de las opciones y sus archivos permanecen intactos. `Core/Transactions.cs:257`. |
| A03 | Baja | La lectura de perfiles JSON admitía campos duplicados. Se activa el modo estricto y se comprueba el perfil de BRUNO de la versión anterior. `Core/Profile.cs:14`. |
| A04 | Baja | Se añade una comprobación de la carpeta del juego al aplicar y restaurar para detectar si la instalación elegida dejó de estar disponible. `Core/Transactions.cs:65`, `Core/Transactions.cs:215`. |

## Controles observados

- El manifiesto de Windows usa `asInvoker`. Las operaciones de instalación presentan una vista previa, comprueban que los procesos pertinentes estén cerrados y preparan respaldos antes de escribir.
- La descarga integrada parte de una URL HTTPS fija de AC Stuff. Se desactivan las redirecciones y cookies en ese cliente, y el ZIP tiene una huella esperada.
- La instalación automática reconoce las ediciones revisadas de CSP y Pure. El extractor integrado de Windows abre el ZIP aprobado de Pure. La aplicación usa listas de rutas permitidas, excluye enlaces y puntos de reanálisis en rutas de escritura y evita ejecutar scripts de los paquetes.
- El perfil exportado contiene versiones, ajustes visuales y la huella del filtro. Los paquetes de Pure y CSP quedan fuera de la entrega.
- La consulta de dependencias NuGet directas y transitivas no reportó avisos conocidos para los proyectos revisados. Este chequeo no cubre por sí solo el runtime autocontenido, el sistema operativo ni los mods que el usuario instale.

## Verificación de esta compilación

- Pasaron las **32 pruebas xUnit**, incluidas las de instalación y restauración de CSP y Pure en carpetas temporales y las regresiones que cubren los hallazgos anteriores.
- `dotnet publish` generó el EXE autocontenido para Windows x64 con el SDK .NET 10.0.403. El perfil previo de BRUNO sigue siendo importable y conserva sus 30 ajustes.
- SignTool incorporó una firma Authenticode SHA-256 sin sello de tiempo. La verificación de Windows devolvió un error de raíz no confiable, coherente con el certificado de prueba. El firmante registrado es `AC Pure Setup - Firma local de prueba`. [Verificación de firmas con SignTool](https://learn.microsoft.com/en-us/windows/win32/seccrypto/using-signtool-to-verify-a-file-signature)
- Microsoft Defender examinó el EXE firmado y el ZIP con un análisis personalizado y no informó amenazas. Las huellas SHA-256 publicadas corresponden a los archivos preparados en esta revisión.

## Límites de distribución

- La firma de prueba se hace con un certificado autofirmado del usuario local. Windows carece de una cadena de confianza pública para ese certificado. Se conservó la configuración de confianza del sistema y la clave privada quedó local y no exportable.
- GitHub Releases admite publicar el código y adjuntar un ZIP o EXE con su versión y huella. Es un canal de descarga. La firma de confianza pública y la revisión del archivo en Drive se gestionan por separado. [Documentación de GitHub Releases](https://docs.github.com/en/repositories/releasing-projects-on-github/about-releases)
- Rust es una opción de implementación y puede cambiar el tamaño del paquete según la interfaz elegida. Cambiar de lenguaje no identifica al editor ante Windows. Para distribuir el binario, el paso relevante es una firma de código de confianza pública con una identidad validada. [Opciones de firma para Windows](https://learn.microsoft.com/windows/apps/package-and-deploy/code-signing-options)
- El aviso de Drive correspondió a la versión 1.2. Los análisis locales y la firma de prueba no determinan el motivo exacto de ese aviso. No se ha modificado el archivo de Drive ni se ha publicado esta versión en GitHub.
