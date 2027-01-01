# Pruebas manuales de TenchyShell

Ejecuta las comprobaciones normales en Windows 11 Pro y LTSC. La candidata 0.9.0
de uso diario se limita a LTSC con un monitor y Explorer disponible. Antes de
comenzar, confirma que los comandos del TOML están disponibles. Si se usa Yazi,
configura `use_terminal = true` y comprueba `yazi.exe`.

## Preparación

```powershell
dotnet build TenchyShell.slnx
dotnet test TenchyShell.slnx
.\scripts\test-installer.ps1
dotnet run --project src/TenchyShell.App/TenchyShell.App.csproj -- config/TenchyShell.example.toml
```

El perfil de ejemplo usa `Ctrl+Alt+Enter`, `Ctrl+Alt+E`, `Ctrl+Alt+Space`,
`Ctrl+Alt+B` y `Ctrl+Alt+Q` para reducir conflictos con Windows. En ese perfil,
la acción de archivos abre `explorer.exe`; para comprobar Arke, configura su ruta
con `use_terminal = false` antes de seguir la prueba correspondiente.

## Diagnóstico y release — Hito 0.5

Antes de iniciar una sesión de prueba, ejecutar:

```powershell
dotnet run --project src/TenchyShell.App/TenchyShell.App.csproj -- --check config/TenchyShell.example.toml
```

El comando no registra hotkeys, no inicia ventanas y no detiene Explorer. Debe mostrar `[OK]` para Windows Terminal, PowerShell, `explorer.exe` y el navegador configurado en el ejemplo. Si una dependencia no está instalada, corregirla o confirmar que la advertencia es esperada. `--check` escribe logs y puede migrar datos heredados.

Para generar artefactos reproducibles:

```powershell
.\scripts\publish.ps1 -Configuration Debug
.\scripts\publish.ps1 -Configuration Release
```

Verificar que existan `publish/TenchyShell/Debug/win-x64/TenchyShell.exe`, `publish/TenchyShell/Release/win-x64/TenchyShell.exe` y ambos archivos TOML de ejemplo. Probar cada publicación con `--check` antes de iniciar el perfil normal.

## Hito 0.7.7 — Release instalable

- [ ] Con el árbol limpio, ejecutar `dotnet test TenchyShell.slnx`, `./scripts/test-installer.ps1` y `./scripts/publish.ps1 -Configuration Release`.
- [ ] Para una versión aprobada, crear el tag válido `vX.Y.Z` en el commit correspondiente. El push del tag construye y valida los artefactos sin publicar. Ejecutar `Release` mediante `workflow_dispatch` sobre ese tag e indicar el SHA completo aprobado en `approved_sha` para publicar tras las comprobaciones y la aprobación obligatoria del entorno.
- [ ] Proteger los tags de versión contra cambios y eliminaciones mediante reglas de GitHub. El workflow comprueba el SHA remoto antes de crear el borrador y después de adjuntar los archivos. La protección externa limita la carrera entre la última consulta y la publicación.
- [ ] Descargar ZIP, `.sha256` y `Install-TenchyShell.ps1`; comprobar el checksum e instalar en una carpeta de prueba con el bootstrapper.
- [ ] Ejecutar `TenchyShell.exe --check` desde la instalación. Confirmar que Windows Terminal se detecta o se instala mediante WinGet y que el instalador detecta Arke en su ruta habitual o advierte si falta.
- [ ] Cambiar el navegador en `%USERPROFILE%\.config\tenchyshell\config.toml`, reinstalar y confirmar que el TOML y scripts existentes se conservan.
- [ ] En un usuario secundario o VM, ejecutar el perfil publicado con `--without-explorer`, recuperar Explorer con `Ctrl+Alt+Shift+E` y confirmar que Winlogon no cambia.
- [ ] Conservar URL de CI, checksum, salida de `--check` y resultados de la sesión aislada.

## Publicación automática de GitHub Actions

Estas comprobaciones requieren un repositorio de prueba con las mismas reglas
de protección. No crear tags ni releases de prueba en el repositorio de
producción.

