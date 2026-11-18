# Onaylı dosya taşıma

## Akış

1. Önizleme, planlanan kaynaklar için SHA-256, boyut/zaman/öznitelikler yanında
   fiziksel hacim GUID yolu, hacim seri numarası, NTFS dosya kimliği ve bağlantı
   sayısı kaydeder. Hash ve metadata aynı açık dosyadan okunur; önizleme dosya taşımaz.
2. UI planı ve sürümünü saklar; kuralların JSON içeriğini onaydan önce ve sonra
   karşılaştırır. Sayıları içeren onay penceresinde Evet seçilmeden servis çağrılmaz.
3. Servis yalnızca `Planned` satırları işler. Yinelenen kaynak/hedef, zincirleme
   plan, aynı yol, kaynak dışı dosya, sistem/salt okunur kaynak ve korumalı yollar reddedilir.
4. Yalnızca aynı yerel sabit **NTFS hacmi** desteklenir. UNC/aygıt, farklı disk,
   ReFS/FAT, disk kökü, 240 karakterden uzun yollar ve `~` içeren yollar reddedilir.
   Bu son kısıt, gerçek kısa ad olmayan `~` içeren normal adları da bilinçli olarak dışlar.
5. Kaynak ve hedef üst klasörleri kökten başlayarak reparse point izlenmeden açılır.
   Her bileşenin normal klasör olması, fiziksel üst yolu ve normalleştirilmiş DOS
   yolunun istenen yolla uyuşması gerekir. Fiziksel DOS adıyla uyuşmayan 8.3/SUBST
   gibi alternatif gösterimler reddedilir; korumalı yol karşılaştırması ayrıca
   hacim GUID yolu üzerinden yapılır. Fiziksel hacim kökleri de reddedilir.
   Hacim türü açık handle üzerinden doğrulanır.
   Windows/Program Files/Sift program-veri kökleri de fiziksel olarak çözülür ve
   karşılaştırılır; herhangi biri güvenilir çözülemiyorsa işlem reddedilir.
6. Kaynak READ + DELETE erişimiyle, yalnızca READ paylaşımıyla açılır. Kimlik,
   fiziksel yol, tek hard link ve snapshot aynı handle üzerinden doğrulanır.
   Kaynak ve üst klasör handle'ları işlem sonuna kadar açık tutulur. Normal
   yazma/silme/yeniden adlandırma açılışlarıyla çakışma varsa işlem reddedilir.
   Son hedef klasörü READ | WRITE paylaşımıyla açılır; DELETE paylaşılmaz.
   Kaynak dosya ve diğer üst klasörlerin paylaşımı yalnızca READ olarak kalır.
7. Eksik hedefler, açık ve doğrulanmış üst klasörün hacim GUID yoluyla tek tek oluşturulup
   aynı yöntemle açılır. Kaynak tekrar hash edilir; açık üst dizinlerin fiziksel
   yolları ve özellikleri tekrar kontrol edilir.
8. İptal, son işletim sistemi çağrısından hemen önce kontrol edilir. Kaynak
   handle'ına `SetFileInformationByHandle(FileRenameInfo)` uygulanır.
   `RootDirectory=NULL` ve doğrulanan hedef handle'ından okunan tam hacim GUID yolu
   kullanılır. Hedef tekrar doğrulanır; kullanıcı yolu doğrudan native çağrıya geçmez.
   Değişken uzunluklu UTF-16 tamponda uzunluk bayt cinsindedir; üzerine yazma kapalıdır.
   Yol üzerinden yeniden `File.Move` çağrısı, kopyala-sil veya güvensiz
   yedek yöntem yoktur. Destek/erişim/paylaşım hatasında kaynak taşınmaz.
9. Sonuçlar satır bazında toplanır; bir hata diğer dosyaları durdurmaz. İptal sonrası
   tamamlanan rename **Taşındı** olarak kalır; kalanlar atlanır, başarılı işlemler
   geri alınmaz. UI sayıları ve sonucu onaylanan kaynak/sürüm bilgisiyle gösterir.
