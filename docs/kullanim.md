# Kullanım

## Dosya listesi

**Klasör seç…** düğmesi `FolderBrowserDialog` açar. Dosya adı, uzantı, konum,
KB/MB cinsinden boyut ve değiştirilme tarihi listelenir. Gizli/sistem dosyaları
ve alt klasör taraması varsayılan olarak kapalıdır; ilgili CheckBox ile açılır.
Klasör veya seçenek değiştiğinde liste yenilenir. Toplam dosya ve okunamadığı için
atlanan öğe sayısı altta görünür. Boş sonuçlar durum satırında açıklanır.

Yeni tarama eskisini iptal eder. Erişilemeyen alt klasörler atlanır; ana klasör
okunamazsa mesaj gösterilir. Bağlantılar (junction/symlink/reparse point) izlenmez.
Listeleme kullanıcı dosyalarını değiştirmez.

Sütun başlıklarına tıklayarak dosya adı, uzantı, boyut, değiştirilme tarihi veya
konuma göre sıralayın. Aynı başlığa yeniden tıklamak yönü tersine çevirir; ok simgesi
yönü gösterir. Boyutlar gerçek bayt değerine, tarihler gerçek tarihe göre sıralanır.
Artan sıralama `▲`, azalan sıralama `▼` ile gösterilir.
Seçilen sıralama klasör veya tarama seçenekleri değiştiğinde korunur.

## Kurallar

**Yeni kural**, **Düzenle**, **Sil**, **Aktif / Pasif** ve **Yeniden yükle** düğmeleri
kullanılır. Düzenlemek için satırı seçin veya çift tıklayın. Silmede onay istenir.
Kural adı, hedef klasör ve en az bir koşul zorunludur.

- Dosya adı eklenen anahtar kelimelerden herhangi birini içerir.
- Uzantı eklenen uzantılardan birine eşittir: `pdf` ve `.pdf` kabul edilir.
- Boyut KB/MB değerinden büyük veya küçüktür (1 KB = 1024 bayt).
- Değiştirilme tarihi seçilen takvim gününden önce veya sonradır.

Kelimeleri ve uzantıları tek tek yazıp **Ekle** veya Enter ile ekleyin. Etikete
tıklamak o değeri kaldırır. Boş ve yinelenen değerler eklenmez; uzantının başındaki
nokta otomatik tamamlanır. Kaydet sırasında kutuda bekleyen giriş de eklenir.
Bir koşulu kapatmak o koşulun değerlerini kayıttan çıkarır.

Her liste kendi içinde **veya** (OR), farklı koşullar arasında **ve** (AND)
mantığı kullanır: `(lecture veya ders) ve (.pdf veya .pptx)`.
Alanların yanındaki **?** simgelerinin üzerine gelerek kısa açıklamaları okuyun.
Etiket alanları içerik yokken yer kaplamaz; ekleme ve silmede yüksekliği değişir.
Küçük pencerede içerik kaydırılabilir; Kaydet/Vazgeç düğmeleri altta sabit kalır.
**Hedef klasör**, taşınacak dosyaların gideceği yerdir; tarama kaynağı değildir.

Seçili koşulların tamamı sağlanmalıdır (AND). Ad ve uzantı karşılaştırması büyük/küçük
harfe duyarsızdır. Eşit boyut veya aynı gün eşleşmez. Pasif kurallar eşleşmez.
Aynı dosya birden fazla kuralla eşleşebilir. Kurallar listesindeki en üstteki
eşleşen aktif kural seçilir. **Yukarı/Aşağı** düğmeleriyle önceliği değiştirin.
Öncelik sütununda 1 en yüksek önceliktir; sıra JSON dizisinde saklanır. Yeni kurallar
sona eklenir. Eski JSON kayıtlarının mevcut sırası korunur.

## Kural önizlemesi

Dosyalar sekmesinden kaynak seçtikten sonra **Önizleme** sekmesinde
**Önizlemeyi oluştur** düğmesine basın. Klasör, mevcut alt klasör ve gizli/sistem
dosyası seçenekleriyle yeniden okunur. İşlem arka planda hesaplanır; dosyalar değişmez.

Tablo dosya adını, mevcut konumu, seçilen kuralı, hedefi, işlem durumunu ve açıklamayı
gösterir. Sütun başlıklarıyla sıralanabilir ve sütunlar elle genişletilebilir.

