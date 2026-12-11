# Project Context & Memory

> Terakhir diperbarui: 2026-12-11 (dari PC Windows)
> Branch: `main` | Release target: `v1.5.5` (Windows GPU/stutter overhaul di atas macOS hardening `v1.5.4`)

## 1. Ringkasan Progres Terakhir
- **Perbaikan Stutter Wallpaper & YouTube / GPU Contention Windows (`v1.5.5`):**
  - **Root cause terukur di AMD Ryzen 5 5600G (Vega 7, 512 MB VRAM):**
    1. `FullscreenDetectorService` sebelumnya hanya memeriksa `GetForegroundWindow()`, sehingga saat Brave/YouTube di-maximize di Monitor 1 lalu user fokus ke IDE non-maximized, wallpaper Monitor 1 ikut menyala (`Playing=2/2`) dan mendekode 2× `2560×1440@60fps` di belakang YouTube.
    2. Mode `Duplicate` sebelumnya membuat 2 WebView2 renderer & 2 hardware video decoder terpisah untuk video yang sama (beban AMD VCN `Video Codec 0` 2× lipat: `31.4%–40%` vs `15.8%`).
    3. GPU process `msedgewebview2.exe` berjalan di prioritas Windows **10 (`AboveNormal`)**, lebih tinggi dari browser/YouTube (prioritas `8`), sehingga merebut jatah GPU & scheduler.
    4. Canvas `#pauseFrame` (1920×1080) dibiarkan hidup di VRAM saat video sedang play, dan stall watchdog terlalu agresif melakukan seek `+0.04s` tiap 2 detik (memicu 42× keyframe re-decode spike).
  - **Solusi yang diimplementasikan & diverifikasi:**
    - **True Per-Monitor Occlusion + True-Fullscreen Global Pause (`FullscreenDetectorService.cs`, `PlaybackPolicy.cs`):** Menggunakan `EnumWindows` untuk mendeteksi semua window visible/non-cloaked/opaque yang menutupi monitor (baik fokus maupun tidak, termasuk maximized atas `WorkingArea`). True borderless/exclusive fullscreen (tanpa `WS_CAPTION`, mis. F11 YouTube / game) otomatis mem-pause **semua monitor (`0%` GPU)**.
    - **Single-Decoder WebGL2 `Duplicate` Mode (`WallpaperWindow.cs`, `App.xaml.cs`):** Menggunakan 1 jendela WebView2 + 1 `<video>` hardware decoder + 1 WebGL2 canvas (`requestVideoFrameCallback`) yang me-render ke semua viewport monitor. Terukur memotong AMD VCN decode **50%** (`31.4%` → `15.8%`), memangkas renderer process & VRAM decoder **50%**, dan memangkas dropped frames dari `17` → `1`.
    - **WebView2 Process Priority Tuning:** Menurunkan prioritas process tree WebView2 (browser, `gpu-process`, `renderer`) ke `BelowNormal` via `CreateToolhelp32Snapshot` agar YouTube, game, dan aplikasi foreground selalu menang prioritas.
    - **VRAM & Watchdog Cleanup:** Membebaskan ukuran canvas `#pauseFrame` (`1×1`, `display:none`) saat playing, dan menaikkan ambang seek watchdog ke 4 detik (coba `play()` ringan dulu di detik ke-2).
- **Perbaikan & Hardening macOS (`6710b06` / `v1.5.4`, diverifikasi langsung di MacBook):**
  - Menyamakan bundle identifier `macos/Info.plist` ke `com.exa.exawallpaper`, menghapus label `WebM`, dan menampilkan ikon brand ExaWallpaper di header `SettingsView`.
  - Menambahkan `macos/Sources/Services/PlaybackPolicy.swift` agar kebijakan pause macOS setara Windows: per-monitor fullscreen pause, konversi koordinat CG → AppKit yang akurat, dan deteksi intersection area.
  - Memperbaiki `WorkspaceObserverService.swift`, `DesktopWindowService.swift`, `WallpaperViewModel.swift`, dan `MenuBarView.swift` (`NSWindowDelegate` reset Settings window), serta menjadikan `exa_purple_live.mp4` sample default utama.
  - Smoke test lokal di MacBook via `./scripts/build-macos.sh` lulus (`AppIcon.icns` + `exa_purple_live.mp4` ter-bundle ke `/Applications/ExaWallpaper.app`).
- **Live Wallpaper & Branding (`v1.5.3`):** `sample-wallpapers/exa_purple_live.mp4` (1920×1080 60fps seamless loop), ikon brand `Resources/app.png` & `Resources/app.ico`, perbaikan Win11 lifecycle/tray/flicker.
- **Testing & CI/CD:**
  - Windows: 22 automated unit & Win32 lifecycle tests di `tests/ExaWallpaper.Tests/` (**22/22 pass**) + Chromium Real-Video E2E (**9/9 pass**: 5 standard player + 4 WebGL2 single-decoder duplicate).
  - macOS: 6 automated Swift unit tests di `macos/Tests/ExaWallpaperTests/ExaWallpaperTests.swift` (**6/6 pass** via `swift test`) dan terhubung ke `.github/workflows/ci.yml`.

