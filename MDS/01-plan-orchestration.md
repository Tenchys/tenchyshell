# 0.9.0 · Evidencia de orquestación del benchmark externo

Plan independiente de las correcciones de sesión. Revisión estática. La
implementación y las pruebas quedan pendientes.

## Contrato y alcance

El [recolector](../scripts/measure-performance.ps1) marca `official` según
la ausencia de `-SmokeTest` antes de conocer el cierre de la sesión. El
[orquestador](../scripts/invoke-performance-benchmark.ps1) agrega `diagnostic`
antes de las comprobaciones finales del log y del análisis. Ninguno escribe
`orchestration`. El [resumidor](../scripts/summarize-performance.ps1) exige
ese bloque en capturas oficiales. La [prueba sintética](../scripts/test-performance.ps1)
lo construye a mano, por lo que el defecto queda fuera de su recorrido.

El flujo actual solo ejecuta TenchyShell/Idle en
`benchmarks/diagnostic/<runId>/capture/<BatchId>/`. El resumidor histórico
lee los JSON inmediatos del lote y exige una captura por cada uno de los
cinco grupos. Una captura individual puede cumplir el contrato oficial
sin constituir un lote comparable. Conservar la matriz, las rutas, las
repeticiones, el aislamiento de v2 y los límites de recuperación actuales.
La automatización de las otras cuatro combinaciones requiere una decisión
separada.

## Implementación propuesta

1. **Recolector.** Guardar siempre `official = false` y conservar `valid`,
   `invalidReasons`, muestras y metadatos. Mantener la comprobación de
   `BatchId` y las cinco repeticiones fuera de smoke. La invocación directa
   produce datos de diagnóstico. Solo el orquestador puede promover una
   captura. Mantener `-PlanOnly` sin efectos.
2. **Identidad de la publicación.** Antes de iniciar el shell, comprobar el
   manifiesto de [publish.ps1](../scripts/publish.ps1) y el checkout. En
   ejecución candidata a oficial exigir esquema 1, producto TenchyShell,
   Release win-x64, commit completo coincidente y `gitDirty` booleano falso.
   Revisar `Get-GitMetadata` y la generación del manifiesto para comprobar
   `$LASTEXITCODE` tras cada llamada a Git. Un fallo de `status` sin salida
   debe dejar el estado desconocido. Contrastar otra vez el commit y la
   limpieza con `environment` al finalizar. Mantener la publicación normal
   y el smoke disponibles sin Git. El manifiesto identifica el commit
   declarado de la publicación.
3. **Evidencia de telemetría.** Medir fuera de las muestras, antes de
   `--check` y después de la salida del shell y la copia de artefactos.
   Comparar dos inventarios de `benchmarks/live` con nombres ordenados,
   tamaños y SHA-256 de los archivos `live-*.jsonl` y sus marcadores
   `.owner`. Excluir el bloqueo transitorio `.live-writer.lock`. Leer por
   streaming, sin escribir ni crear el directorio. Distinguir ausencia
   confirmada, directorio vacío y error. Revalidar listado y metadatos
   durante cada lectura. Una desaparición, escritura concurrente detectada,
   acceso denegado o lectura incompleta deja la evidencia indeterminada.
   Registrar en `diagnostic` método, alcance, instantes, recuentos, huellas
   agregadas y resultado, sin contenidos ni rutas personales. El booleano
   `liveTelemetryUnchanged` solo será verdadero con inventarios completos e
   idénticos, incluidos dos estados de ausencia confirmada. Esta comparación
   acredita igualdad en los extremos y carece de atribución por proceso.
   Medir el coste de lectura en Release antes de valorar optimizaciones.
4. **Supresión y exportación.** El arranque con `--automated-benchmark`
   pasa `suppressLiveBenchmark` desde Program a ShellHost. Conservar
   `diagnostic.telemetryIntegrity` con `applicable=false`,
   `status=not_applicable` y `reason=automated_benchmark_recorder_suppressed`
   únicamente para ese lanzamiento. La supresión explica la ausencia de
   exportación. Para rutas con recorder activo conservar la comprobación
   de cobertura y completitud por RunId. Exigir igualdad observada para
   promocionar nuevas capturas incluso con supresión.
