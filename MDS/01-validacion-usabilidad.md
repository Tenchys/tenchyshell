# Validación manual de TenchyShell 0.9.0 en Windows 11 LTSC

Un monitor físico, una sesión local y compilación Release .NET 10. Registrar
edición, compilación de Windows, resolución, escala, versión del ejecutable,
revisión del árbol, perfil efectivo y fecha. Repetir los casos visuales con
100 % y la escala habitual si difieren. La aceptación funcional de uso diario
se consolida en la matriz siguiente, con sus límites de evidencia.

## Preparación y registro

1. Trabajar desde una consola PowerShell independiente de la pestaña TUI.
   Comprobar que Ctrl+Shift+Esc abre el Administrador de tareas y que
   «Ejecutar nueva tarea» está disponible. En Detalles mostrar PID, sesión
   y línea de comandos. Identificar el host, el auxiliar `--session-supervisor`
   y la TUI `--tui` por separado. Anotar el PID de Explorer y verificar escritorio
   y bandeja. Guardar el trabajo y usar documentos desechables.
2. Copiar `config/TenchyShell.example.toml` a `normal.toml` junto al ejecutable.
   Para el laboratorio copiar `config/TenchyShell.without-explorer.example.toml`
   a `lab.toml`. Revisar rutas de Terminal, Arke y navegador. Comparar con las
   teclas efectivas del TOML. Para probar las cuatro acciones del dock usar
   el catálogo integrado omitiendo la sección personalizada `[dock]` y sus
   subtablas en la copia. Conservar los perfiles originales.
3. Ejecutar `.\TenchyShell.exe --check .\normal.toml`. Resolver dependencias
   antes del arranque. Iniciar con `.\TenchyShell.exe .\normal.toml`.
   Tras cada salida anotar `$LASTEXITCODE`. Reiniciar entre casos de cierre.
   Para recuperar la sesión usar Ctrl+Alt+Shift+E. Si falla, abrir
   Ctrl+Shift+Esc → Ejecutar nueva tarea → `explorer.exe` una vez y comprobar
   escritorio y bandeja. Detener la ronda si se pierde la recuperación.
4. Registrar por caso ID, perfil, hora inicial y final con zona, PID,
   identificadores de sesión, pasos realizados, resultado, duración,
   evidencia y anomalías. Usar vídeo externo para transiciones breves,
   capturas de pantalla para estados y una prueba de escritura para el foco.
   Redactar títulos, rutas, argumentos, contenido y datos personales antes
   de compartir evidencias.

**P0** bloquea la aceptación por riesgo de pérdida de sesión o ventanas.
**P1** cubre funciones diarias. **P2** cubre variantes y medición. Marcar
PASS cuando coinciden todos los resultados y registros aplicables, FAIL
ante una discrepancia reproducida o pérdida de sesión, BLOQUEADO si falta
una dependencia o evidencia y PENDIENTE si no se ejecutó. Registrar cada
variante por separado. Una acción solicitada no acredita el efecto en Windows.
Para aceptar la usabilidad deben pasar todos los P0 y P1 aplicables. Documentar
las excepciones y los P2 pendientes.

## Evidencia disponible

- **H** `%LOCALAPPDATA%\TenchyShell\logs\tenchyshell.log`. Host y TUI escriben
  líneas con fecha ISO, `[INFO]` o `[ERROR]`, mensaje y `[sessionId=…]`.
  **S** `%LOCALAPPDATA%\TenchyShell\logs\supervisor.log` usa el mismo formato
  con identificador independiente. Correlacionar por intervalo y PID anotado,
  sin asumir que ambos identificadores coinciden. Consultar también la consola.
- **B** `%LOCALAPPDATA%\TenchyShell\benchmarks\live\live-<yyyyMMdd>-<writerId>.jsonl`
  únicamente con `[benchmark].enabled = true`. Filtrar por `sessionId` y
  `timestamp` UTC. Los eventos llevan `type=event`, `name` y `details`.
  La TUI tiene recorder propio. Identificar cada escritor por `process.pid`
  en muestras. Revisar todos los archivos del intervalo si cambia el día.
  Con benchmark desactivado se exige la evidencia H/S y visual correspondiente.
- **V** observación directa. No hay registro dedicado de cada tecla del hook,
  foco efectivo, liberación satisfactoria del overlay, orden final del canal,
  sondas individuales ni mensajes de consulta y cancelación de Windows.
  Registrar lo observable y dejar pendientes las garantías internas.

