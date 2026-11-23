# Test grupları ve izolasyon

Testler kaynak kodu ve test ikilileri için gerekli güvenlik incelemesi tamamlandıktan
sonra çalıştırılmalıdır. Grup ayrımı veya izolasyon kontrolleri, antivirüs tespitinin
yanlış pozitif olduğunu kanıtlamaz. Aşağıdaki komutlar kullanım örneğidir.

| TestGroup | İçerik | Özellikle dahil edilmeyen davranışlar |
| --- | --- | --- |
| `Logic` (varsayılan) | Eşleştirme, sıralama, JSON, tarama, önizleme, öncelik kaydı, geçici yol korumaları ve izole taşıma | Reflection, UI oluşturma, ACL değiştirme, görsel pencere |
| `Ui` | Reflection ile arayüz, CRUD, öncelik düğmeleri, güncellik ve yerleşim kontrolleri | ACL değiştirme ve görünmez pencere gösterimi |
| `Visual` | UI kontrolleri ve kendi WinForms pencerelerinin PNG çıktıları | ACL değiştirme; masaüstü ekran görüntüsü alma |
| `Permissions` | Kontrollü erişim hatası, ana klasör hatası/alt klasör atlama ve gerçek izin değişikliğinin reddedilmesi | Gerçek ACL değişikliği, UI, reflection ve görsel çıktı |

Grup çalışma zamanında yüklenmez; `.csproj` içindeki koşullu `Compile` öğeleriyle
seçilir. `EnableDefaultCompileItems=false` ile otomatik `.cs` toplama kapalıdır;
ortak `Program`, `TestWorkspace`, `LogicTests`, `PreviewTests`, `IsolationTests`, `MoveTests`, `UndoTests`, `AutomaticTests` ve `BackgroundTests`
açıkça listelenir. Yeni dosya, projeye açıkça eklenmeden derlenmez.
Varsayılan derlemeye `UiTests`, `UiPreviewTests`, `BackgroundUiTests`, `VisualTests` ve
`PermissionTests` dahil edilmez. `--visual` çalışma zamanı seçeneği kullanılmaz.
Ek paket ve süreç başlatma kodu yoktur. Taşıma/önizleme testleri artık üretimdeki
sabit Windows API bildirimlerini de kullanır; yalnızca yerel NTFS üzerinde tasarlanmıştır.
Native API kapsamı ve sınırları [taşıma belgesinde](tasima.md) açıklanır.

`BackgroundTests` saf kapanış kararlarını, izole ayar JSON'unu, bozuk/okunamayan
ayarların korunmasını, sahte başlangıç deposunda sahiplik ve yarım kayıt niyetini,
çıkış kapısının aktif taşıma/geçmişi beklemesini, yeni envanterle devamı ve benzersiz
adlı mutex/event sinyalini kapsar. Gerçek HKCU başlangıcı değiştirilmez; dış süreç
başlatılmaz. `BackgroundUiTests` yalnızca Ui/Visual grubunda ayar ekranını aynı
sahte başlangıç deposuyla kullanır. Gerçek shell/tray ve oturum kapanışı için
[ayrı manuel kontrol listesi](arka-plan.md) uygulanır.

Otomatik düzenleme kaynakları başlangıç dosyalarının dışlanması, kaçırılan olayın
periyodik taramayla bulunması, geçici ad/rename, özel erişim, iki snapshot,
durdurulmuş kuyruk, Undo öncesinde izleme durdurma, kural/geçmiş/kaynak değişimi
ve izleyici hatalarını kapsar. Politika testlerindeki sahte saat/snapshot native
entegrasyon kanıtı değildir. Entegrasyon senaryoları en az 5 saniye kararlılık ve
2 saniye snapshot aralığını korur; yalnızca tarama aralığı kısaltılır. Tüm gerçek
test mutasyonları TestWorkspace sınırından geçer; eski test kökleri temizlenmez.

## Çalıştırma örnekleri

Repository kökünde, güvenlik doğrulamasından sonra yalnızca istediğiniz grubu seçin:

```powershell
dotnet run --project Sift.Tests/Sift.Tests.csproj --configuration Release
dotnet run --project Sift.Tests/Sift.Tests.csproj --configuration Release -p:TestGroup=Ui
dotnet run --project Sift.Tests/Sift.Tests.csproj --configuration Release -p:TestGroup=Visual
dotnet run --project Sift.Tests/Sift.Tests.csproj --configuration Release -p:TestGroup=Permissions
```

Her komut ayrı bir gruptur; hepsini çalıştırmak zorunlu değildir. Çıktılar
`Sift.Tests/bin/<Configuration>/<TestGroup>/net10.0-windows/` altında ayrılır.
Eski çıktı klasörlerindeki ikililer yeni grubun çıktısı olarak kabul edilmemelidir.
`--no-build` kullanılacaksa önce aynı grup ve yapılandırmanın derlenmiş olması gerekir.

## Geçici dosyaların sınırı

