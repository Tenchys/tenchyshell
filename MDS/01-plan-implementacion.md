# Plan de implementación de TenchyShell 0.9.0

Los ocho cambios propuestos pertenecen a la tarea 01. El punto de partida es
la última validación registrada de 351 pruebas aprobadas en Release. Cada
bloque empezará por reproducir el caso con datos controlados y terminará con
una prueba de regresión. El orden prioriza la recuperación de la sesión y
la coherencia de la interfaz. La telemetría puede avanzar en paralelo.

## 1. Recuperación y estado de workspaces

**Archivos previstos**  
`src/TenchyShell.Workspaces/WorkspaceManager.cs`,
`src/TenchyShell.App/ShellHost.cs` y las pruebas `WorkspaceSafetyTests.cs`
y `WorkspaceShutdownTests.cs` de sus respectivos proyectos.

### 1.1. Volver a operar tras un fallo de restauración

En `RestoreForShutdownAsync`, coordinar la liberación de `shutdownRequested`
con el resultado de la restauración y la decisión de mantener abierto el
bucle en `ShellHost`. Usar `transitionGate` para impedir que un cierre anterior
libere el bloqueo de otro intento. Conservar las ventanas pendientes de
restaurar, incluida la identidad de cada una. Mantener la exclusión mientras
una llamada nativa siga pendiente, incluso si se agotó el plazo de espera.

**Aceptación.** Simular una ventana que rechaza la restauración. Tras el fallo
confirmado, el usuario puede volver a usar foco y geometría y reintentar el
cierre. El segundo intento recupera las ventanas pendientes y detiene el
bucle una sola vez. Probar también una excepción, dos solicitudes simultáneas
y una operación que termina tarde. Durante la espera se conserva el registro
de recuperación y se rechazan operaciones concurrentes.

### 1.2. Publicar el estado confirmado antes de admitir otra operación

Después de 1.1, actualizar la instantánea de lectura en el mismo punto de
confirmación que libera `activeTransition`. Usar el workspace y las
asignaciones confirmadas, incluida la reversión si hubo un fallo. Publicar
una copia estable antes de notificar a los suscriptores. Evitar enumerar
ventanas ajenas mientras se mantiene el bloqueo de transición.

**Aceptación.** Cambiar al workspace 2 y bloquear una segunda operación con
una señal de prueba, sin refresco intermedio. `CurrentWorkspace`, selector y
API deben mostrar el workspace 2 y sus ventanas durante la espera. Repetir
con movimiento de ventana, reversión y lectura concurrente.

## 2. Suscripciones y estado de la TUI

**Archivos previstos**  
`src/TenchyShell.App/LocalApiServer.cs`, `src/TenchyShell.Tui/LocalApiClient.cs`,
`src/TenchyShell.Tui/TuiApplication.cs`, `docs/LOCAL_API.md` y pruebas
`LocalApiServerTests.cs` y `TuiTests.cs`. Mantener el protocolo v1.

### 2.1. Validar temas antes de suscribir

Validar la solicitud completa antes de reemplazar los temas. Admitir
`workspace`, `windows` y `applications` con la comparación actual sin
distinción de mayúsculas. Rechazar listas ausentes, vacías o con temas
desconocidos mediante el formato de error de v1. Conservar la suscripción
anterior si falla una solicitud de reemplazo.

**Aceptación.** Probar listas vacías, espacios, temas desconocidos y mezclas
válidas e inválidas. Una conexión nueva con solicitud rechazada conserva el
plazo de inactividad y libera su cupo. Una suscripción válida sigue recibiendo
eventos después de ese plazo.

### 2.2. Aplicar los mensajes en orden de recepción

Vincular la respuesta inicial de `SubscribeAsync` a su solicitud y aplicarla
en el lector antes de completar la tarea pendiente. Procesar después los
eventos del mismo canal. Mantener los callbacks fuera del bloqueo de
solicitudes y descartar respuestas de conexiones cerradas.

