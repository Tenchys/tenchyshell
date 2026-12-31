# TenchyShell

Shell minimalista para Windows 11 Pro y Windows 11 LTSC, orientado al teclado y diseñado para reducir la dependencia cotidiana de `explorer.exe` sin reemplazar el compositor DWM ni la compatibilidad con aplicaciones Win32.

TenchyShell fue desarrollado con asistencia de OpenAI Codex, manteniendo una arquitectura pequeña, nativa y enfocada en la recuperación segura de la sesión.

## Licencia

TenchyShell se distribuye bajo la licencia [MIT](LICENSE). Las dependencias de
terceros conservan sus propias licencias.

## Estado actual

TenchyShell 0.9.0 reúne las correcciones de la [tarea 01](MDS/01.mds).
La candidata de uso diario se limita actualmente a Windows 11 LTSC con un
monitor y Explorer disponible. La meta de prescindir de Explorer aún no se ha
alcanzado. Existe la opción `--without-explorer`, pero aún faltan
funcionalidades para considerar terminado ese modo. TenchyShell incluye el
message loop Win32, recuperación explícita de Explorer, launcher, workspaces,
gestión y layout de ventanas, panel, bandeja propia, red, fondos e idioma de
teclado. La aplicación mantiene una única instancia compatible con el mutex
heredado y las consultas de red del dock se ejecutan fuera del message loop.

Las superficies opcionales del dock y del buscador de aplicaciones pueden
desactivarse independientemente desde `[OPTIONALS]`, sin afectar la bandeja
propia ni la ruta de recuperación. El inicio interactivo normal muestra un
splash nativo temporal con el progreso real de preparación; se libera antes de
la sesión normal y no crea un segundo message loop.

## Problemas conocidos

Una ventana ejecutada como administrador provocó fallos de gestión al usar TenchyShell con permisos normales. Pueden fallar el posicionamiento, la ocultación o el cambio de workspace; se observó `Win32=5` (acceso denegado). Las diferencias de integridad y las restricciones de Windows, incluida UIPI, pueden influir. El código por sí solo no identifica la causa de todos los fallos.

