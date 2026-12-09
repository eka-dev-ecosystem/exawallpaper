# Project Context & Memory

> Terakhir diperbarui: 2026-12-09 (dari MacBook)
> Branch: `main` | Release target: `v1.5.4` (auto-release dari push macOS hardening + Swift tests)

## 1. Ringkasan Progres Terakhir
- **Live Wallpaper & Branding:**
  - Membuat live wallpaper baru `sample-wallpapers/exa_purple_live.mp4` (1920×1080, 60fps, 10 detik seamless loop, H.264 `yuv420p` `bt709`, tema ungu dengan teks `"exa"` di tengah).
  - Mendesain ulang ikon brand ExaWallpaper (`Resources/app.png` 1024×1024 & `Resources/app.ico` multi-size 16–256px) dan memperbaiki tray icon Windows yang sebelumnya tidak muncul (load dari embedded WPF pack URI).
- **Perbaikan Stabilitas & Multi-Monitor Windows (`c9f50d9`, `e9ca4bc`, `77b0c7b`, `06a33b5`):**
  - Fix crash `ObjectDisposedException` saat Explorer/Progman reset + auto-recovery via event `WallpaperHandlesLost`.
  - Fix wallpaper mengambang & mengganggu Alt+Tab (`WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`, `ShowWithoutActivation`, `SetParent` sebelum `Show`).
  - Fix kedip-kedip (flicker) di Monitor #1 Samsung (`Duplicate` mode) via sequential Z-order chaining (`EnforceZOrderChain`), hapus `WS_EX_TRANSPARENT`, suppress `WM_ERASEBKGND`, shared `CoreWebView2Environment`, dan `--disable-direct-composition-video-overlays`.
  - Fix layar ngeblink hitam saat auto-pause fullscreen & freeze saat resume via `#pauseFrame` canvas snapshot, `--disable-backgrounding-occluded-windows --disable-renderer-backgrounding`, watchdog stall 1 detik, `__EXA_READY__` + `SyncStateToWebView()`, serta per-monitor fullscreen pause (`PlaybackPolicy`).
  - Fix detector fullscreen agar tidak false-positive pada window tersembunyi/overlay (`DWMWA_EXTENDED_FRAME_BOUNDS`, `DWMWA_CLOAKED`, filter Win11 shell/overlay).
  - Tambah recovery `SessionSwitch` (lock/unlock) & `ResumedFromSleep`, rotasi log `debug.log` (2 MB), dan tombol Reset per-monitor di Settings.
- **Perbaikan & Hardening macOS (diverifikasi langsung di MacBook):**
  - Menyamakan bundle identifier `macos/Info.plist` ke `com.exa.exawallpaper`, menghapus label `WebM`, dan menampilkan ikon brand ExaWallpaper di header `SettingsView`.
  - Menambahkan `macos/Sources/Services/PlaybackPolicy.swift` agar kebijakan pause macOS setara Windows: per-monitor fullscreen pause (mode `PerMonitor` hanya pause layar yang tertutup; `Duplicate`/`Span` pause jika semua layar tertutup), konversi koordinat CG → AppKit yang akurat, dan deteksi intersection area (tidak false-positive saat window layar sebelah menyentuh tepi 1px).
  - Memperbaiki `WorkspaceObserverService.swift` untuk mengecualikan window sistem macOS (`Wallpaper`, `WallpaperAgent`, `Control Center`, `Notification Center`, `WindowManager`) dan melaporkan `onCoveredScreensChanged`.
  - Memperbaiki `DesktopWindowService.swift` & `WallpaperViewModel.swift` agar `exa_purple_live.mp4` jadi default sample utama, state Low Power & Fullscreen tersinkron saat startup maupun saat toggle di Settings, serta `onWindowsReconfigured` menjaga status pause tetap konsisten setelah plug/unplug monitor.
  - Memperbaiki `MenuBarView.swift` (`NSWindowDelegate`) agar menutup jendela Settings lewat tombol merah `×` mereset instance dan tidak menampilkan state basi saat dibuka ulang.
  - Smoke test lokal di MacBook via `./scripts/build-macos.sh` lulus: `AppIcon.icns` (1.6 MB) dan `exa_purple_live.mp4` (7.9 MB) ter-bundle ke `/Applications/ExaWallpaper.app`, window desktop aktif tepat di `(0, 0, 1680, 1050)` layer `-2147483623`.
- **Testing & CI/CD:**
  - Windows: 16 automated unit & Win32 lifecycle tests di `tests/ExaWallpaper.Tests/` (**16/16 pass**) + Chromium E2E (**5/5 pass**).
  - macOS: 6 automated Swift unit tests di `macos/Tests/ExaWallpaperTests/ExaWallpaperTests.swift` (**6/6 pass** via `swift test`) dan sudah terhubung ke `.github/workflows/ci.yml`.