## Consolidación de la aceptación diaria

La candidata 0.9.0 se acepta funcionalmente para uso diario en Windows 11
LTSC, un monitor y Explorer disponible. A15 queda como excepción de evidencia
aceptada para este alcance, sin repetir la ronda ni asignar PASS al
solapamiento. La aceptación no certifica cada variante de los procedimientos
de referencia. Los criterios PASS originales se conservan en los casos.
Las horas de la matriz son UTC−3. Los registros históricos no incluyen SHA
del ejecutable y no permiten atribuir todas las observaciones a una revisión
única. En la sesión reciente se verificó el PDB correspondiente a `01d460f`.
La suite Release de esa revisión aprobó 609/609 pruebas .NET y 53/53 Pester.
Los resultados automatizados complementan la observación gráfica.

| Caso | Evidencia y alcance de la aceptación |
|---|---|
| A01 | Arranque funcional con Explorer disponible. En la sesión del 01/01 el host fue PID 27980 y el supervisor PID 38972. Se verificó el PDB de `01d460f`. El bloqueo y desbloqueo se observó entre 01:29:24 y 01:35:09. No se infiere la entrega de cada sonda del supervisor. |
| A02 | El 26/12 a las 03:11 se registró una segunda instancia en una sesión sin Explorer. El usuario confirmó salida 1 para TOML inválido. Se acepta el rechazo funcional con esos alcances. |
| A03 | Se confirmó el uso diario de los lanzadores configurados. Los registros de lanzamiento apoyan la solicitud; no acreditan por sí solos cada variante de `--launch` ni la disponibilidad de una ventana nueva. |
| A04 | El 26/12 se observaron solicitudes del launcher para Win32 y MSIX, incluido un timeout de Settings seguido de éxito. Se acepta el lanzamiento funcional; la solicitud y la activación no demuestran por sí solas cada variante de filtrado. |
| A05 | El 27/12 a las 00:57 se registró foco del selector, con confirmaciones en B. La navegación Alt+Tab se aceptó funcionalmente. La evidencia no cubre todas las combinaciones de ambos Alt ni cada transición rápida. |
| A06 | La evidencia de confirmación de B complementa la aceptación funcional del selector. No se acreditan por separado la lista vacía, la ventana minimizada y el cierre durante selección. |
| A07 | El 28/12 entre 02:07:55 y 02:07:59 se registraron traslado al workspace 2, cambio y retorno. El 30/12 a las 18:03 se observaron ciclos entre 3 y 1. Se acepta el flujo de traslado y cambio observado. |
| A08 | Se acepta la gestión diaria de ventanas dentro del uso observado. No hay evidencia individual suficiente para cada geometría, restricción de foco o ventana especial. |
| A09 | Los registros contienen 14 inicios de arrastre y uso de zonas 1 y 2. La aceptación cubre el flujo observado del overlay y las zonas. Los inicios registrados no acreditan por sí solos cada cancelación o liberación de recursos. |
| A10 | Se acepta el acceso diario al panel y a la bandeja. Las solicitudes registradas no acreditan cada variante de red, idioma, ratón y teclado por separado. |
| A11 | El 27/12 a las 03:27 constan confirmación y cancelación de `ExitShell`. El 28/12 a las 02:44 consta doble confirmación de `Shutdown`. La aceptación cubre la protección funcional observada. |
| A12 | El 31/12 se registraron cinco pares de copia al portapapeles y guardado PNG. Se acepta la captura repetida. Los registros no sustituyen la inspección de dimensiones y contenido de cada imagen. |
| A13 | La TUI está deshabilitada en el perfil personal. Queda fuera de la aceptación interactiva de ese perfil. |
| A14 | Ctrl+C el 27/12 a las 19:02:05 registró cierre del host y supervisor. Los cierres desde el dock del 30/12 a las 11:44:12 y 23:37:07 registraron finalización H/S y `clean=true` en B. Hubo un nuevo arranque a las 11:54. Se acepta el cierre ordenado observado. |
| A15 | El último arrastre del 27/12 comenzó a las 19:01:42.407 y Ctrl+C se registró 23,52 s después en la misma sesión. No se acredita solapamiento entre arrastre y cierre. Se acepta esta excepción de evidencia para 0.9.0 sin atribuir PASS al solapamiento. Las pruebas automáticas cubren errores de identidad de ventanas como comprobación independiente. |
| A16 | El 27/12 se registró una omisión de foco `AccessDenied` con `skippedKnownRestriction=true`. Ese registro no acredita un conflicto de hotkey. El manejo funcional de conflictos de atajos se acepta por la observación de uso, sin atribuirle el error de foco. No se acredita por separado el cambio de atajo en una copia del perfil. |

