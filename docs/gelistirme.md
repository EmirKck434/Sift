# Geliştirme

## Sınıflar ve sorumluluklar

| Dosya | Sorumluluk |
| --- | --- |
| `Sift/Program.cs` | Uygulamanın başlangıç noktası |
| `SiftApplicationContext.cs` | Pencereden bağımsız mesaj döngüsü, tray ve tek gerçek çıkış görevi |
| `Forms/TrayController.cs` | NotifyIcon, koyu menü, bildirim ve ikon/menü temizliği |
| `Forms/SettingsControl.cs` | Arka plan ve başlangıç tercihleri |
| `Models/AppSettings.cs` | Varsayılan kapalı tercihler ve başlangıç sahiplik/niyet makbuzu |
| `Data/JsonAppSettingsRepository.cs` | Ayar JSON doğrulaması, bozuk dosyayı koruma, atomik değiştirme |
| `Services/AppSettingsService.cs` | Açık tercih ile ayar/registry güncellemesi ve kısmi hata durumu |
| `Services/WindowsStartupService.cs` | Yalnızca HKCU ürün kaydı; tırnaklı tam Sift.exe yolu |
| `Services/SingleInstanceService.cs` | Kullanıcıya özel global mutex ve oturuma özel Aç sinyali |
| `Services/AutomaticOrganizationController.cs` | Ekran ve tray için ortak izleme komutları, duraklat/devam |
| `Services/AppLifecyclePolicy.cs` | X, modal pencere, gerçek çıkış ve Windows kapanışı kararı |
| `Forms/MainForm.cs` | Klasör seçimi, arka planda tarama ve kullanıcı mesajları |
| `Forms/MainForm.Designer.cs` | Ana pencere ve yeniden boyutlanabilen kontroller |
| `Forms/RuleEditorForm.cs` | Kural oluşturma ve düzenleme penceresi |
| `Forms/RuleValueListControl.cs` | Tek tek değer ekleme/kaldırma ve etiket gösterimi |
| `Forms/RulesControl.cs` | Kural listesi ve kayıt işlemleri |
| `Forms/PreviewControl.cs` | Asenkron önizleme, sayaçlar, sıralama ve güncellik durumu |
| `Forms/FileHistoryForm.cs` | Kalıcı geçmiş, çoklu seçim, açık Undo onayı ve dosya bazlı sonuçlar |
| `Forms/AutoOrganizeControl.cs` | İzleme onayı, başlat/durdur, sayaç ve durum listesi |
| `Models/FileItem.cs` | Dosya bilgileri ve görüntüleme boyutu |
| `Models/ScanOptions.cs` | Tarama seçenekleri ve sonucu |
| `Models/OrganizationRule.cs` | Kural verileri ve karşılaştırma türleri |
| `Models/PreviewItem.cs` | Plan satırı, durum ve özet sonucu |
| `Models/FileSnapshot.cs` | Kaynak boyut/zaman/öznitelik/SHA-256 ve fiziksel NTFS kimliği |
| `Models/FileMoveResult.cs` | Onaylı istek ve satır bazında taşıma sonuçları |
| `Models/FileHistoryEntry.cs` | Kalıcı işlem durumları, önce/sonra snapshot'ları ve Undo sonuçları |
| `Services/FileListingService.cs` | Dosya sisteminden salt okunur tarama |
| `Services/FileSortingService.cs` | Metin, bayt ve DateTime değerlerine göre sıralama |
| `Services/RuleValues.cs` | Çoklu değer normalizasyonu ve eski alanların listelere dönüşümü |
| `Services/RuleMatchingService.cs` | UI'dan bağımsız AND eşleştirmesi |
| `Services/RuleValidation.cs` | Kural doğrulaması |
| `Services/PreviewService.cs` | İlk aktif eşleşme, salt okunur plan ve çakışma kontrolü |
| `Services/PreviewPathService.cs` | Tam yol normalizasyonu ve bağlantı/üst klasör kontrolleri |
| `Services/FileSnapshotService.cs` | Salt okunur, iptal edilebilir içerik özeti |
| `Services/FileMoveService.cs` | Plan doğrulaması ve dosya bazında taşıma akışı |
| `Services/FileUndoService.cs` | Geçmiş kimliklerinden açık onaylı geri alma |
| `Services/FileHistoryRecoveryService.cs` | Yarım kayıtları gerçek dosya konumu/kimliği ile salt okunur değerlendirme |
| `Services/FolderWatchService.cs` | Doğrudan klasör olayları ve fiziksel metadata envanteri |
| `Services/FileReadinessService.cs` | Kararlılık, geçici ad, özel erişimli iki snapshot ve zaman aşımı |
| `Services/AutomaticOrganizationService.cs` | Oturum, başlangıç envanteri, aday kuyruğu ve otomatik taşıma |
| `Services/FileOperationCoordinator.cs` | Manuel/otomatik/Undo ortak işlem kapısı |
| `Models/AutomaticOrganization.cs` | İzleme durumları, seçenekleri, metadata ve tek kullanımlık otomatik yetki |
| `Services/IFileMoveStore.cs` | Testlerde sınırlandırılabilen taşıma I/O sözleşmesi |
| `Services/WindowsFileSafety.cs` | Sabit Windows API, fiziksel yol/kimlik, NTFS ve bağlantı doğrulaması |
| `Services/FileMoveStore.cs` | Doğrulanmış kaynak/hedef handle oturumu ve üzerine yazmasız rename |
| `Data/IRuleRepository.cs` | Kural yükleme/kaydetme sözleşmesi |
| `Data/JsonRuleRepository.cs` | JSON okuma ve kayıt |
| `Data/IFileHistoryRepository.cs` | Özel kilitli geçmiş oturumu sözleşmesi |
| `Data/JsonFileHistoryRepository.cs` | Doğrulanan JSON geçmişi, kalıcı niyet ve tamamlanma kaydı |
| `Data/IJsonFileStore.cs` | JSON I/O adımlarının sözleşmesi |
| `Data/JsonFileStore.cs` | Üretimde yeni geçici dosya yazma ve JSON girdisini değiştirme |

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
  Testlerde `IJsonFileStore` enjekte edilir; her gerçek I/O adımı test köküyle
  sınırlandırılır. Geçici dosya yalnızca `CreateNew` ile oluşturulur; çakışan
  mevcut dosyaya yazılmaz ve bu dosya temizlik sırasında silinmez.
