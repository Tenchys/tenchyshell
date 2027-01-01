# Auditoría de código de TenchyShell 0.9.0

Revisión estática del árbol de trabajo del 23 de diciembre de 2026.
Alcance: Core, App, Workspaces, Win32, TUI, bridge de notificaciones, pruebas,
instalador, herramientas de benchmark, empaquetado y publicación.
Los hallazgos son candidatos de corrección de la tarea 01. Su implementación,
priorización definitiva y validación siguen pendientes.

## Prioridades

- **P1 — Alta.** Puede comprometer recuperación, datos, disponibilidad de la
  sesión, ejecución de código o confianza de un artefacto. Resolver los
  escenarios relevantes antes de publicar.
- **P2 — Media.** Defecto funcional, exposición local, consumo sin límite o
  comportamiento incorrecto ante fallos. Incorporar según incidencia y
  dependencias.
- **P3 — Baja.** Robustez y observabilidad de situaciones acotadas. Candidato
  a revisión posterior.

Las ubicaciones corresponden a esta revisión y pueden variar con futuras
ediciones. Los impactos describen rutas deducidas del código. Las condiciones
que precisan reproducción en Windows se indican expresamente. Las
oportunidades de rendimiento tienen su propia sección y requieren evidencia
cuantitativa.

## P1 — Correcciones de prioridad alta

### A01. Restauración de ventanas ocultas al finalizar el shell

**Código.** `src/TenchyShell.Workspaces/WorkspaceManager.cs:120-133`,
`src/TenchyShell.App/ShellHost.cs:515-538`,
`src/TenchyShell.Win32/MinimizedWindowVisibilityService.cs:83-106`.

El cambio de workspace oculta ventanas pertenecientes al espacio anterior.
Durante la salida se restaura la colección propia del servicio de minimización,
pero falta una restitución equivalente para las ventanas ocultadas por los
workspaces. Pueden quedar ventanas invisibles y fuera del alcance de Explorer
cuando el shell termina.

**Propuesta.** Registrar únicamente las ocultaciones efectuadas por
TenchyShell con identidad de ventana y proceso. Restaurarlas en cierre normal
y rutas de error, respetando las que estaban legítimamente minimizadas u
ocultas. Evitar restaurar un HWND que haya sido reutilizado.

**Verificación.** Simular varios workspaces, cambio, desaparición y
reutilización de ventanas, y terminación del shell. Comprobar manualmente que
las aplicaciones siguen accesibles después de Ctrl+C y recuperación.

### A02. Inversión de candados entre API local y message loop

**Código.** `src/TenchyShell.App/LocalApiServer.cs:112-139`,
`src/TenchyShell.App/LocalApiStateProvider.cs:140-166`.

La ruta de publicación conserva `publicationGate` al esperar un snapshot
solicitado al hilo del message loop. Un cambio de estado publicado desde ese
hilo puede intentar adquirir el mismo candado. La concurrencia de ambas rutas
puede bloquear el hilo que prepara el snapshot, la respuesta a los hotkeys
y la API hasta que intervenga un timeout.

**Propuesta.** Reducir la región crítica a gestionar suscriptores y
publicaciones ordenadas. Separar la obtención de estado, el envío y el
bloqueo de suscripciones. Mantener el orden de publicación y backpressure
existentes.

**Verificación.** Prueba concurrente determinista donde una publicación
coincide con una mutación de estado en el message loop. Comprobar entrega,
orden, desconexión por saturación y que el hilo no queda bloqueado.

### A03. Operaciones tardías de la API después de devolver un error

**Código.** `src/TenchyShell.App/LocalApiStateProvider.cs:146-166`.

Tras vencer `WaitAsync`, la acción encolada conserva la capacidad de
ejecutarse posteriormente. Una solicitud de cambio de workspace o de traslado
de ventana puede producir efectos pese al error recibido por el cliente.

**Propuesta.** Asociar cancelación y estado a la solicitud. Invalidar trabajo
que siga pendiente cuando venza su plazo, diferenciar trabajo ya iniciado y
exponer el resultado con semántica inequívoca.

**Verificación.** Bloquear temporalmente el despacho de mensajes hasta que
venza una solicitud. Al reanudar, comprobar que no se aplicó una mutación
pendiente y que la conexión puede volver a utilizarse.

### A04. Identidad y estado de ventanas en Workspaces

**Código.** `src/TenchyShell.Workspaces/WorkspaceManager.cs:15-18,45-60,75-82,159-197,212`,
`src/TenchyShell.Win32/WorkspaceWindowService.cs:74-81`.

La pertenencia a workspaces se conserva por HWND sin una identidad
interoperación. Un HWND reutilizado entre capturas puede heredar el workspace
de una ventana anterior. Además, `MoveForegroundTo` modifica los mapas antes
de validar el snapshot. Puede registrar como movida una ventana excluida
o desaparecida, devolver error después de mutar, o éxito sin efectuar la
acción. `FindSnapshot` convierte el resultado por defecto de un struct en
nullable, dificultando distinguir una búsqueda sin coincidencia.