- [ ] Configurar el entorno `release` con revisores obligatorios, deshabilitar
  la omisión de las reglas por administradores y permitir
  `master` y, para la ruta manual, tags de versión. Comprobar que las reglas y
  permisos del repositorio permiten la consulta del entorno y la creación
  de tags y releases.
- [ ] Fusionar un PR de `testing` a `master` con cambio válido de
  `ProductInfo.Version`. Confirmar que el SHA del evento coincide con
  `merge_commit_sha` y que solo se publica tras las pruebas, las atestaciones
  y la aprobación real del entorno.
- [ ] Probar una fusión sin cambio de versión, un push directo y un PR desde
  otra rama o repositorio. Confirmar que no publican. Comprobar también squash
  y rebase cuando estén habilitados.
- [ ] Comprobar que las atestaciones del ZIP y del instalador identifican
  `refs/heads/master` y el SHA exacto del evento. Confirmar que el tag apunta
  al mismo SHA y que los assets y el checksum coinciden.
- [ ] Sin revisores obligatorios, comprobar que el job rechaza la publicación
  antes de crear el tag. Verificar que un tag existente con otro SHA o un
  release existente detiene la operación sin sobrescribirlos.
- [ ] Comprobar que el historial del run contiene una aprobación de usuario
  para el ID del entorno `release`. Un reintento del job debe detenerse sin
  publicar aunque el run anterior tenga una aprobación.
- [ ] Simular una interrupción tras crear el tag. Revisar tags, releases y
  borradores. Si el SHA coincide y no hay release ni borrador, iniciar un run
  nuevo sobre el tag con `approved_sha` y aprobarlo. Un borrador parcial bloquea
  la publicación automática y requiere revisión manual de sus assets y procedencia.
- [ ] Verificar en un repositorio de prueba que un cambio de tag durante la carga
  deja el borrador sin publicar y que no se reemplazan releases ni assets.
- [ ] Para la ruta manual, verificar `workflow_dispatch` sobre el tag con
  `approved_sha` correcto e incorrecto. Confirmar que las atestaciones usan
  `refs/tags/<tag>` y que un push de tag por sí solo no publica.

## Consolidación y rendimiento — Hitos 0.7.6 y 0.8.7

- [ ] Con una copia de prueba en `%LOCALAPPDATA%\MinimalShell`, iniciar
  TenchyShell y confirmar que los perfiles conocidos, el estado válido del
  fondo y el log se copian a `%LOCALAPPDATA%\TenchyShell` sin borrar el origen.
- [ ] Repetir el inicio: no se duplican archivos ni se sobrescribe un destino
  diferente; los conflictos aparecen en consola y `tenchyshell.log`.
- [ ] Confirmar que no puede ejecutarse simultáneamente una instancia antigua
  que posea `Local\MinimalShell.SingleInstance` y una instancia TenchyShell.
- [ ] Abrir la bandeja y confirmar que aparece inmediatamente con `Red` en
  estado de consulta; la enumeración WLAN se completa después sin congelar el
  teclado, el mouse ni el message loop.
- [ ] Antes del Día 0, publicar Release desde un árbol limpio, ejecutar la suite,
  `scripts/test-performance.ps1` y el smoke test `TenchyShell / Idle`; comprobar
  la ausencia de `Shell_TrayWnd` y la ruta de recuperación manual.
- [ ] Ejecutar la medición oficial `TenchyShell / Idle` descrita en
  `docs/PERFORMANCE.md`, con cinco repeticiones, y conservar el JSON, el estado
  de limpieza y el análisis de recursos fuera del repositorio.
- [ ] Confirmar que `summary.md` muestra `Core`, `ShellSession` y el observador,
  que el PID del observador no participa en ningún agregado y que el modo
  automatizado no crea ni amplía archivos de telemetría live.
- [ ] Anotar hardware, build de Windows, commit, estado del árbol, procesos
  incluidos, muestras descartadas y limitaciones antes de comparar medianas.

## Perfil normal

