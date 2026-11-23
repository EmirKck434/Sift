# Sift açıkken otomatik düzenleme

## Kullanım

Sidebar'daki **Otomatik Düzenleme** ekranından klasör seçip **Başlat** düğmesini
kullanın. Açık onay bu klasör ve mevcut kurallar için yalnızca o izleme oturumunda
geçerlidir. Sonradan gelen dosyalar için ayrı ayrı taşıma sorusu gösterilmez.
Dosyalar ekranındaki manuel kaynak seçiminden bağımsız bir izleme klasörü vardır.

Her açılışta izleme kapalıdır. İsteğe bağlı [tepsi ayarı](arka-plan.md) açıksa
pencere gizliyken mevcut oturum devam eder; uygulamadan çıkıldığında izleme biter.
Windows başlangıcı izlemeyi açmaz. **Durdur** kalan işleri iptal eder; bitmiş
Windows rename işlemini geri çeviremez. Son 200 durum olayı ve oturum sayaçları
ekranda görünür; bu durum listesi oturum belleğidir. Gerçek taşımalar kalıcı
[Undo geçmişine](geri-alma.md) yazılır ve **Otomatik** olarak ayırt edilir.

## Başlangıç ve yeni dosya sınırı

1. Kaynak yerel sabit NTFS klasörü olmalı; korumalı yollar, disk kökü, bağlantı,
   belirsiz kısa ad ve mevcut uzun yol kısıtları korunur.
2. Geçmiş doğrulanır, kurallar yüklenir ve kaynağın fiziksel klasör kimliği tutulur.
3. Watcher başlatılır, doğrudan içerik için tam metadata/kimlik envanteri alınır.
   Bu sırada olay gelmişse sınırdaki dosyalar da başlangıç envanterine katılır.
   Envanter bitmeden hiçbir dosya taşınmaz. Eksik envanter veya izleyici hatası
   başlangıcı reddeder; eksik okuma boş klasör kabul edilmez.
4. Başlangıç dosyalarının hacim/NTFS kimlikleri ve yolları oturum boyunca dışlanır.
   Eski dosyanın normal rename'i veya aynı adın atomik değiştirilmesi onu otomatik
   aday yapmaz. Bu muhafazakâr tercih, oturum başında var olan adla sonradan gelen
   gerçekten yeni bir dosyayı da dışlayabilir. Böyle dosyalar için manuel önizleme kullanın.
5. Alt klasörler taranmaz. Aktif kuralın hedefi izlenen klasörün altındaysa oraya
   taşınan dosyalar tekrar taranmaz. Kaynakla aynı hedef, mevcut önizleme/taşıma
   kontrolleriyle atlanır; hedef sorununda düşük öncelikli başka kurala düşülmez.

## Olaylar ve yeniden tarama

`Created`, `Changed`, `Renamed` ve `Deleted` callback'leri yalnızca sınırlı durum
bayraklarını günceller; callback içinde hash veya taşıma yoktur. Aynı dosya için
yinelenen olaylar tek yeniden tarama talebine birleştirilir. Çalışan tek görev
adayları sırayla değerlendirir; her çevrimde en fazla bir dosya gerçekten taşınır.

Bir saniyelik çevrimde olaylar ve hazır olmayı bekleyen dosyalar değerlendirilir.
Olay gelmese de en geç 30 saniyelik tarama aralığında doğrudan içerik yeniden
karşılaştırılır ve geçmiş deposunun sağlığı kontrol edilir. Tek tampon taşması
taşıma öncesinde yeniden tarama gerektirir. Beş dakika içinde ikinci taşma veya
izleyicinin başka hatası otomatik düzenlemeyi durdurur. Hata beklerken taşıma
yetkisi geçerli sayılmaz. Kaybolmuş dosya izlenmeye devam edilerek taşınmaya çalışılmaz.

Tam tarama en fazla 10.000 doğrudan girdiyi kabul eder. Oturum envanteri de
sınırlıdır; sınır aşılınca bellek büyütmek yerine izleme durur. Aynı kimliği taşıyan
başarılı dosya aynı oturumda tekrar taşınmaz. Eşleşmeyen/çakışan değişmemiş dosya
sürekli yeniden denenmez; kaynak sürümü değişirse tekrar değerlendirilebilir.

## Dosyanın hazır olması

- `.crdownload`, `.part`, `.partial`, `.tmp`, `.temp`, `.download`, `.filepart`
  uzantıları taşınmaz; son ada dönüşmesi beklenir. Başlangıçta var olan geçici
  dosya kimliği de eski envanter sayılır; son ada dönse bile otomatik işlenmez.
- Gizli, sistem, salt okunur dosyalar, klasörler, reparse point ve hard link
  adayları atlanır. Kimliği okunamayan canlı dosya hazır kabul edilmez; bekletilir.