Se conservan dos incidencias anteriores del supervisor, del 30 y 31/12,
con causa indeterminada. Los cierres limpios observados no resuelven esas
incidencias ni demuestran todos los órdenes posibles de mensajes de Windows.
La ronda B sin Explorer y los casos P2 quedan fuera de la aceptación diaria.
La sesión completa sin Explorer continúa pendiente. Los procedimientos que
siguen conservan las variantes de prueba y sus criterios originales.

## Ronda A con Explorer disponible

| ID | Preparación y pasos | Resultado y evidencia |
|---|---|---|
| A01 P0 | Ejecutar `--check` y luego iniciar normalmente. Verificar splash, versión y disponibilidad del panel. | El diagnóstico termina sin auxiliar ni cambios de sesión. El arranque muestra 0.9.0, progresa y retira el splash. S contiene «Supervisor conectado al host verificado.» y «Supervisor preparado.». H contiene «TenchyShell iniciado.» y «Modo de desarrollo con Explorer disponible.». V confirma un solo auxiliar y Explorer operativo. |
| A02 P1 | Con A01 activo, iniciar otra instancia desde otra consola. Probar después un perfil temporal con TOML inválido en `--check`. | La segunda instancia sale con error y H «TenchyShell ya está ejecutándose.». El TOML inválido produce diagnóstico en consola. La sesión original sigue respondiendo. |
| A03 P1 | Probar Ctrl+Alt+Enter, Ctrl+Alt+E y Ctrl+Alt+B en el perfil normal. Repetir con `--launch terminal`, `--launch files` y `--launch browser` seguidos del TOML, una vez cerrado el host. | Cada acción abre la aplicación configurada. H «Se lanzó … (PID: …)» o «No se pudo lanzar …». B `hotkey` con `id, action, configuredValue` para atajos del host. V comprueba ventana utilizable aunque la aplicación reutilice proceso. |
| A04 P1 | Abrir Ctrl+Alt+Space, escribir una búsqueda sin resultados, borrar y buscar una aplicación Win32 y una MSIX instalada. Probar Escape y Enter en rondas separadas. | H «Launcher mostrado.» y «Launcher ocultado.» al alternar el atajo. V confirma filtrado, cancelación sin lanzamiento y una apertura por Enter. B `application_requested` con `DisplayName, Target, Arguments`. Si falla MSIX, H «Falló la activación MSIX/UWP» con AUMID, etapa, HRESULT, timeout y detalle. |
| A05 P1 | Abrir tres ventanas A, B y C con títulos distinguibles. Enfocar C. Mantener Alt y pulsar Tab, repetir hasta completar el ciclo y retroceder con Shift+Tab. Soltar Alt. Repetir rápidamente, con ambos Alt y liberando uno primero. | V muestra solo las ventanas del workspace, sin duplicados. La primera selección avanza desde C, el ciclo es reversible y solo la última liberación confirma. Escribir en el destino. H «Selector enfocó HWND …». B `window_switcher_confirmation` con `selectedHandle, selectedTitle, foregroundBefore, foregroundAfter, focused, failure, durationMs` en la ruta normal. |
| A06 P1 | Repetir A05 con Escape y con Enter antes de soltar Alt. Probar lista vacía, una ventana, una minimizada y una que se cierra mientras está seleccionada. | Escape devuelve el foco anterior. Enter confirma una vez. Ninguna liberación posterior repite la acción. V confirma que no queda selector bloqueado. H puede indicar «El selector descartó HWND …» o «El selector no tenía una ventana válida para enfocar.». |
| A07 P0 | Con A y B en el workspace 1, mover B con Ctrl+Alt+Shift+2. Cambiar con Ctrl+Alt+2 y volver con Ctrl+Alt+1. Repetir hacia el 9. | H «Ventana activa movida al workspace 2.» y «Workspace activo: 2.» con los números correspondientes. V comprueba visibilidad, escritura y aislamiento del selector. B `workspace_window_operation` con `operation, enumWindows, metadataQueries, durationMs, discardedHandles, revalidationFailures`. Ninguna ventana desaparece al volver. |
| A08 P1 | Maximizar y restaurar con Ctrl+Alt+M/R. Mover y redimensionar con las flechas configuradas. Probar Ctrl+Alt+F y Ctrl+Alt+Q sobre un documento desechable. | V confirma geometría, foco y cierre de la ventana correcta. H «Se solicitó el cierre de la ventana activa mediante WM_CLOSE.». B `focus_operation_completed` con `succeeded, error, durationMs` cuando se ejecuta esa ruta. Una ventana con restricciones debe dejar el shell operativo. |
| A09 P1 | Aplicar Ctrl+Win+1 y 2. Arrastrar con Ctrl+Shift y botón izquierdo sobre una ventana normal. Soltar en una zona, repetir cancelando con Escape y soltando un modificador. | H «Arrastre de layout iniciado sobre HWND …». V confirma zona resaltada, posición final y retirada del overlay. La cancelación conserva la geometría. H «No se pudo mostrar el overlay de layout.» o «No se pudo liberar completamente el overlay de layout.» indica FAIL. |
| A10 P1 | Mostrar y ocultar el panel con Ctrl+Alt+S. Abrir bandeja con Ctrl+Alt+T y desde el panel. Navegar con ratón y teclado, restaurar una minimizada y consultar red e idioma. | H «Panel informativo mostrado mediante hotkey.», «Se solicitó acceso a la bandeja del sistema.» y «Se restauró y enfocó una ventana minimizada desde la bandeja.» según acción. V confirma selección, foco, estado de red y método de entrada. Con dos métodos habilitados probar el cambio y escribir. |
| A11 P0 | Seleccionar una sola vez cada acción de sesión del dock, una por ronda. Cancelar con otra acción del dock. Repetir con teclado y ratón. | V confirma aviso, filas inmóviles y posición de clic estable. H «Se solicitó confirmación para la acción de sesión: …» y «Se canceló la confirmación de sesión.» o «Se canceló la confirmación pendiente al solicitar otra acción de sesión: …». Ningún cierre tras una sola selección. |
| A12 P1 | Copiar texto de prueba. Pulsar Alt+S, arrastrar y cancelar con Escape. Repetir y soltar. Pulsar Alt+Shift+S. Pegar en Paint y abrir los PNG nuevos. | Cancelar conserva texto y archivos. Ambas capturas válidas producen H «Captura. Imagen copiada al portapapeles.» y «Captura. PNG guardado.». V confirma dimensiones, región y pantalla completa en `%LOCALAPPDATA%\TenchyShell\Screenshots\Screenshot-*.png`. El contenido protegido puede aparecer negro. |
| A13 P1 | Verificar la pestaña TUI automática. Navegar con flechas y Enter, volver con Escape y cerrar desde el menú principal con Escape. Reiniciar con `--without-tui` y abrir `--tui .\normal.toml` aparte. | H «TUI iniciada dentro de …» o «Inicio automático de la TUI deshabilitado por --without-tui.». V confirma que cerrar la TUI conserva host y auxiliar. La TUI independiente no registra atajos ni crea otro supervisor. Con widgets configurados buscar «Widget '…' actualizado.» o el error aislado. |
| A14 P0 | Dejar B oculto en workspace 2 y una ventana minimizada. Confirmar dos veces Cerrar TenchyShell. Repetir en otra sesión con Ctrl+C en la consola del host. | H «Ejecutando acción de sesión confirmada: ExitShell.» o «Cierre solicitado mediante Ctrl+C.», seguido de «TenchyShell finalizado; se liberaron hotkeys y recursos Win32.». S «Supervisor finalizado.». V confirma salida 0, ventanas accesibles, Explorer original operativo y ambos PID ausentes. Reiniciar para probar reutilización de atajos. |
| A15 P0 | Con consola del host enfocada, mantener Ctrl+Shift y arrastrar sobre otra ventana hasta ver el overlay. Sin soltar el ratón pulsar C, comprobar si se recibió Ctrl+C y liberar las teclas. | Si H confirma Ctrl+C durante el arrastre, exigir A14, overlay ausente y sin errores de liberación ni «El message loop rechazó una acción.». Si la combinación no envía Ctrl+C, registrar BLOQUEADO para el solapamiento y repetir A14 tras cancelar el arrastre. |