- [ ] Confirmar que existe un log en `%LOCALAPPDATA%\TenchyShell\logs\tenchyshell.log`.
- [ ] `Ctrl+Alt+Space`: el launcher aparece, recibe foco, busca una aplicación Win32 y una MSIX; `Enter` las abre y `Escape` cancela.
- [ ] `Ctrl+Alt+Enter`: abre Windows Terminal.
- [ ] `Ctrl+Alt+E`: abre el gestor configurado. Con Arke y `use_terminal = false`, lo abre directamente. Con Yazi y `use_terminal = true`, abre Yazi en una única ventana de Windows Terminal.
- [ ] En el perfil sin Explorer, `Win+F` abre el gestor configurado, Arke directamente si `use_terminal = false` y su ruta es válida.
- [ ] `Ctrl+Alt+B`: abre el navegador configurado.
- [ ] `Ctrl+Alt+Q`: cierra Bloc de notas y permite su diálogo normal de guardado cuando corresponde.
- [ ] `Ctrl+Alt+1` y `Ctrl+Alt+2`: alternan entre dos workspaces sin terminar las aplicaciones.
- [ ] `Ctrl+Alt+Shift+2`: mueve la ventana activa al workspace 2; al cambiar allí, vuelve a mostrarse y recibe foco.
- [ ] `Ctrl+Alt+Left/Right/Up/Down`: mueve la ventana activa dentro del área del monitor.
- [ ] `Ctrl+Alt+Shift+Right/Left`: aumenta y reduce el tamaño sin salir del monitor.
- [ ] `Ctrl+Alt+M` y `Ctrl+Alt+R`: maximiza y restaura la ventana activa.
- [ ] `Ctrl+Alt+F`: devuelve el foco a la ventana activa válida.
- [ ] `Ctrl+Alt+T`: muestra la bandeja propia sin iniciar ni enfocar Explorer; `Tab`/flechas navegan, `Enter` abre terminal/gestor de archivos/navegador y `Escape` la cierra.
- [ ] Con al menos dos idiomas o distribuciones habilitados en Windows, abrir la bandeja sobre Notepad, seleccionar `Idioma` y elegir la otra opción con flechas y `Enter`; comprobar que el texto introducido usa la nueva distribución. El elemento activo se marca con `*` y el dock muestra su etiqueta (`ES`/`EN` por defecto).
- [ ] Repetir el cambio desde Windows Terminal y una aplicación MSIX. Si un IME o una aplicación elevada rechaza el cambio, confirmar que TenchyShell registra el error y continúa funcionando.
- [ ] Con `config/TenchyShell.example.toml`, el elemento `Mouse` actualiza su texto mediante `scripts/mouse-battery.example.ps1`; si no hay batería WMI, muestra `N/D` sin terminar el shell.
- [ ] `Ctrl+Alt+S`: muestra y oculta el panel informativo sin robar el foco; el borde izquierdo lo muestra temporalmente.
- [ ] Al hacer clic sobre el panel izquierdo visible, se abre el menú desplegable de bandeja a su derecha.
- [ ] En la bandeja, `Red` muestra el estado de las interfaces y `Enter` actualiza el centro propio sin iniciar Explorer.
- [ ] Si existe Wi-Fi, `Red` lista cada SSID con porcentaje de señal, protección y `[Conectar]`/`[Desconectar]`; seleccionar la acción actualiza el estado sin iniciar Explorer.
- [ ] Si existe Ethernet activa, `Red` indica `Cable`, la IP IPv4 y la velocidad negociada (`100 Mb/s`, `1 Gb/s` o similar), y permite `[Desconectar]`.
- [ ] Con permisos suficientes, una interfaz Ethernet inactiva ofrece `[Conectar]`; sin permisos, el error queda registrado sin bloquear TenchyShell.
- [ ] `Fondos` carga en segundo plano las imágenes soportadas de `Imágenes`; seleccionar una aplica el fondo sin iniciar Explorer.
- [ ] Tras seleccionar un fondo, cerrar y volver a iniciar TenchyShell: el mismo fondo se restaura desde `%LOCALAPPDATA%\TenchyShell\state\wallpaper.json`. Si la imagen fue eliminada, TenchyShell inicia sin bloquearse.
- [ ] El panel refleja el workspace activo y actualiza la hora cada segundo aproximadamente.
- [ ] `Ctrl+Alt+Shift+E`: inicia Explorer si no estaba ejecutándose.
- [ ] Cerrar TenchyShell con `Ctrl+C`; confirmar en el log que se liberaron hotkeys y recursos.
- [ ] Intentar abrir una segunda instancia; confirmar que informa que ya existe una en ejecución.

