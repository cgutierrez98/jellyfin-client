# CStream para Windows

![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)
![Platform](https://img.shields.io/badge/Windows-10%2F11%20x64-0078D6?logo=windows&logoColor=white)
![Video Engine](https://img.shields.io/badge/Direct%20Play-mpv-6C3483)
![Release](https://img.shields.io/github/v/release/cgutierrez98/jellyfin-client?label=Release&color=E50914)
![License](https://img.shields.io/badge/License-MIT-green)

**CStream** es un cliente de escritorio nativo para Windows conectado a **Jellyfin**, desarrollado en **.NET 10 / WPF** y diseñado para reproducción **Direct Play** de películas, series y anime (MKV, HEVC y subtítulos ASS/SSA con estilos), con soporte opcional de modo remoto HLS, **4 skins con diseño y distribución distintos** (incluyendo el OSD del reproductor), **transferencia entre dispositivos** y **endurecimiento de seguridad**.

Integra el motor de vídeo **`mpv`** directamente en el instalador para funcionar desde el primer arranque sin configuraciones adicionales.

---

## Características

### Reproducción y vídeo
- **Direct Play con `mpv` integrado:** escalado `spline36` / `mitchell`, aceleración por hardware (`hwdec=auto-safe`), fuentes embebidas y subtítulos externos arrastrables al vuelo (`.srt`, `.ass`, `.ssa`, `.vtt`, `.sub`).
- **Calidad remota opcional (HLS):** selector en *Ajustes → Motor de vídeo* (`Original / Direct Play`, `20 Mbps`, `10 Mbps` o `4 Mbps`) para conexiones fuera de la red local.
- **Controles completos en pantalla (OSD):** barra interactiva con vista previa en miniatura (*Trickplay* en Jellyfin 10.10+), lista de capítulos MKV (`☰`), capturas de pantalla (`S`), velocidad (`0.75x`–`2x`), retraso y tamaño de subtítulos, **retraso de audio** (`-50ms` / `+50ms`), normalizador (`dynaudnorm`), volumen hasta `150%`, ajustes de imagen (brillo, contraste, saturación), **modos de zoom / relación de aspecto (`Z`)** y botón de detención (`■`).
- **Estadísticas técnicas en pantalla (`Tab`):** panel *overlay* con modo de reproducción (*Direct Play* / *HLS*), resolución, códecs de vídeo/audio, decodificación HW, *dropped frames*, modo de zoom y desfase de audio.
- **Saltar intro / créditos:** compatible con la API nativa `/MediaSegments` de Jellyfin 10.10+, el plugin **Intro Skipper** (`/IntroSkipperSegments` y `/IntroTimestamps`) y respaldo automático por capítulos MKV (`OP`, `ED`, `Intro`, `Outro`, `Credits`, `Recap`, `Apertura`, `Cierre`). Incluye atajo **`Enter`**, paso directo al siguiente episodio al saltar créditos finales y opción de **salto automático** en Ajustes.
- **Mini-reproductor flotante:** transición fluida mediante *proxy* acelerado en GPU (sin re-dimensionar el *swapchain* de `mpv` en cada fotograma), acople magnético a las cuatro esquinas y barra inferior persistente con selector rápido (`CC`) y búsqueda por arrastre.
- **Continuidad:** memoria de pistas de audio/subtítulos por idioma en cada serie, idiomas preferidos globales, salto automático al siguiente episodio con miniatura 16:9, reproducción de archivos locales (*drag & drop*) y bloqueo de suspensión de Windows.

### Exploración y biblioteca
- **Inicio:** banner *Hero* adaptable con degradado de contraste, fila combinada de *Continuar viendo* (`Resume` + `NextUp`) con descarte persistente y botón *Deshacer*, filas de contenido reciente con desplazamiento suave (`‹` / `›` o `Shift + rueda`), carrusel de *Visto recientemente*, tarjetas *skeleton* de carga y botón **🎲 Sorpréndeme**.
- **Organización:** *Lista para ver* (favoritos), *Colecciones y sagas* (`BoxSet`), *Playlists* personalizadas (crear y añadir desde cualquier ficha), *Descargas* para ver sin conexión (con progreso y cancelación), bibliotecas paginadas con **índice alfabético `# / A–Z`**, filtros por estado, género, año dinámico y resolución (`4K`, `1080p`, `720p`), contador de títulos y botón para limpiar filtros.
- **Búsqueda y detalle:** buscador global adaptable (`Ctrl+K`) filtrable por tipo (*Todo*, *Películas*, *Series*, *Episodios*), fichas con reparto clicable, etiquetas de género, información técnica, selector de versiones (`MediaSources`), episodios con miniaturas 16:9, temporada activa resaltada y títulos similares.

### Skins, temas y escritorio
- **4 skins con distinto diseño y distribución** *(Ajustes → Apariencia → Skin)*, con cambio en vivo:
  - **Clásica:** menú lateral izquierdo colapsable (`☰`), *Hero* alineado a la izquierda y pósters verticales `2:3`.
  - **Zafiro:** navegación superior sin barra lateral, *Hero* grande centrado, fila de tarjetas *hub* por biblioteca y esquinas redondeadas (`10 px`).
  - **Cian:** navegación superior compacta, *Hero* compacto y carruseles de *Inicio* en formato panorámico `16:9`.
  - **Amatista:** navegación superior editorial, *Hero* alto (`350 px`), botones en forma de píldora (`20 px`) y acento morado sobre obsidiana violeta.
- **Temas:** *Oscuro*, *Claro* y *Sistema (Windows)* combinables con cualquiera de las 4 skins y barra de título nativa (DWM). El reproductor siempre permanece oscuro.
- **Integración con Windows:** icono en la bandeja del sistema (*System Tray*), botones de transporte en la barra de tareas, teclas multimedia físicas y **SMTC nativo** de Windows 10/11 (mediante `RoGetActivationFactory`) con carátula y controles.
- **Perfiles y sesión segura:** cambio rápido entre usuarios/servidores guardados desde el **avatar superior**, PIN de acceso local opcional (hash SHA-256 con sal), migración automática de `%LOCALAPPDATA%\JellyfinClient` → `%LOCALAPPDATA%\CStream` (tokens cifrados con **DPAPI**, la contraseña nunca se guarda) y verificación de `ServerId` en descubrimiento UDP `7359` y servidores fallback.
- **Control remoto y transferencia entre dispositivos:** receptor WebSocket autenticado por cabeceras (`Authorization` / `X-Emby-Token`, sin token en URL y con límite anti-DoS), banner **Traer aquí** con refresco periódico y botón **`📤 Enviar a otro dispositivo`** en el OSD del reproductor.
- **Control por mando (XInput):** soporte nativo para los 4 slots de mandos Xbox / compatibles tanto en navegación de biblioteca como en reproducción.
- **Experiencia de biblioteca v2.0:** estantes de Inicio reordenables y ocultables, **vistas/filtros inteligentes guardados**, **tráilers integrados**, **modo sin conexión automático** (acceso directo a descargas locales), planificador **Modo viaje / fin de semana**, **cola de reproducción persistente**, **historial de búsqueda**, opacidad del mini-reproductor, selector de monitor preferido para pantalla completa y **atajos de teclado personalizables**.
- **Actualizaciones automáticas seguras:** comprueba releases en GitHub, descarga `CStream-Setup-<ver>.msi` solo desde orígenes `https://` de GitHub con barra de progreso en vivo, verifica el hash **`SHA-256`** cuando está disponible y limpia automáticamente instaladores antiguos en `%TEMP%` al arrancar.
- **Rendimiento:** carga paralela de inicio, caché de imágenes en streaming con `PathCache` en O(1) y límite de `250 MB` en disco, caché de *tiles* Trickplay, brochas y *easings* congelados, animaciones en GPU y compilación *ReadyToRun* (`win-x64`).

---

## Instalación

1. Descarga el último archivo `JellyfinClient-Setup-X.Y.Z.msi` desde la sección [**Releases**](https://github.com/cgutierrez98/jellyfin-client/releases).
2. Ejecuta el asistente de instalación en español. **`mpv` ya viene incluido** dentro del paquete.
3. Introduce la URL de tu servidor Jellyfin, tu usuario y tu contraseña.

### Requisitos
- Windows 10 (build 19041+) o Windows 11 (x64)
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)

> Al desinstalar la aplicación desde *Aplicaciones instaladas*, se eliminan también los datos locales en `%LOCALAPPDATA%\JellyfinClient`. Durante una actualización entre versiones, la sesión y preferencias se conservan.

---

## Atajos de teclado

| Tecla | Acción |
| --- | --- |
| `Espacio` / `K` | Reproducir / Pausar |
| `←` / `J` | Retroceder 10 segundos |
| `→` / `L` | Avanzar 30 segundos |
| `↑` / `↓` o `Rueda` | Subir / Bajar volumen (hasta 150%) |
| `M` | Silenciar audio |
| `F` / Doble clic | Pantalla completa |
| `I` | Minimizar / Expandir mini-reproductor |
| `Enter` | Saltar intro / créditos (cuando el botón está visible) |
| `Z` | Cambiar modo de zoom / relación de aspecto |
| `Tab` | Mostrar / ocultar estadísticas técnicas |
| `S` | Captura de pantalla instantánea (`Imágenes\JellyfinClient`) |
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
│   └── release.yml                 # CI/CD: tests (incl. smoke test XAML), publish ReadyToRun, bundle mpv y MSI
├── installer/
│   ├── JellyfinClient.wxs          # Definición del instalador WiX 6 (WixUI_InstallDir)
│   └── assets/                     # Gráficos y licencia del asistente
├── src/JellyfinClient/
│   ├── Controls/                   # CachedImage (disco + RAM), MpvHost (HwndHost)
│   ├── Converters/                 # Convertidores de enlace WPF
│   ├── Models/                     # DTOs y RangeObservableCollection
│   ├── Services/                   # JellyfinApiClient, MpvController, SmtcService, TrayIconService, DownloadService, ThemeService, SessionStore, UpdateService...
│   ├── ViewModels/                 # MainViewModel (CommunityToolkit.Mvvm)
│   ├── Views/                      # PlayerOverlayWindow (OSD transparente)
│   ├── App.xaml / App.xaml.cs      # Estilos dinámicos e instancia única (Mutex)
│   └── MainWindow.xaml / .cs       # Ventana principal, skins y coordinación del reproductor
└── tests/JellyfinClient.Tests/     # 35 pruebas unitarias y smoke test STA de XAML (xUnit)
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
  -culture es-ES -d Version=1.6.1.0 `
  -o JellyfinClient-Setup-1.6.1.msi
```

### Publicar una nueva release
El flujo de GitHub Actions (`.github/workflows/release.yml`) se ejecuta automáticamente al subir un tag `v*` o manualmente desde *Actions*:

```powershell
git tag -a v1.6.2 -m "v1.6.2: Descripción de los cambios"
git push origin v1.6.2
```

---

## Créditos y licencias

- Este proyecto se distribuye bajo la licencia **MIT**.
- Utiliza el motor de reproducción [**mpv**](https://mpv.io) (`GPLv2+` / `LGPLv2.1+`), empaquetado a partir de las builds oficiales de [`shinchiro/mpv-winbuild-cmake`](https://github.com/shinchiro/mpv-winbuild-cmake).
- Diseñado para interactuar con servidores [**Jellyfin**](https://jellyfin.org).
