# Capturas de pantalla en TenchyShell 0.9.0

## Alcance y decisiones propuestas

En la sesión interactiva, **Alt+S** congela el escritorio y permite arrastrar
un rectángulo. Al soltar el botón izquierdo se confirma la selección.
**Alt+Shift+S** captura inmediatamente el escritorio virtual completo,
incluidos todos los monitores. Ambas acciones copian la imagen al portapapeles
y guardan un PNG. Escape cancela la selección sin modificar ningún destino.
El panel conserva Ctrl+Alt+S. Las dos combinaciones propuestas están libres
en los perfiles del repositorio. Windows confirma su disponibilidad al registrar.

## Configuración e integración

1. Añadir a `ShellConfiguration` y `TomlConfigurationProvider` una sección
   opcional con estos valores predeterminados. Documentarla en ambos TOML de
   ejemplo. Los perfiles existentes heredan los valores sin reescritura.

   ```toml
   [screenshots]
   enabled = true
   region_hotkey = "Alt+S"
   full_hotkey = "Alt+Shift+S"
   directory = "%LOCALAPPDATA%/TenchyShell/Screenshots"
   ```

2. Validar tipos, combinaciones y ruta en la carga y en `--check`. Expandir
   variables, rechazar las sin resolver y exigir una ruta absoluta de unidad
   local, sin segmentos de recorrido ni rutas de dispositivo. Crear la carpeta
   solo al guardar. Informar de errores de configuración con el campo afectado.
3. En `ShellHost.ConfigureHotkeys` registrar ambas acciones opcionales con
   identificadores libres (73 y 74), mediante `HotkeyParser` y
   `MessageLoopHost`. Respetar el registro diferido durante la transición
   sin Explorer. Detectar duplicados por combinación normalizada y dar prioridad
   a los atajos existentes, incluida la recuperación. Un conflicto externo
   desactiva solo la acción afectada y se informa por consola y log.
   Con el módulo deshabilitado se omiten ambos registros.
4. Despachar desde `OnHotkeyPressed` y liberar el controlador al cerrar.
   Mantener una sola operación activa hasta terminar ambos destinos.
   Ignorar nuevas solicitudes mientras esté ocupada. Reutilizar el loop
   existente y su desregistro. Sin procesos externos, hooks, polling ni timers.

## Captura y selección

1. En Core, usar `WindowRect` para calcular la unión de los límites de pantalla,
   normalizar arrastres en cualquier dirección y recortar por intersección.
   Usar coordenadas físicas con extremos derecho e inferior exclusivos.
   Comprobar dimensiones, stride y tamaño en bytes con aritmética comprobada.
   Rechazar áreas vacías, selecciones solo en huecos y tamaños no representables.
2. En Win32, comprobar el contexto DPI efectivo PerMonitorV2 antes de capturar.
   Enumerar con `MonitorService.GetAll` y usar `MonitorArea` completo.
   Abortar si faltan pantallas o la enumeración es incompleta. Tomar una
   instantánea del escritorio compuesto por DWM mediante el DC de pantalla y
   `BitBlt` con `SRCCOPY | CAPTUREBLT` hacia una DIB de 32 bits de arriba
   abajo. Copiar cada monitor a su desplazamiento respecto al origen virtual,
   que puede ser negativo. Inicializar los huecos en negro opaco y normalizar
   el alfa. Si falla una copia, descartar toda la imagen. Mantener DWM activo.
3. Para la región, crear después de la copia una ventana Win32 temporal por
   monitor, sin marco ni entrada en el selector de ventanas. Pintar la misma
   instantánea a escala 1:1 con sombreado y contorno de selección. Usar el
   cursor en coordenadas de pantalla y capturar el ratón durante el arrastre
   para cruzar monitores. Actualizar solo por eventos. Recortar los píxeles
   originales, sin adornos, al confirmar. La captura completa omite las ventanas.
4. Dar foco a la selección y cancelar si falla la activación, se pierde el foco
   o la captura del ratón, cambia la topología o el DPI, se pulsa Escape o
   se cierra la sesión. Destruir las superficies y devolver el foco cuando
   proceda. Distinguir la liberación normal del ratón de una cancelación.
   Las aplicaciones protegidas pueden producir áreas negras.

## Salida y recursos

- Preparar un DIB independiente en memoria global movible para `CF_DIB`.
  Abrir el portapapeles con un HWND válido del loop, vaciarlo solo después
  de preparar los datos y cerrar en todo caso. Transferir la propiedad al
  sistema únicamente tras `SetClipboardData` exitoso. Si falla después de
  vaciarlo, indicar que pudo quedar vacío. Si está ocupado, continuar con PNG.
- Codificar PNG con GDI+ en una tarea puntual fuera del loop, usando píxeles
  propios y sin compartir handles de las ventanas. Escribir un temporal
  exclusivo en la carpeta destino y publicar mediante renombrado sin
  sobrescritura. Usar fecha y hora con milisegundos y sufijo único. Eliminar
  el temporal propio al fallar. El cierre cancela o completa la escritura
  pendiente antes de liberar sus recursos, sin esperar callbacks del loop.
- Informar del resultado de cada destino por separado. Un fallo de disco
  conserva la copia disponible en el portapapeles. Registrar etapa y código
  de error sin píxeles, títulos ni rutas personales. Encapsular P/Invoke en
  Win32. Restaurar el objeto seleccionado antes de destruir el bitmap, liberar
  cada DC según su origen y cerrar imágenes y sesión GDI+ en orden inverso.

## Verificación pendiente

- Core.Tests y App.Tests. Cubrir perfiles antiguos, tipos, rutas, módulo
  deshabilitado, duplicados y conflictos de registro. Probar arrastres inversos,
  un píxel, límites, huecos, monitores a izquierda y arriba, recorte y
  desbordamiento. Comprobar cancelación, reentrada y cierre.
- Win32.Tests. Simular fallos de enumeración, copia, creación de ventanas,
  portapapeles y escritura. Verificar liberación y transferencia de propiedad,
  resultado parcial, PNG decodificable, colisiones y ausencia de archivos
  incompletos. Compilar y ejecutar la suite .NET 10 en Release.
- Windows 11 Pro y LTSC. Probar primero con Explorer disponible y después
  en una sesión controlada sin Explorer. Verificar ambos atajos, reasignación,
  conflicto, panel y recuperación. Comparar PNG y pegado en una aplicación
  Win32 con una pantalla y con monitores de distinta escala y orientación.
  Comprobar dimensiones, bordes, huecos y arrastre entre pantallas. Repetir
  con WinUI, ventanas superiores y contenido protegido. Probar Escape,
  desconexión de monitor, cierre durante la selección y carpeta sin permisos.
- Comparar en Release memoria y CPU en reposo, latencia de captura y handles
  GDI/USER antes y después de capturas y cancelaciones repetidas. Registrar
  configuración, resultados y fallos según el protocolo de rendimiento del
  proyecto. Confirmar que el shell sigue respondiendo y que no se inicia Explorer.