- **Taşınacak (yalnızca plan):** eşleşme var ve kontrol anında çakışma görülmedi.
- **Eşleşen kural yok:** aktif kuralların hiçbiri eşleşmedi.
- **Çakışma:** hedefte aynı isimli dosya/klasör var veya birden fazla kaynak aynı
  hedef dosya yoluna yöneliyor. Üzerine yazma veya otomatik ad değiştirme yapılmaz.
- **Atlandı:** aynı kaynak/hedef, geçersiz hedef, okunamayan/değişen dosya veya
  kaynak ağacı içindeki bir aktif kural hedefinde bulunan dosya. Açıklama sütununu okuyun.

İlk eşleşen kuralın hedefi sorunluysa daha düşük öncelikli kurala geçilmez; sorun
gösterilir. Kaynak içindeki hedef klasörlerin dosyaları tekrar düzenlenmesin diye
atlanır. Aynı kaynak ve hedef yolu da ayrıca atlanır. Eksik hedef klasör oluşturulmaz.

Sayaçlardaki **eşleşen**, kuralı belirlenmiş satırları içerir; çakışan ve atlanan
eşleşmeler de bu sayıya dahildir. **İncelenen**, taramadan alınan satır sayısıdır;
taramada okunamayan öğe sayısı ayrıca gösterilir. **Eşleşmeyen** yalnızca
“Eşleşen kural yok” satırlarını sayar.

Kaynak, seçenekler veya kurallar/sıraları değişirse eski sonuçlar kaldırılır ve
güncel değil uyarısı gösterilir. Sonuçlar anlık görüntüdür: uygulama dışından
dosya/JSON değişikliklerini sürekli izleme yoktur. Diskte değişiklik yaptıysanız
yeniden önizleme oluşturun. Önizleme oluşturmak kendi başına dosya taşımaz.

## Onaylı dosya taşıma

Güncel önizlemede planlanan dosya varsa **Dosyaları taşı** etkinleşir. Düğme,
planlanan, çakışmalı ve diğer atlanacak dosya sayılarını gösteren onay penceresi açar.
Varsayılan cevap Hayır'dır. Vazgeçmek dosyaları veya hedef klasörleri değiştirmez.

Onaylanan plan yeniden doğrulanır. Yalnızca aynı yerel sabit NTFS hacmi desteklenir;
ağ/çıkarılabilir/farklı diskler, bağlantılar ve korumalı sistem/uygulama yolları
reddedilir. Disk kökü kaynak veya hedef olamaz. Sistem/salt okunur kaynak dosyaları
atlanır. 8.3 kısa adlar, `~` içeren adlar, 240 karakterden uzun yollar ve güvenilir
fiziksel doğrulama yapılamayan yollar desteklenmez. Eksik hedef klasörler yalnızca
onaydan sonra oluşturulur.

İşlem sırasında kaynak ve kural sekmeleri ile taşıma/önizleme düğmeleri kilitlenir.
Normal pencere kapatma, işlem bitene kadar engellenir. **Kalanları durdur** devam
eden okumayı ve kalan işleri durdurur; o anda tamamlanmakta olan veya tamamlanan
taşıma geri alınmaz. **Son taşıma sonuçları** sekmesinde **Taşındı**, **Atlandı**
veya **Başarısız** durumları ve gerçek sayılar görünür. Sonuçların kaynak klasörü
ve onaylanan önizleme sürümü ayrıca yazılır; yeni önizleme bu sonuçları silmez.
Dosya listesi yenilenir. Aynı plan tekrar kullanılamaz; yeniden önizleme gerekir.

**Son taşıma sonuçları → İşlem geçmişi / Geri al** ile kalıcı kayıtları açın.
Geri alınabilir satırları seçin ve açık onay verin. Dosya değişmişse veya eski yol
doluysa işlem atlanır. Eksik eski üst klasör oluşturulmaz. Kapsam ve kesinti
davranışı [geri alma belgesinde](geri-alma.md), taşıma sınırları
[taşıma belgesinde](tasima.md) açıklanır.

## Kayıt ve hata durumları

Kurallar `%LocalAppData%\Sift\rules.json` altında kaydedilir ve yeniden yüklenir.
JSON eksikse boş liste açılır. JSON bozuksa veya okunamazsa mesaj gösterilir;
üzerine yazmayı önlemek için düzenleme kapatılır. Dosyayı düzeltip **Yeniden yükle**
kullanın. Kayıt başarısızsa ekrandaki önceki liste korunur.

