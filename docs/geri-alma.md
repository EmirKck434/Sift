# Kalıcı geçmiş ve güvenli geri alma

## Kullanım

Önizleme sekmesinde **Son taşıma sonuçları → İşlem geçmişi / Geri al** düğmesini açın.
Geçmiş uygulama yeniden açıldığında da erişilebilirdir. Satırları Ctrl/Shift ile
seçip **Seçilenleri geri al** düğmesine basın. Sayıları içeren onaya **Hayır**
yanıtı dosya işlemi başlatmaz. Sonuç alanı her dosyanın başarılı, atlanan veya
başarısız durumunu ve nedenini gösterir. Yeni işlem için geçmişi yeniden yükleyin.

Yalnızca bu sürümün başarıyla kaydettiği, taşıma sonrası snapshot'ı bulunan
`Moved` kayıtları adaydır. Kuralların sonradan değişmesi geçmişi değiştirmez;
Undo kuralları yeniden uygulamaz. Önceki sürümlerin kayıtsız taşımaları içe aktarılmaz.

## Kayıt ve doğrulama

- `%LocalAppData%\Sift\history.json` uygulama verisidir; kaynak/hedef klasörlere
  günlük yazılmaz. `rules.json` biçimi değişmez. Kayıt kimliği, toplu işlem kimliği,
  UTC zamanları, ilk kaynak kökü, eski/yeni yollar, kural bilgisi ve önce/sonra
  snapshot'ları saklanır. Snapshot fiziksel hacim GUID yolu, hacim seri numarası,
  NTFS dosya kimliği, link sayısı, SHA-256, boyut, zaman ve öznitelikleri içerir.
- Taşıma niyeti (`MovePending`) hedef klasör oluşturmadan/rename'den önce yazılır.
  Geçici JSON `CreateNew` ile yazılıp `Flush(true)` sonrası atomik dosya değiştirme
  ile yayımlanır. Tamamlanma snapshot'ı kaynak tanıtıcısı kapanmadan alınır.
  Doğrulanırsa `Moved` kaydı yazılır. Son kayıt başarısızsa dosya taşınmış olarak
  raporlanır, kayıt belirsiz bırakılır ve kalan dosyalar işlenmez.
- Bozuk, boş, geçersiz alanlı veya okunamayan geçmiş boş listeye çevrilmez,
  silinmez veya sıfırlanmaz. Taşıma/Undo güvenli biçimde reddedilir; kullanıcı hata
  açıklamasını görür. İlk çalışmada gerçekten bulunmayan dosya boş geçmiş sayılır.
- Aynı uygulama verisini kullanan işlemler, `history.json.lock` üzerinde özel
  oturum kilidi alır. Kilit dosyası yerinde kesilmez ve otomatik silinmez; kapanan
  süreç Windows tanıtıcısını bırakır. Kilit alınamıyorsa işlem reddedilir.
  Oturum boyunca dışarıdan değişen JSON içeriği de yazmadan önce karşılaştırılır.
- JSON okuması normal, tek bağlantılı dosyanın açık tanıtıcısından yapılır;
  reparse point/hard link ve fiziksel yol uyuşmazlığı reddedilir. Veri klasörü
  üstleri doğrulanarak açık tutulur. Uygulama veri konumu da mevcut yerel NTFS
  güvenlik sınırlarına uymalıdır; desteklenmeyen konumda güvensiz yedeğe geçilmez.
- Özel/test geçmişi, kaynak veya hedefin üst dizinine konulmamalıdır. O dizinde
  tutulan READ paylaşım kilitleri JSON'un atomik değiştirilmesiyle çakışabilir.
  Kaynak/hedeften ayrı bir `Journal` alt dizini, üretimin ayrı uygulama verisi
  düzenini korur; paylaşım güvenlik kontrolleri gevşetilmez.

## Undo

