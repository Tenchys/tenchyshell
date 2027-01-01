# Arquitectura

TenchyShell mantiene dependencias unidireccionales y concentra Win32 en una
capa dedicada. DWM sigue siendo el compositor. TenchyShell ofrece recuperación
explícita de Explorer y la candidata de uso diario mantiene Explorer disponible.

```text
TenchyShell.App
 ├─ TenchyShell.Workspaces ── TenchyShell.Win32 ── TenchyShell.Core
 ├─ TenchyShell.Win32 ──────────────────────────── TenchyShell.Core
 └─ TenchyShell.Core

```

| Componente | Descripción | Dependencias |
| --- | --- | --- |
| `TenchyShell.App` | Entrada, ciclo de vida, TOML y composición de servicios. | Core, Win32, Workspaces. |
| `TenchyShell.Core` | Modelos, configuración, comandos, logging y estado. | Tomlyn 0.18.0. |
| `TenchyShell.Win32` | P/Invoke: ventanas, hotkeys, monitores, foco, red y surfaces. | Core, Win32/DWM. |
| `TenchyShell.Workspaces` | Asociación de HWND, visibilidad y foco. | Core, Win32. |
| `TenchyShell.UI` | Ensamblado reservado para UI futura. | Plataforma Windows. |
| `TenchyShell.Tui` | Interfaz de consola, diagnósticos y widgets. | Core, Win32. |
| `tests/*` | Pruebas unitarias de Core, Win32 y Workspaces. | xUnit. |

## Datos y fronteras

- Configuración TOML y migración idempotente, no destructiva, desde MinimalShell.
- Estado, logs e iconos temporales en `%LOCALAPPDATA%\TenchyShell`.
- Las APIs nativas no se dispersan fuera de Win32; la lógica no gráfica vive en
  Core y debe poder probarse sin sesión gráfica.