10. Sonuçlar **Son taşıma sonuçları** sekmesinde tutulur. Önizleme sürümü değişmişse
    eski tamamlanma yeni planın tablosuna, durumuna veya özetine yazmaz. Önizleme
    yenilense bile gerçek sonuçlar ayrı görünür. Kaynak/kural sekmelerinde geçiş
    `Selecting` olayıyla, ilgili kontroller de ayrıca kilitlenerek engellenir.

## Güvenlik sınırları

- Bu tasarım yol ile dosyayı tekrar açma yarışını azaltır: doğrulanan kaynak nesne
  aynı handle ile taşınır. Hedef tam yolu açık hedef handle'ından türetilir;
  native çağrı hedef handle'ına göre göreli çözümleme yapmaz.
  Sembolik bağlantı/junction/mount point veya birden çok hard link reddedilir.
  Fiziksel çözümleme ve paylaşım kilitleri sağlanamıyorsa taşıma denenmez.
- Windows API'leri beş sabit Kernel32 bildirimiyle sınırlıdır:
  `CreateFileW`, `GetFinalPathNameByHandleW`, `GetFileInformationByHandle`,
  `GetVolumeInformationByHandleW`, `SetFileInformationByHandle`.
  DLL arama alanı System32 ile sınırlıdır. Dinamik adres çözme, kod üretme,
  süreç başlatma, ayrıcalık yükseltme ve üçüncü taraf paket yoktur. Bu API'lerin
  varlığı antivirüs uyumluluğunu veya önceki tespitin yanlış pozitif olduğunu kanıtlamaz.
- Hedefte WRITE paylaşımı dahili rename açılışının çalışmasını sağlar; bu paylaşım,
  dışarıdan yazma açılışlarına da izin verir. DELETE paylaşılmaz; ancak bu,
  reparse verisinin/özniteliklerin değişmeyeceğine dair garanti değildir.
  Reparse/NTFS/fiziksel yol kontrolleri native çağrıya yakın tekrarlanır; kontrol
  ile çağrı arasındaki yarış bütünüyle ortadan kalkmaz. Hedef başka süreçlerin
  kontrolündeyse taşıma güvenliği garanti edilmez.
- Handle kilitleri tüm sistemi kapsayan bir işlem değildir. Önceden oluşturulmuş
  yazılabilir bellek eşlemeleri, ayrıcalıklı/kernel düzeyi müdahale, dosya sistemi
  sürücüsü hatası ve hacim eşlemesinin dışarıdan değiştirilmesi gibi durumlar için
  mutlak garanti yoktur. Hash kontrolünden sonra içeriğin asla değişmeyeceği iddia
  edilmez. Dış süreçlerin kontrolündeki klasörlerde güvenlik garanti edilmez.
- İptal işletim sistemi rename işlemini geri alamaz. Son iptal kontrolüyle çağrı
  arasında çok küçük bir pencere kalır; o anda başarıyla taşınan dosya sonuçlara
  başarı olarak yazılır. `Kalanları durdur` yalnızca devam eden okumayı/kalan işleri durdurur.
- Hedefin son anda oluşması OS düzeyinde üzerine yazmasız rename hatasıdır; kaynak
  silinerek veya ad değiştirilerek telafi edilmez. Farklı hacimde kopyala-sil yapılmaz.
  Hata/iptal halinde oluşturulmuş boş hedef klasörler kalabilir; otomatik silinmez.
- Her gerçek taşıma öncesinde kalıcı niyet kaydı yazılır; rename sonrasında aynı
  açık dosyadan snapshot alınır ve geçmiş tamamlanır. Son kayıt yazılamazsa gerçek
  taşıma sonuçta gizlenmez; kalan işler durur. Güvenli geri alma, geçmiş deposunun
  hata davranışı ve kesinti sınırları [geri alma belgesinde](geri-alma.md) açıklanır.
