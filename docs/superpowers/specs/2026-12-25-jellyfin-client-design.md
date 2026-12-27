# Cliente Local de Jellyfin para Windows

## 1. Intención y por qué
Construir un cliente de escritorio nativo para Windows en **.NET 10 / WPF** que ofrezca una experiencia unificada en una sola ventana oscura, priorizando **Direct Play** real sin transcodificación en el servidor para **películas, series y anime** (MKV, HEVC/H.265, subtítulos ASS/SSA complejos con estilos y fuentes embebidas).

## 2. Objetivos (Goals)
- **Direct Play fiel con `mpv`**: reproducción directa de streams HTTP de Jellyfin (`/Videos/{id}/stream?static=true` o `DirectStream`) usando `libass` para renderizado exacto de subtítulos ASS/SSA, fuentes embebidas y aceleración por hardware (`hwdec=auto`).
- **Interfaz integrada en una sola ventana**: diseño oscuro con barra lateral de navegación (Inicio, Bibliotecas, Búsqueda, Ajustes), cuadrícula de pósters con fondos/backdrop, página de detalle con selector de temporadas/episodios, y reproductor embebido en la propia ventana.
- **Inicio de sesión persistente**: guardar URL del servidor, usuario, `AccessToken` y `UserId` en `%LOCALAPPDATA%\JellyfinClient` para entrar directamente al abrir la app.
- **Exploración y búsqueda**: listado de bibliotecas (Películas, Series, Anime, etc.), filtrado y búsqueda global contra el servidor Jellyfin.
- **Seguir viendo y sincronización de progreso**: sección *Continue Watching* en Inicio, y reporte periódico de progreso (`Sessions/Playing`, `Sessions/Playing/Progress`, `Sessions/Playing/Stopped`) al servidor Jellyfin.
- **Controles de reproducción completos**:
  - Overlay/OSD flotante con play/pause, barra de progreso con seek, volumen/silencio, pantalla completa y atajos de teclado (Espacio, flechas, `F`, `M`, `Esc`).
  - Selector de pistas de audio y subtítulos en tiempo real desde la interfaz (cambiando el `aid`/`sid` de `mpv` vía IPC).
  - Salto automático al siguiente episodio con cuenta atrás al finalizar (o botón *Siguiente episodio*).

## 3. No-objetivos (Non-goals en v1)
- Descargas locales / modo offline.
- Música, audiolibros o TV en directo (IPTV).
- Múltiples cuentas simultáneas o cambio rápido de servidor en vivo (se soporta cerrar sesión y conectar a otro).
- Transcodificación forzada en el cliente o gestor de calidad de red avanzado.
- Soporte de mando/gamepad (modo TV 10-foot).

## 4. Anti-objetivos (qué haría fallar la app)
- Obligar al servidor Jellyfin a transcodificar MKV/HEVC o quemar subtítulos ASS/SSA.
- Perder estilos, fuentes o posicionamiento en subtítulos ASS/SSA de anime.
- Abrir ventanas externas separadas de `mpv` que rompan la sensación integrada en una sola ventana.
- Bloquear la interfaz de WPF durante llamadas de red o comandos IPC.

## 5. Restricciones y entorno
- **SO:** Windows (PowerShell 5.1 disponible en desarrollo).
- **SDK disponible:** `.NET 10.0.401` (`dotnet`), `winget` `v1.30.320`.
- **Motor de vídeo:** `mpv` no está instalado actualmente; la app buscará `mpv.exe` en:
  1. Subcarpeta local `mpv\mpv.exe` junto al ejecutable (si se incluye o configura).
  2. `PATH` del sistema o ruta estándar de instalación (`winget`).
  3. Mostrará un aviso claro en la app si falta, con instrucción para instalarlo (`winget install --id=shinchiro.mpv` o equivalente).
- **Ubicación del proyecto:** `C:\Users\carlo\.gemini\antigravity\scratch\jellyfin-client`.

## 6. Enfoques considerados
| Enfoque | Ventajas | Desventajas | Decisión |
|---|---|---|---|
| **WPF (.NET 10) + `mpv` embebido (`--wid`) vía JSON IPC (named pipe)** | Mejor renderizado de ASS/SSA (`libass`) para anime, HEVC/HDR nativo, control exacto bidireccional de pistas/posición/eventos, cero transcodificación. | Requiere `mpv` y una ventana overlay propia para el OSD (por la limitación de airspace de HWND en WPF). | **Elegido** — único que cumple Direct Play fiel para anime + experiencia integrada de escritorio. |
| **WPF (.NET 10) + `LibVLCSharp.WPF`** | VLC ya está instalado en el sistema; controles XAML integrados. | Menor fidelidad en subtítulos ASS/SSA complejos y fuentes embebidas de anime. | Descartado. |
| **WPF (.NET 10) + VLC externo** | Muy rápido de implementar, cero dependencias extra. | Dos ventanas separadas y sincronización más frágil. | Descartado. |