- **Veri erişimi:** küçük `IRuleRepository` arayüzü JSON bağımlılığını UI'dan ayırır;
  MySQL desteği ayrı bir uygulama olarak eklenebilir. Ek UI framework'ü veya NuGet
  paketi kullanılmaz.
- **Önizleme:** JSON dizi sırası kural önceliğidir. İlk eşleşen aktif kural seçilir;
  hedef hatasında düşük öncelikli kurala düşülmez. Önizleme servisi yazma/taşıma
  yordamı içermez. `MatchesConditions`, hedef doğrulamasından ayrı tutulur; geçersiz
  hedefin satırda açıklanmasını sağlar. Normal kural CRUD doğrulaması korunur.
  Satırlar kaynak/hedef tam yollarını ve kural kimliğini taşır; yürütülebilir taşıma
  komutu değildir. Yeni bir taşıma katmanı işlem anında yeniden doğrulama yapmalıdır.
  Yol karşılaştırması mantıksaldır; fiziksel dosya kimliği/hard link çözümlemesi veya
  dosya sistemi kilidi sağlamaz. İzin/yazılabilirlik ve disk alanı garantisi vermez.
- **Taşıma:** önizlemeden ayrı `FileMoveService`, yalnızca onaylanan planı işler.
  UI onayı, güncellik ve çift başlatma engeli `PreviewControl` içinde tutulur;
  disk/path/snapshot kontrolleri servistedir. `IFileMoveStore`, test mutasyonlarını
  geçici kökle sınırlar. Kural JSON formatı değişmez. Algoritma ve kalan riskler
  [taşıma belgesinde](tasima.md) açıklanır.
- **Geri alma:** aynı doğrulanmış taşıma oturumu ters yönde kullanılır. Eski hedefin
  fiziksel yolu ilk kayıtla, kaynak da taşıma sonrası snapshot ile karşılaştırılır.
  Geçmiş bozulursa işlem engellenir; yarım kayıtlarda otomatik dosya taşıma yapılmaz.
  Kilit ve kesinti sınırları [geri alma belgesinde](geri-alma.md) açıklanır.

## Otomatik testler

Komutlar için [hızlı başlangıca](../README.md) bakın. Test çalıştırıcısı eşleştirme,
sınır değerleri, aktif/pasif kurallar, JSON oluşturma/düzenleme/silme ve yeniden
yükleme, geçersiz veri ve kayıt hatalarında önceki dosyanın korunması, tarama
seçenekleri, erişim hataları, iptal ve eski sonuçların engellenmesini denetler.
Ayrıca çoklu OR/AND eşleştirmesi, eski/yeni JSON dönüşümü, etiket ekleme/kaldırma,
yardım metinleri ve yenileme sonrasında sütun sıralaması kontrol edilir.

Test grupları derleme sırasında seçilir: varsayılan `Logic`, ayrıca `Ui`, `Visual`
ve `Permissions`. Kaynaklar açık izin listesiyle derlenir. Reflection ve görünmez
pencere kodları varsayılan derlemeye dahil değildir. Gerçek ACL/öznitelik değiştirme
reddedilir; metadata ve erişim hataları kontrollü okuma yordamlarıyla sınanır.
`TestWorkspace`, test dosyalarını yerel geçici `Sift.Tests/<GUID>`
köküyle sınırlar. Ayrıntılar ve komutlar [test belgesindedir](testler.md).
Modal etkileşimler [elle kontrol listesinde](kullanim.md#elle-kontrol) bulunur.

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
