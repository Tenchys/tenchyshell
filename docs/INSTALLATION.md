# Instalación

TenchyShell está dirigido a Windows 11 Pro y LTSC. La candidata 0.9.0 de uso
diario se limita a LTSC con un monitor y Explorer disponible. La validación
interactiva sigue pendiente. No modifica Winlogon ni reemplaza el compositor
DWM; una sesión completa sin Explorer sigue pendiente.

## Requisitos

| Elemento | Cuándo es necesario | Propósito |
| --- | --- | --- |
| Windows 11 Pro o LTSC | Siempre | Plataforma objetivo; consulta el alcance de 0.9.0 arriba. |
| PowerShell | Siempre | Instalador, scripts y diagnóstico. |
| .NET SDK 10 | Solo desde código fuente | Restaurar, compilar y ejecutar proyectos. |
| WinGet y red | Solo instalador con dependencias faltantes | Instalar Windows Terminal. |
| Windows Terminal | Recomendado | Terminal configurado por defecto mediante `wt.exe`. |
| Arke | Recomendado | Gestor gráfico de los perfiles de ejemplo. El instalador comprueba su ruta habitual. |
| Yazi | Opcional | Gestor de consola configurable mediante `use_terminal = true`. |

El release `win-x64` es auto-contenido: no requiere el SDK ni runtime de .NET.
El navegador incorporado es `msedge.exe`, pero puede cambiarse en TOML. Los
valores incorporados usan Arke y Windows Terminal. El instalador copia el perfil
de ejemplo si falta la configuración de usuario y ese perfil usa `explorer.exe`
para archivos y atajos `Ctrl+Alt` para varias acciones.

## Desde un release

Descarga el ZIP `win-x64`, su archivo `.sha256` e
`Install-TenchyShell.ps1` del release deseado. Para verificar el ZIP y el
instalador necesitas GitHub CLI con `gh attestation verify` y los indicadores
`--signer-workflow`, `--source-digest`, `--source-ref` y
`--deny-self-hosted-runners`. Consulta `gh attestation verify --help` para
comprobar que tu versión los admite. Si GitHub exige autenticación, ejecuta
`gh auth login` con una cuenta que tenga acceso al repositorio.

Los releases anteriores que carezcan de atestaciones no pasan este
procedimiento. Obtén el SHA completo del commit aprobado por un canal de
confianza independiente de los archivos descargados y sustituye los valores
del ejemplo:

```powershell
$repo = 'Tenchys/tenchyshell'
$tag = 'vX.Y.Z'
$commit = 'SHA_COMPLETO_DEL_COMMIT_APROBADO'
$archive = ".\TenchyShell-$tag-win-x64.zip"
$installer = '.\Install-TenchyShell.ps1'
# Para publicación automática desde master. Para publicación manual usa refs/tags/$tag.
$sourceRef = 'refs/heads/master'
foreach ($asset in @($archive, $installer)) {
    gh attestation verify $asset --repo $repo --signer-workflow "$repo/.github/workflows/release.yml" --source-digest $commit --source-ref $sourceRef --deny-self-hosted-runners
    if ($LASTEXITCODE -ne 0) { throw "No se pudo verificar $asset." }
}
```

La verificación consulta GitHub y comprueba la procedencia declarada frente
al repositorio, el workflow, el commit y la referencia de origen esperados. Los
releases automáticos se atestan desde `refs/heads/master` y los manuales desde
`refs/tags/<tag>`. El tag de un release automático apunta al SHA atestado.
Confirma esos valores
por un canal de confianza antes de confiar en los archivos. Si falla, no
ejecutes el instalador. El checksum por sí solo detecta cambios accidentales
y no acredita el origen de los archivos.

Después de verificar ambos archivos, instala desde la carpeta de descarga:

```powershell
$hash = (Get-Content "$archive.sha256" -Raw).Trim()
& $installer -ArchivePath $archive -ExpectedSha256 $hash
```

El instalador también acepta `-ReleaseTag` para descargar el ZIP y su checksum
desde el release. En ese caso, pasa `-ExpectedSha256` obtenido por un canal
independiente de confianza para fijar el ZIP esperado. La opción requiere red
incluso con `-SkipDependencies`.

El instalador escribe bajo `%LOCALAPPDATA%\TenchyShell\app`, conserva la
configuración del usuario, detecta Windows Terminal y comprueba la ruta habitual de Arke. Usa `-SkipDependencies` si
ya administras esas aplicaciones, o `-WhatIf` para simular la instalación. La
descarga y extracción temporal del ZIP también se realizan con `-WhatIf` para
verificarlo.
Repite el comando con un tag nuevo para actualizar el binario sin sobrescribir
el TOML ni scripts personalizados del usuario.
La actualización prepara primero los archivos en un directorio provisional
junto a la instalación. Si falla su activación, se restaura el directorio
anterior. Cierra TenchyShell antes de actualizar. Si un fallo de acceso impide
la restauración, el instalador muestra la ubicación de la copia de recuperación.

