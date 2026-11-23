# Sift

C# ve Windows Forms ile geliştirilen, kurallara dayalı dosya düzenleme uygulaması.
Dosyaları salt okunur listeler, kuralları yönetir ve düzenleme planını önizler.
Önizlemedeki dosyaları açık onayla aynı yerel sabit NTFS hacmi içinde taşır; üzerine yazmaz.

## Hızlı başlangıç

Windows ve .NET 10 SDK gereklidir. Repository kökünde:

```powershell
dotnet build Sift/Sift.csproj --configuration Release
dotnet run --project Sift/Sift.csproj --configuration Release --no-build
```

Visual Studio ile `Sift.slnx` açılarak Sift başlangıç projesi seçilebilir.
Derleme öncesinde aynı çıktı klasöründen çalışan Sift uygulamasını kapatın.

## Test

```powershell
dotnet run --project Sift.Tests/Sift.Tests.csproj --configuration Release --no-build
```

Test ikililerini yalnızca kaynak ve ikili güvenlik incelemesinden sonra çalıştırın.
Bu komut önceden derlenmiş varsayılan `Logic` grubunu çalıştırır. Testler ek NuGet paketi gerektirmez;
başarısızlıkta sıfırdan farklı çıkış kodu döndürür. `dotnet test` kullanılmaz.
UI, görsel ve izin testleri ayrıca seçilir: [test grupları ve izolasyon](docs/testler.md).

## Kullanım

**Dosyalar** sekmesinde klasör seçin; gizli/sistem dosyalarını ve alt klasör
taramasını isteğe bağlı açın. **Kurallar** sekmesinde kural oluşturun, düzenleyin,
silin veya aktif/pasif yapın. Sütun başlıklarıyla sıralayın; kurallara birden fazla
kelime ve uzantı ekleyin. Aynı listedekiler OR, farklı koşullar AND mantığıyla değerlendirilir.
Kurallar `%LocalAppData%\Sift\rules.json` altında saklanır.
Kuralları **Yukarı/Aşağı** ile önceliklendirin; **Önizleme** sekmesinde
**Önizlemeyi oluştur** ile eşleşmeleri ve çakışmaları görün. **Dosyaları taşı**
yalnızca güncel planda ve onayla çalışır. **Son taşıma sonuçları → İşlem geçmişi / Geri al**
ile kayıtlı taşımaları görün, dosyaları seçin ve geri almayı ayrıca onaylayın.
Geçmiş `%LocalAppData%\Sift\history.json` altında saklanır. Değişmiş dosya veya dolu
eski konum geri alınmaz; eski sürümlerin kayıtsız taşımaları kapsama girmez.
Hedef yolunu elle yazabilir veya klasör seçebilirsiniz; eksik hedef klasör yalnızca
onaylı taşıma sırasında oluşturulur.

**Otomatik Düzenleme** ekranında klasör seçip **Başlat** ile bu oturumdaki yeni
dosyalar için açık onay verebilirsiniz. Başlangıç dosyaları ve alt klasörler işlenmez.
Hazır bulunan yeni dosyalar aktif kurallarla taşınır; geçmişte **Otomatik** olarak
görünür. Özellik her açılışta kapalıdır; yalnızca Sift açıkken çalışır.

- [Kullanım ve elle kontrol adımları](docs/kullanim.md)
- [Sınıflar, teknik tercihler ve geliştirme](docs/gelistirme.md)
- [Taşıma algoritması ve güvenlik sınırları](docs/tasima.md)
- [Kalıcı geçmiş, güvenli geri alma ve kesinti davranışı](docs/geri-alma.md)
- [Otomatik izleme, dosya hazırlığı ve durdurma davranışı](docs/otomatik-duzenleme.md)
