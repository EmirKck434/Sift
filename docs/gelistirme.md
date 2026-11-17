# Geliştirme

## Sınıflar ve sorumluluklar

| Dosya | Sorumluluk |
| --- | --- |
| `Sift/Program.cs` | Uygulamanın başlangıç noktası |
| `Forms/MainForm.cs` | Klasör seçimi, arka planda tarama ve kullanıcı mesajları |
| `Forms/MainForm.Designer.cs` | Ana pencere ve yeniden boyutlanabilen kontroller |
| `Forms/RuleEditorForm.cs` | Kural oluşturma ve düzenleme penceresi |
| `Forms/RuleValueListControl.cs` | Tek tek değer ekleme/kaldırma ve etiket gösterimi |
| `Forms/RulesControl.cs` | Kural listesi ve kayıt işlemleri |
| `Models/FileItem.cs` | Dosya bilgileri ve görüntüleme boyutu |
| `Models/ScanOptions.cs` | Tarama seçenekleri ve sonucu |
| `Models/OrganizationRule.cs` | Kural verileri ve karşılaştırma türleri |
| `Services/FileListingService.cs` | Dosya sisteminden salt okunur tarama |
| `Services/FileSortingService.cs` | Metin, bayt ve DateTime değerlerine göre sıralama |
| `Services/RuleValues.cs` | Çoklu değer normalizasyonu ve eski alanların listelere dönüşümü |
| `Services/RuleMatchingService.cs` | UI'dan bağımsız AND eşleştirmesi |
| `Services/RuleValidation.cs` | Kural doğrulaması |
| `Data/IRuleRepository.cs` | Kural yükleme/kaydetme sözleşmesi |
| `Data/JsonRuleRepository.cs` | JSON okuma ve kayıt |

`Program.cs` dışındaki uygulama yolları `Sift/` klasörüne göredir.

## Teknik tercihler ve sınırları

- **SDK seçimi:** `global.json`, 10.0.100 taban sürümünü ve `latestFeature`
  politikasını kullanır. Kurulu kararlı .NET 10 feature band'lerine geçişe izin
  verir; önizleme sürümlerini kabul etmez. Böylece her geliştiricinin aynı eski
  SDK'yı yüklemesi gerekmez. Karşılığında makineler birebir aynı SDK'yı kullanmayabilir.
  Tam sürüm sabitlemesi daha tekrarlanabilir derleme sağlar, fakat SDK güncellemeleri
  ve güvenlik düzeltmeleri için dosyanın düzenli güncellenmesini gerektirir.
- **Arka plan taraması:** `Task.Run` UI iş parçacığını dosya sistemi okumasından
  ayırır. İptal belirteci ve tarama sürümü eski sonuçların ekrana yazılmasını önler.
  Dosya sistemi okuması sürerken değişen/silinen öğeler hata olarak sayılıp atlanır.
  Tüm sonuçlar bellekte tutulur; çok büyük listelerin tabloya bağlanması ayrıca
  sanallaştırılmamıştır. İptal, devam eden bir işletim sistemi I/O çağrısını zorla kesmez.
- **Bağlantılar:** reparse point öğeleri izlenmez; döngüler önlenir. Bunun karşılığı
  bağlantılar üzerinden erişilen dosyaların listede bulunmamasıdır.
- **Karşılaştırma:** `OrdinalIgnoreCase`, ad/uzantı eşleşmesini sistem kültüründen
  bağımsız yapar; dilbilimsel Türkçe harf eşleştirmesi sunmaz. Tarih koşulları saatten
  bağımsız takvim günüdür; büyük/küçük ve önce/sonra işlemleri eşitliği dışlar.
  Kelimeler ve uzantılar kendi listelerinde OR, koşul türleri arasında AND kullanır.
- **Sıralama:** servis görüntülenen boyut metni yerine `SizeInBytes`, tarih metni
  yerine `LastModified` kullanır. UI seçilen sütun ve yönü saklar; tarama sonucunu
  bağlarken yeniden uygular. Eşit değerlerde ad ve tam yol ile tutarlı sıra sağlanır.
- **JSON:** kullanıcıya özel uygulama verisi klasörü, programın kurulum ve tarama
  klasörlerinden ayrıdır. Doğrulamadan sonra aynı dizinde geçici dosyaya yazılır,
  ardından hedef kaydın yerine geçirilir. Başarısız kayıtta geçici dosya temizlenir.
  Bu yöntem bir veritabanı işlemi veya çoklu uygulama örneği eşzamanlılık kontrolü
  sağlamaz. İki açık Sift örneğinin aynı kuralları düzenlemesinde son kayıt kazanabilir.
  Eski `NameContains` ve `Extension` alanları okunur, listelerle birleştirilir ve
  yinelenen değerler temizlenir. Yeni kayıtta `Keywords`/`Extensions` yazılır;
  okuma sırasında diskteki dosya değiştirilmez.
- **Veri erişimi:** küçük `IRuleRepository` arayüzü JSON bağımlılığını UI'dan ayırır;
  MySQL desteği ayrı bir uygulama olarak eklenebilir. Ek UI framework'ü veya NuGet
  paketi kullanılmaz.

## Otomatik testler

Komutlar için [hızlı başlangıca](../README.md) bakın. Test çalıştırıcısı eşleştirme,
sınır değerleri, aktif/pasif kurallar, JSON oluşturma/düzenleme/silme ve yeniden
yükleme, geçersiz veri ve kayıt hatalarında önceki dosyanın korunması, tarama
seçenekleri, erişim hataları, iptal ve eski sonuçların engellenmesini denetler.
Ayrıca çoklu OR/AND eşleştirmesi, eski/yeni JSON dönüşümü, etiket ekleme/kaldırma,
yardım metinleri ve yenileme sonrasında sütun sıralaması kontrol edilir.

Test verileri yalnızca `Sift.Tests/bin/` altında oluşturulur; Git'e eklenmez.
Erişim testinde yalnızca testin oluşturduğu klasörün ACL'si geçici değiştirilir.
UI kontrolleri programatik olarak sınanır; dosya seçme ve silme onayı gibi modal
pencerelerin insan tarafından kullanılması otomatik test kapsamında değildir.
Bu adımlar [elle kontrol listesinde](kullanim.md#elle-kontrol) bulunur.

## Geliştirme ortamı ve ekip çalışması

Windows, .NET 10 SDK ve Git kullanılır. VS Code veya Visual Studio tercih edilebilir;
VS Code zorunlu değildir. SDK'yı kontrol etmek ve VS Code'u açmak için:

```powershell
dotnet --version
code .
```

Görevleri ayrı branch ve pull request ile yürütmek için örnek akış:

```powershell
git switch main
git pull --ff-only
git switch -c feature/gorev-adi
# İnceleme ve commit sonrasında:
git push -u origin feature/gorev-adi
```

Değişiklikler pull request ile `main` branch'ine birleştirilebilir.