## 2. File Utama yang Sedang Dikerjakan
- **macOS (sudah di-hardening, diuji unit test & smoke test di MacBook):**
  - `macos/Sources/Services/PlaybackPolicy.swift` — kebijakan playback per-monitor & geometri deteksi fullscreen
  - `macos/Sources/Services/WorkspaceObserverService.swift` — deteksi covered screens per-`NSScreen` & filter overlay sistem
  - `macos/Sources/Services/DesktopWindowService.swift` — binding player per-screen, `applyPlaybackPolicy`, callback `onWindowsReconfigured`
  - `macos/Sources/ViewModels/WallpaperViewModel.swift` — orkestrasi state playback, default sample `exa_purple_live`, sinkronisasi toggle auto-pause
  - `macos/Sources/Views/SettingsView.swift`, `macos/Sources/Views/MenuBarView.swift` — ikon brand & reset delegate window Settings
  - `macos/Tests/ExaWallpaperTests/ExaWallpaperTests.swift`, `macos/Package.swift` — unit test Swift
- **Windows (sudah stabil & lolos test):**
  - `Views/WallpaperWindow.cs`, `Services/WallpaperWindowService.cs`, `Services/FullscreenDetectorService.cs`, `Services/PlaybackPolicy.cs`, `Services/PowerMonitorService.cs`, `App.xaml.cs`, `Views/SettingsWindow.xaml.cs`
  - `tests/ExaWallpaper.Tests/` (`PlaybackPolicyTests.cs`, `ConfigAndAssetsTests.cs`, `Win32WindowLifecycleTests.cs`)
- **Installer, Assets & CI/CD:**
  - `sample-wallpapers/exa_purple_live.mp4`, `Resources/app.png`, `Resources/app.ico`
  - `installer/ExaWallpaper.wxs` (WiX v3 untuk CI `windows-latest`), `installer/ExaWallpaper.iss` (64-bit Program Files)
  - `.github/workflows/ci.yml`, `.github/workflows/release.yml`, `scripts/build-macos.sh`
  - `.agent/rules/sync-context.md`, `.agent/CONTEXT.md`

## 3. Keputusan Teknis & Arsitektur
- **Sinkronisasi konteks lintas perangkat:** Menggunakan Git via `.agent/CONTEXT.md` + aturan `always_on` di `.agent/rules/sync-context.md`.
- **CI/CD Auto-Release:** Setiap push ke `main` otomatis menaikkan tag semver di `.github/workflows/release.yml` (`feat:` → minor, lainnya → patch). **Gunakan `[skip release]`** di pesan commit jika hanya memperbarui `.agent/CONTEXT.md` atau dokumentasi agar tidak memicu rilis versi baru.
- **macOS Architecture:** Native Swift + AVFoundation (`AVPlayer` / `AVQueuePlayer` + `NSWindow` di desktop window level), dengan `PlaybackPolicy` pure-Swift agar konsisten dengan Windows dan mudah diuji lewat `swift test`.
- **Windows Architecture:** .NET 8 WPF + WinForms `WS_CHILD` di bawah `Progman`/`WorkerW` + shared `CoreWebView2Environment`. Keep `installer/ExaWallpaper.wxs` dalam format WiX v3 untuk kompatibilitas runner `windows-latest`.
- **Preferensi User:** Saat perbaikan sudah diverifikasi/lulus test dan user meminta update, selesaikan sampai commit & push tanpa perlu bolak-balik menanyakan izin commit/push; komunikasi ringkas dalam bahasa Indonesia santai.

## 4. Error / Blocker yang Masih Terbuka
- **Tidak ada blocker build/test.** Unit test macOS (`6/6 pass`) dan smoke test lokal `/Applications/ExaWallpaper.app` pada layar Built-in Retina sudah hijau.
- **Uji opsional saat monitor eksternal terpasang di MacBook:** Saat smoke test dilakukan, hanya layar internal (`Built-in Retina Display`) yang tersambung — uji visual langsung dengan monitor eksternal untuk mode `Per-Monitor` & `Span` bisa dicek saat monitor eksternal dicolok kembali (logika koordinat & kebijakan multi-monitor sudah ter-cover unit test).

## 5. Langkah Konkret Berikutnya
1. Pantau GitHub Actions untuk rilis terbaru pasca push perbaikan macOS + Swift tests (`v1.5.4`).
2. Saat monitor eksternal tersambung di MacBook, uji visual interaktif `Duplicate` / `Span` / `Per-Monitor` + fullscreen di salah satu layar.
3. (Opsional, repo terpisah `anime-walpaper`): Cek perubahan multi-monitor yang masih belum di-commit di `/Users/macbookair/projects/anime-walpaper` jika ingin ikut di-push.