**A16 P1.** En una copia del perfil cambiar `[window_switcher].hotkey` a
Ctrl+Alt+W y reiniciar. Abrir y ocultar el selector con ese atajo. H
«Selector de ventanas mostrado.» y «Selector de ventanas ocultado.».
Comprobar que Alt+Tab queda disponible para Windows. Volver al perfil
original. Repetir A05 con una ventana que ya haya rechazado el foco.
Si se omite por restricción conocida, H «El selector omitió HWND …» y B
`window_switcher_confirmation` con `focused=false`, `failure=AccessDenied`
y `skippedKnownRestriction=true`. Confirmar que el foco anterior se conserva.

**A17 P2.** Probar una copia con `[screenshots].directory` en una ruta local
inaccesible para el usuario de prueba. Capturar una región y pegarla.
H debe indicar error en la etapa PNG y «Captura. Imagen copiada al
portapapeles.». Si el portapapeles está ocupado, comprobar en cambio
«Captura. No se pudo abrir el portapapeles.» y el PNG con ruta válida.
Registrar por separado cada destino y la continuidad del shell.

## Ronda B exclusivamente en VM o usuario secundario

Usar una VM con instantánea para apagado, reinicio, suspensión y pruebas de
fallo. En un equipo compartido el usuario secundario también puede apagar
toda la máquina. Restaurar el estado inicial entre casos. Ejecutar
`.\TenchyShell.exe --check .\lab.toml` y luego
`.\TenchyShell.exe --without-explorer .\lab.toml`. Repetir A03–A15 con los
atajos del perfil de laboratorio. Terminal Win+T, archivos Win+F, navegador
Win+B, launcher Alt+Space, cierre Win+Q, cambio Win+n y movimiento Win+Shift+n.
El código de arrastre usa Ctrl+Shift aunque el ejemplo declare Ctrl+Win.
Registrar la discrepancia y probar ambas combinaciones por separado.