Abre las aplicaciones sin permisos de administrador cuando sea posible. Mantén TenchyShell con permisos normales y conserva las vías de recuperación. Consulta [Uso diario](docs/USAGE.md#ventanas-elevadas) para el diagnóstico.

## Documentación

La documentación completa para uso, instalación, configuración, arquitectura,
desarrollo y operación segura está en [docs/README.md](docs/README.md).

## Requisitos

- Windows 11 Pro.
- .NET SDK 10.0 o posterior compatible con `net10.0`.
- PowerShell.
- Windows Terminal y Arke para los perfiles de ejemplo. Yazi y WezTerm siguen siendo configurables.

## Instalación

Cada tag `vX.Y.Z` genera un GitHub Release `win-x64` auto-contenido: no requiere instalar el SDK ni el runtime de .NET. Descarga el asset `Install-TenchyShell.ps1` del release y ejecútalo con el tag:

```powershell
.\Install-TenchyShell.ps1 -ReleaseTag vX.Y.Z
```

El bootstrapper descarga el ZIP y su archivo `.sha256` del mismo release, valida el checksum y después instala. Como alternativa, puedes descargar los tres assets manualmente y usar el ZIP local:

```powershell
$hash = Get-Content .\TenchyShell-vX.Y.Z-win-x64.zip.sha256
.\Install-TenchyShell.ps1 -ArchivePath .\TenchyShell-vX.Y.Z-win-x64.zip -ExpectedSha256 $hash
```

El bootstrapper instala TenchyShell en `%LOCALAPPDATA%\TenchyShell\app`, instala Windows Terminal mediante WinGet si falta y comprueba la ruta habitual de Arke. Usa `-SkipDependencies` si ya los gestionas manualmente y `-WhatIf` para revisar las operaciones sin escribir ni instalar. Requiere WinGet y red si falta Windows Terminal. Repetirlo con un tag nuevo actualiza el binario y conserva la configuración de usuario.

La instalación nunca instala un navegador: el perfil inicial usa `msedge.exe`, que puedes cambiar en el TOML.

### Desde el código fuente

Requiere el SDK de .NET 10:

```powershell
git clone https://github.com/Tenchys/tenchyshell.git
Set-Location tenchyshell
dotnet restore TenchyShell.slnx
dotnet build TenchyShell.slnx -c Release
.\scripts\publish.ps1 -Configuration Release
```

La publicación queda en:

```text
publish\TenchyShell\Release\win-x64\
```

Puedes copiar esa carpeta, por ejemplo, a:

```text
%LOCALAPPDATA%\TenchyShell\
```

### Ejecutar la instalación publicada

Desde la carpeta publicada:

```powershell
.\TenchyShell.exe TenchyShell.example.toml
```

La publicación de release es auto-contenida. Para desarrollo, el SDK de .NET 10 sigue siendo necesario.

No uses `--without-explorer` en la sesión principal. Ese modo debe probarse únicamente en una VM o usuario secundario.

## Comandos de desarrollo

Ejecutar desde la raíz del repositorio:

```powershell
# Restaurar dependencias
dotnet restore TenchyShell.slnx

# Compilar todos los proyectos
dotnet build TenchyShell.slnx

# Ejecutar las pruebas
dotnet test TenchyShell.slnx

# Ejecutar las pruebas aisladas del bootstrapper (requiere Pester 5 o posterior)
.\scripts\test-installer.ps1

# Ejecutar la aplicación mínima
dotnet run --project src/TenchyShell.App/TenchyShell.App.csproj

# Ejecutar usando un archivo TOML específico
dotnet run --project src/TenchyShell.App/TenchyShell.App.csproj -- config/TenchyShell.example.toml

# Diagnosticar configuración y dependencias sin iniciar el shell
dotnet run --project src/TenchyShell.App/TenchyShell.App.csproj -- --check config/TenchyShell.example.toml

# Ejecutar una sesión acotada que se cierra limpiamente (benchmarks/integración)
dotnet run --project src/TenchyShell.App/TenchyShell.App.csproj -- --exit-after-seconds 60 config/TenchyShell.example.toml

# Mantener el splash de inicio tras preparar la sesión (capturas manuales)
# Haz clic sobre el splash para cerrarlo sin detener TenchyShell.
dotnet run --project src/TenchyShell.App/TenchyShell.App.csproj -- --keep-splash --without-tui config/TenchyShell.example.toml

# Probar un lanzamiento concreto sin iniciar el message loop
dotnet run --project src/TenchyShell.App/TenchyShell.App.csproj -- --launch terminal
dotnet run --project src/TenchyShell.App/TenchyShell.App.csproj -- --launch files
dotnet run --project src/TenchyShell.App/TenchyShell.App.csproj -- --launch browser

# Acciones de sesión: requieren confirmación explícita y cierran/reinician la sesión real
dotnet run --project src/TenchyShell.App/TenchyShell.App.csproj -- --session logout --confirm
dotnet run --project src/TenchyShell.App/TenchyShell.App.csproj -- --session shutdown --confirm
dotnet run --project src/TenchyShell.App/TenchyShell.App.csproj -- --session restart --confirm

# Publicar el ejecutable para Windows x64
dotnet publish src/TenchyShell.App/TenchyShell.App.csproj -c Release -r win-x64 --self-contained false

# Publicar en publish/TenchyShell/Debug/win-x64 o publish/TenchyShell/Release/win-x64
.\scripts\publish.ps1 -Configuration Debug
.\scripts\publish.ps1 -Configuration Release
```

La compilación debe finalizar sin advertencias ni errores. Las pruebas no deben apagar, reiniciar ni cerrar sesión en la máquina.

`--check` comprueba que estén disponibles el terminal, el shell de comandos, el gestor de archivos y el navegador configurados. Las ausencias se reportan como advertencias y no impiden el arranque normal; el modo de comprobación termina con código `2` si falta alguna dependencia.

## Configuración TOML y ubicación predeterminada

Al iniciar TenchyShell se abre la TUI integrada dentro del terminal configurado.
También puede ejecutarse directamente con `TenchyShell.exe --tui <ruta.toml>`;
`--without-tui` permite iniciar sólo el shell durante diagnóstico o recuperación.

Tras la instalación, la aplicación carga automáticamente la configuración del usuario si se inicia sin argumentos:

```text
%USERPROFILE%\.config\tenchyshell\config.toml
```

El instalador crea ese archivo solo si no existe; nunca sobrescribe una configuración existente. También deja los scripts de ejemplo bajo `.config\tenchyshell\scripts` sin reemplazar archivos que ya existan. Una ruta TOML pasada como argumento tiene prioridad. Si no hay archivo en la ruta predeterminada, la aplicación usa los valores incorporados.

En una publicación generada desde este repositorio, el archivo se copia automáticamente a:

```text
publish\TenchyShell\Release\win-x64\TenchyShell.example.toml
```

El archivo `TenchyShell.without-explorer.example.toml` es el perfil de prueba sin Explorer. TenchyShell acepta cualquier ruta TOML como primer argumento:

```powershell
.\TenchyShell.exe C:\ruta\TenchyShell.toml
```

Si no se proporciona una ruta, la aplicación usa los valores incorporados en el código; no modifica ni crea archivos TOML automáticamente. Los comentarios de los archivos de ejemplo describen cada opción, incluidas hotkeys, terminal, panel, zonas y tamaño proporcional de los números del overlay.

La sección `[OPTIONALS]` controla las superficies adicionales sin cambiar las
funciones esenciales:

```toml
[OPTIONALS]
dock = true
application_search = true
```

Ambas opciones están activas por defecto. `dock = false` o
`[status_panel].enabled = false` evita crear el panel y registrar su hotkey;
`application_search = false` o `[launcher].enabled = false` evita crear el
catálogo, la ventana y el hotkey del launcher. Los cambios se aplican al
siguiente inicio y los valores no booleanos se rechazan antes de iniciar la
sesión.

## Estructura

```text
src/TenchyShell.App          Ciclo de vida y composición de la aplicación
src/TenchyShell.Core         Dominio independiente de Windows
src/TenchyShell.Win32        Interoperabilidad nativa encapsulada
src/TenchyShell.Workspaces   Workspaces y gestión futura de ventanas
src/TenchyShell.UI           UI futura, inicialmente reservada
tests/                         Pruebas automatizadas
config/                        Configuraciones de ejemplo
logs/                          Marcador de la carpeta de logs de desarrollo
```

## Configuración y logs

La configuración normal está en [`config/TenchyShell.example.toml`](config/TenchyShell.example.toml) y evita atajos reservados por Windows. Para la prueba aislada sin Explorer usa [`config/TenchyShell.without-explorer.example.toml`](config/TenchyShell.without-explorer.example.toml). La aplicación puede recibir la ruta del archivo TOML como primer argumento; si no se proporciona, utiliza los valores por defecto.

El modo `--launch` inicia un proceso y termina inmediatamente; sirve también para diagnosticar terminal, gestor de archivos y navegador sin registrar hotkeys.

### Migración desde MinimalShell

En el primer inicio, TenchyShell revisa `%LOCALAPPDATA%\MinimalShell` y copia
únicamente archivos conocidos hacia `%LOCALAPPDATA%\TenchyShell`: perfiles TOML,
el estado del fondo y el log heredado. La migración es idempotente, no borra el
origen y no sobrescribe un destino diferente; cualquier conflicto queda en
consola y en `%LOCALAPPDATA%\TenchyShell\logs\tenchyshell.log`.

Durante la transición, TenchyShell adquiere los mutex de ambos nombres para
impedir que una versión antigua y una nueva registren hotkeys simultáneamente.
Los perfiles antiguos también pueden seguir pasándose explícitamente por ruta.

## Rendimiento

El protocolo, las métricas y los criterios para aceptar optimizaciones están en
[`docs/PERFORMANCE.md`](docs/PERFORMANCE.md). El orquestador actual guarda cada
captura `TenchyShell / Idle` en
`%LOCALAPPDATA%\TenchyShell\benchmarks\diagnostic\<run-id>\` y no versiona esos
datos porque contienen metadatos de la máquina y de sus procesos. Antes de una
captura oficial puede verificarse el instrumental con
`scripts\test-performance.ps1`; si la limpieza de WezTerm/Yazi falla, el JSON
se conserva como diagnóstico no oficial con el detalle de los procesos
pendientes.

El esquema v3 identifica el núcleo por PID, muestra por separado `Core` y
`ShellSession`, excluye y cuantifica al observador PowerShell/CIM. El benchmark
diagnóstico conserva la telemetría live durante `--automated-benchmark` y copia
los artefactos por ejecución. Las capturas v2 permanecen
solo como evidencia histórica y no son línea base válida para el hito 0.8.7.

Para observar un flujo de trabajo real instalado, habilita `[benchmark]` en el
TOML. Este modo no cierra Explorer ni altera la sesión: crea registros JSONL
diarios en `%LOCALAPPDATA%\TenchyShell\benchmarks\live\`, conserva 14 días y
un máximo de 256 MB por defecto. El perfil `detailed` puede guardar títulos de
ventana y comandos solicitados desde TenchyShell; no guarda decisiones por cada
ventana enumerada y limita sus agregados al intervalo de muestra. Revisa esos
archivos antes de compartirlos.

Para obtener un resumen pequeño de la última sesión —sin abrir ni compartir los
JSONL completos— ejecuta:

```powershell
.\scripts\summarize-live-telemetry.ps1
```

El informe muestra deltas de recursos, CPU promedio, cadencia de muestreo,
agregados de actividad y anomalías de telemetría o logs. Usa
`-IncludeErrorMessages` sólo si necesitas el texto de los errores locales.

La TUI incluye también **Telemetría** en su menú principal. La vista ejecuta el
resumen al abrirse y al pulsar `R`; sus resultados se desplazan con las flechas,
PageUp/PageDown, Home y End.

## Hotkeys

Los valores de `[hotkeys]` en el TOML se registran al iniciar el shell. Las combinaciones repetidas se rechazan antes de entrar en modo operativo; si Windows u otra aplicación ya reservó una combinación opcional, el error queda en consola y en el log, mientras TenchyShell continúa funcionando.

El selector de ventanas usa `Alt+Tab` por defecto y reemplaza el conmutador de Windows mientras TenchyShell está activo: enumera únicamente el workspace actual. Mantén Alt, usa Tab o Shift+Tab para recorrer y suelta Alt para confirmar; Escape cancela. Puedes configurar otro atajo si necesitas conservar el comportamiento nativo.

- `Ctrl+Alt+Enter`: terminal.
- `Ctrl+Alt+E`: gestor de archivos configurado.
- `Ctrl+Alt+Space`: launcher.
- `Ctrl+Alt+B`: navegador.
- `Ctrl+Alt+Shift+E`: recuperación, inicia `explorer.exe`.
- `Ctrl+Alt+1..9`: cambiar al workspace 1..9.
- `Ctrl+Alt+Shift+1..9`: mover la ventana activa al workspace 1..9.
- `Ctrl+Win+1..9`: colocar la ventana activa en la zona de layout configurada.

`Win+Q` solicita el cierre normal de la ventana activa. Las aplicaciones pueden mostrar sus propios diálogos de guardado; TenchyShell nunca termina el proceso de forma forzada.

Las teclas de función `F1` a `F24` pueden usarse sin modificadores. Si F12 no está reservado en tu sesión, puedes cambiar el launcher así:

```toml
[hotkeys]
launcher = "F12"
```

Detén cualquier instancia anterior de TenchyShell y vuelve a iniciarla con ese archivo TOML para aplicar el cambio.

Los hotkeys de workspaces se configuran en `[hotkeys.workspaces]` mediante `switch_1` a `switch_9` y `move_1` a `move_9`.

Las operaciones básicas de ventana usan `[hotkeys.window]`: flechas para mover, `resize_grow`/`resize_shrink` para cambiar tamaño, `maximize`, `restore` y `focus`. Las operaciones respetan el área de trabajo del monitor y no terminan procesos.

El layout inicial se define en `[layout]` y usa dos columnas con una fila (`1x2`). Las zonas se expresan con coordenadas normalizadas y las hotkeys se configuran en `[hotkeys.layout]`. El layout selecciona el monitor exacto, `primary` o `*`, y usa el área de trabajo real con DPI por monitor. Durante el arrastre, `Ctrl+Shift` muestra un overlay click-through y permite soltar la ventana en la zona resaltada.

## Funciones principales

- Lanzamiento del terminal, gestor de archivos y navegador configurados.
- Launcher nativo para buscar aplicaciones instaladas y aplicaciones MSIX.
- Ejecución de comandos `!comando` en PowerShell interactivo dentro del terminal configurado.
- Workspaces 1..9, cambio de workspace y traslado de ventanas.
- Movimiento, redimensionamiento, maximización, restauración y foco de ventanas.
- Layout por zonas con `Ctrl+Win+1..9`.
- Overlay de arrastre con `Ctrl+Shift` para seleccionar una zona visualmente.
- Layouts independientes por monitor, coordenadas negativas y DPI por monitor.
- Panel informativo auto-ocultable con workspace y hora local.
- Bandeja propia Win32 con `Ctrl+Alt+T`, independiente de Explorer.
- Cierre cooperativo de la ventana activa.
- Recuperación mediante `explorer.exe`.
- Acciones de sesión para cerrar sesión, apagar o reiniciar, siempre con `--confirm`.
- Diagnóstico de dependencias y logs en `%LOCALAPPDATA%\TenchyShell\logs\`.

El dock propio se organiza en `equipo`, `aplicaciones` y `sesion`; sus acciones
de sesión requieren confirmación doble. La guía de Yazi es de sólo lectura y
usa `YAZI_CONFIG_HOME` o `%APPDATA%\yazi\config`, sin ejecutar contenido de
`keymap.toml`.

La aplicación no reemplaza permanentemente Winlogon, no implementa una taskbar
completa y no incluye búsqueda web, plugins ni un administrador de archivos
interno. Su bandeja es propia y solo expone integraciones declaradas.

### Bandeja del sistema

`Ctrl+Alt+T` abre la superficie de bandeja propia de TenchyShell. También puede abrirse haciendo clic sobre el panel izquierdo cuando está visible; el menú aparece desplegado a su derecha. No inicia, enfoca ni usa `explorer.exe`. La superficie ya tiene navegación por teclado y ciclo de vida propio; los iconos de aplicaciones de terceros requieren integración explícita porque Windows no ofrece una API pública para enumerarlos o reubicarlos automáticamente.

Los elementos estáticos y dinámicos se configuran en `[system_tray]`. Un elemento dinámico ejecuta el `command` con sus `arguments` y debe devolver JSON con `text`, `tooltip`, `icon`, `state` y `action`. Consulta `scripts/mouse-battery.example.ps1` como ejemplo; el script puede reemplazarse por uno específico del fabricante del dispositivo.

### Idioma de teclado

El elemento `Idioma` de la bandeja muestra el método de entrada activo de la
ventana que tenía el foco antes de abrirla. Selecciónalo con `Enter` o clic para
ver los idiomas y distribuciones que Windows ya tiene habilitados; la opción
activa se marca con `*`. Al elegir otro, TenchyShell solicita el cambio a esa
ventana y actualiza el estado sin iniciar Explorer ni instalar paquetes de
idioma.

La sección opcional `[input_language]` permite deshabilitar el elemento,
cambiar su título, usar `label_format = "short"` (`ES`, `EN`) o `"full"`, y
definir un `hotkey` para abrir directamente el selector. Algunos IME,
aplicaciones elevadas, UWP/WinUI o sesiones remotas pueden rechazar o aplicar el
cambio de forma diferida; el error se registra y la configuración avanzada se
mantiene en Windows.

Para validar o publicar TenchyShell 0.9.0:

```powershell
dotnet test TenchyShell.slnx
.\scripts\publish.ps1 -Configuration Release
.\publish\TenchyShell\Release\win-x64\TenchyShell.exe --check .\publish\TenchyShell\Release\win-x64\TenchyShell.example.toml
```

## Panel informativo

El panel opcional se controla con `[OPTIONALS].dock` y está habilitado por
defecto. También debe estar habilitado en `[status_panel]`:

```toml
[status_panel]
enabled = true
hotkey = "Ctrl+Alt+S"
width = 220
height = 96
edge_zone = 4
monitor = "primary"
```

Permanece oculto al iniciar. `Ctrl+Alt+S` lo muestra u oculta de forma persistente; llevar el mouse al borde izquierdo lo muestra temporalmente y se oculta al salir del panel. No recibe foco ni comandos y solo muestra el workspace activo y la hora local.

## Launcher mínimo

El launcher propio se abre con `Ctrl+Alt+Space` por defecto y busca aplicaciones del Menú Inicio y de `shell:AppsFolder`. La búsqueda funciona con el teclado: escribe texto, usa las flechas y presiona `Enter` para lanzar; `Escape` cancela. El hotkey se puede cambiar en `[hotkeys].launcher`; `Win+Space` y `Win+Alt+Space` pueden estar reservados por Windows o PowerToys. Si `[OPTIONALS].application_search = false` o `[launcher].enabled = false`, no se crea.

Para ejecutar un comando en la terminal configurada, escribe `!` seguido del comando y presiona `Enter`:

```text
!ipconfig
!git status
!dotnet build
```

El comando se ejecuta en una sesión persistente de PowerShell dentro del terminal configurado. Por defecto se usa Windows Terminal (`wt.exe`). La ventana del launcher pide confirmación antes de abrir la terminal.

Los logs de ejecución deben escribirse en:

```text
%LOCALAPPDATA%\TenchyShell\logs\
```

La carpeta `logs/` del repositorio solo documenta la ubicación reservada; no debe contener logs reales ni datos de usuario.

## Prueba del message loop y recuperación

Ejecutar el shell desde una consola de desarrollo:

```powershell
dotnet run --project src/TenchyShell.App/TenchyShell.App.csproj
```

La aplicación debe permanecer ejecutándose sin mostrar una ventana propia. Durante el desarrollo:

- `Ctrl+C` solicita un cierre limpio y libera la ventana de mensajes y el hotkey registrado.
- el hotkey configurado en `recovery` inicia `explorer.exe` como mecanismo de recuperación.

### Modo de prueba sin Explorer

Solo en una VM o usuario secundario, TenchyShell puede detener Explorer tras haber registrado el hotkey de recuperación:

```powershell
dotnet run --project src/TenchyShell.App/TenchyShell.App.csproj -- --without-explorer config/TenchyShell.without-explorer.example.toml
```

El programa registra primero el hotkey obligatorio de recuperación y
mantiene operativo el message loop mientras solicita la salida cooperativa
de `explorer.exe`. El inicio continúa tras verificar que el escritorio, la
barra de tareas y todos los procesos Explorer de la sesión han desaparecido
de forma estable.

Para una prueba controlada inmediatamente después de iniciar sesión, se
puede combinar `--force-explorer-residual` con `--without-explorer`. Esta
opción autoriza un cierre forzado acotado del proceso original si el
cierre cooperativo se queda incompleto y se cumplen las comprobaciones de
identidad y estado. Consulta [Operación segura](docs/OPERATIONS.md) para las
condiciones de uso y recuperación.

Realiza las pruebas sin Explorer en una máquina virtual o con un usuario
secundario. Para recuperar la sesión, pulsa el hotkey de recuperación
configurado, espera que Explorer aparezca y luego cierra TenchyShell con
`Ctrl+C`.

Cuando la salida de Explorer termina limpiamente, TenchyShell usa el área completa de cada monitor para sus operaciones de layout, movimiento, redimensionado, panel y bandeja. Al recuperar Explorer vuelve a respetar el área reservada por su taskbar; TenchyShell no modifica el área global de trabajo de Windows.

## Seguridad durante el desarrollo

No cambiar permanentemente la configuración de Winlogon. Las pruebas sin `explorer.exe` deben realizarse primero en una máquina virtual o con un usuario secundario y siempre debe conservarse una ruta para iniciar `explorer.exe` manualmente.

La verificación manual completa y las limitaciones conocidas están en [`docs/MANUAL_TESTING.md`](docs/MANUAL_TESTING.md).
