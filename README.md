# Sift

C# ve Windows Forms ile geliştirilen, kurallara dayalı dosya düzenleme uygulaması.
Dosyaları salt okunur listeler, kuralları yönetir ve düzenleme planını önizler.
Önizlemedeki dosyaları açık onayla aynı yerel sabit NTFS hacmi içinde taşır; üzerine yazmaz.

Uygulamanın arayüz dili İngilizcedir. Ortak başlık ve eylemler `Sift/UiText.cs`
içinde tutulur; uygulama onayları koyu temalı İngilizce düğmeler kullanır.
Windows klasör seçicisi ve işletim sisteminden gelen bazı hata ayrıntıları Windows'un
görüntüleme dilinde kalabilir. Kullanıcı verileri ve eski geçmiş açıklamaları çevrilmez;
JSON alan adları, enum değerleri ve bölgesel sayı girişi değişmez.

## Hızlı başlangıç

Windows ve .NET 10 SDK gereklidir. Repository kökünde:

```powershell
dotnet build Sift/Sift.csproj --configuration Release
dotnet run --project Sift/Sift.csproj --configuration Release --no-build
```

Visual Studio ile `Sift.slnx` açılarak Sift başlangıç projesi seçilebilir.
Derleme öncesinde aynı çıktı klasöründen çalışan Sift uygulamasını kapatın.

## Windows Release

`tools/Publish-Windows.ps1`, yalnızca Sift uygulamasından Windows x64 self-contained
ZIP ve SHA-256 dosyası üretir. Kullanıcı bilgisayarında .NET kurulumu gerekmez;
ZIP'in tamamı yerel sabit NTFS diske çıkarılmalıdır. Veriler AppData'da kalır.
İlk sürüm `0.1.0-beta.1`; temiz Windows çalışma testi yapılmadan doğrulanmış sayılmaz.
[Paketleme, güncelleme ve izole test yönergeleri](docs/release.md).

## Test

```powershell
dotnet run --project Sift.Tests/Sift.Tests.csproj --configuration Release --no-build
```

Test ikililerini yalnızca kaynak ve ikili güvenlik incelemesinden sonra çalıştırın.
Bu komut önceden derlenmiş varsayılan `Logic` grubunu çalıştırır. Testler ek NuGet paketi gerektirmez;
başarısızlıkta sıfırdan farklı çıkış kodu döndürür. `dotnet test` kullanılmaz.
UI, görsel ve izin testleri ayrıca seçilir: [test grupları ve izolasyon](docs/testler.md).

## Kullanım

**Files** sekmesinde klasör seçin; gizli/sistem dosyalarını ve alt klasör
taramasını isteğe bağlı açın. **Rules** sekmesinde kural oluşturun, düzenleyin,
silin veya aktif/pasif yapın. Sütun başlıklarıyla sıralayın; kurallara birden fazla
kelime ve uzantı ekleyin. Aynı listedekiler OR, farklı koşullar AND mantığıyla değerlendirilir.
Kurallar `%LocalAppData%\Sift\rules.json` altında saklanır.
Kuralları **Up/Down** ile önceliklendirin; **Preview** sekmesinde
**Generate Preview** ile eşleşmeleri ve çakışmaları görün. **Move Files**
yalnızca güncel planda ve onayla çalışır. **Last Move Results → History / Undo**
ile kayıtlı taşımaları görün, dosyaları seçin ve geri almayı ayrıca onaylayın.
Geçmiş `%LocalAppData%\Sift\history.json` altında saklanır. Değişmiş dosya veya dolu
eski konum geri alınmaz; eski sürümlerin kayıtsız taşımaları kapsama girmez.
Hedef yolunu elle yazabilir veya klasör seçebilirsiniz; eksik hedef klasör yalnızca
onaylı taşıma sırasında oluşturulur.

**Auto Organize** ekranında klasör seçip **Start** ile bu oturumdaki yeni
dosyalar için açık onay verebilirsiniz. Başlangıç dosyaları ve alt klasörler işlenmez.
Hazır bulunan yeni dosyalar aktif kurallarla taşınır; geçmişte **Automatic** olarak
görünür. Özellik her açılışta kapalıdır; yalnızca Sift açıkken çalışır.

**Settings** ekranından isteğe bağlı tepside çalışma ve Windows başlangıcı açılabilir;
ikisi de varsayılan kapalıdır. Tepsi tercihi açıksa X pencereyi gizler, açık izleme
devam eder. Tamamen kapatmak için **Exit Sift** kullanın. Windows ile açılmak
izlemeyi başlatmaz. Tercihler `%LocalAppData%\Sift\settings.json` içinde saklanır.

- [Kullanım ve elle kontrol adımları](docs/kullanim.md)
- [Sınıflar, teknik tercihler ve geliştirme](docs/gelistirme.md)
- [Taşıma algoritması ve güvenlik sınırları](docs/tasima.md)
- [Kalıcı geçmiş, güvenli geri alma ve kesinti davranışı](docs/geri-alma.md)
- [Otomatik izleme, dosya hazırlığı ve durdurma davranışı](docs/otomatik-duzenleme.md)
- [Sistem tepsisi, güvenli çıkış ve Windows başlangıcı](docs/arka-plan.md)
