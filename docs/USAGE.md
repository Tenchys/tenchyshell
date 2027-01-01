# Uso y configuración

En 0.9.0, la candidata de uso diario se evalúa en Windows 11 LTSC con un
monitor y Explorer disponible. La sesión sin Explorer sigue siendo una meta
pendiente. `--without-explorer` permite probar la transición en un entorno
aislado y todavía requiere funcionalidades antes de considerarse completa.

Inicia TenchyShell con un TOML. Para uso diario, revisa el archivo instalado en
`%USERPROFILE%\.config\tenchyshell\config.toml` o copia y edita
`config/TenchyShell.example.toml` en una ubicación propia. Sin argumento se usa
el TOML de usuario si existe y, en su ausencia, los valores incorporados.
El perfil de ejemplo activa la API local y la TUI. La API incorporada está
deshabilitada por defecto. Revisa `[api].enabled` y `[tui].enabled` si no deseas
estas funciones.

```powershell
dotnet run --project src/TenchyShell.App/TenchyShell.App.csproj -- .\config\TenchyShell.example.toml
```

`--check <toml>` valida dependencias y configuración sin registrar hotkeys ni
cambiar la sesión. Reinicia el shell para aplicar cambios TOML.

Al iniciar, TenchyShell abre una pestaña del terminal configurado con su TUI.
La TUI también puede ejecutarse directamente con `TenchyShell.exe --tui
<ruta.toml>`; no crea ventanas Win32 ni registra hotkeys. `--without-tui`
mantiene el shell sin abrir esa pestaña durante diagnóstico o recuperación.

## Splash de inicio

El arranque interactivo normal muestra un splash Win32/GDI temporal que informa
las fases reales de preparación. Usa el mismo message loop de TenchyShell, no
inicia Explorer y se cierra y libera antes de que comience la sesión normal.
No se muestra en `--check`, `--launch`, `--session`, `--tui`,
`--diagnose-packaged` ni `--automated-benchmark`.

Para una captura manual, `--keep-splash` conserva la superficie visible cuando
la sesión ya está preparada. Haz clic sobre ella para cerrarla sin detener el
shell:

```powershell
TenchyShell.exe --keep-splash --without-tui .\config\TenchyShell.example.toml
```

Si no puede crearse el splash o falla una fase obligatoria, TenchyShell cierra
la superficie, informa el error en consola y logs, y termina con un código de
error.

## Diagnóstico comparativo de activación MSIX/UWP

`--diagnose-packaged` ejecuta la activación oficial por `AppUserModelId` dentro
de una instancia real de TenchyShell. Compara `CLSCTX_INPROC_SERVER` y
`CLSCTX_LOCAL_SERVER` sin usar `explorer.exe` como fallback ni abrir la TUI.
Se puede repetir un AUMID; `both` es el contexto predeterminado y el cierre
acotado es obligatorio.

```powershell
TenchyShell.exe --diagnose-packaged <AUMID-1> --diagnose-packaged <AUMID-2> `
  --activation-context both --exit-after-seconds 30 --without-tui config.toml
```

La consola muestra AUMID, contexto, estado de Explorer, PID, HRESULT y las
marcas temporales de cada intento. Los logs permanentes solo registran el
contexto, el estado de Explorer, el resultado y el HRESULT. Obtén los AUMID
reales con `Get-StartApps` antes de probar. Para la variante sin Explorer usa
solo una VM o usuario secundario y `--automated-benchmark --without-explorer`;
el mecanismo de benchmark no restaura Explorer al finalizar; la recuperación
posterior es manual.

### Comparación ETW controlada

Para atribuir una espera en `ActivateApplication`, el script
[`trace-packaged-activation-dependency.ps1`](../scripts/trace-packaged-activation-dependency.ps1)
captura dos ETL comparables: primero sin Explorer y después con Explorer
iniciado explícitamente. Requiere Windows Performance Toolkit (`wpr.exe`) y una
VM o usuario secundario que ya comience sin `Shell_TrayWnd` ni `explorer.exe`.
No usa Explorer como fallback del launcher, no toca Winlogon, el registro,
paquetes ni servicios.

Obtén los AUMID de Configuración y Calculadora con `Get-StartApps` y ejecuta,
por ejemplo, contra un binario ya compilado:

```powershell
.\scripts\trace-packaged-activation-dependency.ps1 `
  -TenchyShellPath .\src\TenchyShell.App\bin\Debug\net10.0-windows\TenchyShell.exe `
  -ConfigurationPath .\config\TenchyShell.without-explorer.example.toml `
  -AppUserModelId '<AUMID-Configuracion>', '<AUMID-Calculadora>' `
  -AcknowledgeIsolatedSession