## 2. File Utama yang Sedang Dikerjakan
- **Windows (baru diperbarui di `v1.5.5`):**
  - `Services/FullscreenDetectorService.cs` — `EnumWindows` per-monitor occlusion & deteksi true fullscreen (`WS_CAPTION`)
  - `Services/PlaybackPolicy.cs` — multi-monitor occlusion policy, true-fullscreen global pause, `CanUseSingleWindowDuplicate`
  - `Views/WallpaperWindow.cs` — `BuildDuplicatePlayerHtml` (WebGL2 single-decoder), `LowerWebViewProcessTreePriority`, cleanup VRAM `#pauseFrame`, smarter stall watchdog
  - `Services/NativeMethods.cs`, `Services/WallpaperWindowService.cs`, `App.xaml.cs` — wiring single-decoder `Duplicate` mode & evaluasi occlusion
  - `tests/ExaWallpaper.Tests/PlaybackPolicyTests.cs` — 22 unit tests
- **macOS (sudah di-hardening di `v1.5.4`, diuji unit test & smoke test di MacBook):**
  - `macos/Sources/Services/PlaybackPolicy.swift`, `WorkspaceObserverService.swift`, `DesktopWindowService.swift`, `WallpaperViewModel.swift`, `SettingsView.swift`, `MenuBarView.swift`, `macos/Tests/ExaWallpaperTests/ExaWallpaperTests.swift`
- **Installer, Assets & CI/CD:**
  - `sample-wallpapers/exa_purple_live.mp4`, `Resources/app.png`, `Resources/app.ico`
  - `installer/ExaWallpaper.wxs` (WiX v3 untuk CI `windows-latest`), `installer/ExaWallpaper.iss` (64-bit Program Files)
  - `.github/workflows/ci.yml`, `.github/workflows/release.yml`, `scripts/build-macos.sh`
  - `.agent/rules/sync-context.md`, `.agent/CONTEXT.md`

## 3. Keputusan Teknis & Arsitektur
- **Sinkronisasi konteks lintas perangkat:** Menggunakan Git via `.agent/CONTEXT.md` + aturan `always_on` di `.agent/rules/sync-context.md`. Gunakan `[skip release]` jika hanya memperbarui `.agent/CONTEXT.md` atau dokumentasi.
- **Single-Decoder `Duplicate` Fallback (Windows):** Aktif otomatis jika `screens.Count >= 2`, ukuran virtual screen `<= 7680×4320`, dan `boundingArea <= totalScreenArea * 1.5`; layout ekstrem fallback ke window terpisah. Jika WebGL2 tidak tersedia, fallback ke 2D canvas.
- **CI/CD Auto-Release:** Setiap push ke `main` otomatis menaikkan tag semver di `.github/workflows/release.yml` (`feat:` → minor, lainnya → patch). Keep `installer/ExaWallpaper.wxs` dalam format WiX v3 untuk runner `windows-latest`.
- **macOS Architecture:** Native Swift + AVFoundation dengan `PlaybackPolicy` pure-Swift yang diuji lewat `swift test`.
- **Preferensi User:** Saat perbaikan sudah diverifikasi/lulus test dan user meminta update, selesaikan sampai commit & push tanpa bolak-balik menanyakan izin; komunikasi ringkas dalam bahasa Indonesia santai.

## 4. Error / Blocker yang Masih Terbuka
- **Tidak ada blocker build/test.** Windows (`22/22` xUnit + `9/9` Chromium E2E) & macOS (`6/6` Swift test) hijau.
- **Uji visual pasca install di Windows:** Install `dist/ExaWallpaper-v1.5.5-win-x64.msi` (tutup dulu instance lama dari system tray) lalu uji nonton YouTube + live wallpaper bersamaan di dual monitor.
- **Uji opsional monitor eksternal di MacBook:** Saat monitor eksternal dicolok kembali ke MacBook, uji visual `Duplicate` / `Span` / `Per-Monitor` + fullscreen.

## 5. Langkah Konkret Berikutnya
1. **Di PC Windows:** Install `dist/ExaWallpaper-v1.5.5-win-x64.msi` dan pastikan stutter di live wallpaper maupun YouTube sudah hilang (pantau `debug.log` & Task Manager GPU Video Decode).
2. **Di MacBook:** Saat monitor eksternal tersambung, uji visual interaktif `Duplicate` / `Span` / `Per-Monitor` + fullscreen di salah satu layar.
3. (Opsional, repo terpisah `anime-walpaper`): Cek perubahan multi-monitor yang belum di-commit di `/Users/macbookair/projects/anime-walpaper` jika ingin ikut di-push.