- NTFS/handle kilidi/interop davranışları Windows üzerinde entegrasyon doğrulaması
  gerektirir. Normal bir dizinde kilit alınamaması bile dosyanın atlanmasına/başarısız
  sayılmasına neden olabilir; güvensiz geri dönüş yapılmaz.

## Test kapsamı

`MoveTests.cs` Logic kaynak izin listesinde kalır. Kaynak/hedef ve seçilen kök
`TestWorkspace` tarafından sınırlandırılır; gerçek taşıma aynı üretim handle
oturumu üzerinden yalnızca sahipliği kayıtlı geçici fixture'larda yapılacak
şekilde tasarlanmıştır. Başarılı işlem sonrası sahiplik kaydı güncellenir.
Kök ataları ve korumalı klasörlerin yalnızca metadata/fiziksel yol bilgisi okunabilir;
bu klasörlerde dosya içeriği okunmaz veya mutasyon yapılmaz.

Regresyon kaynakları: 8.3/tilde reddi, eksik/uyuşmayan fiziksel kimlik ve yol,
hard link sayısı uyuşmazlığı, doğrulama API'sinin kullanılamaması, açık kaynak
değişiminin engellenmesi, hedefin son anda oluşması, rename öncesi/sonrası iptal
ve kısmi başarı; mevcut/eksik hedef klasörü, Unicode ad ve eski sabit tamponu aşan
fiziksel GUID yolu. Bağlantı durumları gerçek symlink oluşturmadan metadata ile temsil
edilir. Gerçek 8.3, SUBST ve junction entegrasyonunu bu simülasyonlar kanıtlamaz.

Ui/Visual kaynaklarında sürüm değişirken tamamlanan gerçek işlemin korunması,
yeni önizlemeden ayrı sonuçlar, sekme seçiminin engellenmesi, onay ve tekrar
tıklama senaryoları vardır. Simülasyonlar gerçek Windows API entegrasyon
doğrulamasının yerine geçmez. Çalıştırma grupları için [test belgesine](testler.md) bakın.

## Windows taşıma tercihi

Üretim çağrısı `FileRenameInfo=3`, `RootDirectory=NULL` ve doğrulanmış hedef
tanıtıcısından türetilen tam hacim GUID yolunu kullanır. Dosya adı değişken uzunluklu
UTF-16 tamponuna yazılır; uzunluk bayt cinsindedir ve üzerine yazma kapalıdır.
Win32 belgesi göreli ad ile dolu `RootDirectory` kullanımına da izin verir;
izole karşılaştırmada bu biçim 87 vermiştir. Bu gözlem hatanın işletim sistemi
içindeki kesin nedenini açıklamaz; üretimde başarılı tam yol biçimi tercih edilir.

32 kodu paylaşım çakışmasıdır; uygulamanın kendi tanıtıcıları da buna neden olabilir.
Sürücü belgesi hedef dizinin dahili açılışında FILE_WRITE_DATA | SYNCHRONIZE
istenebildiğini belirtir. Son hedef dizin bu nedenle READ | WRITE paylaşımıyla;
kaynak ve diğer üst dizinler yalnızca READ paylaşımıyla tutulur. DELETE paylaşımı
eklenmez. Başarılı rename, yukarıdaki yarış ve dosya sistemi risklerinin tümünün
giderildiği anlamına gelmez.

## API dayanakları

- [Fiziksel yol çözümleme](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-getfinalpathnamebyhandlew)
- [NTFS dosya kimliği ve bağlantı sayısı](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/ns-fileapi-by_handle_file_information)
- [Açık nesnenin dosya sistemi](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-getvolumeinformationbyhandlew)
- [Dizine göre göreli, üzerine yazmasız rename bilgisi](https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-file_rename_info)
- [Handle üzerinden dosya bilgisi değiştirme](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-setfileinformationbyhandle)