| ID | Preparación y pasos | Resultado y evidencia |
|---|---|---|
| B01 P0 | Iniciar con Explorer y observar hasta que el shell responda. Repetir con Explorer ya ausente en una sesión de laboratorio preparada. | S «Supervisor preparado.» antes de «Transición de Explorer finalizada. Estado …, éxito …, solicitud propia …». H «El modo sin Explorer solicitará la salida cooperativa tras registrar el hotkey de recuperación.». B `explorer_transition_completed` con `state, ProcessId, WasForced, Succeeded, cancelled`. V confirma ausencia de escritorio y bandeja de Explorer y shell usable. Anotar si la solicitud fue propia. |
| B02 P0 | Durante la transición pulsar recuperación. Repetir una vez iniciada la sesión, con dos pulsaciones seguidas. | V confirma escritorio y bandeja recuperados sin lanzamientos repetidos. Registrar si el host continúa o cancela el inicio según el momento. El auxiliar puede atender el atajo sin evento H `hotkey`. S «No se pudo verificar Explorer.» indica fallo. Si no se alcanzó la transición, dejar esa variante pendiente. |
| B03 P0 | Tras B01 con solicitud propia, ejecutar A14 y A15. Repetir sin solicitud propia. | Con obligación propia, recuperar escritorio y bandeja antes de salir. Sin obligación, comprobar que el cierre no inicia Explorer por sí solo. Aplicar recuperación manual si sigue ausente. H «No se completó la preparación del cierre: …» exige comprobar que el host sigue activo y permite cambiar de workspace antes de reintentar. |
| B04 P0 | Reservar el atajo de recuperación con una utilidad de hotkeys de laboratorio. Intentar iniciar B01. Liberarlo y repetir con un conflicto de atajo ordinario. | El conflicto de recuperación impide el inicio antes de cambiar Explorer. Revisar consola, H «Error no controlado al ejecutar TenchyShell.» y S «Falló el supervisor.» si se emitieron. El conflicto ordinario deja el resto utilizable. H «No se pudo registrar el hotkey de …» con código Win32. |
| B05 P0 | Con Explorer ausente y B oculto, cerrar la ventana del terminal que aloja al host. En una ronda independiente finalizar solo el PID del host desde Detalles. | V confirma recuperación de B y Explorer y salida del auxiliar. Si el canal se pierde antes de la orden final, S «Canal desconectado sin cierre final. Se recuperan las obligaciones antes de salir.». Registrar los PID y el tiempo hasta recuperar la sesión. |
| B06 P0 | En VM, suspender solo el host con una herramienta de depuración disponible. Esperar la advertencia, probar recuperación y reanudar. Repetir con bloqueo de sesión y suspensión real de Windows. | V «TenchyShell no responde.» tras tres vencimientos consecutivos. El host permanece vivo y el atajo funciona. Tras reanudar responde de nuevo. No debe aparecer una alerta espuria por bloqueo o suspensión. Registrar tiempos y vídeo. |
| B07 P0 | En una VM con aplicación de prueba que permita cancelar el cierre de Windows, pedir cierre de sesión y cancelar desde Windows. Repetir con apagado y reinicio si Windows ofrece cancelación. | V confirma continuidad, cambio de workspace y recuperación disponible tras cancelar. S «Cierre de Windows sin resolver. Se conserva la recuperación pendiente.» indica una consulta sin resolución. Si Windows no ofrece cancelación, registrar BLOQUEADO. |
| B08 P0 | En rondas independientes confirmar dos veces Cerrar sesión, Apagar y Reiniciar. Guardar los registros después del siguiente inicio. | H «Ejecutando acción de sesión confirmada: …» y «Se solicitó la acción de sesión: …» con Logout, Shutdown o Restart si se alcanzó la escritura. V confirma la operación solicitada y ausencia de recuperación de Explorer durante el cierre confirmado. Corroborar con el registro Sistema de Windows y la hora de inicio posterior. No exigir mensajes finales si Windows terminó los procesos. |
| B09 P1 | Si aparece un proceso residual tras la salida cooperativa, registrar PID, sesión, bandeja y escritorio. Repetir solo en VM desechable con `--without-explorer --force-explorer-residual .\lab.toml` tras comprobar que no hay trabajo abierto. | Registrar estado `ResidualProcess` si se observa, S y B01. El modo ordinario debe informar el fallo sin terminación forzada. En la variante explícita comprobar `WasForced` y H «La transición de Explorer incluyó una solicitud de terminación forzada.» cuando corresponda. Si no aparece el residual, dejar pendiente. |