**Aceptación.** Entregar respuesta inicial A y evento B consecutivos mientras
se retrasa la continuación de la suscripción. El estado final del cliente y
de la TUI es B. Comprobar también errores de suscripción y reconexión.

### 2.3. Acotar las actualizaciones pendientes

Después de 2.2, sustituir la cola de snapshots por una única actualización
pendiente por conexión. Conservar por separado el último estado de conexión
y su error. Programar un solo trabajador de render y descartar actualizaciones
de conexiones anteriores. El lector debe poder prestar servicio mientras la
interfaz mantiene `renderSync` durante la conexión o desconexión.

**Aceptación.** Retener el render durante una ráfaga de 1.000 eventos.
Comprobar que queda como máximo un snapshot pendiente y que al liberar el
render aparece el último. Simular un error y una reconexión durante la ráfaga
para verificar que se muestra el estado de la conexión vigente.

## 3. Integridad de la telemetría

**Archivos previstos**  
`scripts/summarize-live-telemetry.ps1`, `scripts/invoke-performance-benchmark.ps1`,
`scripts/test-live-telemetry-summary.ps1`, pruebas Pester del exportador y
`docs/PERFORMANCE.md`. Usar directorios temporales con registros sintéticos.

### 3.1. Leer archivos activos sin impedir escrituras

Usar lectores con `FileShare.ReadWrite` y liberación garantizada en las
pasadas del resumen y del exportador. Conservar la lectura incremental.
Tratar una última línea sin terminar como pendiente y distinguirla de un
registro completo con JSON inválido.

**Aceptación.** Mantener abierto un escritor y añadir datos durante la lectura.
El resumen procesa las líneas completas y una segunda lectura incorpora la
línea terminada una sola vez. Verificar archivos diarios antiguos y archivos
por proceso.

### 3.2. Atribuir errores a la sesión correcta

Después de 3.1, comprobar el identificador del sufijo `[sessionId=…]` del
log junto con la ventana temporal. Contabilizar las líneas antiguas sin
identificador como incidencias sin atribución, separadas del total de sesión.
Respetar la opción de inclusión de mensajes.

**Aceptación.** Intercalar errores de dos sesiones con horarios idénticos y
una línea antigua. Cada resumen incluye exclusivamente los errores de su
sesión y contabiliza aparte el registro sin identificador.

### 3.3. Indicar exportaciones incompletas

Después de 3.1, conservar el filtro exacto por `RunId` y registrar errores de
lectura, líneas truncadas y JSON inválido en el resultado de exportación.
Mantener los registros válidos y añadir un indicador de integridad y recuentos
al manifiesto. Cuando se desconozca la sesión afectada, indicar que la cobertura
del origen es incierta. Excluir esas capturas de comparaciones concluyentes.

**Aceptación.** Repartir un RunId entre archivos e intercalar otro. Probar
un archivo bloqueado y una línea truncada. La exportación conserva una sola
copia de cada registro válido solicitado y señala la incidencia. Una captura
íntegra mantiene el formato JSONL y los resultados previos.

## 4. Validación prevista antes de cerrar la versión

- Compilar la solución en Release con .NET 10 y ejecutar las pruebas afectadas
  y la suite completa. Registrar el recuento nuevo, los fallos y las omisiones.
- Ejecutar las pruebas de PowerShell con Pester 5 y comprobar el resumidor
  y el exportador con datos sintéticos. Verificar el empaquetado MSIX en
  un entorno de prueba.
- En Windows 11 Pro y LTSC, comprobar cambio rápido de workspace, Alt+Tab,
  foco, cierre y recuperación con aplicaciones Win32 y empaquetadas. Probar
  primero con Explorer disponible y después en una VM o usuario secundario
  con recuperación explícita. Verificar la TUI durante conexión y reconexión.
- Comparar en Release la latencia del render, memoria y coste de lectura con
  la misma carga antes y después. Registrar las condiciones y mediciones según
  el protocolo del proyecto. Mantener abiertas las comprobaciones pendientes
  de cada edición y documentar los resultados en `01.mds`.
