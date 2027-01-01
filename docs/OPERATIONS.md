# Operación segura

## Recuperación de un release 0.9.0 fallido

Si el push de promoción a `master` falló antes de crear el tag o el release,
integra la corrección de infraestructura mediante otro PR de `testing` a
`master`. Comprueba el SHA actual de `master` y el ID del run fallido. Inicia un
run nuevo del workflow **Release** sobre `master` con `release_mode=recovery`,
`approved_sha` igual al SHA completo de `master` y `failed_run_id` igual al ID
del push fallido. Por ejemplo, tras sustituir los valores:

```powershell
gh workflow run release.yml --ref master -f release_mode=recovery -f approved_sha=SHA_COMPLETO -f failed_run_id=53093124100
```

La recuperación está limitada a 0.9.0. Se comprueban el repositorio y workflow
del run fallido, los PR de promoción, la ascendencia y que las diferencias estén
en la lista de archivos autorizados. Si existen el tag o el release, se aborta.
El job `publish` requiere la aprobación del entorno `release` en el primer intento
del run. Tras la aprobación se comprueban de nuevo `master` y la ausencia de
recursos antes de crear el tag. Se conservan las verificaciones de procedencia,
hashes y assets. Si el estado remoto cambia o queda un borrador tras un fallo,
inspecciónalo antes de iniciar otra operación. El flujo no sobrescribe tags ni
releases existentes. La publicación manual desde un tag sigue usando
`release_mode=tag` y el SHA de ese tag, sin `failed_run_id`.

Los PR hacia `testing` y `master` ejecutan la compilación y las pruebas Release
en Windows, incluidos los scripts Pester. Los jobs de publicación no se ejecutan
en PR. La recuperación de 0.9.0 admite también cambios en las pruebas específicas
de bandeja y API local, el recorder de benchmark live y su prueba de concurrencia.
También se admite el ejecutor de scripts de bandeja.
La lista de archivos permitidos permanece cerrada en `resolve-release.ps1`.

## Sesión normal y recuperación

Ejecuta TenchyShell primero con Explorer disponible. El hotkey `recovery`
inicia `explorer.exe` explícitamente si necesitas recuperar su superficie;
la candidata de uso diario mantiene Explorer disponible. El perfil normal de
ejemplo también lo configura como gestor de archivos. Puedes elegir otro gestor
en `[file_manager]`.

Eventos y excepciones quedan en `%LOCALAPPDATA%\TenchyShell\logs\tenchyshell.log`.

La candidata 0.9.0 de uso diario se limita a Windows 11 LTSC con un monitor y
Explorer disponible. Ejecuta TenchyShell como usuario normal. Las diferencias de
integridad entre procesos y UIPI pueden limitar el foco, movimiento u ocultación
de ventanas elevadas. `Win32=5` significa acceso denegado y no demuestra por sí
solo que UIPI sea la causa. Elevar el shell aumenta los privilegios de los procesos
que lance y el impacto de scripts o comandos inseguros. Si es posible, vuelve a
abrir la aplicación afectada sin elevación.

## Prueba sin Explorer

`--without-explorer` es solo para una VM o usuario secundario. Registra
efectivamente el hotkey de recuperación antes de solicitar el cierre
cooperativo de Explorer. Durante la transición permanecen operativos el
splash y el procesamiento de mensajes de Windows.

```powershell
dotnet run --project src/TenchyShell.App/TenchyShell.App.csproj -- --without-explorer .\config\TenchyShell.without-explorer.example.toml
```

El arranque solo continúa cuando la bandeja `Shell_TrayWnd`, la ventana de
escritorio del shell y todos los procesos `explorer.exe` de la sesión han
desaparecido y esa condición se mantiene durante 2 segundos. Si queda un
proceso residual al agotarse la espera cooperativa, TenchyShell informa el
estado y aborta el arranque. Este es el comportamiento predeterminado.

### Cierre forzado opcional de un proceso residual

Para validar un arranque inmediatamente después de iniciar sesión en una VM
o usuario secundario, se puede autorizar explícitamente un intento de cierre
forzado de Explorer residual.

```powershell
dotnet run --project src/TenchyShell.App/TenchyShell.App.csproj -- --without-explorer --force-explorer-residual .\config\TenchyShell.without-explorer.example.toml
```

Esta opción permite terminar exclusivamente el proceso original identificado
durante la solicitud cooperativa si permanece vivo al agotarse la espera,
las superficies del shell están ausentes de forma estable y las
comprobaciones de identidad, sesión y ventanas visibles son concluyentes.
Ante un proceso nuevo, una identidad ambigua, una ventana de aplicación,
una consulta fallida o una cancelación, se interrumpe la ruta forzada.
Después de solicitar la terminación, TenchyShell comprueba la salida real
del proceso y la ausencia estable del shell antes de continuar el arranque.

Usa esta opción únicamente en un inicio de sesión controlado y después de
guardar los datos. Explorer puede alojar extensiones y operaciones de archivo
pendientes incluso cuando sus ventanas han desaparecido. La terminación
forzada puede interrumpir ese trabajo.

### Recuperación de la transición

El hotkey `recovery` (por defecto `Ctrl+Alt+Shift+E`) y `Ctrl+C` permiten
cancelar la transición en curso. Una solicitud cooperativa ya enviada puede
seguir ejecutándose. Si la sesión necesita recuperar Explorer, debe
comprobarse que vuelvan el escritorio y la barra de tareas. Conserva una
terminal funcional antes de detener Explorer. Si el proceso residual
impide la recuperación, abre el Administrador de tareas con
`Ctrl+Shift+Esc` para inspeccionar su estado. Desde una terminal se puede
iniciar Explorer mediante `Start-Process explorer.exe`.

El modo `--automated-benchmark` utiliza únicamente el cierre cooperativo y
requiere recuperación manual de Explorer al finalizar. La opción
`--force-explorer-residual` es incompatible con ese modo. Winlogon conserva
la configuración de Windows en todas estas modalidades.

## Límites conocidos

- Ventanas elevadas, protegidas, UWP/WinUI, juegos o always-on-top pueden no
  enumerarse, moverse, ocultarse o recibir foco como una Win32 normal.
- La bandeja privada de Explorer no se captura; solo hay elementos propios y
  datos de APIs públicas.
- Redes, IME y adaptadores dependen de permisos y políticas de Windows; el
  error debe quedar observable sin terminar el shell.

## Datos locales

| Ruta | Contenido |
| --- | --- |
| `%LOCALAPPDATA%\TenchyShell\logs` | Logs del shell. |
| `%LOCALAPPDATA%\TenchyShell\state` | Fondo, migración y caché temporal de iconos. |
| `%LOCALAPPDATA%\TenchyShell\benchmarks\live` | Telemetría de benchmark, con posible información sensible. |
| `%LOCALAPPDATA%\TenchyShell\diagnostics` | ETL y salidas de diagnóstico local de activación MSIX; pueden incluir rutas, PID y actividad de la sesión. |

Revisa estos datos antes de compartirlos y retíralos deliberadamente si ya no
los necesitas.
