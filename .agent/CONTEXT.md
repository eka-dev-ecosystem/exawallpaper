# Project Context & Memory

> Terakhir diperbarui: 2026-12-09 (dari PC Windows, siap dilanjutkan di MacBook)
> Branch: `main` | Release terbaru: `v1.5.3` (commit `06a33b5`) — build Windows & macOS sukses di GitHub Actions.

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
- **Perbaikan macOS (`06a33b5` — sudah terkompilasi sukses di CI `v1.5.3`):**
  - Menyamakan bundle identifier di `macos/Info.plist` ke `com.exa.exawallpaper`.
  - Menghapus label format `WebM` yang menyesatkan di `macos/Sources/Views/SettingsView.swift` (AVFoundation tidak mendukung WebM secara native).
  - Memperbaiki `macos/Sources/ViewModels/WallpaperViewModel.swift` agar state pause di-reset saat toggle auto-pause dimatikan.
  - Memperbaiki `macos/Sources/Services/WorkspaceObserverService.swift` untuk deteksi fullscreen multi-monitor per-`NSScreen` bounds.
- **Testing & CI/CD:**
  - Menambahkan 16 automated unit & Win32 lifecycle tests di `tests/ExaWallpaper.Tests/` (**16/16 pass**) dan dihubungkan ke `.github/workflows/ci.yml`.
  - Verifikasi Chromium real-video E2E terhadap `exa_purple_live.mp4` (**5/5 pass**: autoplay, non-black pause snapshot, rapid pause/play stress, watchdog, start-paused sync).
  - GitHub Release **`v1.5.3`** sudah live dengan artefak lengkap: `ExaWallpaper-Installer.dmg`, `ExaWallpaper-v1.5.3-macos-arm64.dmg/.zip`, `ExaWallpaper-Installer.msi`, `ExaWallpaper-v1.5.3-win-x64.msi/.zip`, dan `ExaWallpaper.exe`.

## 2. File Utama yang Sedang Dikerjakan
- **macOS (target pengerjaan berikutnya di MacBook):**
  - `macos/Sources/Services/WorkspaceObserverService.swift` — deteksi fullscreen multi-monitor per-`NSScreen`
  - `macos/Sources/ViewModels/WallpaperViewModel.swift` — orkestrasi state playback, pause/resume, multi-monitor config
  - `macos/Sources/Views/SettingsView.swift` — UI pengaturan macOS
  - `macos/Info.plist` — metadata & bundle ID `com.exa.exawallpaper`
  - `scripts/build-macos.sh` — packaging `.app`, `.zip`, `.dmg`, `ExaWallpaper-Installer.dmg`
- **Windows (sudah stabil & lolos test):**
  - `Views/WallpaperWindow.cs`, `Services/WallpaperWindowService.cs`, `Services/FullscreenDetectorService.cs`, `Services/PlaybackPolicy.cs`, `Services/PowerMonitorService.cs`, `App.xaml.cs`, `Views/SettingsWindow.xaml.cs`
  - `tests/ExaWallpaper.Tests/` (`PlaybackPolicyTests.cs`, `ConfigAndAssetsTests.cs`, `Win32WindowLifecycleTests.cs`)
- **Installer, Assets & CI/CD:**
  - `sample-wallpapers/exa_purple_live.mp4`, `Resources/app.png`, `Resources/app.ico`
  - `installer/ExaWallpaper.wxs` (WiX v3 untuk CI `windows-latest`), `installer/ExaWallpaper.iss` (64-bit Program Files)
  - `.github/workflows/ci.yml`, `.github/workflows/release.yml`
  - `.agent/rules/sync-context.md`, `.agent/CONTEXT.md`

## 3. Keputusan Teknis & Arsitektur
- **Sinkronisasi konteks lintas perangkat:** Menggunakan Git via `.agent/CONTEXT.md` + aturan `always_on` di `.agent/rules/sync-context.md`.
- **CI/CD Auto-Release:** Setiap push ke `main` otomatis menaikkan tag semver di `.github/workflows/release.yml` (`feat:` → minor, lainnya → patch). **Gunakan `[skip release]`** di pesan commit jika hanya memperbarui `.agent/CONTEXT.md` atau dokumentasi agar tidak memicu rilis versi baru.
- **macOS Architecture:** Native Swift + AVFoundation (`AVPlayer` / `AVQueuePlayer` + `NSWindow` di desktop window level), jauh lebih ringan dari WebView2 dan tidak butuh workaround Win32 `WorkerW`/MPO. Pastikan perubahan perilaku (misal per-monitor fullscreen pause, duplicate/span sync, sample wallpaper bundling) konsisten dengan fitur Windows.
- **Windows Architecture:** .NET 8 WPF + WinForms `WS_CHILD` di bawah `Progman`/`WorkerW` + shared `CoreWebView2Environment`. Keep `installer/ExaWallpaper.wxs` dalam format WiX v3 untuk kompatibilitas runner `windows-latest`.
- **Preferensi User:** Saat perbaikan sudah diverifikasi/lulus test dan user meminta update, selesaikan sampai commit & push tanpa perlu bolak-balik menanyakan izin commit/push; komunikasi ringkas dalam bahasa Indonesia santai.

## 4. Error / Blocker yang Masih Terbuka
- **Tidak ada blocker build/test.** Semua CI job (`build-windows`, `build-macos`, `release`) di `v1.5.3` hijau.
- **Perlu verifikasi runtime di MacBook:** Perubahan Swift pada commit `06a33b5` (`WorkspaceObserverService.swift`, `WallpaperViewModel.swift`, `SettingsView.swift`, `Info.plist`) baru terverifikasi kompilasi di GitHub Actions `macos-latest` — belum diuji langsung secara visual/interaktif di hardware macOS (khususnya multi-monitor fullscreen auto-pause & transisi duplicate/span).
- **Catatan minor untuk dicek di Mac:** Pastikan `scripts/build-macos.sh` ikut membundel `sample-wallpapers/exa_purple_live.mp4` dan ikon baru `Resources/app.png` ke dalam `.app`/`.icns` jika belum otomatis.

## 5. Langkah Konkret Berikutnya (Di MacBook)
1. Jalankan `git pull origin main` di MacBook agar mendapatkan kode terbaru (`06a33b5`) beserta folder `.agent/`.
2. Install/uji langsung rilis **`v1.5.3`** (`ExaWallpaper-Installer.dmg` dari GitHub Releases) atau build lokal via `./scripts/build-macos.sh`.
3. Lakukan smoke test runtime di macOS:
   - Cek ikon app & menu bar icon sudah pakai brand ExaWallpaper baru (`Resources/app.png`).
   - Cek `exa_purple_live.mp4` ter-bundle & tampil smooth 60fps tanpa glitch.
   - Uji multi-monitor (`Duplicate`, `Span`, `Per-Monitor`) dan auto-pause saat ada aplikasi fullscreen di salah satu layar (pastikan layar lain tidak ikut berhenti jika kebijakan per-monitor aktif, serta resume mulus saat keluar fullscreen atau saat toggle auto-pause dimatikan).
   - Uji wake from sleep / lock-unlock & disconnect/reconnect monitor eksternal.
4. Jika ada bug atau enhancement di macOS, perbaiki + tambahkan unit test Swift (`swift test`) bila memungkinkan, lalu push ke `main` agar CI otomatis merilis versi baru.
5. Sebelum pindah kembali ke PC Windows, ketik **"simpan konteks"** lalu commit & push `.agent/CONTEXT.md` (pakai `[skip release]` jika hanya update konteks).