5. **Cierre y publicación.** Separar la finalización en una función
   comprobable con datos temporales. Tras el bloque de limpieza, verificar
   una única captura nueva, esquema 3, escenario, fase, lote, PID y hora
   de inicio del proceso lanzado, repeticiones y muestras completas,
   `valid` global y por repetición, disponibilidad del shell, salida
   con código cero, ausencia final de superficie, cierre cooperativo de
   Idle sin restos y artefactos legibles del RunId. Comprobar el log
   y `resource-analysis.json` antes de decidir. Mantener los errores
   del recolector aunque haya producido JSON.
6. **Contrato final.** Escribir `orchestration` con `mode=Automated`,
   `version=2`, `releaseGitCommit` del manifiesto, `shellLifecycleManaged`
   e `idleToolManaged` según las acciones realizadas,
   `liveTelemetryUnchanged`, `completed` y `errors` como arreglo.
   Derivar `completed` del resultado de la ejecución y sus verificaciones.
   Un smoke satisfactorio puede completarse sin ser oficial. Derivar
   `official` y `diagnostic.officialUsable` de la misma decisión final,
   con exclusión de smoke y exigencia de identidad Release limpia.
   Mantener la invalidez de muestras y de exportaciones incompletas.
   Conservar el diagnóstico y registrar el motivo ante cualquier fallo.
7. **Persistencia.** Preparar el JSON final en un temporal exclusivo del
   mismo directorio, verificar su lectura y publicar mediante reemplazo
   atómico como último paso. Preparar previamente el estado de fase y
   corregirlo a fallido si el reemplazo falla. Ante interrupción o error
   de escritura debe quedar el original no oficial. El estado de fase
   es auxiliar y el JSON de captura decide la elegibilidad. Evitar
   reescrituras del log o comprobaciones obligatorias posteriores.

## Compatibilidad y validación

Conservar las reglas históricas del resumidor para v2 y v3, incluida la
excepción de supresión exacta para datos anteriores. Para capturas con
la nueva evidencia, comprobar que el resultado coincide con el booleano
de orquestación y rechazar contradicciones, errores o tipos incorrectos
como la cadena `"false"`. Mantener la exigencia de matriz completa.
Actualizar [PERFORMANCE.md](../docs/PERFORMANCE.md) con la ruta real,
el archivo `Idle-run-status.json` y la diferencia entre diagnóstico,
captura oficial individual e informe histórico. Corregir la descripción
de selección automática de grupos.

- Ampliar [ToolingSafety.Tests.ps1](../tests/ToolingSafety.Tests.ps1)
  con funciones extraídas por AST y archivos en TestDrive. Cubrir ausencia,
  vacío, igualdad, creación, borrado, cambio de contenido con tamaño y
  fecha conservados, bloqueo, fallo de enumeración y concurrencia.
  Verificar que los archivos originales permanecen intactos.
- Probar finalización con datos temporales y dobles de procesos y Git.
  Cubrir smoke, invocación directa, éxito, commit distinto, estado sucio
  o desconocido, PID reutilizado, captura duplicada, muestras inválidas,
  timeout, salida fallida, limpieza incompleta, log ausente, exportación
  truncada y fallo de reemplazo. Comparar el JSON persistido con el
  estado de fase y comprobar que ningún fallo promueve la captura.
- En `test-performance.ps1`, pasar una captura generada por la función
  real de finalización al resumidor junto a los cuatro grupos sintéticos
  restantes. Comprobar aceptación del lote completo y rechazo de Idle
  aislado, bloque ausente, versiones cruzadas, commit discordante,
  evidencia contradictoria y supresión incorrecta. Mantener los casos
  históricos v2/v3. Ejecutar Pester 5 y las pruebas del instrumental.
- Tras autorización para la validación interactiva, usar Release win-x64
  en una VM o usuario secundario de Windows 11 Pro y LTSC. Ejecutar
  primero smoke y luego Idle con lote propio. Verificar artefactos,
  identidad, cierre, huellas y recuperación manual. Conservar el
  protocolo comparativo vigente para cualquier afirmación de rendimiento.
