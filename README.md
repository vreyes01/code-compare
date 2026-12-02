# Code Compare

Comparador de **archivos y carpetas para Windows**, pensado para desarrolladores.
WPF sobre .NET 10, con un núcleo de comparación independiente de la interfaz (`CodeCompare.Core`) que se puede probar y reutilizar.

![código vs comentarios](docs/colores.svg)

## Qué hace

### Comparación de archivos
- Vista **lado a lado** con números de línea, mapa de diferencias (regla lateral), navegación entre bloques (`F8` / `Mayús+F8`) y selección/copia de líneas.
- **Código y comentarios con colores distintos**:
  | | agregado | eliminado | modificado |
  |---|---|---|---|
  | **código** | verde | rojo | ámbar |
  | **comentarios** | turquesa | púrpura | azul |

  Cada línea se clasifica por su contenido real (no por heurísticas de formato): un lexer propio reconoce comentarios de línea, comentarios de bloque (incluso anidados), cadenas multilínea y literales para **~50 lenguajes** (C#, C/C++, Java, Kotlin, Go, Rust, JS/TS, Python, Ruby, PHP, SQL, Shell, PowerShell, Batch, Lua, HTML/XML, YAML, TOML, Dockerfile, Makefile, …). Los comentarios también se muestran en otro color de texto.
- Resaltado **intra-línea**: solo se marcan los tokens que cambian, y cada uno conserva su tipo (código / comentario).
- **Ámbito de comparación**: *código y comentarios*, *solo código* (ignora comentarios) o *solo comentarios*.
- Opciones de espacios (significativos, extremos, cantidad, todos), mayúsculas/minúsculas y líneas en blanco.
- **Fusión**: copiar un bloque a la izquierda/derecha (flechas en la columna central), deshacer, guardar manteniendo codificación y saltos de línea originales.
- Detección de codificación (UTF-8/16/32 con BOM, UTF-8 sin BOM, Windows-1252) y fin de línea; detección de binarios.
- Buscar texto, **exportar diff unificado** (`.patch`), selección manual del lenguaje.

### Comparación de carpetas (optimizada para árboles enormes)
- Recorrido **en paralelo** de ambos árboles con `FileSystemEnumerable` (sin crear `FileInfo` por archivo) y comparación de contenido en paralelo con lectura por flujo (sin cargar archivos en memoria, salida temprana en el primer byte distinto).
- Árbol compacto en memoria y lista **virtualizada**: solo se materializan las filas visibles. Probado con 150 000 pares de archivos (300 000 entradas) en ~5 s.
- Cancelación, progreso en vivo y filtros instantáneos (distintos, solo izquierda/derecha, solo comentarios, equivalentes, idénticos, búsqueda por nombre).
- Modos de comparación: **Inteligente** (bytes y, si difieren, análisis de texto), **Contenido**, **Rápido** (tamaño + fecha) y **Tamaño**.
- Estados pensados para desarrolladores:
  - *Idéntico* · *Equivalente* (solo difieren espacios / fin de línea / mayúsculas) · ***Solo comentarios*** (el código es igual) · *Distinto* · *Solo izquierda* · *Solo derecha*.
- Exclusiones con **sintaxis `.gitignore`** (por defecto `.git/`, `node_modules/`, `bin/`, `obj/`…), máscaras de inclusión (`*.cs;*.ts`) y opción de **respetar los `.gitignore`** de cada árbol.
- Copiar archivos/carpetas entre lados, mostrar en el Explorador, doble clic para abrir la comparación detallada del archivo.

### Integración
- Línea de comandos: `CodeCompare.exe <izquierda> <derecha>` (archivos o carpetas).
- Arrastrar y soltar dos elementos sobre la ventana.
- Tema claro / oscuro / del sistema (tema Fluent de WPF), fuente y tabulación configurables.
- Configuración en `%AppData%\CodeCompare\settings.json`.

#### Como herramienta de diff/merge de git
```bash
git config --global diff.tool codecompare
git config --global difftool.codecompare.cmd '"C:/Ruta/a/CodeCompare.exe" "$LOCAL" "$REMOTE"'
git config --global difftool.prompt false
git difftool            # o: git difftool -d  (compara carpetas)
```

## Compilar

Requisitos: [.NET 10 SDK](https://dotnet.microsoft.com/download) (para ejecutar en Windows 10/11).

```bash
dotnet build CodeCompare.sln -c Release
dotnet test  tests/CodeCompare.Tests
dotnet run --project src/CodeCompare.App            # en Windows

# ejecutable portátil de un solo archivo
dotnet publish src/CodeCompare.App -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
```

El flujo de GitHub Actions (`.github/workflows/build.yml`) compila, ejecuta las pruebas y publica los `.zip` como artefactos; al subir una etiqueta `v*` crea además un *release*.

## Estructura

```
src/CodeCompare.Core   Núcleo sin dependencias de UI
  Diff/                Myers O(ND) en espacio lineal (con recorte de prefijo/sufijo y límite de coste)
  Text/                Lenguajes, lexer de código/comentarios, claves normalizadas, comparador de texto, diff intra-línea, parche unificado
  Folders/             Sesión de comparación en paralelo, nodos compactos, reglas .gitignore, comparación en streaming
src/CodeCompare.App    Aplicación WPF
  Controls/DiffView    Visor lado a lado con renderizado propio y virtualización (IScrollInfo)
  Controls/OverviewMap Regla lateral de diferencias
  Views/               Vista de archivos y vista de carpetas
tests/CodeCompare.Tests  Pruebas xUnit del núcleo
```

### Cómo se mantiene el rendimiento
- El diff trabaja sobre **enteros** (líneas internadas), recorta el prefijo/sufijo común y usa Myers en espacio lineal: un archivo de 1 millón de líneas con pocos cambios se compara en menos de un segundo (≈0,4–0,7 s medidos).
- El estado del lexer se guarda por línea (un `int`), así el visor solo vuelve a analizar las líneas visibles.
- En carpetas, los nodos guardan solo lo imprescindible, los estados se agregan en un bitmask por carpeta (filtrar no recorre el árbol completo) y la lista visible se reconstruye sin crear contenedores para filas ocultas.