## Ventanas elevadas — comprobación opcional

Realiza la prueba con Explorer disponible, TenchyShell con permisos normales y documentos guardados. No eleves aplicaciones automáticamente para esta prueba. Si ya tienes una ventana elevada disponible y es seguro usarla, comprueba lo siguiente.

- [ ] Prueba primero el posicionamiento y el cambio de workspace con una ventana normal de prueba.
- [ ] Repite con la ventana ya elevada e intenta posicionarla y cambiar de workspace. Anota si permanece visible, se mueve o rechaza la operación. Revisa el log por errores como `Win32=5`; la ausencia del código no descarta restricciones de Windows.
- [ ] Comprueba que TenchyShell sigue respondiendo y que puedes regresar al workspace original. Si la ventana queda oculta o inaccesible, usa una terminal o el Administrador de tareas y conserva disponible el atajo de recuperación de Explorer.

## Perfil sin Explorer

Solo en una VM o usuario secundario:

Usa explícitamente `config/TenchyShell.without-explorer.example.toml` o una
copia revisada de ese perfil con un gestor de archivos independiente de Explorer.

```powershell
dotnet run --project src/TenchyShell.App/TenchyShell.App.csproj -- --without-explorer config/TenchyShell.without-explorer.example.toml
```

En este perfil, TenchyShell espera que desaparezcan `Shell_TrayWnd`, la
ventana de escritorio del shell y todos los procesos `explorer.exe` de la
sesión durante un intervalo estable de 2 segundos. Conserva una terminal
funcional y el Administrador de tareas como vías independientes de
recuperación.

- [ ] Iniciar el perfil sin Explorer. Confirmar en consola/log que el registro efectivo del hotkey de recuperación precede a la solicitud de salida. Verificar que el splash muestra el progreso, responde durante la espera y se cierra al terminar o abortar el arranque.
- [ ] Provocar un fallo de registro del hotkey obligatorio de recuperación en un entorno controlado y comprobar que Explorer conserva su sesión.
- [ ] Confirmar que desaparecen la bandeja, el escritorio del shell y los procesos `explorer.exe` de la sesión durante 2 segundos antes de iniciar los módulos. Comprobar también el caso de Explorer previamente ausente.
- [ ] Si queda un proceso residual, verificar que el perfil predeterminado aborta con un diagnóstico observable sin solicitar su terminación forzada.
- [ ] Comprobar que varios procesos, una identidad ambigua o el relanzamiento de Explorer impiden iniciar la sesión sin Explorer y que se conserva la ruta de recuperación. Confirmar que Winlogon permanece intacto.
- [ ] Pulsar `Ctrl+Alt+Shift+E` y `Ctrl+C` por separado durante la transición. Confirmar cancelación, ausencia de nuevos intentos de cierre y un resultado de recuperación observable.
- [ ] Comprobar que, tras una salida parcial de Explorer o un fallo de arranque, la recuperación verifica el retorno del escritorio y la barra antes de declarar la sesión restaurada. Si persiste un proceso residual, comprobar el mensaje y usar el Administrador de tareas.
- [ ] Confirmar que el arranque exitoso utiliza el área completa del monitor y que el retorno de Explorer restaura el uso del área normal de trabajo.
- [ ] Probar launcher, terminal, gestor de archivos configurado, navegador y cierre de ventana.
- [ ] Pulsar `Ctrl+Alt+Shift+E` y comprobar que Explorer vuelve a iniciarse.
- [ ] Pulsar `Ctrl+Alt+T`; confirmar que no inicia Explorer, muestra la bandeja propia y se cierra con `Escape`.
- [ ] Con dos distribuciones ya habilitadas, abrir `Idioma` desde la bandeja, cambiar la selección y escribir en Notepad o Windows Terminal; comprobar que funciona sin Explorer y que `Ctrl+Alt+Shift+E` sigue recuperándolo.
- [ ] Cerrar TenchyShell con `Ctrl+C` y restaurar la sesión normal.

### Probar el cierre forzado opcional

