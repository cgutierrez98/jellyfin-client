# Jellyfin Client para Windows

Cliente de escritorio nativo en **.NET 10 / WPF** con interfaz oscura, barra lateral de navegación, barra de control inferior acoplada y reproducción **Direct Play** real con **`mpv`**.

## Características principales
- **Direct Play con `mpv`** (`spline36` / `mitchell`), soporte completo para MKV, HEVC, subtítulos ASS/SSA de anime y subtítulos externos (`.srt` / `.ass` / `.vtt`).
- **Mini-reproductor arrastrable** a cualquiera de las 4 esquinas con barra de progreso inferior acoplada (`CC`, velocidad, arrastre).
- **Saltar intro / créditos** vía API nativa `/MediaSegments` de Jellyfin 10.10+ (*Intro Skipper*) y respaldo automático por capítulos `OP/ED/Intro/Credits/Outro` del MKV.
- **Vista previa en miniatura (*Trickplay*)** al pasar el ratón por la barra de progreso.
- **Continuar viendo persistente** (`Resume` + `NextUp`), botón `✕` con **Deshacer**, *Lista para ver*, filtros por estado/género, paginación y `Títulos similares`.
- **Caché de imágenes en disco + RAM**, cifrado del token con **DPAPI** de Windows y control de **instancia única**.
- **Actualizador automático** conectado a GitHub Releases (descarga e instala el nuevo `.msi`).

## Requisitos
- Windows 10/11 (x64)
- Runtime de .NET 10 Desktop
- **`mpv` ya viene incluido** dentro del instalador `.msi` (no hace falta instalar nada aparte).

## Compilar y generar el instalador localmente
```powershell
dotnet test JellyfinClient.slnx
dotnet publish src/JellyfinClient/JellyfinClient.csproj -c Release -r win-x64 --self-contained false -o publish
cd installer
wix build JellyfinClient.wxs -arch x64 -d Version=1.0.0.0 -o JellyfinClient-Setup-1.0.0.msi
```

## Publicar una nueva versión en GitHub
El workflow `.github/workflows/release.yml` compila, ejecuta los tests, genera el `.msi` y publica el **GitHub Release** automáticamente al subir un tag `v*`:
```powershell
git tag v1.0.1
git push origin v1.0.1
```
