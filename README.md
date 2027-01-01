# TenchyShell

> **Aviso sobre el desarrollo**
> TenchyShell se desarrolla con asistencia de inteligencia artificial. Revisa el
> código y la documentación y decide si deseas instalarlo en tu equipo. La
> validación interactiva de 0.9.0 sigue pendiente.

Shell modular para Windows 11, orientado al teclado. Reúne el lanzamiento de aplicaciones, los espacios de trabajo y la gestión de ventanas en una sesión ligera. DWM y las aplicaciones Win32 siguen a cargo de Windows. El proyecto conserva una vía explícita para recuperar Explorer.

## Estado de 0.9.0

La candidata de uso diario se limita a Windows 11 LTSC con un monitor y Explorer disponible. La validación interactiva continúa pendiente. Una sesión completa sin Explorer sigue siendo una meta pendiente. `--without-explorer` permite probar la transición únicamente en una VM o con un usuario secundario.

La [tarea 01](MDS/01.mds) reúne las correcciones de arranque y recuperación, el selector de ventanas con Alt+Tab, las capturas propias, el cierre ordenado y el supervisor de sesión. El supervisor se ejecuta como auxiliar del mismo programa, vigila el loop y coordina la recuperación de cambios propios. Sus límites y las pruebas pendientes se describen en [Operación segura](docs/OPERATIONS.md) y [Pruebas manuales](docs/MANUAL_TESTING.md). No se declara una mejora de rendimiento medida.

## Funciones

- Launcher de aplicaciones y ejecución de comandos en el terminal configurado.
- Nueve workspaces, selector de ventanas del workspace actual y operaciones de movimiento, tamaño, foco y zonas.
- Panel autoocultable y bandeja propia con acciones de aplicaciones, estado de red, idioma de teclado y sesión. La bandeja muestra integraciones declaradas y datos disponibles mediante APIs públicas.
- Capturas de región o del escritorio virtual, con copia al portapapeles y guardado PNG en `%LOCALAPPDATA%\TenchyShell\Screenshots` por defecto.
- Selección de fondos y métodos de entrada ya habilitados por Windows.
- Splash temporal con progreso de arranque, diagnóstico de atajos y logs. El cierre del shell restaura ventanas y recupera Explorer si el shell solicitó su salida.

## Instalar un release

