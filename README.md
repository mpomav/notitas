# Notitas

Notas adhesivas para el escritorio de Windows, con tags, panel de búsqueda, modo oscuro y archivos Markdown compatibles con Obsidian.
Es un solo `Notitas.exe`, sin instalación. Solo necesita .NET Framework 4.8, que ya viene con Windows 10 (1903 o posterior) y Windows 11.

## Uso

| Acción | Cómo |
| --- | --- |
| Nueva nota | `Ctrl+Alt+N` (personalizable) |
| Abrir el panel | `Ctrl+Alt+K` o clic en el icono de la bandeja |
| Traer las notas al frente | `Ctrl+Alt+F` |
| Despejar el escritorio o devolver las notas | `Ctrl+Alt+D` |
| Mover una nota | Arrastrar la franja superior; `Alt` desactiva el imán |
| Plegar una nota a una línea | Doble clic en la franja |
| Agregar un tag | Escribirlo abajo y pulsar `Enter`, espacio o coma |
| Guardar una nota en el panel | La X de la nota; no la borra |
| Lista de tareas (checklist) | `Ctrl+Shift+L` para crear, `Ctrl+Enter` para marcar/desmarcar |
| Negrita / cursiva | `Ctrl+B` / `Ctrl+I` |
| Zoom de texto por nota | `Ctrl++` / `Ctrl+-` / `Ctrl+0` |
| Abrir enlace web | `Ctrl+Clic` sobre una URL `http://` o `https://` |
| Búsqueda avanzada en el panel | `#tag`, `color:mint`, `is:desktop`, `is:stored` |

El clic derecho en el icono de la bandeja da las demás opciones: ordenar en columnas, ordenar por tag, plegar todas, configuración y salir.
Desde el menú `···` de cada nota puedes cambiar color, ajustar **opacidad**, insertar lista de tareas o enviarla a la papelera.

## Apariencia y Configuración

En **Configuración** puedes elegir:
- **Tema**: Sistema (sigue el modo claro/oscuro de Windows en vivo), Claro u Oscuro.
- **Color inicial** para notas nuevas.
- **Atajos globales** personalizables.
- **Carpeta de notas** con selector moderno de Windows.

## Datos

Todo vive junto al exe, así que copiar la carpeta se lleva todo:

```
Notitas.exe
datos/
  config.json       configuración, tema y atajos
  layout.json       posición, tamaño, opacidad, zoom y estado de cada nota
  notas/*.md        una nota por archivo
  notas/.papelera/  notas borradas
```

## Obsidian y sincronización

Cada nota es Markdown con frontmatter (`id`, `title`, `tags`, `color`, `created`, `updated`).
En **Configuración > Cambiar carpeta**, elige una carpeta dentro de tu bóveda, por ejemplo `MiBoveda/Postits`.
Los cambios viajan en ambos sentidos usando verificación por hash SHA-256 (sin falsos conflictos por OneDrive, Syncthing o FAT32), escrituras atómicas y preservación de propiedades externas.
Si una nota se edita en los dos lados a la vez, la versión externa queda como una nota aparte con "(conflicto)" en el título.

## Compilar y probar

Requiere el SDK de .NET.

```powershell
.\build.ps1                 # deja el exe en dist\
.\tests\roundtrip.ps1       # formato Markdown y seguridad YAML
.\tests\run-ui-tests.ps1    # UI dentro del proceso, sin teclado ni mouse globales
```
