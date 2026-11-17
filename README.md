# Sift

Rule-based file organizer built with C# and Windows Forms

## Teknoloji

- C#
- .NET 10 SDK
- Windows Forms (Windows)

## Gelistirme ortami

.NET 10 SDK, Git ve VS Code gereklidir. SDK secimi global.json ile yapilir.

```powershell
dotnet --version
code .
```

## Aşama 1 — Klasör seçme ve dosya listeleme

Windows üzerinde repository kökünde çalıştırın:

```powershell
dotnet build Sift.slnx
dotnet run --project Sift/Sift.csproj
```

Visual Studio ile `Sift.slnx` dosyasını açıp Sift projesini başlangıç projesi olarak çalıştırabilirsiniz.

**Klasör seç…** düğmesi `FolderBrowserDialog` açar. Seçilen yol ekranda gösterilir;
yalnızca bu klasördeki dosyalar ad, uzantı, KB/MB cinsinden boyut ve son değiştirilme
tarihiyle listelenir. Alt klasörler taranmaz. Boş klasörler ve okuma hataları için
anlaşılır mesajlar gösterilir. Dosyalarda hiçbir değişiklik yapılmaz.

- `Sift/Forms/MainForm.cs`: klasör seçimi, arka planda listeleme ve kullanıcı mesajları.
- `Sift/Forms/MainForm.Designer.cs`: pencere ve yeniden boyutlanabilen kontroller.
- `Sift/Models/FileItem.cs`: tek dosyanın bilgileri ve boyutun görüntüleme biçimi.
- `Sift/Services/FileListingService.cs`: dosya sisteminden salt okunur listeleme.
- `Sift/Data/`: sonraki aşamalar için veri erişimi klasörü; henüz kayıt yapılmaz.
- `Sift/Program.cs`: uygulamanın başlangıç noktası.

Elle kontrol: dosya içeren klasör seçin; boş klasör seçin; yalnızca alt klasör içeren
klasörde dosya listelenmediğini doğrulayın; seçimi iptal edin; pencereyi yeniden
boyutlandırın. Erişim izni olmayan bir klasör seçilebiliyorsa hata mesajını kontrol edin.

Kurallar, önizleme, taşıma, geri alma ve JSON kaydı henüz uygulanmamıştır.

## Ekip calismasi

Ana branch `main` olarak kullanilir. Her gorev icin main uzerinden ayri bir branch acilir:

```powershell
git switch main
git pull --ff-only
git switch -c feature/gorev-adi
# Degisiklikler commit edildikten sonra:
git push -u origin feature/gorev-adi
```

Degisiklikler pull request ile main branch'ine birlestirilir. Henuz ekip daveti veya branch koruma kurali eklenmedi.