El paquete `win-x64` es autocontenido. Para usarlo no necesitas el SDK ni el
runtime de .NET. Para instalar v0.9.0, descarga el instalador, el ZIP y su
checksum del [release oficial](https://github.com/Tenchys/tenchyshell/releases/tag/v0.9.0).
Necesitas GitHub CLI con `gh attestation verify` y los indicadores usados abajo.
Si GitHub solicita autenticación, inicia sesión con `gh auth login`.

PowerShell puede bloquear un script descargado sin firma Authenticode. Comprueba
la política efectiva y las políticas por ámbito antes de ejecutar el instalador.
La atestación de GitHub verifica la procedencia del archivo y es independiente de
la firma Authenticode. El checksum por sí solo no acredita el origen.

El siguiente bloque descarga los tres archivos en una carpeta nueva, verifica la
procedencia del ZIP y del script, y comprueba el checksum. Se detiene ante un
error. Revisa los resultados antes de continuar con la instalación.

```powershell
& {
    $ErrorActionPreference = 'Stop'
    $repo = 'Tenchys/tenchyshell'
    $tag = 'v0.9.0'
    $commit = '4752e1b27e59b064fddb1aa64dde35b1561bfe2a'
    $folder = Join-Path $env:TEMP ("TenchyShell-$tag-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $folder | Out-Null
    $archiveName = "TenchyShell-$tag-win-x64.zip"
    gh release download $tag --repo $repo --dir $folder --pattern 'Install-TenchyShell.ps1' --pattern $archiveName --pattern "$archiveName.sha256"
    if ($LASTEXITCODE -ne 0) { throw 'Falló la descarga del release.' }
    $archive = Join-Path $folder $archiveName
    $installer = Join-Path $folder 'Install-TenchyShell.ps1'
    foreach ($asset in @($installer, $archive)) {
        gh attestation verify $asset --repo $repo --signer-workflow "$repo/.github/workflows/release.yml" --source-ref refs/heads/master --source-digest $commit --deny-self-hosted-runners
        if ($LASTEXITCODE -ne 0) { throw "No se pudo verificar la procedencia de $asset." }
    }
    $hash = (Get-Content -LiteralPath "$archive.sha256" -Raw).Trim()
    if ($hash -notmatch '\A[0-9a-fA-F]{64}\z' -or
        (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ine $hash) {
        throw 'El checksum del ZIP no coincide.'
    }
    Get-ExecutionPolicy -List
    Get-ExecutionPolicy
    Get-AuthenticodeSignature -LiteralPath $installer | Select-Object Status, StatusMessage
    Write-Host "Archivos verificados en: $folder"
}
```

Si el bloque falla, no instales. Si una directiva de grupo establece la política,
o la política efectiva es `AllSigned` o `Restricted`, detente y consulta al
administrador o la política aplicable. No cambies políticas globales ni uses
`Bypass` para eludirlas. Con `RemoteSigned`, si está permitido en tu equipo,
puedes desbloquear únicamente el script ya verificado con `Unblock-File`.
Reemplaza la ruta del ejemplo por la carpeta mostrada arriba. El siguiente bloque
vuelve a comprobar la procedencia y el hash antes de desbloquear o instalar.

Sustituye la ruta y ejecuta el bloque solo después de una verificación exitosa.

```powershell
& {
    $ErrorActionPreference = 'Stop'
    $folder = 'C:\ruta\a\la\carpeta\verificada'
    $repo = 'Tenchys/tenchyshell'
    $archive = Join-Path $folder 'TenchyShell-v0.9.0-win-x64.zip'
    $installer = Join-Path $folder 'Install-TenchyShell.ps1'
    foreach ($asset in @($installer, $archive)) {
        gh attestation verify $asset --repo $repo --signer-workflow "$repo/.github/workflows/release.yml" --source-ref refs/heads/master --source-digest 4752e1b27e59b064fddb1aa64dde35b1561bfe2a --deny-self-hosted-runners
        if ($LASTEXITCODE -ne 0) { throw "No se pudo verificar la procedencia de $asset." }
    }
    $hash = (Get-Content -LiteralPath "$archive.sha256" -Raw).Trim()
    if ($hash -notmatch '\A[0-9a-fA-F]{64}\z' -or
        (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ine $hash) {
        throw 'El checksum del ZIP no coincide.'
    }
    $policies = Get-ExecutionPolicy -List
    $policies
    if ($policies | Where-Object { $_.Scope -in @('MachinePolicy', 'UserPolicy') -and $_.ExecutionPolicy -ne 'Undefined' }) {
        throw 'Hay una directiva de grupo. Consulta al administrador.'
    }
    $policy = Get-ExecutionPolicy
    if ($policy -eq 'RemoteSigned') {
        # Solo si está permitido desbloquear este archivo verificado.
        if ((Read-Host '¿Está permitido desbloquear el script verificado? Escribe SI para continuar') -cne 'SI') {
            throw 'Instalación cancelada.'
        }
        Unblock-File -LiteralPath $installer
    } elseif ($policy -ne 'Unrestricted') {
        throw "La política $policy requiere revisar la configuración con el administrador."
    }
    & $installer -ArchivePath $archive -ExpectedSha256 $hash
}
```

El instalador escribe bajo `%LOCALAPPDATA%\TenchyShell\app`. Puede instalar
Windows Terminal mediante WinGet si falta y comprueba la ruta habitual de Arke.
Usa `-SkipDependencies` si las gestionas por tu cuenta o `-WhatIf` para revisar
las operaciones previstas. Cierra TenchyShell antes de actualizar. El instalador
conserva el TOML y los archivos ajenos al release, y sobrescribe los archivos de
la aplicación que coinciden con los del paquete. Consulta
[Instalación](docs/INSTALLATION.md) para actualizar o desinstalar.
Para otros releases, consulta allí cómo confirmar el commit y la referencia de
origen correspondientes antes de verificar los archivos.

## Primer arranque

Comprueba las dependencias antes de iniciar la sesión normal:

```powershell
& "$env:LOCALAPPDATA\TenchyShell\app\TenchyShell.exe" --check
& "$env:LOCALAPPDATA\TenchyShell\app\TenchyShell.exe"
```

El instalador crea `%USERPROFILE%\.config\tenchyshell\config.toml` si no existe. Un TOML pasado como argumento tiene prioridad. `--check` informa dependencias faltantes sin registrar hotkeys y devuelve código 2 si falta alguna.

Los valores incorporados usan Windows Terminal (`wt.exe`), Arke (`%ProgramFiles%/Arke/arke.exe`) y `msedge.exe`. El instalador copia el [TOML de ejemplo](config/TenchyShell.example.toml) si todavía no existe una configuración de usuario. Ese perfil usa `explorer.exe` como gestor de archivos y atajos alternativos para varias acciones. Revisa el TOML instalado y ajusta `[file_manager]`, `[terminal]` y `[applications]` a tus programas. Para usar Arke directamente, configura su ruta y `use_terminal = false`. Yazi puede configurarse mediante el terminal con `use_terminal = true`. Reinicia TenchyShell para aplicar cambios.

## Atajos

Estos son los atajos incorporados. El perfil de ejemplo cambia terminal, archivos,
navegador y cierre de ventana a `Ctrl+Alt+Enter`, `Ctrl+Alt+E`, `Ctrl+Alt+B` y
`Ctrl+Alt+Q`, respectivamente.
Consulta `[hotkeys]` y sus subsecciones para los atajos principales, y
`[status_panel]`, `[window_switcher]`, `[system_tray]` y `[screenshots]` para los
del panel, selector, bandeja y capturas.

| Acción | Atajo |
| --- | --- |
| Launcher | `Ctrl+Alt+Space` |
| Terminal | `Win+Enter` |
| Gestor de archivos | `Win+E` |
| Navegador | `Win+B` |
| Solicitar cierre de ventana | `Win+Q` |
| Recuperar Explorer | `Ctrl+Alt+Shift+E` |
| Cambiar workspace | `Ctrl+Alt+1..9` |
| Mover ventana a workspace | `Ctrl+Alt+Shift+1..9` |
| Colocar ventana en zona | `Ctrl+Win+1..9` |
| Selector de ventanas | `Alt+Tab` |
| Bandeja propia | `Ctrl+Alt+T` |
| Panel | `Ctrl+Alt+S` |
| Captura de región | `Alt+S` |
| Captura completa | `Alt+Shift+S` |

En el selector mantén Alt, recorre con Tab o Shift+Tab y suelta Alt para confirmar. Escape cancela. En el launcher escribe para buscar, usa las flechas y pulsa Enter. El dock ofrece **Cerrar TenchyShell** con doble confirmación. `Ctrl+C` también solicita el cierre ordenado.

Windows u otras aplicaciones pueden reservar combinaciones. Los conflictos opcionales se muestran al iniciar y se registran sin detener el shell. La interceptación opcional requiere `[hotkeys].override_conflicts = true` y tiene límites de Windows. Consulta [Uso y configuración](docs/USAGE.md).

## Recuperación y límites

En una sesión normal, `Ctrl+Alt+Shift+E` solicita iniciar Explorer. Si TenchyShell solicitó su salida, el cierre comprueba su recuperación antes de terminar. Si falla, el shell permanece activo para permitir otra recuperación. Conserva una terminal funcional y la vía de recuperación de Windows.

Prueba `--without-explorer` solo en una VM o con un usuario secundario, después de guardar el trabajo. La transición solicita una salida cooperativa y verifica la ausencia del shell. La opción adicional `--force-explorer-residual` puede terminar un proceso residual identificado y tiene riesgo de interrumpir operaciones de archivos. Consulta [Operación segura](docs/OPERATIONS.md) antes de usarla. TenchyShell no modifica Winlogon.

Las ventanas elevadas, protegidas, UWP/WinUI, juegos y ventanas siempre visibles pueden rechazar movimiento, foco u ocultación. Las diferencias de integridad y UIPI pueden limitar operaciones; un error `Win32=5` indica acceso denegado. Mantén el shell con permisos normales y evita elevar aplicaciones cuando sea posible. No se garantiza la gestión de todas las ventanas ni la captura automática de iconos privados de Explorer.

Elevar TenchyShell amplía los privilegios de los procesos que pueda lanzar y
aumenta el impacto de una configuración o script inseguro. Ejecútalo como usuario
normal. Si una aplicación necesita elevación, algunas operaciones sobre su ventana
pueden seguir limitadas por Windows.

Los logs se guardan en `%LOCALAPPDATA%\TenchyShell\logs\`. La telemetría opt-in puede contener títulos y comandos según el perfil. Revisa los datos antes de compartirlos.

## Flujo de ramas y promoción

Las ramas de trabajo siguen la convención `feature/<descripcion>` y se integran
mediante un pull request a `testing`. Tras validar los cambios en `testing`,
abre otro pull request de `testing` a `master` para promoverlos. Evita abrir
pull requests de ramas de trabajo directamente a `master`.

Para iniciar una tarea desde una copia actualizada de `testing`:

```powershell
git fetch origin
git switch -c feature/mi-cambio origin/testing
# Realiza los cambios y crea los commits correspondientes.
git push -u origin feature/mi-cambio
gh pr create --base testing --head feature/mi-cambio
```

Una vez integrado y validado el cambio en `testing`, crea el pull request de
promoción desde el mismo repositorio:

```powershell
git fetch origin
gh pr create --base master --head testing
```

El workflow `promotion-source-testing` comprueba que un pull request dirigido a
`master` provenga de `testing` del mismo repositorio. El resultado del check se
asocia al SHA evaluado por GitHub. Para exigirlo al integrar, configura la
protección de `master` para requerir el check correspondiente. Los checks pueden
compartirse entre pull requests con el mismo SHA, y el workflow puede cambiar
en un pull request. Por ello, este check por sí solo no garantiza el origen
frente a cambios deliberados o reutilización de un SHA. Revisa también la
rama de origen y los cambios del workflow antes de integrar.

## Compilar desde el código fuente

Para desarrollo necesitas Windows, PowerShell y el SDK de .NET 10. Desde la raíz del repositorio:

```powershell
dotnet restore TenchyShell.slnx
dotnet build TenchyShell.slnx -c Release
dotnet test TenchyShell.slnx -c Release
.\scripts\test-installer.ps1
.\scripts\publish.ps1 -Configuration Release
```

Las pruebas del instalador requieren Pester 5 o posterior. La publicación queda en `publish\TenchyShell\Release\win-x64\`. Para comprobarla y abrir el perfil de ejemplo:

```powershell
& .\publish\TenchyShell\Release\win-x64\TenchyShell.exe --check .\publish\TenchyShell\Release\win-x64\TenchyShell.example.toml
& .\publish\TenchyShell\Release\win-x64\TenchyShell.exe .\publish\TenchyShell\Release\win-x64\TenchyShell.example.toml
```

## Documentación

- [Uso y configuración](docs/USAGE.md) · [Instalación](docs/INSTALLATION.md)
- [Operación segura](docs/OPERATIONS.md) · [Pruebas manuales](docs/MANUAL_TESTING.md)
- [Arquitectura](docs/ARCHITECTURE.md) · [Desarrollo](docs/DEVELOPMENT.md)
- [Rendimiento](docs/PERFORMANCE.md) · [Índice de documentación](docs/README.md)

### Asistentes de IA

La [guía para asistentes de IA](docs/AI_GUIDE.md) reúne un prompt práctico,
rutas, configuración segura, diagnóstico y recuperación. Revisa y redacta los
datos sensibles antes de compartir archivos o logs con un asistente.

## Licencia

[MIT](LICENSE). Las dependencias de terceros conservan sus propias licencias.