`TestWorkspace`, yerel geçici dizinde `Sift.Tests/<GUID>` kökü oluşturur.
TEMP yolu 8.3 kullanıcı adı içeriyorsa uzun bileşenler salt okunur OS dizin
sorgusuyla çözülür; çözülemiyorsa test başlamaz. Üretimin kısa ad reddi kapatılmaz.
Tüm fixture yazma, silme, dosya kilitleme ve test JSON erişimleri bu yardımcıdan
geçer. Oluşturulan dosya ve klasör yolları ayrıca kaydedilir; teste ait olduğu
kayıtlı olmayan mevcut girdiler üzerinde işlem reddedilir.
Uygulamanın gerçek `%LocalAppData%` kaydı kullanılmaz.
Görsel çıktı da aynı köke yazılır. Kullanıcıdan fixture yolu alınmaz.

Koruma tam yolu normalize eder; kök dışı yolları, `..` ile kaçışı, benzer önekli
kardeş klasörleri, UNC/aygıt yollarını, alternatif veri akışlarını ve mevcut
junction/symlink/reparse point içeren yolları reddeder. Reddedilen yol için dosya
oluşturulmaz. İzolasyon testleri bu reddetmeleri sınar. Yalnızca kendi fixture
dosyası, kaybolan kaynak senaryosunu sınamak için silinebilir; toplu/özyinelemeli
silme yordamı bulunmaz. Test klasörleri otomatik silinmez; tanılama için korunur.

Yazma `CreateNew` ve `FileShare.None` ile yalnızca yeni bir geçici dosyada yapılır.
Mevcut dosya yerinde açılıp kısaltılmaz; tamamlanan geçici dosya hedef dizin
girdisinin yerine geçirilir. Silme yalnızca kayıtlı test dosyasının girdisini
kaldırır. Bu yaklaşım mevcut hedefin hard link olduğu durumda diğer linkteki
içeriğe yerinde yazılmasını önler. Genel fixture yazma/silme yordamları hard link sayısını doğrulamaz; yerinde yazma
yapmama politikası korunur. Önizleme snapshot'ı ve taşıma oturumu ise açık nesnenin
NTFS kimliğini, fiziksel yolunu ve tek hard link olmasını üretim servisiyle doğrular.

Mevcut dosyanın özniteliklerini veya gerçek klasör izinlerini değiştirme isteği
güvenli kimlik doğrulanamadığından `NotSupportedException` ile reddedilir.
Gizli/sistem dosyası, gizli alt klasör ve erişim hatası senaryoları tarama servisine
kontrollü metadata/erişim sonucu verilerek sınanır. Üretim varsayılanı gerçek
dosya sistemi okumasıdır. Testlerin bu bölümü gerçek Windows öznitelik/ACL
entegrasyonunu doğrulamaz.

`JsonRuleRepository`, bütün I/O adımlarını `IJsonFileStore` üzerinden yürütür.
Testlerde `WorkspaceJsonFileStore` her okuma, klasör oluşturma, yeni JSON yazma,
kaynak/hedef değiştirme ve geçici dosya silme adımını aynı kökle sınırlar.
Geçici dosya adı çakışırsa mevcut dosya açılmaz veya temizlik adı altında silinmez.

Bu bir işletim sistemi sandbox'ı değildir. Kontrol ile I/O arasındaki anda başka
bir süreç yolu değiştirebilir. Gerçek kullanıcı dosyalarının bulunduğu klasörler
test kökü yapılmamalı; testler yükseltilmiş yönetici yetkisi gerektirmemelidir.

## İsteğe bağlı grupların yan etkileri

`Ui`, özel üyelere managed reflection ile erişir; yerel fonksiyon adresi çözmez.
`Visual`, yalnızca uygulamanın test pencerelerini görünmez açar ve `DrawToBitmap`
ile kendi kontrollerini çizer; PNG yazması da çalışma alanı yardımcısından geçer.
`Permissions` gerçek ACL değiştirmez; erişim hatalarının davranışını kontrollü
enumeration yordamıyla sınar. Gruplar ayrı seçilerek testin kapsamı açık tutulur.

UI senaryoları otomatik kontrol edilse de klasör seçme ve silme onayı gibi modal
etkileşimler ayrıca [elle kontrol](kullanim.md#elle-kontrol) gerektirir.

Taşıma testleri onaylı planları yalnızca `TestWorkspace` içindeki fixture'lara
uygular. Geri alma ve geçmiş kayıt testleri de aynı sınırlandırılmış adaptörleri
kullanır; gerçek `%LocalAppData%` deposu yerine test kökündeki JSON ve oturum kilidi
verilir. Geçmiş kilidinin süreçler arası Windows davranışı bu testlerle kanıtlanmaz.
Test geçmişi `history-store` alt dizininde tutulur; kaynak klasörlerin üst dizinine
konulmaz. Kaynak atalarındaki READ paylaşımı, o dizindeki JSON'un atomik
değiştirilmesiyle çakışabilir. Üretimin ayrı uygulama verisi yerleşimi korunur.
I/O adaptörü kaynak/hedef sınırlarını her mutasyonda doğrular ve üzerine
yazmayı reddeder. Taşıma oturumu üretimdeki handle kilitlerini kullanır. Gerçek
symlink/junction oluşturulmaz; bu durumlar kontrollü metadata ile verilir. Kimlik,
takma ad, iptal sınırı ve eski sürüm sonuçları için regresyon kaynakları vardır.
Kök ataları ve korumalı köklerde yalnızca metadata/fiziksel yol okunabilir; mutasyon
kaynak/hedefleri çalışma alanının içinde kalır. [Kapsam ve sınırlar](tasima.md#test-kapsamı).
