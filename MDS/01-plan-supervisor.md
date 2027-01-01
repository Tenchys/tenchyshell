# Supervisor de sesión en 0.9.0

## Alcance y garantías

El supervisor acompaña al arranque interactivo normal, con y sin Explorer.
Quedan fuera los modos de diagnóstico, comandos individuales y benchmarks
automatizados que ya tienen un contrato de cierre propio. Conservar la versión
central y la recuperación manual. El proceso auxiliar vive en la misma sesión,
usuario, escritorio e integridad que TenchyShell. Su vida termina tras el
cierre confirmado o la recuperación acotada. No instalar servicios, tareas,
entradas de inicio, cambios de Winlogon ni mecanismos de reinicio automático.

La instantánea inicial sirve para comprobar precondiciones. La reversión
requiere además una operación propia registrada y evidencia vigente de su
efecto. No restaurar globalmente el escritorio, posiciones, foco, procesos,
configuración o registros de otras aplicaciones. Si la atribución es dudosa,
conservar el estado observado y explicar el conflicto. Win32 no ofrece una
transacción entre la observación y la mutación de ventanas externas. Una
escritura ajena idéntica o una reutilización indistinguible de HWND pueden
escapar a la detección. Documentar estos límites y evitar garantías absolutas.

## 1. Arranque y aislamiento

- En Program y ShellHost iniciar el supervisor después de validar argumentos y
  configuración y antes de activar hooks, ocultar ventanas, registrar atajos
  o solicitar la salida de Explorer. Usar un modo interno del mismo ejecutable
  publicado, con ruta absoluta, sin elevación ni shell intermedio. Evitar que
  la rama auxiliar ejecute migración, UI, API, scripts o arranque recursivo.
- Crear un canal privado bilateral con identificador aleatorio por ejecución.
  Reutilizar NamedPipeSessionSecurity y BoundedNdjsonReader donde corresponda.
  Rechazar clientes remotos, verificar PID de ambos extremos mediante Win32,
  usuario, sesión, identidad de proceso y versión del protocolo. Retener handles
  de proceso con derechos mínimos y comprobar creación antes de aceptar el
  enlace. Evitar heredar otros handles o incluir secretos en argumentos.
  Limitar tamaño, número de solicitudes pendientes y tiempo de espera.
- El auxiliar necesita un loop propio con ventana superior oculta, sin barra
  de tareas ni activación. MessageLoopHost usa HWND_MESSAGE y no recibe los
  broadcasts de cierre. Mantener el loop libre de esperas de IPC, comprobaciones
  de salud y operaciones de recuperación. Evitar que Ctrl+C o un job de
  procesos hijos destruya al auxiliar junto al host. Comprobar el comportamiento
  con terminal, consola cerrada y jobs restrictivos. Si el entorno impide
  independencia, abortar antes de modificar la sesión.
- Adquirir exclusión por sesión y usuario. Capturar estado inicial de Explorer
  mediante ExplorerShellController, identidad del shell y estado de las
  ventanas que el gestor considera elegibles. Registrar el estado inicial de
  cada ventana nueva al incorporarla. Confirmar disponibilidad del canal,
  monitor, ventana de sesión y atajo de recuperación antes de entregar READY.
  Ante error o timeout, liberar recursos propios, registrar el motivo y salir
  con error. Un segundo arranque no debe sustituir al supervisor activo.

## 2. Propiedad y reversión

Separar en Core la máquina de estados y el registro de operaciones. En Win32
encapsular observación y mutaciones. En App conectar ambos procesos con mensajes
tipados y número de operación monotónico. El auxiliar conserva en memoria el
registro hasta completar la recuperación. Un reintento con el mismo identificador
devuelve el resultado conocido. Rechazar identificadores reutilizados con datos
distintos, mensajes fuera de fase y órdenes genéricas de ejecutar procesos.

- Explorer. Tras el registro de atajos obligatorios, delegar la transición
  completa al auxiliar. Reutilizar TryExitCurrentSession y sus controles de
  identidad, sesión, ventanas y autorización explícita del cierre forzado.
  Registrar la intención inmediatamente antes de PostExplorerExit o del intento
  autorizado de terminación y el resultado inmediatamente después. Conservar
  la solicitud aceptada aunque falle la transición o muera el host. Una ausencia
  inicial o una petición rechazada no generan obligación de recuperación.