```

La confirmación de PowerShell es deliberada. El script crea el perfil `.wprp`
en `%TEMP%`, lo elimina en `finally` y guarda los ETL, salida de consola y un
resumen JSON en `%LOCALAPPDATA%\TenchyShell\diagnostics`. Cada traza queda en
memoria y no puede durar más de 60 segundos; TenchyShell termina justo tras la
matriz de diagnóstico cuando no hay bloqueo. Si llega a iniciar Explorer para
el escenario B, el bloque `finally` solicita su salida cooperativa mediante
TenchyShell y valida que `Shell_TrayWnd` desapareció.

En WPA, correlaciona el hilo de TenchyShell bloqueado en
`ActivateApplication` con COM/RPC, CLSID y el PID/imagen del servidor. Declara
una dependencia directa de Explorer solo si el destino es `explorer.exe` (o un
servidor COM alojado explícitamente por él) y el escenario B elimina la espera.
Si aparece `RuntimeBroker.exe`, `dllhost.exe`, `svchost.exe` u otro proceso, la
dependencia es de ese broker o componente de sesión. Si B funciona pero la
traza no identifica el servidor, documenta únicamente una dependencia del
entorno iniciado por Explorer. Los ETL incluyen rutas, PID y actividad de la
sesión: consérvalos localmente solo hasta documentar la conclusión y elimínalos
después de revisarlos.

## Uso diario

- **Launcher:** busca aplicaciones Win32 y MSIX; `Enter` abre y `Escape` cierra.
- **Workspaces:** cada uno conserva sus ventanas; las demás se ocultan al
  cambiar. El hotkey configurado mueve la activa entre workspaces.
- **Selector:** `Alt+Tab` muestra las ventanas del workspace actual.
- **Layout:** las zonas aplican posición y tamaño a la ventana activa; el
  modificador configurado muestra el overlay de arrastre.
- **Dock y bandeja:** ofrecen terminal, gestor de archivos, navegador, red, idioma, elementos
  configurados sin depender de Explorer.
- **Recuperación:** el hotkey `recovery` permite iniciar Explorer por petición.

Ventanas elevadas, protegidas, UWP/WinUI o juegos pueden no aceptar foco u
operaciones como una ventana Win32 convencional.

### Ventanas elevadas

Se observó que una ventana ejecutada como administrador provocó fallos de posicionamiento, ocultación o cambio de workspace con TenchyShell en ejecución normal. En el diagnóstico apareció `Win32=5` (acceso denegado). Las diferencias de nivel de integridad y las restricciones de Windows, incluida UIPI, pueden limitar algunas operaciones. El resultado depende de la operación y de la ventana, y el código no confirma por sí solo que UIPI sea la causa.

Si la aplicación no necesita privilegios elevados, ciérrala y ábrela de forma normal. Evita elevar todo el shell como solución general. Revisa `%LOCALAPPDATA%\TenchyShell\logs\tenchyshell.log` para identificar la operación fallida. Si una ventana queda oculta o no responde a los atajos, conserva una terminal o el Administrador de tareas como vía independiente de recuperación. El atajo `recovery` inicia Explorer a petición.

## Referencia TOML

| Sección | Campos principales | Efecto |
| --- | --- | --- |
| `[terminal]` | comandos y argumentos | Terminal y argumentos para aplicaciones de consola. |
| `[file_manager]` | `command`, `use_terminal` | Gestor de archivos y modo de lanzamiento. |
| `[OPTIONALS]` | `dock`, `application_search` | Superficies opcionales; ambas activas por defecto. |
| `[launcher]`, `[applications]` | `enabled`, `command`, `browser` | El launcher integrado se habilita con `enabled`; `command` configura la paleta externa del dock y `browser` el navegador. |
| `[status_panel]`, `[system_tray]` | `enabled`, `hotkey`, tamaño | Dock y bandeja propios. |
| `[window_switcher]` | `enabled`, `hotkey`, tamaño | Selector del workspace actual. |
| `[input_language]` | etiqueta, título, hotkey | Selector de idiomas habilitados por Windows. |
| `[wallpaper]` | carpeta, extensiones, monitor | Fondo propio detrás de las ventanas. |
| `[layout]` y `[[layout.zones]]` | preset, zonas, monitor | Layout de ventanas y overlay. |
| `[hotkeys]` y subtablas | combinaciones globales | Acciones del shell, workspaces, ventanas y layout. |
| `[benchmark]` | perfil, intervalo, cuota | Registro de sesión real. |
| `[logging]` | `console` | Duplica el log persistente en stdout/stderr. |
| `[tui]`, `[[tui.widgets]]` | habilitación, título, tipo y fuente | Interfaz de consola y widgets aislados. |
| `[api]` | `enabled` | API local por named pipe, deshabilitada por defecto. |

El perfil normal de ejemplo abre `explorer.exe` directamente con
`use_terminal = false`. Para usar Arke, configura `command` como
`"%ProgramFiles%/Arke/arke.exe"` y conserva `use_terminal = false`. Si Arke está
instalado en otra ruta, cambia `command`. Las variables de entorno del comando se expanden al
cargar la configuración. Para Yazi, usa `command = "yazi.exe"` y
`use_terminal = true`. Un TOML sin `use_terminal` conserva el lanzamiento
mediante la terminal y sus `file_manager_arguments`; si además omite `command`,
se usa `yazi.exe`. Sin TOML se usa Arke directamente.

Windows Terminal (`wt.exe`) es el terminal predeterminado. Para usar WezTerm,
configura `command = "wezterm-gui.exe"` y ajusta los argumentos del bloque
`[terminal]` a `start --always-new-process --` para `file_manager_arguments` y
`start --always-new-process -- {shell} -NoExit -Command` para
`command_arguments`. Si se omiten los argumentos, se eligen los valores
históricos para terminales distintos de `wt.exe`. Los valores explícitos se
conservan al actualizar la instalación.

### Dock por categorías y Yazi

El dock conserva por defecto las categorías `equipo`, `aplicaciones` y `sesion`.
Cada una admite `id`, `title`, `order`, `visible` y una lista `items` con
`id`, `title`, `action` y `visible`. Si `[dock]` o `categories` no existen se
usan los valores integrados; `recovery` se añade siempre a la sesión. Sólo se
aceptan acciones integradas y el orden debe ser positivo y único. La acción
`exit-shell` se añade en memoria a los perfiles anteriores que no la incluyen.

Las acciones `exit-shell`, `logout`, `shutdown` y `restart` requieren dos pulsaciones de la
misma acción. Escape, cerrar el dock o elegir otra acción cancela la solicitud;
una acción en ejecución no admite activaciones duplicadas.

Cerrar TenchyShell restaura las ventanas y libera los recursos de la sesión.
Si TenchyShell había cerrado Explorer al arrancar, intenta recuperar y verificar
su escritorio y bandeja antes de salir. Si falla, TenchyShell permanece activo
y registra el error. Ctrl+C utiliza la misma ruta de cierre ordenado. La acción
no cierra la sesión de Windows ni apaga el equipo.

La vista `Atajos de Yazi` lee `%YAZI_CONFIG_HOME%\keymap.toml` cuando la variable
existe, o `%APPDATA%\yazi\config\keymap.toml` como alternativa. Si el archivo no
existe, muestra el preset predeterminado integrado en TenchyShell, identificado
como `preset integrado`; no crea ningún archivo en AppData. Muestra capas,
secuencias, modificadores, acciones y descripciones sin ejecutar `run`, plugins
o comandos. Ausente, inválido, ilegible y TOML corrupto se informan como estados
separados.
Los hotkeys son globales y pueden fallar si Windows u otra aplicación los
reserva; TenchyShell lo registra sin terminar la sesión.

`[hotkeys].override_conflicts` vale `false` por defecto. Al activarlo,
TenchyShell intenta primero `RegisterHotKey`. Solo ante el error 1409 puede
interceptar una combinación opcional configurada mediante `WH_KEYBOARD_LL`.
El log distingue el registro y la interceptación. Los conflictos internos y
los fallos de instalación siguen siendo visibles en el aviso de inicio.

La recuperación obligatoria y el selector Alt+Tab mantienen sus mecanismos
propios. La interceptación excluye Tab, Escape, Delete, modificadores solos,
atajos críticos de Windows, Ctrl+Alt+F1 a F24 y combinaciones Win+Ctrl.
Como excepción, las acciones de layout de zona pueden interceptar
Ctrl+Win+1..9 de la fila superior, con la opción activa y solo ante el error
1409. No se incluyen el cero, el teclado numérico ni modificadores adicionales.
Los eventos inyectados y AltGr pasan sin interceptarse. No se registran las
teclas recibidas ni se reinyectan teclas del usuario. Tras despachar el primer
down físico de un atajo interceptado con Win, el hook envía una liberación
sintética de la tecla virtual 0xFF, marcada para ignorarla. Esta máscara sigue
el método de [PowerToys](https://github.com/microsoft/PowerToys/blob/main/src/runner/centralized_kb_hook.cpp)
y evita que Inicio aparezca al soltar Win cuando Windows no recibió la tecla
principal. No se aplica a repeticiones ni a despachos fallidos. Windows puede
reservar otras combinaciones o impedir su interceptación. `SendInput` está
sujeto a UIPI y puede fallar ante diferencias de integridad sin indicar la
causa. El despacho ya realizado se conserva y no se reintenta la máscara.
Valida las combinaciones elegidas en la sesión real.

Al terminar el arranque interactivo, una ventana no modal resume los atajos
opcionales rechazados y sus códigos de error. Puede cerrarse con el botón
Cerrar, Escape o la X. Los detalles permanecen en los logs. Si la ventana no
puede crearse, la sesión continúa. Los modos de diagnóstico, las acciones por
CLI y los benchmarks acotados no muestran este aviso.

`[OPTIONALS].dock = false` deshabilita el panel y su hotkey, mientras que
`[OPTIONALS].application_search = false` deshabilita el catálogo, la ventana y
el hotkey del launcher. `[status_panel].enabled = false` y
`[launcher].enabled = false` también deshabilitan respectivamente esas
superficies. La sección es opcional, sus dos valores predeterminados son
`true`, y los cambios se aplican al siguiente inicio. Un valor no booleano se
rechaza antes del message loop.

### Elementos de bandeja

`[[system_tray.items]]` define un elemento. Sin `command` es estático; con
`command` ejecuta un proceso y recibe JSON con `text`, `tooltip`, `icon`,
`state` y `action`. Las acciones se declaran con
`[system_tray.actions."<id>".<acción>]`. El ejemplo
`scripts/mouse-battery.example.ps1` muestra el formato y debe tener timeout
acotado.

### Benchmark

Benchmark está desactivado por defecto y puede registrar títulos de ventanas y
comandos en `%LOCALAPPDATA%\TenchyShell\benchmarks\live`; no registra una
decisión por cada ventana enumerada y limita los agregados de enumeración al
intervalo de muestra. Revísalos antes de compartir. Consulta
[Rendimiento](PERFORMANCE.md).

Para revisar una sesión sin cargar los JSONL completos, ejecuta:

```powershell
.\scripts\summarize-live-telemetry.ps1
```

El script selecciona el último `sessionId`, calcula deltas entre la primera y
última muestra y resume la actividad y los errores de telemetría y logs. Acepta
`-SessionId`, `-LiveDirectory` y `-LogDirectory` para diagnóstico dirigido; no
imprime títulos o comandos de eventos normales. `-IncludeErrorMessages` añade
el texto de las entradas de error de log.

La opción `Telemetría` de la TUI ejecuta este mismo resumen al abrirse y con
`R`, sin actualizarse en segundo plano de forma periódica. La salida se puede
desplazar con flechas, PageUp/PageDown, Home y End. La TUI busca el script junto
al TOML efectivo, en el árbol de desarrollo o junto a la instalación; si no lo
encuentra muestra el error y conserva la TUI operativa.

Los perfiles antiguos pueden conservar la tabla `[notifications]`. El shell la ignora sin modificar el archivo.

### TUI y widgets

`[tui] enabled` controla el inicio automático y `title` define su encabezado.
Un widget puede ser `static` (texto en `source`), `configuration` (por ejemplo
`hotkeys.terminal` o `terminal.command`) o `command`. Los comandos externos
usan exclusivamente `command` y `arguments` declarados en TOML y se ejecutan
fuera del proceso del shell, con `timeout_ms` (100–60000),
`max_output_bytes` (64–1048576) y actualización manual (`update_ms = 0`). Un
fallo o timeout se muestra en ese widget y se registra sin cerrar la sesión.

## Capturas de pantalla

Alt+S congela el escritorio y permite arrastrar una región. Suelta el botón
izquierdo para copiarla al portapapeles y guardarla como PNG. Escape cancela
sin modificar los destinos. Alt+Shift+S captura inmediatamente todos los
monitores. Los huecos entre pantallas se guardan en negro. Las aplicaciones
protegidas pueden aparecer en negro.

Durante la selección, una capa negra oscurece la imagen congelada fuera del
rectángulo. El redondeo de GDI puede diferir en un nivel por canal respecto
del oscurecimiento anterior. El marco es solo visual y la imagen entregada
conserva los píxeles originales.

La sección `[screenshots]` permite deshabilitar las capturas, reasignar
`region_hotkey` y `full_hotkey` y cambiar `directory`. La carpeta debe ser
una ruta absoluta de unidad local sin segmentos de recorrido. Se expanden
variables de entorno y la carpeta se crea al guardar. Los perfiles anteriores
usan los valores predeterminados sin reescribirse. El panel conserva Ctrl+Alt+S.
Los conflictos de registro se informan en consola y logs, y solo deshabilitan
la acción afectada. Si el portapapeles está ocupado se intenta guardar el PNG
de todos modos. Un fallo de disco conserva la copia del portapapeles.

Tras codificar el PNG en memoria, el escritor libera el bitmap de GDI+ y el
bloqueo de los píxeles antes de escribir el archivo. El guardado conserva el
archivo temporal y su renombrado final. Ante cancelación se intenta eliminar el
temporal.

## Supervisor de sesión

El arranque interactivo normal inicia un auxiliar del mismo ejecutable antes de
registrar atajos u ocultar ventanas. El auxiliar conserva el registro de
ocultaciones confirmadas y solicitudes propias de salida de Explorer. El
atajo `hotkeys.recovery` se registra en el auxiliar y permite iniciar Explorer
aunque el loop principal no responda. Ante tres vencimientos consecutivos de
las sondas del loop se muestra una advertencia. El supervisor nunca termina
el host por un timeout. Ctrl+Shift+Esc sigue disponible para abrir el
Administrador de tareas.

El canal privado verifica los procesos y la sesión. Un conflicto del atajo,
un fallo de separación del job o de preparación impide iniciar la sesión.
Si el atajo obligatorio de recuperación está ocupado, se muestra un aviso
nativo después de liberar los recursos del supervisor y el arranque termina
con un código distinto de cero.
Los modos de diagnóstico y los benchmarks acotados conservan su ciclo de
vida sin supervisor. Los mensajes del auxiliar se guardan en
`%LOCALAPPDATA%\TenchyShell\logs\supervisor.log`.

Windows puede consultar el cierre y cancelarlo. Durante la consulta se suspenden
las operaciones de recuperación. Una confirmación de Windows impide iniciar
Explorer; una cancelación permite continuar o recuperar si el host terminó.

En un cierre ordenado, el host confirma la orden final después de liberar los
recursos del shell. El supervisor espera entonces la salida real del proceso.
Si el canal se pierde antes de esa confirmación, conserva las obligaciones de
recuperación. Una solicitud de cierre por sí sola no las elimina.
Las solicitudes de apagado, reinicio y cierre de sesión tienen un aviso
temporal que expira si Windows no inicia el cierre.

La identidad de ventana incluye HWND, PID, hilo, creación del proceso, sesión
y clase. Los eventos observados de mostrar o destruir invalidan la propiedad.
Windows no ofrece una transacción para observar y modificar ventanas ajenas.
Una reutilización indistinguible de HWND, eventos perdidos o una modificación
externa idéntica pueden escapar a la detección. Una solicitud de visibilidad
sin confirmación puede ejecutarse tarde y queda fuera de la reversión automática.
Si ambos procesos terminan simultáneamente se pierde el registro en memoria.
Ante una situación ambigua use el atajo de recuperación o el Administrador de
tareas. No se modifican Winlogon, servicios ni tareas programadas.

La validación interactiva requiere Windows 11 Pro y LTSC, primero con Explorer
y después en una sesión secundaria controlada. Verifique cierre normal y
Ctrl+C, cierre de terminal, bloqueo del loop, terminación inesperada, conflicto
del atajo, cambios externos de ventanas, suspensión y desbloqueo. Compruebe
apagado, reinicio y cierre de sesión con cancelación en un entorno recuperable.
Mida recursos, latencia y falsos positivos según el protocolo 0.7.6 antes de
afirmar una mejora de rendimiento.

Si se pierde el canal o un acuse, el auxiliar bloquea nuevas mutaciones,
espera las operaciones aceptadas y recupera las obligaciones verificables.
El host espera la salida real del auxiliar antes de cerrar o usar la ruta
local. Una recuperación completada evita repetirla. Ante un fallo se conserva
la validación de identidad y se espera estabilidad adicional antes de solicitar
Explorer. Durante una consulta de Windows no se restauran ventanas ni se inicia
Explorer. Si Windows cancela la consulta, el cierre puede continuar.

Con `[benchmark].enabled = true`, cada captura aceptada registra dos eventos
`screenshot_resource_metrics`, antes de capturar y al finalizar. Incluyen el
modo, la fase, el resultado y muestras de memoria privada, conjunto de trabajo,
heap y memoria comprometida y fragmentada del último GC, colecciones de
generación 2 y objetos GDI/USER. Una fuente no disponible puede aparecer como
`null`. La selección cancelada, los errores, la entrega parcial y el cierre
también producen un evento terminal. Los atajos rechazados mientras hay una
captura activa no generan muestras. Los eventos no contienen rutas, píxeles,
HWND ni datos del portapapeles. Las muestras son instantáneas del proceso
completo y pueden incluir actividad ajena a la captura. No se fuerza un GC.