Geri alma, dosyayı yeniden keşfedip rastgele bir kural seçmez. Kayıt kimliğiyle
güncel geçmiş yeniden okunur; `After` snapshot'ı gerçek taşınmış dosyayla
karşılaştırılır. Aynı `FileMoveStore` oturumu ve Windows rename yöntemi kullanılır.
Dosya kimliği, SHA-256 veya metadata değişmişse; dosya kaybolmuşsa; eski dosya
yolunda başka girdi varsa; eski üst klasör yoksa işlem yapılmaz. Eski klasör
otomatik yeniden oluşturulmaz. Açık eski hedef klasörünün fiziksel yolu, `Before`
snapshot'ındaki ilk fiziksel dosya yolu ile de karşılaştırılır.

`UndoPending` kalıcılaştırıldıktan sonra üzerine yazmasız rename uygulanır.
Aynı açık dosya ilk snapshot ile tekrar doğrulanır ve `Undone` kaydı yazılır.
İşlem tamamlandıktan sonraki iptal veya günlük hatası gerçek geri almayı gizlemez.
İptal kalan dosyaları durdurur; bitmiş rename'i tersine çevirmez. Tek dosyadaki
çakışma/değişiklik diğer güvenli dosyaları engellemez; günlük arızası kalan işleri durdurur.
UI işlem sırasında kaynak/kural/önizleme değişimini ve normal pencere kapanmasını
engeller. Sonrasında dosya listesi yenilenir ve önizleme geçersizleşir.

## Yarım işlemler

Açılışta ve geçmiş yeniden yüklenirken yarım kayıtların eski/yeni dosya konumları
ve snapshot'ları salt okunur değerlendirilir. Hiçbir dosya otomatik taşınmaz.

| Kayıt | Diskte doğrulanan durum | Kayıt sonucu |
| --- | --- | --- |
| `UndoPending` | İlk snapshot eski konumda; taşınan konum boş | `Undone`; yalnızca kayıt tamamlanır |
| `UndoPending` | Son snapshot taşınan konumda; eski konum boş | `Moved`; tekrar Undo için yeni açık onay gerekir |
| `UndoPending` | İki konum dolu, ikisi boş, dosya değişmiş veya doğrulanamıyor | `NeedsReview`; Undo kapalı |
| `MovePending` | Herhangi bir durum | Konumlar değerlendirilir, fakat tamamlanma kanıtı eksik olduğundan `NeedsReview` |

## Sınırlar ve elle doğrulama

Dosya sistemi rename'i ile JSON kaydı tek atomik işlem değildir. Flush, niyet
kaydı ve atomik JSON değiştirme tutarsızlık penceresini azaltır; güç kaybı,
donanım/NTFS hatası veya kötü niyetli süreç karşısında tam işlem garantisi sağlamaz.
JSON kimliği kriptografik olarak imzalanmaz; aynı kullanıcı yetkileriyle geçmişi
ve dosyaları birlikte değiştirebilen bir saldırgana karşı kanıt sistemi değildir.
Kilit başka yazılımları kilit dosyasına uymaya zorlamaz; son kontrol ile dosya
değiştirme arasındaki dış müdahale riski bütünüyle ortadan kalkmaz. Mevcut
[taşıma sınırları](tasima.md), aynı sabit NTFS hacmi, korumalı
yollar, kısa ad, reparse point, hard link ve uzun yol reddi korunur.

Güvenlik doğrulamasından sonra yalnızca yeni izole deneme dosyalarıyla taşıma →
yeniden açma → Undo; hedef dosyayı değiştirme/silme; eski konuma başka dosya koyma;
Hayır ve durdurma; yarım kayıt uzlaştırma ve bozuk geçmiş senaryoları doğrulanmalıdır.
`UndoTests.cs` bu durumların ve günlük yazma arızalarının izole test kaynaklarını,
`UiPreviewTests.cs` ise onay iptali için UI akış kaynağını içerir. Bunlar çalışma
zamanı veya gerçek güç kesintisi doğrulamasının yerine geçmez.
