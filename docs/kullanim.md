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
**Hedef klasör**, ileride taşınacak dosyaların gideceği yerdir; tarama kaynağı değildir.

Seçili koşulların tamamı sağlanmalıdır (AND). Ad ve uzantı karşılaştırması büyük/küçük
harfe duyarsızdır. Eşit boyut veya aynı gün eşleşmez. Pasif kurallar eşleşmez.
Aynı dosya birden fazla kuralla eşleşebilir. Eşleştirme servisi bulunur; arayüzden
önizleme veya kuralları dosyalara uygulama özelliği sunulmaz. Hedef klasör yalnızca
kural verisi olarak saklanır; bu klasörde işlem yapılmaz.

## Kayıt ve hata durumları

Kurallar `%LocalAppData%\Sift\rules.json` altında kaydedilir ve yeniden yüklenir.
JSON eksikse boş liste açılır. JSON bozuksa veya okunamazsa mesaj gösterilir;
üzerine yazmayı önlemek için düzenleme kapatılır. Dosyayı düzeltip **Yeniden yükle**
kullanın. Kayıt başarısızsa ekrandaki önceki liste korunur.

Eski tek kelime/uzantı içeren kurallar açılırken listelere dönüştürülür. Okuma
işlemi dosyayı değiştirmez; sonraki başarılı kayıtta `Keywords` ve `Extensions`
listeleri yazılır. Kural kimliği, hedefi ve diğer koşulları korunur.

Uygulama verileri, taranmak üzere seçilen klasörlere yazılmaz. Önizleme, taşıma,
geri alma ve işlem geçmişi mevcut özellikler arasında değildir.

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