**Propuesta.** Vincular las asignaciones a la identidad de la ventana y
su proceso, revisar la identidad al capturar, y validar elegibilidad y
existencia antes de actualizar el estado. Comunicar el fallo de la operación
cuando se rechace; considerar PID, instante de creación cuando sea consultable
y eventos de destrucción para evitar reutilizaciones.

**Verificación.** Probar reutilización, desaparición entre consultas,
ventana propia, ausencia de foco válido y rechazo de una operación. Comprobar
que los mapas conservan una asignación coherente y que el resultado coincide
con lo ocurrido.

### A05. Operaciones Win32 síncronas sobre aplicaciones ajenas

**Código.** `src/TenchyShell.Win32/WorkspaceWindowService.cs:116-137,159-217`,
`src/TenchyShell.Win32/NativeWindowApi.cs:74-83`.

Las rutas de visibilidad y geometría utilizan `ShowWindow` y
`SetWindowPos` sobre ventanas de otras aplicaciones, desde el hilo que
también atiende los hotkeys. El fallback de foco adjunta colas de entrada con
`AttachThreadInput`. Un destino que deja de procesar mensajes puede
comprometer la respuesta del shell. La reproducción y la duración concreta
de este bloqueo dependen del comportamiento de Windows y del destino.

**Propuesta.** Evaluar solicitudes asíncronas de Win32 cuando correspondan,
revalidar el resultado con operaciones acotadas, y garantizar la separación
de las colas adjuntadas, incluso si falla la operación. Mantener semántica de
visibilidad y foco de los workspaces.

**Verificación.** En una sesión secundaria, usar una ventana de prueba
que deje de procesar mensajes. Confirmar la respuesta de los hotkeys, la
recuperación, la liberación de colas y los resultados de cada operación.

### A06. Agotamiento de recursos y bloqueo en canales IPC

**Código.** `src/TenchyShell.App/LocalApiServer.cs:245-263,324-329`,
`src/TenchyShell.Tui/LocalApiClient.cs`,
`src/TenchyShell.Win32/NotificationBridgeClient.cs:39-54,108-129`,
`src/TenchyShell.Win32/NotificationWindow.cs:244`,
`src/TenchyShell.Win32/SystemTrayService.cs:1194`.

Los lectores comprueban límites después de materializar una línea completa.
Una conexión que envía datos sin separador de línea puede provocar
crecimiento de memoria antes de alcanzar el rechazo. En el bridge,
`Dismiss` escribe sincrónicamente con `AutoFlush` bajo un candado al
solicitar el descarte de una notificación desde la interfaz. Un cliente del
mismo usuario que deja de leer puede bloquear esa ruta, incluida la
liberación de recursos. También existen escrituras del servidor de la API
sin plazo propio.

**Propuesta.** Limitar tamaños en bytes mientras se recibe el mensaje.
Aplicar plazos y cancelación a lectura/escritura pertinentes, preservar las
colas acotadas de la API y usar una salida asíncrona acotada para
notificaciones. Aislar el error de conexión del hilo de interfaz.

**Verificación.** Con servidores/clientes de prueba, enviar mensajes sin
salto de línea, tamaños justo por encima del límite y clientes que no leen.
Medir memoria, liberación de plazas, respuesta del message loop y
recuperación tras desconexión.

### A07. Resolución y ejecución de scripts externos de telemetría

**Código.** `src/TenchyShell.Tui/TelemetrySummaryScriptLocator.cs:13-35`,
`src/TenchyShell.Tui/TuiApplication.cs:436-446`.

El localizador de scripts busca en rutas derivadas de la configuración o
del directorio actual. La TUI ejecuta el script resultante mediante
PowerShell con bypass de política de ejecución. Un archivo homónimo en
una ubicación controlable puede sustituir el script esperado y ejecutar
código con los permisos del usuario de TenchyShell.

**Propuesta.** Resolver la herramienta integrada desde una ubicación
confiable del producto, conservar explícita cualquier configuración externa
de comandos que esté autorizada y evitar buscar el script integrado en
directorios arbitrarios. Evaluar si el bypass sigue siendo necesario.

**Verificación.** Colocar scripts ficticios homónimos junto al TOML
y en el directorio actual. Verificar con procesos simulados que solo se
selecciona la herramienta autorizada.

### A08. Inyección en comandos de la publicación de GitHub Actions

**Código.** `.github/workflows/release.yml:10,31-32,48`.

El workflow interpola directamente `github.ref_name` dentro del script
PowerShell y tiene permiso `contents: write`. Si una referencia que
contiene caracteres de sintaxis llega a disparar el workflow, podría
alterar el script. El alcance depende de las restricciones de creación
de referencias y publicación del repositorio.
Se confirmó mediante `git check-ref-format` que un nombre de tag con
una subexpresión de PowerShell puede ser una referencia Git válida,
por lo que no basta la validación integrada de nombres de Git.