- Boyut/yazılma zamanı en az üç gözlemde ve en az beş saniye kararlı olmalıdır.
- Sonra iki saniye veya daha uzun arayla iki SHA-256/kimlik snapshot'ı alınır.
  Bu yeni hazırlık okuması `FileShare.None` ile açılır; mevcut okuyan/yazan
  tanıtıcıyla çakışırsa bekler. İki snapshot aynı olmalıdır.
- Planın snapshot'ı da hazırlık snapshot'ıyla aynı olmalıdır. Gerçek taşıma
  servisi kaynak ve hedefi yeniden doğrular; hash ve native kontrolleri atlanmaz.
- Beş dakika içinde hazır olmayan yol oturumda bırakılır, açık mesaj gösterilir.
  Aynı yoldaki değişiklikler beklemeyi sonsuza kadar uzatmaz. Son ada rename ile
  başka yola dönüşen yeni indirme yeniden değerlendirilebilir.

Kararlılık, zaman aşımı ve tarama aralıkları monoton saatle hesaplanır; sistem
saatinin ileri/geri alınması hazır olma süresini kısaltmaz. Ekrandaki saat yereldir.

Metadata envanteri yalnızca `FILE_READ_ATTRIBUTES` ile mevcut sabit Windows
API'sini kullanır; yazıcıları engellememek için paylaşım açıktır. İçerik okunmaz,
bu tanıtıcıyla taşıma yapılmaz. Hazırlığın içerik okuması paylaşımı tamamen
kapatır. Mevcut gerçek taşımanın kaynak erişim/paylaşım ayarları değiştirilmez.
Salt okunur gözlem klasörünün son bileşeninde WRITE paylaşımı başka dosyaların
üretilmesini gereksiz yere engellemez; DELETE paylaşılmaz, fiziksel zincir doğrulanır.

## Koordinasyon ve değişiklikler

`FileOperationCoordinator` aynı süreçte manuel taşıma, otomatik taşıma ve Undo'yu
tek kapıda sıraya koyar. Manuel taşıma veya geçmiş/Undo ekranı açılırken izleme
durdurulur; Undo ile dönen dosya otomatik olarak yeniden taşınmaz. Yeniden Başlat
yeni envanter kurar. Gerçek taşıma sırasında kaynak/kural etkileşimleri kilitlenir.

Kural, öncelik veya izlenen klasör değişirse eski oturum iptal edilir. UI dışındaki
kural JSON değişikliği de içerik karşılaştırmasıyla saptanır. Kaynak klasörün
fiziksel kimliği ve kural içeriği çevrimde, plan öncesinde ve native rename'e yakın
yetki kontrolünde doğrulanır. Otomatik yetki yalnızca tek bir değişmez plan için
üretilir; sadece `IsConfirmed=true` veya `Origin=Automatic` yeterli değildir.

Geçmiş okunamaz/yazılamazsa, kilit alınamazsa veya taşıma sonrası doğrulama/geçmiş
tamamlanamazsa izleme durur. Kayıt boş listeyle sıfırlanmaz. Tamamlanan gerçek
taşıma başarı olarak gösterilmeye devam eder. Yeni `Origin` ve `AutomaticSessionId`
alanları Undo'da korunur; alanları olmayan eski kayıtlar Manuel olarak okunur.
Yeni geçmiş biçimi eski uygulama sürümlerince desteklenmeyebilir.

## Sınırlar ve doğrulama

Dosyasını kapatıp daha sonra yeniden yazan her üretici için “indirme kesin bitti”
garantisi yoktur. Geçici ad, kararlılık, özel erişim ve hash kontrolleri bu riski
azaltır; üreticiye özgü tamamlanma bildiriminin yerine geçmez. Erişimi çok sıkı
olan antivirüs veya uygulama tanıtıcıları güvenli dosyaları da bekletebilir.

Son kural/yetki/iptal kontrolü ile native çağrı arasındaki küçük yarış penceresi
tamamen yok edilemez; başlamış başarılı rename iptal edilemez. Dışarıdan kontrol
edilen dizinlerde veya ayrıcalıklı müdahalede mutlak güvenlik garantisi verilmez.
Mevcut [taşıma](tasima.md) ve [geçmiş](geri-alma.md) sınırları geçerlidir.

`AutomaticTests.cs` politika için sahte monoton saat/snapshot; entegrasyon için
yalnızca TestWorkspace TEMP kökündeki dosyaları ve üretim servislerini kullanır.
Eksik/tekrarlanan olay ve izleyici arızaları kontrollü enjekte edilir; native
taşıma güvenlik kontrolleri kaldırılmaz. Test grupları [test belgesindedir](testler.md).
