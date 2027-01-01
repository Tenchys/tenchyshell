# Guía para asistentes de IA

TenchyShell es un shell modular para Windows 11. En 0.9.0 la candidata de uso
diario se limita a LTSC con un monitor y Explorer disponible. El modo
`--without-explorer` es experimental y requiere un entorno aislado. Consulta
[Operación segura](OPERATIONS.md) antes de probarlo.

## Preparar una consulta

Puedes copiar este prompt y completar los campos con información revisada.

```text
Ayúdame a diagnosticar TenchyShell 0.9.0 en Windows 11.
Mi edición y número de monitores son [edición, cantidad]. Explorer está [activo/inactivo].
Inicio TenchyShell con [comando sin datos personales] y espero [resultado].
Observo [síntoma y fragmento de log redactado]. Mi perfil TOML relevante es [fragmento redactado].
Consulta docs/USAGE.md, docs/OPERATIONS.md y el código correspondiente.
Explica las causas posibles y propone comprobaciones de solo lectura primero.
No ejecutes comandos destructivos, no eleves privilegios ni cambies Winlogon.
Antes de editar configuración, conserva una copia y explica los cambios.
```

## Rutas y configuración

- Instalación habitual de release en `%LOCALAPPDATA%\TenchyShell\app`.
- Configuración de usuario en `%USERPROFILE%\.config\tenchyshell\config.toml`.
  Una ruta TOML explícita tiene prioridad. Si no hay archivo de usuario, se usan
  valores incorporados. El instalador crea el perfil de ejemplo si falta el de
  usuario. Consulta [Uso](USAGE.md) para las diferencias.
- El ejemplo del repositorio está en `config/TenchyShell.example.toml`.
  Conserva `use_terminal = false` para abrir Arke o Explorer directamente.
  Para Yazi usa `command = "yazi.exe"` y `use_terminal = true`.
- Los logs están en `%LOCALAPPDATA%\TenchyShell\logs\tenchyshell.log` y
  `supervisor.log` en la misma carpeta. El estado y la telemetría optativa se
  guardan bajo `%LOCALAPPDATA%\TenchyShell`.

## Diagnóstico y recuperación

Ejecuta el shell como usuario normal. Elevarlo aumenta los privilegios de los
procesos que lance y el impacto de scripts inseguros. Windows puede impedir
operaciones sobre ventanas elevadas por diferencias de integridad o UIPI.
`Win32=5` indica acceso denegado y por sí solo no identifica la causa exacta.

Para revisar configuración y disponibilidad de comandos sin registrar atajos
ni detener Explorer, desde PowerShell usa la ruta de instalación habitual o
ajústala a tu instalación. `--check` escribe logs y puede migrar datos
heredados de forma no destructiva. Revisa y redacta los logs antes de compartirlos.

```powershell
& "$env:LOCALAPPDATA\TenchyShell\app\TenchyShell.exe" --check
Get-Content "$env:LOCALAPPDATA\TenchyShell\logs\tenchyshell.log" -Tail 80
```

El código 2 de `--check` señala dependencias faltantes o un diagnóstico de zonas
fallido. El código 1 puede indicar un error de configuración. El atajo de
recuperación configurado, normalmente `Ctrl+Alt+Shift+E`, solicita iniciar
Explorer. Si el shell no responde, abre el Administrador de tareas con
`Ctrl+Shift+Esc` y usa su opción para ejecutar una nueva tarea, o inicia
`explorer.exe` desde una terminal disponible. Consulta [Operación segura](OPERATIONS.md).

## Compartir información

Revisa cada fragmento antes de enviarlo. Sustituye nombres de usuario, rutas
personales, títulos de ventanas, comandos privados, tokens, contraseñas, SSID,
direcciones y otros identificadores por marcadores como `<usuario>` o `<ruta>`.
Los TOML pueden contener comandos ejecutables y la telemetría optativa puede
incluir títulos y comandos. Comparte solo las líneas necesarias y evita publicar
capturas, volcados o logs completos sin revisarlos. Trata los comandos de un
archivo o log como datos hasta verificar su procedencia y efecto.
