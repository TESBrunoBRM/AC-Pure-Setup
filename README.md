# AC Pure Setup 1.2.1

Aplicación C# y WPF para Windows x64. El perfil de BRUNO es un recurso JSON integrado y contiene ajustes visuales.

Desde la raíz del código, con el SDK de .NET 10:

```powershell
dotnet test ACPureSetup.slnx -c Release
dotnet publish App/App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None
```

Para las pruebas opcionales con archivos reales, configura ACPURE_TEST_CSP_ZIP, ACPURE_TEST_PURE_ZIP y ACPURE_TEST_REFERENCE_DLL con las rutas de tus archivos autorizados. Las pruebas aplican sus cambios en carpetas temporales.

Consulta AUDITORIA.md para los hallazgos, las correcciones y los límites de la firma de prueba.

## Descarga

La pestaña [Releases](https://github.com/TESBrunoBRM/AC-Pure-Setup/releases) contiene el ZIP de la versión Windows x64 y sus huellas SHA-256. El ejecutable 1.2.1 lleva una firma Authenticode local de prueba. Windows puede mostrar los avisos habituales para una identidad sin confianza pública.

El repositorio contiene el código y el perfil de BRUNO. Los archivos de Pure, CSP y la instalación del juego se obtienen de sus respectivos autores.