Realizar esta validación al iniciar sesión en una VM o usuario secundario
con todos los datos guardados. Consultar [Operación segura](OPERATIONS.md)
para comprender las condiciones y el riesgo de interrumpir operaciones
pendientes de Explorer.

```powershell
dotnet run --project src/TenchyShell.App/TenchyShell.App.csproj -- --without-explorer --force-explorer-residual config/TenchyShell.without-explorer.example.toml
```

- [ ] Reproducir un Explorer residual tras el cierre cooperativo. Confirmar que se identifica al proceso original, se verifica la ausencia de superficies y ventanas de aplicación y se solicita una única terminación tras agotar la espera.
- [ ] Comprobar que la salida real del proceso y la ausencia estable de Explorer preceden al arranque. Registrar los tiempos, estado, PID y resultado de cada fase.
- [ ] Comprobar que un proceso previamente residual de identidad desconocida, una ventana de aplicación visible, el relanzamiento, un proceso adicional, la identidad inconclusa, un acceso denegado o la cancelación impiden el cierre forzado.
- [ ] Verificar que un fallo de terminación o de comprobación posterior aborta el arranque y permite recuperar la sesión. Confirmar las vías de recuperación independientes y el estado de otras sesiones.
- [ ] Confirmar que `--force-explorer-residual` requiere `--without-explorer`, y que su combinación con `--automated-benchmark` se rechaza antes de modificar la sesión.

## Hito 0.8.4 — Diagnóstico comparativo MSIX/UWP

En una VM o usuario secundario que ya se encuentre sin Explorer, obtén los AUMID
reales de Configuración y Calculadora con `Get-StartApps`, compila el binario y
ejecuta la comparación ETW:

```powershell
.\scripts\trace-packaged-activation-dependency.ps1 `
  -TenchyShellPath .\src\TenchyShell.App\bin\Debug\net10.0-windows\TenchyShell.exe `
  -ConfigurationPath .\config\TenchyShell.without-explorer.example.toml `
  -AppUserModelId '<AUMID-Configuracion>', '<AUMID-Calculadora>' `
  -AcknowledgeIsolatedSession
```

El script crea un perfil WPR temporal en `%TEMP%` y deja los dos ETL, la salida
de consola y un resumen JSON en `%LOCALAPPDATA%\TenchyShell\diagnostics`. Se
niega a funcionar si la sesión ya tiene `Shell_TrayWnd` o un `explorer.exe`
residual. El escenario B inicia Explorer explícitamente; su `finally` lo cierra
de forma cooperativa mediante TenchyShell.

- [ ] El resumen confirma `Shell_TrayWnd` ausente antes y después del ETL `without-explorer`.
- [ ] El resumen confirma `Shell_TrayWnd` presente antes y después del ETL `with-explorer`.
- [ ] Ambos ETL contienen la misma matriz: Configuración y Calculadora con `in-process` y `local-server`.
- [ ] En WPA, correlacionar el hilo bloqueado en `ActivateApplication` con COM/RPC, CLSID y PID/imagen del servidor esperado.
- [ ] Declarar dependencia directa de Explorer solo si el destino es `explorer.exe` o un servidor COM alojado explícitamente por Explorer y el escenario B elimina la espera.
- [ ] Si el destino es `RuntimeBroker.exe`, `dllhost.exe`, `svchost.exe` u otro proceso, documentar la dependencia de ese broker o componente de sesión, no de Explorer.
- [ ] Si B funciona pero WPA no identifica el servidor, documentar solo una dependencia del entorno iniciado por Explorer.
- [ ] Tras documentar la conclusión, eliminar los ETL locales por contener rutas, PID y actividad de la sesión.

## Acciones destructivas

Solo en una sesión desechable. Las acciones requieren `--confirm` y no se deben ejecutar como parte de las pruebas automatizadas:

```powershell
dotnet run --project src/TenchyShell.App/TenchyShell.App.csproj -- --session logout --confirm
dotnet run --project src/TenchyShell.App/TenchyShell.App.csproj -- --session shutdown --confirm
dotnet run --project src/TenchyShell.App/TenchyShell.App.csproj -- --session restart --confirm
```

## Limitaciones conocidas

