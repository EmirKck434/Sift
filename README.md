# Sift

C# ve Windows Forms ile geliştirilen, kurallara dayalı dosya düzenleme uygulaması.
Mevcut sürüm dosyaları salt okunur listeler, kuralları yönetir ve düzenleme planını önizler; dosya taşımaz,
silmez veya yeniden adlandırmaz.

## Hızlı başlangıç

Windows ve .NET 10 SDK gereklidir. Repository kökünde:

```powershell
dotnet build Sift.slnx --configuration Release
dotnet run --project Sift/Sift.csproj --configuration Release --no-build
```

Visual Studio ile `Sift.slnx` açılarak Sift başlangıç projesi seçilebilir.
Derleme öncesinde aynı çıktı klasöründen çalışan Sift uygulamasını kapatın.

## Test

```powershell
dotnet run --project Sift.Tests/Sift.Tests.csproj --configuration Release --no-build
```

Bu komut varsayılan `Logic` grubunu seçer. Testler ek NuGet paketi gerektirmez;
başarısızlıkta sıfırdan farklı çıkış kodu döndürür. `dotnet test` kullanılmaz.
UI, görsel ve izin testleri ayrıca seçilir: [test grupları ve izolasyon](docs/testler.md).

## Kullanım

**Dosyalar** sekmesinde klasör seçin; gizli/sistem dosyalarını ve alt klasör
taramasını isteğe bağlı açın. **Kurallar** sekmesinde kural oluşturun, düzenleyin,
silin veya aktif/pasif yapın. Sütun başlıklarıyla sıralayın; kurallara birden fazla
kelime ve uzantı ekleyin. Aynı listedekiler OR, farklı koşullar AND mantığıyla değerlendirilir.
Kurallar `%LocalAppData%\Sift\rules.json` altında saklanır.
Kuralları **Yukarı/Aşağı** ile önceliklendirin; **Önizleme** sekmesinde
**Önizlemeyi oluştur** ile eşleşmeleri ve çakışmaları görün. Gerçek taşıma yapılmaz.

- [Kullanım ve elle kontrol adımları](docs/kullanim.md)
- [Sınıflar, teknik tercihler ve geliştirme](docs/gelistirme.md)