### Observación parcial de B08 — 26/12, UTC−3

El usuario comunicó un apagado externo. H y S sitúan la transición de
Explorer solicitada por TenchyShell entre las 05:11:39 y las 05:11:43.
La última línea del host es de las 05:39:15. B contiene su último evento
a las 05:41:10, sin `session_stopped`. S registra su finalización genérica
a las 05:41:12, sin errores registrados. El siguiente arranque de
TenchyShell registrado es de las 20:23:36.

No constan `WindowsPending` ni `WindowsConfirmed`, eventos correlacionados
en el registro Sistema ni evidencia explícita de que Explorer no se
relanzara durante el cierre. El siguiente arranque del shell no acredita
un reinicio de Windows. La observación queda parcial y B08 sigue pendiente
de validar las acciones desde el dock por separado. B07 sigue pendiente.

### Observación parcial de B08 — apagado desde el dock, 26/12, UTC−3

El usuario comunicó el apagado desde el dock. H registra las dos
confirmaciones a las 20:35:12.256 y 20:35:12.724, y la solicitud `Shutdown`
a las 20:35:12.765. A las 20:35:13.283 el host registra «El supervisor terminó.
Se solicita el cierre ordenado del host». No constan `session_stopped` ni
el mensaje final del supervisor. El siguiente arranque registrado del host
es de las 20:40:43.

La consulta del registro Sistema de Windows muestra los eventos EventLog
6006 a las 20:35:16 y 6005 a las 20:35:50. En la consulta no aparecen
1074, 6008 ni 41. Estos registros no acreditan una decisión `WindowsPending`
o `WindowsConfirmed`, ni la ausencia de relanzamiento de Explorer. Tampoco
permiten afirmar un cierre limpio de TenchyShell. La salida del supervisor
durante el cierre podría corresponder a una carrera y queda por investigar.

B08 queda parcial para apagado, con incidencia del supervisor. Reinicio y
cierre de sesión siguen pendientes, al igual que B07 y sus variantes de
cancelación. No se da por validada la ausencia de relanzamiento de Explorer.

**B10 P0.** En VM, con B oculto y Explorer ausente, finalizar solo el
auxiliar. H «El supervisor terminó. Se solicita el cierre ordenado del host.»
si el host detecta la salida. Confirmar que no se aceptan nuevas
ocultaciones, comprobar B, escritorio y bandeja y anotar cualquier
intervención manual. Si quedó una ventana inaccesible o la recuperación
falla, registrar FAIL y restaurar la instantánea. Nunca terminar ambos PID
simultáneamente en una sesión de trabajo.