- Extraer RestoreExplorerCore y centralizar su ejecución en el auxiliar.
  Conservar los tiempos acotados de estabilización, la ruta absoluta del
  Explorer de Windows y la verificación de escritorio y bandeja. Esperar
  solicitudes tardías y comprobar ausencia estable antes de iniciar una sola
  instancia por intento. Si reaparece otro shell, respetarlo. Ante estado
  ambiguo, residual o cambio de identidad, registrar y ofrecer recuperación
  manual. El atajo explícito puede solicitar Explorer incluso si estaba ausente
  inicialmente, conforme al comportamiento actual.
- Visibilidad. Integrar WorkspaceManager, WorkspaceWindowService y
  MinimizedWindowVisibilityService en el punto común de ocultación. Antes de
  ocultar una ventana visible, registrar la identidad disponible, estado
  anterior, efecto esperado y propietario. Exigir confirmación del auxiliar
  antes de la mutación. Confirmar después mediante lectura real, porque el
  retorno de ShowWindow expresa visibilidad previa. Retirar la obligación
  cuando se confirma que la ventana volvió a mostrarse. Para evitar una
  mutación tardía tras una recuperación, ejecutar los cambios de visibilidad
  gestionados en el auxiliar y serializarlos con el cierre. Preservar los
  filtros, resultados y reglas de minimización existentes. Validar que el
  cambio de proceso no altere permisos, foco ni comportamiento de ventanas.
- Revalidar HWND, PID, creación del proceso, hilo, clase, sesión y estado
  esperado justo antes de cada reversión. Usar la identidad más fuerte que
  soporte el servicio. Invalidar la obligación ante destrucción, sustitución,
  cambio externo observable o pérdida de evidencia. Una ventana visible de
  nuevo y posteriormente oculta por terceros queda fuera. Si se perdió una
  notificación, se desconoce el origen de una ocultación o falta confirmación
  de una operación, registrar el caso y omitir la reversión ambigua.
  Recuperar la visibilidad sin activar ni desminimizar y comprobar el resultado.
  Acotar las esperas ante ventanas colgadas y continuar con las demás.
- Inventariar otras mutaciones antes de ampliar el registro. Los cambios de
  layout solicitados por el usuario, las aplicaciones abiertas, capturas y
  preferencias persistentes son resultados de uso. La liberación de hooks,
  ventanas propias y atajos del proceso corresponde a Windows al terminar.
  No simular pulsaciones, restaurar combinaciones de terceros ni editar
  accesos directos, registro o políticas del sistema.

## 3. Monitor y cierre

Usar espera del handle real del host para detectar terminación, sin buscar
procesos por nombre. Para detectar bloqueo del loop, enviar una sonda con
secuencia por el canal y responder únicamente desde una acción efectivamente
despachada por MessageLoopHost. Una respuesta de un worker solo acredita IPC.
Mantener una sonda pendiente, reloj monotónico y plazos independientes del
loop. Probar inicialmente cada dos segundos y exigir tres vencimientos
consecutivos antes de declarar falta de respuesta. Ajustar con mediciones
Release. Reiniciar la comprobación tras suspensión, cambio de escritorio o
desbloqueo y descartar respuestas caducadas. Un loop activo puede coexistir
con un servicio bloqueado. Un arranque lento, diálogo modal o suspensión
puede parecer un cuelgue. Separar la preparación de la vigilancia normal y
acotar también la preparación.

Ante sospecha, mostrar estado y permitir recuperación explícita. Confirmar
de nuevo el handle, la sesión y la falta de respuesta. No terminar procesos
por un timeout. Para recuperar automáticamente con el host aún vivo, exigir
primero una barrera en el auxiliar que rechace nuevas mutaciones y drene las
ya aceptadas. Si el host vuelve a responder, exigir reconciliación del estado
antes de reanudar. Si la barrera no se puede garantizar, limitar la acción a
la alerta y a la recuperación manual. Evitar que una respuesta tardía
reactive una transición cancelada.

El auxiliar registra el atajo Recovery configurado una sola vez, con el
parser y las reglas actuales. El host conserva el resto de los atajos.
El auxiliar atiende la combinación aunque el loop principal esté bloqueado.
Si Windows rechaza la combinación obligatoria, abortar antes de retirar
Explorer. Al salir, liberar solo registros propios. Windows libera los de
un proceso terminado. El registro no persiste tras terminar el supervisor y
ninguna aplicación puede conocer o reconstruir de forma fiable los registros
privados de otra. Mantener Ctrl+Shift+Esc como ruta manual independiente.

