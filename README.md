# Jellyfin Client para Windows

![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)
![Platform](https://img.shields.io/badge/Windows-10%2F11%20x64-0078D6?logo=windows&logoColor=white)
![Video Engine](https://img.shields.io/badge/Direct%20Play-mpv-6C3483)
![Release](https://img.shields.io/github/v/release/cgutierrez98/jellyfin-client?label=Release&color=E50914)
![License](https://img.shields.io/badge/License-MIT-green)

Cliente de escritorio nativo para Windows desarrollado en **.NET 10 / WPF**, enfocado en reproducción **Direct Play** sin transcodificación en el servidor para películas, series y anime (MKV, HEVC y subtítulos ASS/SSA con estilos).

Integra el motor de vídeo **`mpv`** directamente en el instalador para que funcione desde el primer arranque sin configuraciones adicionales.

---

## Características

### Reproducción y vídeo
- **Direct Play con `mpv` integrado:** escalado `spline36` / `mitchell`, aceleración por hardware (`hwdec=auto-safe`), soporte completo para fuentes embebidas y subtítulos externos (`.srt`, `.ass`, `.ssa`, `.vtt`).
- **Controles completos en pantalla (OSD):** barra de progreso interactiva con vista previa en miniatura (*Trickplay* en Jellyfin 10.10+), marcas de capítulos MKV, control de velocidad (`0.75x`–`2x`), retraso y tamaño de subtítulos, ajustes rápidos de imagen (brillo, contraste, saturación) y botón de detención (`■`).
- **Saltar intro / créditos:** compatible con `/MediaSegments` de Jellyfin (*Intro Skipper*) y respaldo automático detectando capítulos `OP`, `ED`, `Intro`, `Outro`, `Credits` o `Recap` en el propio archivo MKV.
- **Mini-reproductor flotante:** arrastrable con acople magnético a las cuatro esquinas, transición animada y barra de control inferior persistente con selector rápido (`CC`) y búsqueda por arrastre.
- **Continuidad y preferencias:** memoria de pistas de audio/subtítulos por serie, idiomas preferidos globales, salto automático al siguiente episodio, soporte para archivos de vídeo locales (*drag & drop*) y bloqueo de suspensión de Windows durante la reproducción.

### Exploración y biblioteca
- **Inicio:** fila combinada de *Continuar viendo* (`Resume` + `NextUp`) con descarte persistente y botón *Deshacer*, más filas de contenido reciente con desplazamiento suave (`‹` / `›` o `Shift + rueda`).
- **Organización:** *Lista para ver* (favoritos), *Colecciones y sagas* (`BoxSet`), bibliotecas paginadas con filtros por estado, género y ordenación, y control de tamaño de carátulas.
- **Búsqueda y detalle:** buscador global instantáneo (`Ctrl+K`) filtrable por tipo (*Todo*, *Películas*, *Series*, *Episodios*), fichas con reparto, etiquetas de género, información técnica, selector de versiones (`MediaSources`), episodios con estado de visionado y títulos similares.

### Escritorio y seguridad
- **Sesión segura:** el token de acceso se almacena cifrado mediante **DPAPI** de Windows en `%LOCALAPPDATA%\JellyfinClient\session.json` (la contraseña nunca se guarda).
- **Rendimiento:** carga paralela de inicio, caché de carátulas en memoria (FIFO) y en disco con límite automático de `250 MB`, compilación *ReadyToRun* (`win-x64`) y virtualización de listas.
- **Integración con Windows:** barra de título oscura nativa (DWM), instancia única (`Mutex`), teclas multimedia físicas, persistencia de tamaño/posición de ventana y registro de logs con rotación.
- **Actualizaciones automáticas:** comprueba nuevas releases en `cgutierrez98/jellyfin-client`, muestra las notas de la versión en *Ajustes* y descarga/ejecuta el instalador `.msi`.

---

## Instalación

1. Descarga el último archivo `JellyfinClient-Setup-X.Y.Z.msi` desde la sección [**Releases**](https://github.com/cgutierrez98/jellyfin-client/releases).
2. Ejecuta el asistente de instalación en español. **`mpv` ya viene incluido** dentro del paquete.
3. Introduce la URL de tu servidor Jellyfin, tu usuario y tu contraseña.

### Requisitos
- Windows 10 o Windows 11 (x64)
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)

> Al desinstalar la aplicación desde *Aplicaciones instaladas*, se eliminan también los datos locales en `%LOCALAPPDATA%\JellyfinClient`. Durante una actualización entre versiones, la sesión y preferencias se conservan.

---

## Atajos de teclado

| Tecla | Acción |
| --- | --- |
| `Espacio` / `K` | Reproducir / Pausar |
| `←` / `J` | Retroceder 10 segundos |
| `→` / `L` | Avanzar 30 segundos |
| `↑` / `↓` o `Rueda` | Subir / Bajar volumen |
| `M` | Silenciar audio |
| `F` / Doble clic | Pantalla completa |
| `I` | Minimizar / Expandir mini-reproductor |
| `A` / `C` | Cambiar pista de audio / subtítulos |
| `RePág` / `AvPág` | Capítulo MKV anterior / siguiente |
| `Ctrl+K` / `Ctrl+F` | Enfocar buscador global |
| `F5` / `Ctrl+R` | Recargar la vista actual |
| `Esc` | Cerrar menús o detener reproducción |

---

## Estructura del proyecto

```text
jellyfin-client/
├── .github/workflows/
│   └── release.yml                 # CI/CD: tests, publish ReadyToRun, bundle mpv y MSI
├── installer/
│   ├── JellyfinClient.wxs          # Definición del instalador WiX 6 (WixUI_InstallDir)
│   └── assets/                     # Gráficos y licencia del asistente
├── src/JellyfinClient/
│   ├── Controls/                   # CachedImage (disco + RAM), MpvHost (HwndHost)
│   ├── Converters/                 # Convertidores de enlace WPF
│   ├── Models/                     # DTOs y RangeObservableCollection
│   ├── Services/                   # JellyfinApiClient, MpvController, SessionStore, UpdateService...
│   ├── ViewModels/                 # MainViewModel (CommunityToolkit.Mvvm)
│   ├── Views/                      # PlayerOverlayWindow (OSD transparente)
│   ├── App.xaml / App.xaml.cs      # Tema global e instancia única (Mutex)
│   └── MainWindow.xaml / .cs       # Ventana principal y coordinación del reproductor
└── tests/JellyfinClient.Tests/     # Pruebas unitarias (xUnit)
```

---

## Desarrollo y compilación

### Compilar y ejecutar pruebas
```powershell
dotnet restore JellyfinClient.slnx
dotnet build JellyfinClient.slnx
dotnet test JellyfinClient.slnx
```

### Publicar y generar el instalador `.msi` localmente
```powershell
dotnet publish src/JellyfinClient/JellyfinClient.csproj `
  -c Release -r win-x64 --self-contained false `
  -p:DebugType=None -p:DebugSymbols=false `
  -o publish

# Copiar mpv.exe, d3dcompiler_43.dll y fonts.conf en publish\mpv\
# y compilar con WiX 6 (requiere WixToolset.UI.wixext y WixToolset.Util.wixext):
cd installer
wix build JellyfinClient.wxs -arch x64 `
  -ext WixToolset.UI.wixext/6.0.2 `
  -ext WixToolset.Util.wixext/6.0.2 `
  -culture es-ES -d Version=1.0.8.0 `
  -o JellyfinClient-Setup-1.0.8.msi
```

### Publicar una nueva release
El flujo de GitHub Actions (`.github/workflows/release.yml`) se ejecuta automáticamente al subir un tag `v*` o manualmente desde *Actions*:

```powershell
git tag -a v1.0.9 -m "v1.0.9: Descripción de los cambios"
git push origin v1.0.9
```

---

## Créditos y licencias

- Este proyecto se distribuye bajo la licencia **MIT**.
- Utiliza el motor de reproducción [**mpv**](https://mpv.io) (`GPLv2+` / `LGPLv2.1+`), empaquetado a partir de las builds oficiales de [`shinchiro/mpv-winbuild-cmake`](https://github.com/shinchiro/mpv-winbuild-cmake).
- Diseñado para interactuar con servidores [**Jellyfin**](https://jellyfin.org).