**B11 P1.** Si el laboratorio permite observar una recuperación fallida,
intentar Cerrar TenchyShell con una ventana oculta y repetir tras resolver
el impedimento. S «No se pudo verificar Explorer.» y H «No se completó la
preparación del cierre: …» identifican el fallo. Verificar que el host sigue
activo, el cambio de workspace funciona y el siguiente cierre completa B03.
Si no se reproduce, dejar pendiente.

## Medición y límites

**M01 P2.** Copiar el mismo perfil con benchmark desactivado y activado.
Mantener idénticos monitor, escala, aplicaciones, alimentación y carga.
Repetir cinco veces cada condición en Release. Registrar 30 muestras de un
segundo de reposo por repetición con un medidor externo y medir por vídeo
arranque hasta respuesta, cambio hasta foco utilizable y recuperación hasta
escritorio y bandeja. Anotar frecuencia de vídeo, tiempo de detección y
falsas alertas. Separar host, auxiliar y TUI. Registrar CPU, memoria privada,
conjunto de trabajo, handles, hilos y despertares mediante traza del sistema
cuando esté disponible. Conservar datos brutos, medianas, IQR y P95 por
condición. Anotar pérdidas y repeticiones inválidas.

**M02 P2.** Verificar que con benchmark desactivado no aparecen eventos de
esa sesión. Con benchmark activo comprobar `session_started` con `profile`,
muestras `type=sample` con `process.pid, name, privateBytes, workingSetBytes,
handles, threads, totalProcessorTimeMs` y `session_stopped` con `clean, reason`
en salida normal. El tiempo de CPU es acumulado. El intervalo real depende
del perfil. Anotar líneas JSON inválidas y huecos. El recorder del host no
mide por sí solo el coste del auxiliar. La duración de una operación interna
no acredita la latencia visual.

**M03 P2.** Para comparar el supervisor según el protocolo 0.7.6 hace falta
una compilación de referencia equivalente sin auxiliar. Documentar ambas
revisiones y repetir M01. Los modos acotados cambian el ciclo de vida y
quedan fuera de esta comparación. Si falta la referencia o la traza de
despertares, dejar la atribución pendiente. No inferir mejoras del uso diario.

La pérdida simultánea de ambos procesos elimina el registro en memoria.
Las pruebas manuales no acreditan por sí solas pérdida de ACK, reutilización
de HWND, orden exacto de mensajes, rechazo de WM_CLOSE, jobs restrictivos
ni desconexión entre preparación y orden final. Registrar esos casos como
pendientes de instrumentación o prueba controlada si no se observaron.

### B08 — comprobación determinista de orden de entrega

Las pruebas de `SupervisorWindowsOrderingTests` ejercitan `SupervisorState`
con consulta, desconexión, salida del host y decisión de Windows en distintos
órdenes. Tras una consulta recibida, la generación anterior queda invalidada.
La confirmación impide iniciar recuperación en la máquina de estados y la
cancelación permite recuperar si el host ya terminó. Con una salida final
aceptada no se crea una obligación nueva al cancelar. Si el host termina antes
de que el auxiliar reciba la consulta, la recuperación puede ser elegible
durante ese intervalo. La prueba caracteriza esa ventana y no demuestra que
haya ocurrido en el apagado observado.

`SupervisorWindowsRetryTests` controla la entrega de callbacks y ejercita
`SupervisorSessionNotifications`, la decisión `SessionSupervisor.PrepareExit`,
`DeferredStopState`, `SupervisorState` y el reintento de `ShellHost`. Si el
auxiliar avisa mientras el host sigue pendiente, se descarta ese aviso. Si el
host reanuda primero, el intento de preparar el cierre recibe el rechazo
reintentable del auxiliar y espera su señal. También se cubre la señal que
llega antes de procesar el rechazo. La prueba controla el orden sin emitir
señales adicionales. Se aprobaron en Release con salida aislada las 9 pruebas
de orden y las 5 de notificación y reintento. La entrega temporal y la salida
del host se simulan. Estas pruebas no crean ventanas ni procesos y no verifican
la entrega real de mensajes de Windows ni el efecto de `Process.Start`. B08 y
B07 siguen pendientes de validación interactiva.