- `Win+Enter` está reservado por Windows, incluso sin Explorer; el perfil alternativo usa `Ctrl+Alt+Enter`.
- Otros `Win+…` pueden ser reservados por Windows o por aplicaciones instaladas; TenchyShell informa cada conflicto en consola y log.
- TenchyShell no reemplaza permanentemente el shell de Winlogon ni ofrece una taskbar completa; la bandeja propia no captura iconos privados de Explorer.
- El catálogo de aplicaciones se limita al Menú Inicio y `shell:AppsFolder`; no busca ejecutables en todo el disco.
- La ejecución `!comando` abre PowerShell en Windows Terminal después de confirmar dentro del launcher.
## Hito 0.4 — Panel informativo

Con TenchyShell ejecutándose y Explorer disponible:

1. Confirma que no aparece ninguna ventana del panel al iniciar.
2. Pulsa `Ctrl+Alt+S`; debe aparecer un panel de aproximadamente `220x96` en el centro del borde izquierdo.
3. Verifica que la aplicación activa conserva el foco.
4. Pulsa nuevamente `Ctrl+Alt+S`; el panel debe ocultarse.
5. Lleva el cursor a los primeros 4 píxeles del borde izquierdo; el panel debe aparecer.
6. Aleja el cursor del panel; debe ocultarse automáticamente.
7. Vuelve a mostrarlo con el hotkey, mueve el cursor y confirma que permanece visible.
8. Cambia de workspace con los hotkeys configurados y confirma que `Workspace N` se actualiza.
9. Cierra TenchyShell con `Ctrl+C` y confirma que el panel desaparece sin errores.

Repite la comprobación en una VM o usuario secundario con el perfil `config/TenchyShell.without-explorer.example.toml`.

## Hito 0.6.2 — Colocación por hotkeys

Con TenchyShell ejecutándose y una configuración con `[layout]` habilitado:

1. Abre Notepad y Windows Terminal.
2. Pulsa `Ctrl+Win+1`; la ventana activa debe ocupar la mitad izquierda.
3. Pulsa `Ctrl+Win+2`; la ventana activa debe ocupar la mitad derecha.
4. Maximiza una ventana y repite el paso anterior; debe restaurarse y colocarse.
5. Confirma que TenchyShell no roba el foco ni modifica su propio panel o launcher.
6. Pulsa `Ctrl+Win+3..9`; si no existen zonas configuradas, debe registrarse un mensaje claro sin terminar TenchyShell.

## Hito 0.6.3 — Overlay durante el arrastre

Con TenchyShell ejecutándose y `[layout].enabled = true`:

1. Abre Notepad o Windows Terminal y realiza un arrastre normal; el overlay no debe aparecer.
2. Mantén `Ctrl+Shift`, pulsa el botón izquierdo sobre la ventana y arrástrala; debe aparecer el overlay sin robar el foco.
3. Mueve el cursor entre las zonas; solo la zona bajo el cursor debe resaltarse.
4. Suelta sobre una zona; la ventana debe restaurarse si estaba maximizada y ocupar esa zona.
5. Repite el arrastre y pulsa `Escape`; la ventana debe conservar su geometría original.
6. Repite el arrastre y suelta `Ctrl` o `Shift`; el overlay debe cancelarse sin mover la ventana.
7. Repite el arrastre y suelta fuera de una zona; no debe cambiar la geometría.
8. Cierra TenchyShell con `Ctrl+C`; confirma en el log que el overlay desaparece y que los hooks se liberan sin terminar la sesión.

## Hito 0.6.4 — Multi-monitor y DPI

Con dos monitores conectados y `[layout]` habilitado:

1. Ejecuta `--check` y confirma que la configuración es válida.
2. Define un bloque de zonas con `monitor = "primary"` y otro con el identificador exacto de un monitor, por ejemplo `monitor = '\\.\DISPLAY2'`.
3. Abre Notepad en cada monitor y aplica `Ctrl+Win+1..9`; cada monitor debe usar su layout correspondiente.
4. Coloca un monitor a la izquierda del primario y confirma que las ventanas conservan coordenadas negativas válidas.
5. Repite la prueba arrastrando con `Ctrl+Shift` hacia una zona del monitor secundario.
6. Confirma que la ventana queda dentro del área de trabajo y no debajo de la taskbar.
7. Si los monitores tienen escalas DPI distintas, confirma que las zonas mantienen sus proporciones y que el overlay aparece en el monitor correcto.
8. Repite con `config/TenchyShell.without-explorer.example.toml` en una VM o usuario secundario.