Usar una transición serializada por generación entre preparación, activo,
salida solicitada, recuperación, cierre de Windows pendiente, cierre confirmado
y fin. Una única recuperación consume las obligaciones verificadas. El cierre
normal desde dock o Ctrl+C conserva RestoreForShutdownAsync, la doble
confirmación del dock y CancelPreparedShutdown ante fallo. El auxiliar confirma
la recuperación antes del cierre del loop. Un mensaje de despedida por sí solo
no descarta obligaciones. Esperar la salida real y reconciliar pendientes.
Si muere el host, intentar la recuperación una vez por obligación y terminar
con resultado observable. Si muere el auxiliar, bloquear nuevas mutaciones,
conservar el registro local confirmado y usar la recuperación existente del
host después de verificar la muerte del auxiliar. Distinguir pérdida de IPC
de muerte y evitar dos propietarios simultáneos. La pérdida simultánea de
ambos procesos queda fuera de la garantía del registro en memoria.

## 4. Cierre de Windows

Recibir WM_QUERYENDSESSION y WM_ENDSESSION en ventanas superiores ocultas
de ambos procesos. El auxiliar decide la política de recuperación y publica
la fase al host. El callback marca inmediatamente la intención de cierre,
invalida las tareas antiguas y responde TRUE a la consulta. No esperar
procesos, ejecutar recuperación ni bloquear la salida de Windows. Registrar
ENDSESSION_LOGOFF cuando corresponda. Windows puede comunicar apagado y
reinicio con los mismos indicadores.

Con WM_ENDSESSION verdadero, cancelar definitivamente la recuperación,
no lanzar Explorer y liberar recursos propios de forma acotada. Con falso,
restablecer la vigilancia, revalidar la sesión y reconciliar pendientes.
Si murió el host durante la consulta, recuperar entonces. Si sigue vivo,
reanudar las operaciones compatibles y restaurar su capacidad de cierre.
Una solicitud de shutdown.exe desde SessionActionService solo expresa
intención. Un lanzamiento fallido, cancelación o falta de consulta debe
permitir continuar. Coordinar el aviso de intención antes de lanzar el
comando y expirar el aviso si no llega la consulta. No inferir confirmación
por pérdida de IPC o vencimiento. Comprobar la fase justo antes de cada
efecto, incluido Process.Start. Si Windows inicia el cierre después de una
llamada ya emitida, no intentar deshacerla terminando el proceso externo.
Si la consulta queda sin resolución, mantener suspendidos los lanzamientos
y reportar el estado. No hay garantía de entrega ante terminación forzada.

## 5. Pruebas y aceptación

1. Core y App con reloj, canal y plataforma simulados. Cubrir arranque fallido
   en cada fase, doble instancia, rechazo de identidad, mensajes repetidos,
   pérdida de ACK, desconexión, cierre concurrente, salida antes y después de
   cada mutación, recuperación tardía, fallo y reintento. Verificar que no
   se lanza Explorer dos veces y que la recuperación no altera cambios ajenos.
2. Win32 y Workspaces. Cubrir HWND reciclado, PID reutilizado, ventanas
   inicialmente ocultas, minimizadas, elevadas y colgadas, cambios externos,
   pérdida de eventos, ocultación parcial y fallos de identificación.
   Comprobar la liberación del atajo, conflicto de registro y continuidad de
   la recuperación con el loop bloqueado. Simular el worker sano con loop
   detenido, respuestas tardías, suspensión y retorno a la actividad.
3. Reproducir consulta, cancelación y confirmación en ambos órdenes de
   entrega, muerte del host durante la consulta y cancelación mientras
   existe una recuperación pendiente. Verificar que el cierre de Windows
   confirmado nunca inicia una nueva recuperación. Conservar las regresiones
   de ExplorerRecoveryCoordinator, WorkspaceShutdown y MessageLoopHost.
4. Compilar y ejecutar la suite .NET 10 en Release, validar publicación y
   perfiles existentes. En Windows 11 Pro y LTSC usar primero Explorer
   disponible y después una sesión secundaria controlada. Probar dock,
   Ctrl+C, terminación inesperada, bloqueo real, cierre de terminal,
   apagado, reinicio, logoff y cancelación. Verificar escritorio, bandeja,
   ventanas y ausencia de auxiliares residuales. Mantener disponible el
   Administrador de tareas. Registrar errores y transiciones sin títulos,
   contenido de teclas ni datos de aplicaciones.
5. Comparar Release con y sin supervisor según el protocolo 0.7.6. Medir
   memoria, CPU, despertares, latencia de arranque y de cambio de workspace,
   tiempo de detección y recuperación y falsos positivos. Justificar el
   coste del proceso y de las sondas. Actualizar AGENTS.md y documentación
   operativa al implementar. Registrar por separado pruebas realizadas y
   validaciones pendientes.
