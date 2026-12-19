# Yunus Kurt Yönetim Paneli

Windows 11 için hafif, sistem tepsisinde çalışan kişisel bir kontrol merkezi. C# / .NET 10 WinForms ile yazıldı; arayüz
tamamen kendi çizimi (yuvarlak köşeli, katmanlı pencereler, ClearType yazılar). Önceliği **düşük kaynak tüketimi**:
duvar kâğıdı videosu olmadan arka planda yaklaşık 35 MB bellek kullanır.

![Kontrol paneli](docs/kontrol-paneli.png)

## Özellikler

- **Kontrol paneli:** İşlemci, ekran kartı, bellek ve ağ göstergeleri; işlemci geçmişi, diskler, ses çıkışı ve hızlı araçlar.
- **Bilgisayar sağlığı:** Windows Update, disk alanı, disk sağlığı (S.M.A.R.T./Storage Spaces) ve sıcaklıklar; Microsoft PC Manager'dan esinlenildi.
- **Donanım her bilgisayarda sistemden okunur:**
  - **Ekran kartı:** Windows'un grafik çekirdeği (D3DKMT) üzerinden her markada okunur (AMD, NVIDIA, Intel): yük, video belleği, sıcaklık, fan.
  - **İşlemci sıcaklığı:** Intel ve AMD Ryzen'de [PawnIO](https://github.com/namazso/PawnIO) ile okunur.
  - **Monitör adları:** EDID'den alınır.
  - **Kullanıcı adı:** Windows hesabından alınır.
- **Oyun modu ve sessiz mod:**
  - **Oyun modu:** Tam ekran oyunda en hızlı güç planına geçer; istenirse turbo da en atak düzeye çıkar.
  - **Sessiz mod:** Masaüstünde işlemci turbosunu kapatır ve soğutmayı pasife alır; işlemci serinleyince fanlar kendiliğinden yavaşlar.
  - İki mod da yalnızca Windows'un güç ayarlarını kullanır ve değiştirdiği her değeri geri koyar.
- **Görev çubuğu:**
  - Masaüstünde saydam, ekranı kaplayan bir pencere varken düz renk; her monitörde ayrı karar verilir.
  - Explorer'ın içinde çalışan küçük bir Rust DLL'i boyar (`native/yktaskbar`).
- **Hareketli duvar kâğıdı:**
  - Her monitöre ayrı video oynatılır; videoyu ekran kartı çözer (Media Foundation).
  - Video bir kez, o monitörün boyutuna ve kadrajına göre hafif bir kopyaya dönüştürülür; bu, belleği yarıya indirir.
  - Üstü 30 saniye örtülü kalan monitörün videosu kapatılır, pencere kalkınca kaldığı yerden devam eder.
- **Kar:** [Snowhush](https://github.com/mbezruchko/Snowhush) ile masaüstüne kar yağar.
- **YK-Audio:** Sesi iki çıkıştan (ör. iki monitörün hoparlörleri) birden çalar; bunun için ek bir sanal ses kartı gerekmez.
- **Klasör grupları:** Görev çubuğuna sabitlenebilen, macOS tarzı simgeli uygulama grupları.
- **Bakım:**
  - **Başlangıç uygulamaları:** Görev Yöneticisi'nin yöntemiyle açılıp kapatılır.
  - **Temizlik:** Önce ne kadar yer açılacağı ölçülür, sonra yalnız seçilenler silinir.
- **Güncelleştirmeler:** GitHub'daki yeni sürümü günde bir kez denetler. Onay verilince indirir, SHA-256 özetini doğrular ve ayarlara dokunmadan kendini günceller.
- **Aşırı ısınma uyarısı:** İşlemci ya da ekran kartı çok ısınırsa Windows bildirimi gösterir.
- **Tek dosya, kendi kendini kurar:**
  - Exe .NET'i içinde taşır. Başka bir yerden açılınca kurulum penceresini gösterir; kurulum yönetici izni istemez.
  - Sıcaklık okuyucusu için yalnızca bir kez yönetici izni gerekir.
  - "Yüklü uygulamalar"dan kaldırılınca değiştirdiği her şeyi eski haline döndürür.

<p>
  <img src="docs/ayarlar-performans.png" width="49%" alt="Performans ayarları">
  <img src="docs/ayarlar-tema.png" width="49%" alt="Tema ayarları">
</p>
<p>
  <img src="docs/ayarlar-temizlik.png" width="49%" alt="Temizlik">
</p>

## Kurulum

[Sürümler](../../releases) sayfasından `YunusKurtPanel.exe` dosyasını indirip çalıştırın; kurulum penceresi bilgisayarda
bulunanları gösterir ve programı `%LOCALAPPDATA%\Programs\YunusKurtPanel` klasörüne kurar.

Gereksinim: Windows 10/11, 64 bit. Hareketli duvar kâğıdının hafif kopyaları için sistemde
[ffmpeg](https://ffmpeg.org/) bulunması önerilir (yoksa asıl video oynar).

## Derleme

```powershell
# .NET 10 SDK gerekir
dotnet publish src/YNSPanel.csproj -c Release -p:PublishReadyToRun=true -o dist
```

Çıktı tek bir `dist/YunusKurtPanel.exe` dosyasıdır. Gömülen parçalar depoda hazır bulunur:

| Dosya | Kaynağı |
|---|---|
| `src/yktaskbar.dll` | `native/yktaskbar` (Rust, `cargo build --release`) |
| `src/Snowhush/` | [Snowhush](https://github.com/mbezruchko/Snowhush), panele uyarlanmış derleme (aşağıya bakın) |
| `src/embed/IntelMSR.bin`, `AMDFamily17.bin` | [PawnIO.Modules](https://github.com/namazso/PawnIO.Modules) |
| `src/embed/PawnIO_setup.exe` | [PawnIO](https://github.com/namazso/PawnIO) kurulum dosyası |

## Lisans

Bu projenin kendi kodu [GPL-3.0](LICENSE.md) lisanslıdır. İçinde taşıdığı üçüncü taraf parçalar kendi lisanslarıyla
gelir; ayrıntılar için [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) dosyasına bakın. Snowhush yalnızca ticari olmayan
kullanıma izin verdiği için bu program da ticari amaçla dağıtılamaz.
