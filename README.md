# AC Pure Setup · Rust

Edición independiente para **Windows x64** y **Assetto Corsa original de Steam**. Se ejecuta como un EXE nativo de Rust con interfaz en español. El instalador de C# se mantiene en su repositorio y esta edición se entrega por separado.

## Uso

1. Abre el EXE y revisa **Diagnóstico**. La app lee las bibliotecas de Steam. Si hace falta, elige la carpeta que contiene `acs.exe`.
2. En **Config de BRUNO**, pulsa **Cargar/instalar config de BRUNO** para comparar tu equipo. **Descargar config de BRUNO** guarda el perfil JSON incluido. Para aplicar un perfil existente, importa su JSON con **Comparar otro perfil JSON**.
3. **Paquetes** ofrece CSP público `0.2.11` con clima estándar. Para Pure `3.21 Highres`, usa tu ZIP oficial. La instalación automática de Pure se limita a un equipo con CSP `0.3.0-preview675`, compilación `4210`, y Weather FX presentes, con los componentes de Pure y Sol ausentes. El programa puede localizar el ZIP en Descargas o junto al EXE.
4. Revisa los archivos de la vista previa, cierra Assetto Corsa y Content Manager y pulsa **Confirmar cambios**. Si surge un problema, **Restaurar** muestra los respaldos de esta edición y conserva los archivos editados después de instalar.
5. En **Guía y prueba**, sigue la prueba offline sugerida en Monza. El diagnóstico de archivos y el resultado en pista se registran por separado.

## Alcance

- La detección exacta de CSP en Rust se limita a las dos DLL verificadas. Otras instalaciones muestran indicios de CSP y una versión sin confirmar.
- Los ajustes de hardware y los archivos de configuración redirigidos se revisan en Content Manager. Realism Ultra requiere que los archivos del filtro que identifica el perfil estén disponibles.
- Los respaldos de Rust son independientes de los de C#. El perfil portable tiene el mismo esquema en ambos.
- La comprobación de procesos reconoce los ejecutables habituales de Assetto Corsa y Content Manager. La herramienta no los cierra.
- Esta edición se entrega sin firma de confianza pública. La carpeta de distribución incluye el EXE, el perfil, esta guía y los avisos de sus dependencias. Pure, CSP y Realism Ultra se obtienen de sus autores.

## Compilación

Requiere Rust 1.96, el target `x86_64-pc-windows-msvc` y las herramientas de compilación MSVC. El EXE se construye con el runtime de C ligado estáticamente. La interfaz usa el controlador gráfico de Windows mediante OpenGL.

```powershell
cargo fmt --all --check
cargo test --locked
cargo build --release --locked
```

Para probar los paquetes reales, configura `ACPURE_TEST_CSP_ZIP` y `ACPURE_TEST_PURE_ZIP` con tus ZIP autorizados y `ACPURE_TEST_REFERENCE_DLL` con la DLL exacta de CSP Preview 675. Luego ejecuta `cargo test --release --locked -- --include-ignored --test-threads=1`. Las pruebas preparan y restauran archivos solo dentro de carpetas temporales. Una prueba descarga el ZIP público oficial de CSP.

[CSP oficial](https://acstuff.club/patch/) · [Pure 3.21 de Peter Boese](https://www.patreon.com/posts/pure-3-21-153097210)