## Hito 0.6.5 — Integración y release

1. Ejecuta `dotnet build TenchyShell.slnx` y confirma cero advertencias y errores.
2. Ejecuta `dotnet test TenchyShell.slnx` y confirma que Core y Workspaces pasan.
3. Ejecuta `--check` con ambos TOML de ejemplo; debe mostrar también el diagnóstico `[OK]` de layout.
4. Genera las publicaciones Debug y Release:

   ```powershell
   .\scripts\publish.ps1 -Configuration Debug
   .\scripts\publish.ps1 -Configuration Release
   ```

5. Ejecuta `--check` usando los TOML copiados dentro de `publish/TenchyShell/Debug/win-x64` y `publish/TenchyShell/Release/win-x64`.
6. Inicia la publicación Release, prueba hotkeys, launcher, panel y layout, y ciérrala con `Ctrl+C`.
7. Confirma en `%LOCALAPPDATA%\TenchyShell\logs\tenchyshell.log` que se liberaron hotkeys, hooks y recursos Win32.
8. Repite el cierre con Explorer activo y en una VM o usuario secundario sin Explorer.

## Interceptación opcional de hotkeys en conflicto

- [ ] En Windows 11 Pro y LTSC, reserva un atajo opcional con otra aplicación. Con `override_conflicts = false`, confirma el error 1409 y el aviso de inicio.
- [ ] Activa la opción y repite. Comprueba el log de interceptación, la acción, las repeticiones y la liberación de la tecla. Verifica que otros atajos y la escritura normal funcionan.
- [ ] Reserva Ctrl+Win+1..9 para acciones de zona. Con la opción activa y error 1409, comprueba el despacho de cada zona, las repeticiones y la liberación. Verifica que acciones ajenas a zonas, cero, teclado numérico y modificadores adicionales no reciben esta excepción.
- [ ] Comprueba un atajo libre con la opción activa. Debe figurar como registrado mediante `RegisterHotKey`.
- [ ] Comprueba conflictos internos, Alt+Tab, AltGr y la recuperación de Explorer. Verifica que los atajos protegidos siguen disponibles y que no aparecen teclas recibidas en los logs.
- [ ] Reserva un atajo opcional Win+1 u otro Win permitido y activa la interceptación. Prueba Win izquierdo y derecho, mantén la tecla principal para comprobar las repeticiones y suelta Win. Confirma que la acción se ejecuta una vez y que Inicio no aparece. Repite con Alt y Shift, y comprueba que pulsar Win solo conserva su comportamiento. La máscara sintética puede fallar por UIPI ante diferencias de integridad. Comprueba que la acción sigue funcionando en ese caso. Cierra con Ctrl+C y confirma que la aplicación que reservaba el atajo vuelve a recibirlo.
- [ ] Repite con el selector de ventanas deshabilitado y con Explorer disponible antes de probar una sesión sin Explorer en un entorno controlado.

## Recursos de capturas con benchmark opt-in

- [ ] En Windows 11 Pro y LTSC, activa `[benchmark].enabled` y realiza una captura completa y otra de región. Comprueba un evento `before` y uno `after` por operación aceptada en la telemetría live.
- [ ] Cancela una selección con Escape, intenta repetir el atajo durante una captura y cierra el shell con una selección abierta. Comprueba resultados `cancelled` y `shutdown`, sin eventos para solicitudes rechazadas.
- [ ] Prueba el portapapeles ocupado y una carpeta de destino no disponible. Comprueba el resultado `partial` cuando solo un destino funciona y `error` cuando ninguno funciona. Verifica que el flujo de entrega sigue operativo.
- [ ] Comprueba que los eventos no incluyen rutas, píxeles, HWND ni contenido del portapapeles. Repite con el benchmark deshabilitado y confirma que no se emiten estos eventos.