Eski tek kelime/uzantı içeren kurallar açılırken listelere dönüştürülür. Okuma
işlemi dosyayı değiştirmez; sonraki başarılı kayıtta `Keywords` ve `Extensions`
listeleri yazılır. Kural kimliği, hedefi ve diğer koşulları korunur.

Uygulama verileri, taranmak üzere seçilen klasörlere yazılmaz. İşlem geçmişi
`%LocalAppData%\Sift\history.json` içinde saklanır. Bozuk/okunamayan geçmiş korunur;
taşıma ve geri alma güvenli biçimde reddedilir. Kural JSON formatı değişmez.

## Elle kontrol

1. Dosya içeren klasör ve ardından boş klasör seçin; sayıları kontrol edin.
2. Gizli dosya ve alt klasör seçeneklerini açıp kapatın; konum sütununu kontrol edin.
3. Büyük bir klasörü tararken seçenekleri veya klasörü hızla değiştirin.
4. `PDF dekontları` adında, ad koşulu `dekont`, uzantı koşulu `.pdf` olan ve hedef
   klasör içeren bir kural kaydedin.
5. Kuralı düzenleyin, pasif/aktif yapın. Uygulamayı kapatıp açarak kaydı doğrulayın.
6. Silmeyi önce reddedin, ardından onaylayın. Pencereyi yeniden boyutlandırın.
7. Bozuk JSON mesajını denemek için uygulama kapalıyken kendi `rules.json` dosyanızı
   yedekleyip geçersiz içerik yazın. Kontrolden sonra yedeği geri koyup yeniden yükleyin.
8. Sütun başlıklarına iki kez tıklayın. Farklı KB/MB boyutlarını ve tarihleri
   kontrol edin; tarama seçeneklerini değiştirip sıralamanın korunduğunu doğrulayın.
9. Bir kurala `lecture`, `ders`, `.pdf` ve `pptx` ekleyin. Aynı değeri farklı harf
   boyutuyla yeniden eklemeyi deneyin; bir etiketi kaldırıp kaydedin ve yeniden açın.
10. Kural ekranındaki **?** simgelerinin açıklamalarını kontrol edin.
11. Aynı PDF ile eşleşen iki kural oluşturun; sırayı değiştirip önizlemede seçilen
    kuralın değiştiğini kontrol edin. Uygulamayı yeniden açınca sıranın korunduğunu doğrulayın.
12. Kopya test dosyalarıyla hedefte mevcut isim ve iki alt klasörden aynı hedefe
    yönelen isim senaryolarını deneyin; çakışmada dosyaların değişmediğini kontrol edin.
13. Kaynakla aynı hedefi ve kaynak içindeki bir hedefi deneyin; atlama nedenlerini okuyun.
14. Önizlemeden sonra kuralı veya tarama seçeneklerini değiştirin; eski sonuçların
    kaldırıldığını ve yeniden önizleme gerektiğini kontrol edin.
15. Güvenlik doğrulamasından sonra yalnızca kopya test dosyalarıyla taşıma deneyin:
    önce Hayır diyerek değişiklik olmadığını, sonra Evet diyerek içeriklerin hedefe
    geldiğini kontrol edin. Hedefte mevcut aynı adlı dosyanın korunmasını deneyin.
16. Önizlemeden sonra kaynak kopyayı değiştirin veya kaldırın; taşımada atlandığını
    kontrol edin. İşlem sonunda sonuçları, yenilenen dosya listesini ve yeni önizleme
    zorunluluğunu doğrulayın. Gerçek kullanıcı dosyalarını ilk testte kullanmayın.

17. Güvenlik doğrulamasından sonra yalnızca ayrı bir deneme klasöründeki kopyalarla
    çoklu taşıma sırasında **Kalanları durdur** düğmesini deneyin. Tamamlananların
    başarı sayısında kaldığını, kalanların atlandığını ve kaynak/kural sekmelerine
    fare ve Ctrl+Tab ile geçilemediğini kontrol edin.
18. Yeniden önizleme oluşturun veya kaynak değiştirin. Yeni planın ayrı tabloda,
    önceki gerçek işlemlerin **Son taşıma sonuçları** bölümünde kaldığını doğrulayın.
    Gerçek sistem klasörlerinde, SUBST eşlemelerinde veya junction oluşturarak manuel
    deneme yapmayın; bu entegrasyonlar ayrıca izole ve yetkilendirilmiş ortam gerektirir.