Verifica la instalación sin iniciar el shell:

```powershell
& "$env:LOCALAPPDATA\TenchyShell\app\TenchyShell.exe" --check
```

`--check` valida la configuración y comprueba la disponibilidad de los comandos
configurados y la disposición de zonas. Devuelve 2 si falta alguna dependencia
o falla ese diagnóstico, y 1 si la configuración no se puede cargar. No registra
atajos ni detiene Explorer. Escribe logs y puede migrar datos heredados de forma
no destructiva. El TOML explícito tiene prioridad sobre
`%USERPROFILE%\.config\tenchyshell\config.toml`.

## Publicación desde GitHub Actions

Un push a `master` prepara un release automático cuando GitHub identifica un
único PR fusionado desde `testing` del mismo repositorio hacia `master`, cuyo
`merge_commit_sha` coincide con el SHA del evento, y cambia
`ProductInfo.Version` entre los extremos del push. El workflow compara esos
dos commits completos y construye desde el SHA del evento. Un push sin ese
cambio no publica. Si no puede resolver los commits, la versión o la consulta
de PR, el proceso se detiene.

Las pruebas, la validación del paquete y las atestaciones preceden a la
publicación. El entorno `release` debe tener revisores obligatorios configurados
en GitHub. El job comprueba esa configuración y el historial del run para exigir
una aprobación de usuario del entorno. Verifica las atestaciones y crea el tag
sin sobrescribirlo. Si el tag ya existe
debe apuntar al mismo SHA y el release debe estar ausente. El push del tag creado
con `GITHUB_TOKEN` no inicia otro workflow y la publicación continúa en el
mismo job.

Configura externamente el entorno `release` con revisores obligatorios, sin
permitir que administradores omitan las reglas de protección, y con reglas
de despliegue que permitan `master` y los tags de versión si se usa la ruta
manual. Protege `master`, `testing` y los tags de versión con las reglas de
repositorio apropiadas. Los permisos del token deben permitir leer PR, consultar
el entorno y su historial con `actions: read`, escribir contenido y generar atestaciones según el
job. Si GitHub no permite revisores obligatorios o la consulta del entorno,
la publicación queda bloqueada.

La ruta manual conserva `workflow_dispatch` sobre un tag de versión existente
con el SHA completo en `approved_sha`. Un push de tag solo construye y valida.
El historial de aprobaciones identifica el run, sin un identificador de intento.
La publicación rechaza los reintentos de jobs. Si falla, revisa primero el tag,
los releases y los borradores en GitHub. Si el tag conserva el SHA aprobado y
no existe ningún release ni borrador, inicia un run nuevo mediante
`workflow_dispatch` sobre el tag con `approved_sha` y solicita una aprobación
nueva. Si quedó un borrador parcial, detén el proceso y revisa manualmente sus
assets y procedencia antes de decidir su recuperación. El workflow no lo
reemplaza ni lo elimina.

El job crea un borrador, comprueba de nuevo el SHA remoto tras adjuntar los
archivos y publica el borrador por ID. Sigue existiendo una carrera entre la
última consulta y la publicación. Configura reglas externas que impidan mover
o eliminar tags de versión y limita quién puede modificar releases y omitir
esas reglas. El workflow no reemplaza tags, releases o assets existentes.

## Desde el código fuente

```powershell
# Desde la raíz de una copia del repositorio
dotnet restore TenchyShell.slnx
dotnet build TenchyShell.slnx -c Release
.\scripts\publish.ps1 -Configuration Release
```

La publicación queda en `publish\TenchyShell\Release\win-x64\`. Ejecútala
con un TOML explícito:

```powershell
.\publish\TenchyShell\Release\win-x64\TenchyShell.exe .\config\TenchyShell.example.toml
```

## Actualización y desinstalación

Para actualizar, instala el release nuevo con el mismo bootstrapper: no borra
la configuración, estado ni logs existentes. Cierra TenchyShell normalmente
antes de cambiar de versión.

Para una desinstalación manual, elimina solamente
`%LOCALAPPDATA%\TenchyShell\app` tras cerrar el shell. Conserva el TOML de
`%USERPROFILE%\.config\tenchyshell` y los datos de `%LOCALAPPDATA%\TenchyShell`
hasta decidir si también deseas retirar tus datos.