## 7. Arquitectura propuesta (decisiones tomadas)
- **Estructura de la solución (`JellyfinClient.sln`):**
  - `JellyfinClient`: aplicación WPF (.NET 10, `net10.0-windows`) siguiendo MVVM ligero (`CommunityToolkit.Mvvm`).
  - `Models/`: DTOs para Jellyfin REST API (autenticación, vistas/bibliotecas, ítems, temporadas, episodios, pistas media streams, sesiones de reproducción).
  - `Services/`:
    - `JellyfinApiClient`: cliente HTTP tipado con cabecera `Authorization: MediaBrowser ...` y timeouts/manejo de errores.
    - `SessionStore`: persistencia segura de sesión (servidor, token, usuario, `DeviceId`, preferencias básicas) en `%LOCALAPPDATA%\JellyfinClient\session.json`.
    - `MpvController`: gestión del ciclo de vida de `mpv.exe`, arranque con `--wid=<HWND>`, `--input-ipc-server=\\.\pipe\jellyfin-mpv-<pid>`, `--no-osc`, `--hwdec=auto`, `--sub-ass=yes`, `--embeddedfonts=yes`, y comunicación JSON IPC asíncrona (comandos, observación de propiedades `time-pos`, `duration`, `pause`, `eof-reached`, `track-list`, `volume`).
  - `Controls/`:
    - `MpvHost`: `HwndHost` (o panel Win32 nativo) que aloja el handle de ventana para `mpv`.
    - `PlayerOverlayWindow`: ventana `Window` sin bordes, transparente, propiedad de la ventana principal y posicionada sobre `MpvHost` para evitar el problema de *airspace* de WPF y ofrecer un OSD moderno con controles, barra de tiempo, selector de audio/subtítulos y tarjeta de *Siguiente episodio*.
  - `ViewModels/` y `Views/`:
    - `LoginView`: URL del servidor, usuario y contraseña, con feedback claro de conexión/error.
    - `MainShellView`: barra lateral fija oscura (Inicio, bibliotecas dinámicas, Buscar, Ajustes/Cerrar sesión) + contenedor de vistas.
    - `HomeView`: hero/destacado opcional, carrusel horizontal **Seguir viendo**, **Añadido recientemente**.
    - `LibraryView`: cuadrícula adaptable de pósters con ordenación/filtro básico.
    - `ItemDetailView`: fondo difuminado (backdrop), póster, metadatos (año, duración, género, valoración), botón **Reproducir / Reanudar**, sinopsis, y para series/anime selector de temporadas y lista de episodios con progreso.
    - `SearchView`: barra de búsqueda con *debounce* y resultados agrupados por tipo.
    - `PlayerView`: vista de reproducción embebida que ocupa la ventana (o pantalla completa), coordinando `MpvHost`, `PlayerOverlayWindow`, reporte periódico de progreso a Jellyfin (cada 10 s y en pausa/seek/stop) y salto automático al siguiente episodio.

- **Estilo visual (escritorio oscuro):**
  - Paleta oscura profunda (`#111214` fondo principal, `#1A1D21` barra lateral/tarjetas, `#E5A00D` ámbar como acento principal o personalizable, texto `#F2F4F8` / `#9AA4B2`).
  - Imágenes cargadas con caché en disco/memoria desde `/Items/{id}/Images/Primary` y `Backdrop`.

## 8. Decisiones menores asumidas (revisables por el usuario)
- Se usa `CommunityToolkit.Mvvm` para mantener ViewModels limpios sin boilerplate.
- Las credenciales se guardan localmente en `%LOCALAPPDATA%\JellyfinClient\session.json` (solo el `AccessToken` de Jellyfin, nunca la contraseña en texto plano).
- El salto automático al siguiente episodio muestra una tarjeta durante los últimos 15 s (o al terminar) con cuenta atrás de 8 s y botón para cancelar o reproducir ya.
- La sincronización de progreso envía actualizaciones a Jellyfin cada 10 s durante reproducción, y de forma inmediata al pausar, reanudar, hacer seek o detener.
- Al reproducir, se prioriza Direct Play (`/Videos/{id}/stream?static=true&MediaSourceId={msid}&api_key={token}`) con las pistas de audio/subtítulos iniciales seleccionadas por el usuario o las marcadas por defecto por Jellyfin.

## 9. Qué queda a decisión del constructor
- Diseño exacto de espaciados, animaciones suaves del OSD (auto-ocultar tras ~3 s de inactividad del ratón) y iconos vectoriales (Path geometries o Segoe Fluent Icons).
- Detalles internos de reintentos/reconexión del pipe IPC de `mpv` y limpieza de proceso huérfano al cerrar la app.
- Tests unitarios para `JellyfinApiClient` (serialización/endpoints), `SessionStore` y el parser de eventos JSON IPC de `MpvController`.
