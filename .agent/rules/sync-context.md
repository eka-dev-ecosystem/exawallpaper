---
trigger: always_on
---

# Aturan Sinkronisasi Konteks Proyek

1. Setiap kali memulai sesi baru atau menerima perintah **"lanjutkan"**, baca file `.agent/CONTEXT.md` terlebih dahulu sebelum menyentuh kode apa pun agar memahami status terakhir proyek.
2. Setiap kali menyelesaikan fitur besar atau saat saya mengetik **"simpan konteks"**, perbarui `.agent/CONTEXT.md` secara ringkas namun lengkap mencakup:
   - Ringkasan progres terakhir
   - File utama yang sedang dikerjakan
   - Keputusan teknis penting & arsitektur
   - Error / blocker yang masih terbuka
   - Langkah konkret berikutnya
3. **Keamanan:** Jangan pernah menulis API key, token, password, kredensial, atau isi file `.env` ke dalam `.agent/CONTEXT.md`.