**Propuesta.** Transferir la referencia mediante variable de entorno,
validar el patrón de versión permitido antes de empaquetar y utilizar
argumentos de proceso explícitos. Limitar permisos por job cuando sea
compatible con la publicación.

**Verificación.** Probar localmente nombres de tag válidos e inválidos,
con caracteres de sintaxis, espacios cuando sean representables y prefijos
inesperados. La validación debe rechazar la entrada sin ejecutar su
contenido. [GitHub Actions: script injections](https://docs.github.com/en/actions/concepts/security/script-injections)

### A09. Confianza persistente de certificados de desarrollo

**Código.** `scripts/package-notification-bridge.ps1:58-84,87-100`.

El empaquetado importa el certificado de desarrollo en TrustedPeople
y Root del usuario aun cuando se ejecuta sin `-Install`. Una operación
de construcción modifica la confianza de la máquina de forma persistente.
Agregar confianza de Root amplía innecesariamente el efecto cuando
TrustedPeople permite satisfacer la prueba de instalación.

**Propuesta.** Separar creación/firma de instalación y autorización
del certificado. Usar la confianza mínima necesaria para MSIX,
hacer opcional y explícita la importación, y disponer de una forma
documentada de identificar/eliminar exclusivamente el certificado
de desarrollo si el usuario decide hacerlo.

**Verificación.** Con almacenes de prueba o VM, verificar que empaquetar
solamente no modifica los almacenes. Probar instalación del paquete
y la eliminación selectiva del certificado autorizado. [Microsoft: firma de MSIX](https://learn.microsoft.com/windows/msix/package/sign-msix-package-guide)

### A10. Terminación de procesos del usuario durante el benchmark

**Código.** `scripts/measure-performance.ps1:711-725,737-742`.

La limpieza del benchmark identifica nuevas instancias de WezTerm/Yazi
por una diferencia de PID entre muestras. Una instancia iniciada por el
usuario u otro componente durante el intervalo puede coincidir con
la diferencia y ser terminada.

**Propuesta.** Conservar identidades de procesos creados explícitamente
por el escenario y comprobar su pertenencia antes de solicitar su salida.
Si la propiedad es incierta, registrar el caso y dejar la limpieza a
una intervención explícita. Respetar sesión y reutilización de PID.

**Verificación.** Simular procesos del benchmark y procesos ajenos con
los mismos nombres, PIDs desaparecidos y reutilizados. Verificar que
solo los procesos atribuidos al benchmark son candidatos a cierre.

## P2 — Correcciones de prioridad media

### A11. Límite de lectura aplicado a suscripción ociosa y respuesta grande

**Código.** `src/TenchyShell.App/LocalApiServer.cs:248,312-316`.

El plazo de lectura de cinco segundos puede desconectar una suscripción
que continúa esperando actualizaciones sin enviar comandos. Las respuestas
superiores a 64 KiB se descartan, situación posible cuando un catálogo
o conjunto de ventanas aumenta de tamaño.

**Propuesta.** Distinguir lectura de solicitud incompleta y conexión de
suscripción inactiva. Definir una respuesta acotada y observable ante
exceso de tamaño, documentando compatibilidad del cliente y el límite.

**Verificación.** Mantener una suscripción ociosa más de cinco segundos
y verificar que recibe el siguiente evento. Probar snapshots grandes y
comprobar error explícito o entrega válida según contrato.

### A12. Identidad de endpoints IPC y aislamiento entre sesiones

**Código.** `src/TenchyShell.App/LocalApiServer.cs:101-106`,
`src/TenchyShell.Tui/LocalApiClient.cs:72`,
`src/TenchyShell.Win32/NotificationBridgeClient.cs:77-86`.

Las canalizaciones de nombre fijo y restricción por usuario admiten clientes
con la identidad autorizada del usuario. Falta comprobar si también
pueden comunicarse sesiones distintas del mismo usuario o conexiones
remotas en la configuración desplegada. Un cliente local tampoco verifica
la identidad del servidor asociado al nombre. El diseño debe contemplar
suplantación del endpoint, datos de sesión y mutaciones de workspace.
La interferencia con las pruebas de API local mientras TenchyShell está
activo es una hipótesis respaldada por la existencia de la canalización.

**Propuesta.** Definir la frontera de confianza de la API y del bridge.
Evaluar logon SID o sesión, rechazo de conexiones remotas, identificadores
de canal por sesión y validación del endpoint. Aislar la canalización de
las pruebas con nombre exclusivo conservando el contrato de producción.
La identidad del usuario por sí sola no establece autenticidad de proceso.

**Verificación.** Probar sesión propia, otra sesión del mismo usuario,
otro usuario, endpoint simulado y conexión remota habilitada en entorno
controlado. Repetir la suite con y sin una instancia de TenchyShell activa.
[Microsoft: seguridad y acceso a named pipes](https://learn.microsoft.com/en-us/windows/win32/ipc/named-pipe-security-and-access-rights)

### A13. Solicitudes pendientes del cliente después de un fallo de escritura

**Código.** `src/TenchyShell.Tui/LocalApiClient.cs:167-175`.

El cliente registra solicitudes pendientes y puede dejarlas registradas si
la escritura falla, antes de terminar el intercambio. La acumulación y
la respuesta a un cliente desconectado requieren tratamiento uniforme.

**Propuesta.** Eliminar/completar toda solicitud pendiente en error,
cancelación, timeout o cierre y mantener un límite coherente con el uso
concurrente permitido.

**Verificación.** Simular desconexión durante escritura, repetir
solicitudes y confirmar que la colección vuelve a quedar vacía.

### A14. Deadline de scripts de bandeja y widgets

**Código.** `src/TenchyShell.App/SystemTrayScriptRunner.cs:75-83,175-187`,
`src/TenchyShell.Tui/WidgetExecution.cs:77-93,136-149`.

El tiempo de espera del proceso principal no cubre necesariamente el EOF
de stdout/stderr. Si un descendiente heredó los handles y el padre
finaliza, los lectores pueden seguir esperando. Ello puede mantener
ocupado un refresco y dejar descendientes tras cancelar.

**Propuesta.** Aplicar un plazo monotónico al ciclo completo, incluida
la lectura; garantizar la limpieza de lectores y procesos atribuidos
a la ejecución. Evaluar un Job Object solo si resulta necesario para
preservar y comprobar esa propiedad.

**Verificación.** Ejecutar un fixture cuyo padre finaliza dejando un
hijo con el pipe abierto; comprobar resultado acotado, ausencia de
ejecuciones atribuibles y posibilidad del siguiente refresco.

### A15. Carrera de cancelación y recomienzo de scripts de bandeja

**Código.** `src/TenchyShell.Win32/SystemTrayService.cs:280-311,516-576,1528-1529`.

Al cerrar, la bandeja dispone el timer y cancela el token. Un callback
ya ejecutándose o encolado puede sustituir el token cancelado por otro
nuevo, iniciar un script y publicar un resultado de la generación
anterior. La disposición del token y la cancelación pueden competir.

**Propuesta.** Vincular cada actualización al ciclo de visibilidad,
cancelar esa generación, impedir nuevos trabajos y descartar resultados
antiguos. Liberar los recursos de cancelación una vez terminados los
trabajos asociados.

**Verificación.** Cerrar y reabrir repetidamente mientras un script
está pendiente o ejecutándose. Verificar ausencia de ejecuciones tras
cerrar, excepciones de disposición, resultados obsoletos e hijos vivos.

### A16. Cola de despacho Win32 sin equidad y fallo de encolado ignorado

**Código.** `src/TenchyShell.Win32/MessageLoopHost.cs:50-65,275-290`.

Se encola un mensaje Win32 por cada acción y cada mensaje drena toda
la cola gestionada. Una fuente de eventos sostenida puede retrasar
WM_HOTKEY, WM_PAINT y WM_CLOSE. `Post` descarta el resultado de
`TryPost`, incluso en llamadores que necesitan entregar una acción.

**Propuesta.** Garantizar turnos de despacho acotados y avanzar la cola
sin monopolizar el loop. Agrupar señales repetibles cuando el contrato
lo permita y hacer visibles los fallos al encolar acciones relevantes.

**Verificación.** Probar productores continuos, orden de acciones,
destrucción de la ventana, fallo al encolar y tiempos de respuesta
de hotkeys y cierre.

### A17. Inyección de secuencias de control en salida TUI

**Código.** `src/TenchyShell.Tui/TuiApplication.cs:419,475,580-582,666-672`.

Datos externos, como salidas de widgets y etiquetas, se incorporan
a la terminal sin neutralizar todos los caracteres de control. Una
secuencia ANSI puede alterar el estado visual o el comportamiento
de una terminal, según sus capacidades.

**Propuesta.** Preservar texto y saltos admitidos, neutralizar caracteres
de control en datos externos antes de renderizar y mantener las
secuencias generadas por la interfaz en una ruta separada.

**Verificación.** Inyectar datos de prueba con ESC, OSC, retornos de
carro y caracteres de control. Verificar texto visible seguro y
posición/cursor coherentes.

### A18. Render concurrente de la TUI

**Código.** `src/TenchyShell.Tui/TuiApplication.cs:157-165,345-357,522-535`.

Actualizaciones asíncronas y entrada del usuario pueden renderizar desde
hilos diferentes. Las operaciones de cursor, borrado y escritura pueden
intercalarse y producir pantallas dañadas.

**Propuesta.** Serializar las mutaciones y el render a través de un
propietario de la terminal, agrupando señales repetibles cuando sea
compatible con la interacción.

**Verificación.** Con terminal simulada, coordinar actualización de
widget y navegación simultáneas y verificar salida íntegra y consistente.

### A19. Conexión y publicación de eventos del bridge de notificaciones

**Código.** `src/TenchyShell.NotificationBridge/Program.cs:60-65,104-129,170`.

La conexión carece de plazo propio. La planificación de tareas de
notificación puede acumular trabajo y permitir que eventos relacionados
lleguen fuera de orden, por ejemplo alta y eliminación de un aviso.

**Propuesta.** Acotar conexión y reintentos, procesar eventos en un
flujo serializado y acotado, y definir una política observable de
saturación o reconexión que conserve la coherencia del historial.

**Verificación.** Simular servidor ausente, reconexión, ráfaga de
eventos, alta/eliminación del mismo ID y cierre.

### A20. Historial de notificaciones y archivos temporales

**Código.** `src/TenchyShell.Win32/NotificationWindow.cs:83,124-152,232`,
`src/TenchyShell.App/ShellHost.cs:1318`.

Se registra el título de una notificación en logs persistentes normales,
aunque el historial de notificaciones se define para la sesión.
Los títulos pueden contener códigos de acceso o mensajes personales.
Los PNG de tarjetas expiradas no se eliminan hasta disponer la superficie;
su acumulación aumenta el almacenamiento de la sesión y deja huérfanos
después de un cierre abrupto.

**Propuesta.** Sustituir el texto de la notificación por metadatos
agregados necesarios para diagnóstico. Eliminar iconos cuando dejen
de utilizarse y limpiar restos de sesiones anteriores de forma selectiva
y acotada.

**Verificación.** Usar avisos ficticios con contenido identificable,
verificar que no aparece en logs, y comprobar la cuota efectiva tras
alta, expiración, eliminación, cierre y arranque posterior.

### A21. Resolución y confirmación de operaciones de red

**Código.** `src/TenchyShell.Win32/NetworkService.cs:152-157,214-236`.

Se ejecuta `netsh.exe` mediante un nombre sin ruta absoluta, incluso
cuando una operación solicita elevación mediante `runas`. El
comportamiento de búsqueda del ejecutable depende de la ruta utilizada
para lanzar el proceso. Las operaciones sin elevación redirigen
stdout/stderr sin consumirlos y devuelven éxito al iniciar el proceso,
sin confirmar el resultado de netsh.

**Propuesta.** Resolver netsh desde el directorio del sistema y
mantener el uso de argumentos separados. Consumir o evitar redirecciones
innecesarias, observar el resultado con espera asíncrona acotada y
distinguir solicitud, elevación rechazada y operación completada.

**Verificación.** Simular ejecutable homónimo y entorno de búsqueda
alterado sin invocar una operación real. Probar códigos de salida,
salida extensa, permiso denegado y cancelación.

### A22. Excepción diferida al enumerar aplicaciones

**Código.** `src/TenchyShell.Win32/WindowsApplicationCatalog.cs:69-82`.

`Directory.EnumerateFiles` es de ejecución diferida. La protección
de acceso e I/O solo abarca la creación del enumerable; la iteración
fuera del bloque puede lanzar posteriormente y abortar el refresco
o el arranque, por ejemplo al desaparecer un directorio.

**Propuesta.** Tratar errores durante la enumeración efectiva, omitir
directorios inaccesibles y conservar los demás resultados.

**Verificación.** Probar un árbol parcialmente inaccesible y un
directorio eliminado durante el recorrido. El catálogo debe conservar
las entradas válidas y comunicar fallos relevantes.

### A23. Escritura concurrente, cierre y cuota de telemetría live

**Código.** `src/TenchyShell.Core/Diagnostics/LiveBenchmarkRecorder.cs:15,49-58,275-292,347-368,372+`.

Varias rutas escriben JSONL y el cierre de sesión no excluye
completamente nuevas muestras. El límite de cuota se evalúa al inicio,
sin acotar una sesión prolongada. Pueden aparecer líneas incompletas,
muestras posteriores al fin o crecimiento de archivos durante el uso.
La revisión estática no atribuye a esta ruta la línea inválida observada
en un benchmark anterior.

**Propuesta.** Serializar las escrituras y el cierre, garantizar
la ordenación de la marca de fin y aplicar cuota durante la sesión.
Mantener el contrato opt-in, los perfiles y la limpieza de datos.

**Verificación.** Probar escritores concurrentes y cierre durante una
ráfaga, disco lleno, cuota, retención y parseo de todas las líneas.
Medir CPU, asignaciones e I/O para elegir la estrategia de escritura.

### A24. Instalación actualizada sin staging ni reversión

**Código.** `scripts/Install-TenchyShell.ps1:130-133`.

El instalador copia directamente archivos al destino existente. Si
falla una copia o un archivo está en uso, puede quedar una combinación
de versiones que dificulte iniciar o recuperar TenchyShell.

**Propuesta.** Preparar y validar una instalación completa en staging,
realizar el cambio cuando sea seguro, conservar una ruta de reversión
y preservar configuración y datos del usuario.

**Verificación.** Usar directorios temporales, provocar fallo al
copiar y archivo bloqueado, comprobar reversión y actualización
posterior sin pérdida de configuración.

### A25. Comprobación prematura de disponibilidad durante benchmark

**Código.** `scripts/invoke-performance-benchmark.ps1:202-208`.

El criterio de disponibilidad observa barra y PID antes de confirmar
que el shell ha terminado de iniciar. El escenario puede comenzar
mientras la preparación de módulos continúa, contaminando la medición
o ejecutando acciones sobre estado incompleto.

**Propuesta.** Exigir señal de preparación final de la instancia y
correlacionarla con el identificador de sesión del benchmark.
Mantener un plazo de arranque y registrar fallo observable.

**Verificación.** Simular arranque retrasado, fallo de inicio,
PID ajeno y mensaje de disponibilidad correcto. Separar el tiempo de
arranque del intervalo medido.

### A26. Datos de migración heredados de forma válida pero inesperada

**Código.** `src/TenchyShell.Core/Runtime/LegacyDataMigrator.cs:104,134-147`.

Un JSON sintácticamente válido con raíz no objeto puede producir
`InvalidOperationException` al consultar las propiedades esperadas.
La migración puede abortar en el arranque en lugar de informar
la incompatibilidad y conservar los datos existentes.

**Propuesta.** Validar tipo de raíz y propiedades, manejar el dato
incompatible de forma observable y mantener la migración idempotente
y no destructiva.

**Verificación.** Probar raíz array, string, null y objeto válido;
repetir la migración y verificar integridad del origen y destino.

### A27. Validación TOML de tipos y geometría

**Código.** `src/TenchyShell.Core/Configuration/TomlConfigurationProvider.cs:349-352,666-690`.

Algunas claves de tipo incorrecto se sustituyen silenciosamente por
valores por defecto. Las comparaciones de rango ordinarias tampoco
rechazan siempre un valor `NaN`, por lo que un dato de geometría
inválido puede escapar a la validación.

**Propuesta.** Diferenciar clave ausente, tipo incorrecto y valor
inválido. Exigir finitud y rangos para coordenadas y porcentajes,
con error que indique clave y valor esperado.

**Verificación.** Probar TOML incompleto, tipos equivocadamente
configurados, NaN e infinitos y verificar que las configuraciones
válidas anteriores conservan su significado.

### A28. Fallo de creación de directorio para logs antes del manejo de errores

**Código.** `src/TenchyShell.Core/Logging/FileLogger.cs:61`,
`src/TenchyShell.App/Program.cs:42`.

La creación del directorio del log puede lanzar antes de entrar
en el tratamiento de errores del arranque. Una instalación con
ruta denegada o almacenamiento no disponible puede terminar con
diagnóstico incompleto.

**Propuesta.** Capturar y comunicar el fallo inicial en consola,
conservar recuperación y respetar el requisito observable de logs
cuando el directorio pueda utilizarse.

**Verificación.** Usar una ruta no escribible y otra correcta,
simular fallo de I/O y verificar código de salida y mensaje seguro.

### A31. Cambios de catálogo perdidos y desbordamiento del watcher

**Código.** `src/TenchyShell.App/LocalApiApplicationWatcher.cs:43-56`.

El watcher habilita eventos antes de completar el registro de sus handlers.
La ruta de error se refleja únicamente mediante benchmark, de forma que
el desbordamiento de su buffer puede dejar obsoleto el catálogo sin que el
usuario conozca la causa.

**Propuesta.** Registrar los handlers antes de habilitar eventos, comunicar
errores de forma observable y evaluar un refresco explícito tras pérdida de
eventos que respete el scheduler existente.

**Verificación.** Simular un cambio durante el inicio, error del watcher
y desbordamiento. Verificar visibilidad del error, coherencia del catálogo
y cierre concurrente.

### A32. Estado truncado de un widget perdido

**Código.** `src/TenchyShell.Tui/WidgetExecution.cs:94,106-134`.

El lector acotado detecta truncamiento de la salida, pero el resultado
puede perder esa información. Se puede mostrar una salida parcial
como si fuera completa.

**Propuesta.** Propagar el indicador de truncamiento junto al resultado
y exponerlo en el estado del widget.

**Verificación.** Probar salida exactamente al límite y superior
al límite, así como timeout y salida multibyte.

### A33. Activación empaquetada bloqueante y trabajadores residuales

**Código.** `src/TenchyShell.App/ShellHost.cs:1371-1384`,
`src/TenchyShell.Win32/WindowsPackagedApplicationActivator.cs:126-141`.

La activación síncrona espera hasta cinco segundos en una ruta de
interfaz. Si vence el plazo, el hilo COM puede continuar vivo.
Repetir una activación bloqueada puede acumular trabajo residual.

**Propuesta.** Gestionar activaciones con un worker acotado fuera
de la interfaz, impedir acumulación tras timeout y mantener la
semántica de lanzamiento y observación de errores.

**Verificación.** Usar una activación simulada que se queda pendiente,
repetir intentos y verificar respuesta de hotkeys, límite de trabajo
y recuperación ante fallo.

## P3 — Robustez acotada

### A34. Ruta del script de ejemplo al ejecutar desde el repositorio

**Código.** `config/TenchyShell.example.toml`,
`src/TenchyShell.App/SystemTrayScriptRunner.cs:34,40,51,164-172`,
`scripts/Install-TenchyShell.ps1:145-155`.

El ejemplo de batería del mouse conserva una ruta relativa resuelta desde
el directorio de la configuración. Al ejecutar el TOML situado en
`config/`, el script está realmente en el directorio `scripts/` del
repositorio. El ejemplo puede fallar cada cinco segundos con la
bandeja visible. El instalador copia el script a la ruta esperada
para la configuración instalada.

**Propuesta.** Resolver y validar la ruta del ejemplo para el perfil
de desarrollo y mantener la ubicación instalada. Comunicar una ruta
ausente sin generar repetidamente un error de ejecución idéntico.

**Verificación.** Probar ejecución del TOML desde el árbol del
repositorio y una instalación temporal con las rutas del instalador.

### A29. Interpretación del retorno de ShowWindow

**Código.** `src/TenchyShell.Win32/WindowService.cs:195-209`.

`ShowActiveWindow` interpreta la respuesta de `ShowWindow` como
indicador de éxito, aunque representa visibilidad previa. La ruta
`PlaceWindow` reconoce correctamente esa distinción.

**Propuesta.** Verificar el estado posterior y hacer coherente
el adaptador y su tratamiento de errores con A05.

**Verificación.** Probar retorno falso con cambio efectivo y retorno
verdadero sin obtener el estado pretendido.

### A30. Identidad de ventanas recuperadas por el servicio de minimización

**Código.** `src/TenchyShell.Win32/MinimizedWindowVisibilityService.cs:69,83-106,148-177`.

La colección de ventanas ocultas por minimización utiliza HWND y al
disponer restaura cualquier ventana que exista con ese valor.
Un HWND reutilizado puede apuntar a una ventana ajena al registro
original.

**Propuesta.** Aprovechar la identidad estable prevista por A01 y A04,
restaurar solo las ocultaciones propias verificadas y descartar
entradas desaparecidas o distintas.

**Verificación.** Simular minimización, destrucción y reutilización
del HWND y comprobar que la nueva ventana permanece intacta.

## Rendimiento — hipótesis para medir en Release

Las correcciones anteriores resuelven riesgos funcionales y límites de
recursos. Las siguientes rutas requieren medir el coste antes de promover
una optimización. El protocolo del hito 0.7.6 y las condiciones de los
hitos específicos siguen aplicando. Conservar benchmark equivalente,
repeticiones, valores de referencia, datos y criterios de comparación;
no incorporar timers, procesos auxiliares o cachés especulativas.

| Hipótesis | Evidencia y medición propuesta |
| --- | --- |
| Demasiados eventos y capturas duplicadas de ventanas de la API | `src/TenchyShell.Win32/LocalApiWindowChangeMonitor.cs:32-39,52` registra un rango amplio de WinEvents, sin filtrar `eventType` dentro del callback. `src/TenchyShell.App/LocalApiStateProvider.cs:70-79,98` refresca estado y la publicación puede construir otro snapshot. Medir tipos de señales, solicitudes agrupadas, invocaciones de EnumWindows, CPU, asignaciones y P95 de latencia con cliente activo e inactivo. Evaluar reducir capturas o eventos irrelevantes manteniendo la visibilidad correcta. |
| Cálculo de layout demasiado frecuente durante arrastres | `src/TenchyShell.Win32/LayoutInteractionHost.cs:248-262` recalcula zonas para cada movimiento mientras arrastra; `src/TenchyShell.Core/Layout/LayoutZone.cs:35-61` usa múltiples recorridos y arrays. Medir ETW Release, tiempo de callback y asignaciones al arrastrar con uno y varios monitores. Evaluar reutilizar las zonas ya resueltas mientras no cambien monitor, área o configuración. |
| Captura global ante cada evento de minimización | `src/TenchyShell.Win32/MinimizedWindowVisibilityService.cs:122-137` obtiene un snapshot de todos los workspaces para un HWND. Medir llamadas a EnumWindows/metadata, CPU y latencia con ventanas abiertas y ráfagas de minimizar/restaurar; evaluar una ruta específica por evento si conserva la pertenencia e identidad. |
| Fondo en el hilo de interfaz y pico de bitmaps | `src/TenchyShell.Win32/WallpaperSurface.cs:29-44,145-193` decodifica y escala la imagen en llamada sincrónica desde la bandeja o la restauración del fondo (`SystemTrayService.cs:1221`, `ShellHost.cs:726`). Medir P95 de respuesta, memoria fuente/destino, GDI handles y tiempos con 4K, 8K y varios monitores. Evaluar preparar la imagen fuera del hilo Win32 y transferir la propiedad del bitmap con cancelación, si el coste observado es material. |
| Trabajo de logging dentro de hooks globales | `src/TenchyShell.Win32/WindowSwitcherAltTabHook.cs:48-100`, `LayoutInteractionHost.cs:140,244` registran eventos síncronamente y ejecutan consultas. Medir tiempo máximo de callbacks y pérdida de eventos con sesión real; reducir trabajo y preservar diagnóstico agregado opt-in. Esta ruta se coordina con corrección 02 y A16. |
| Coste de catálogo de aplicaciones | `src/TenchyShell.Win32/WindowsApplicationCatalog.cs:26-41,117-158` enumera acceso directo y COM y recoge medidas; comprobar coste real, recursos COM después de refrescos y atribución antes de modificar la estrategia de refresco o cache. |
| Consultas iniciales de TUI construyen snapshots completos | `src/TenchyShell.App/LocalApiServer.cs:298-302`, `src/TenchyShell.Tui/LocalApiClient.cs:91-99` y `TuiApplication.cs:494-499` muestran consultas pequeñas que construyen snapshots completos y una suscripción inicial adicional. Medir capturas, serialización, tiempo de arranque y volumen NDJSON; evaluar aprovechar una instantánea inicial si mantiene coherencia. |
| Instrumentación con benchmark deshabilitado | `src/TenchyShell.App/SystemTrayScriptRunner.cs:149-160`, `src/TenchyShell.Tui/WidgetExecution.cs:103`, `BenchmarkingWidgetCommandRunner.cs:27-37` y `src/TenchyShell.App/LocalApiServer.cs:121-127,195-219` conservan muestreo de procesos u operaciones de contadores/reloj/locks sin benchmark. Medir coste base y confirmar qué instrumentación es imprescindible; evitar la que pertenece exclusivamente a benchmark. |
| Logs síncronos duplicados de operaciones de ventanas | `src/TenchyShell.Workspaces/WorkspaceManager.cs:98,140,193,226-235`, `src/TenchyShell.Win32/WorkspaceWindowService.cs:260-273` registran capturas y fases de una misma operación; `src/TenchyShell.Core/Logging/FileLogger.cs:145-175` usa AppendAllText y lock. Medir I/O físico, tiempo bloqueado y P95 de respuesta, preservando errores y eventos esenciales. |
| Memoria en métricas de FileLogger | `src/TenchyShell.Core/Logging/FileLogger.cs:19-20,195,258,371-376` conserva listas de muestras opt-in y ordena todas para P95. Medir crecimiento con sesiones prolongadas, tiempo de resumen y exactitud; evaluar una representación acotada según el protocolo. |
| Ordenación de búsqueda por cada pulsación | `src/TenchyShell.Core/Applications/ApplicationSearchCatalog.cs:17-31` realiza ordenación al consultar. Medir P95 de búsqueda y asignaciones con tamaños reales del catálogo; evaluar aprovechar orden preexistente si conserva la relevancia de resultados. |
| Frecuencia de procesos de bandeja de ejemplo | Con el script de mouse disponible, el intervalo de 5000 ms de `config/TenchyShell.example.toml` supone aproximadamente 720 ejecuciones/hora con la bandeja permanentemente visible y sin solapamientos. Medir frecuencia real, coste CPU, I/O y frescura en sesiones de uso equivalente antes de ajustar intervalos o visibilidad. Coordinar con A34. |

## Dependencias y validación de la revisión

- La dependencia directa de runtime encontrada es Tomlyn 0.18.0, declarada
  en `src/TenchyShell.Core/TenchyShell.Core.csproj:8`.
- Los assets de restauración disponibles muestran auditoría configurada
  en modo `all`, sin diagnósticos `NU190x` observados. No se realizó
  una consulta de vulnerabilidades completa y actualizada por red;
  confirmar mediante una restauración/auditoría de dependencias antes
  de publicar.
- Se realizó análisis estático de código, flujos de llamadas, scripts
  y pruebas existentes. No se reprodujeron escenarios de concurrencia,
  sesiones, certificados, terminación de procesos ni fallos del sistema
  de archivos durante esta auditoría.
- La evidencia de las tres pruebas de API local fallidas y una instancia
  real con la canalización presente pertenece a la validación anterior,
  registrada en `01.mds`. La auditoría propone aislar la prueba y
  confirmar la causa.

## Propuesta de próximas correcciones

1. Concluir la corrección 02 de Alt+Tab y validar la transición de Explorer.
2. Tratar restauración de ventanas e identidad/consistencia de workspaces
   de forma conjunta (A01, A04, A30), seguida de respuesta a aplicaciones
   bloqueadas y equidad del loop (A05, A16, A29).
3. Corregir el ciclo de vida de IPC (A02, A03, A06, A11-A13 y A19) y
   volver a validar la suite de API local.
4. Endurecer los scripts y la cadena de publicación (A07-A10, A14-A15,
   A21, A24-A25). Aislar pruebas de instalación, permisos, certificados y
   procesos en entornos controlados.
5. Abordar los defectos de TUI, configuración y observabilidad (A17-A18,
   A20, A22-A23, A26-A28, A31-A34).
6. Obtener las mediciones reproducibles de rendimiento y seleccionar
   únicamente cambios justificados por los resultados y los requisitos
   de funcionalidad.

La propuesta establece agrupaciones técnicas para revisión. La inclusión
de cada corrección en 0.9.0, su ejecución y su aceptación se decidirán
siguiendo el flujo de la tarea 01.
