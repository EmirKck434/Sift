# Sistem tepsisi ve arka planda çalışma

## Tercihler

Ayarlar ekranındaki tepside çalışma, Windows ile başlatma ve başlangıçta gizleme
tercihleri varsayılan kapalıdır. Kaydetmeden Windows başlangıcına yazılmaz.
Başlangıçta gizleme, tepside çalışma ve Windows başlangıcı birlikte açıkken
kullanılabilir. Normal elle açılış pencereyi gösterir. `--startup` ile açılış,
yalnızca ilgili tercih ve hazırlanabilen tray simgesi varsa gizli başlar.
Her iki açılışta da otomatik izleme kapalıdır; önceki oturum geri yüklenmez.

Tercihler `%LocalAppData%\Sift\settings.json` içindedir. Dosya yoksa güvenli
varsayılanlar kullanılır; okumak dosya oluşturmaz. Geçersiz/bozuk/okunamayan
dosya korunur ve yazma kapatılır. Boş ayarla üzerine yazılmaz. Harici değişiklik
kaydetmeden önce fark edilirse de mevcut içerik korunur. Bu dosya kural veya
Undo geçmişi içermez; onların yolları/biçimleri gereksiz yere değiştirilmez.

## Pencere ve tray

Tepside çalışma açıksa X pencereyi gizler; aynı controller ve watcher oturumu
devam eder. Gizlemek `Close`/`Dispose` değildir. Çift tıklama veya Aç aynı pencereyi
geri getirir. Tray hazırlanamazsa gizli açılış yapılmaz; X güvenli çıkışa gider.
İlk gizlemede arka planda çalışıldığı ve nasıl çıkılacağı bildirilir. Windows
bildirimi bastırabilir; davranış Ayarlar ekranında da açıklanır.

Duraklat oturumu durdurur, sıradaki işleri bırakır. Devam Ettir pencereyi açıp
yeniden onay ister ve yeni başlangıç envanteri kurar. Duraklamada gelen dosyalar
bu envantere dahil olur; topluca taşınmaz. Kural değişmişse eski Devam yetkisi
reddedilir, yeniden Başlat gerekir. Hata sonrası da açık yeniden başlatma/onay
gerekir. İzleme kapalıyken uygulamanın arka planda olması taşıma başlatmaz.

Açık modal pencere veya manuel işlem varken X ile gizleme yapılmaz. Tray'den
Çık seçilmişse pencere gösterilir, yeni işler engellenir ve açık onayın
yanıtlanması/işlemin tamamlanması beklenir. Hatalar arka planda modal soru
açarak kuyruğu kilitlemez; izleme durumu, tray bildirimi ve ekrandaki açıklama
yeniden Başlat gerektiğini belirtir.

## Gerçek çıkış

Sift'ten Çık veya tepsi tercihi kapalıyken X tek çıkış görevi başlatır.
Tekrarlanan talepler yeni görev oluşturmaz. Ortak koordinatör yeni işleri
reddeder; izleme, tarama, manuel taşıma ve Undo için iptal istenir. Başlamış
native rename geri alınmaz. İşlem kapısı ve UI görevleri bitene, gerçek taşıma
sonucu/geçmiş kaydı tamamlanana kadar pencere ve mesaj döngüsü korunur.
UI iş parçacığında Task.Wait/Result kullanılmaz. Bekleyen dosya sistemi çağrısı
uzarsa Sift zorla sonlandırılmaz; bekleme durumu ekranda ve tray'de görünür.

Sonra NotifyIcon görünmez yapılır ve dispose edilir; menü, ikon, event
abonelikleri ve etkinleştirme dinleyicisi bırakılır. Kullanıcı mutex'i Program'ın
oluşturduğu iş parçacığında, mesaj döngüsü bittikten sonra bırakılır.

Windows oturum kapatma/kapanışı ayrı bir yoldur: kapanış iptal edilmez, gizlemeye
dönüştürülmez ve yeni onay sorulmaz. İptal mümkün olduğunca erken istenir.
İşletim sisteminin ne kadar süre vereceği veya zorla sonlandırma kontrol
edilemez; tüm kapanış kodunun çalışacağı garantisi yoktur. Yarım journal kayıtları
sonraki açılışta mevcut kurtarma servisiyle değerlendirilir. Belirsiz dosya
kendiliğinden taşınmaz/geri alınmaz ve izleme kapalı kalır.

## Windows başlangıcı ve tek örnek

Yalnızca kullanıcıya ait `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`
altındaki `Sift.FileOrganizer` değeri yönetilir. Komut tırnaklı tam `Sift.exe`
yolu ve yalnızca `--startup` içerir; 260 karakteri aşan veya dotnet/test başlatıcısı
yolları reddedilir. Yönetici, görev zamanlayıcısı veya dış PowerShell gerekmez.

Ürün adı tek başına sahiplik kanıtı sayılmaz. Ayarlardaki önceki/pending komut
makbuzu ve gerçek registry içeriği eşleşmelidir. Başka değere dokunulmaz; yabancı
içerik aynı isimdeyse üzerine yazılmaz veya silinmez. Registry yazısından önce
niyet JSON'a kaydedilir. Kesintide niyet korunur; sonraki açılış kayıt onarmaz.
Kısmi hata kullanıcıya bildirilir ve ayar yazması durur. Yalnızca yeniden açık
Kaydet işlemi, doğrulanabilen kendi eski/pending kaydını değiştirir.

Uygulama taşınırsa eski yol kendiliğinden düzelmez; yeni konumdan açıp tercihi
kontrol ederek kaydetmek gerekir. Windows başlangıç girdisinin bulunması,
Windows'un onu kullanıcı/kurum ilkesiyle devre dışı bırakmadığını kanıtlamaz.

Tek örnek kilidi yol/sürümden bağımsız ve aynı kullanıcıya özeldir. .NET'in
kullanıcıya sınırlandırılmış adlandırılmış mutex'i Windows oturumları arasında
paylaşılır. Aç sinyali aynı kullanıcının etkileşimli oturumundaki event üzerinden
verilir; dosya yolları, izleme/taşıma komutları veya argümanlar iletilmez.
Başka oturumda açık örnek varsa ikinci izleyici açılmaz; pencerenin oradan
etkinleştirilemediği bildirilir. İlk örnek henüz hazırlanıyorsa tekrar açmak
gerekebilir. Ayrı kullanıcıların çalışmaları ayrı kapsamdadır.

Sahiplik makbuzu ve tekrar okuma yanlış kaydı değiştirme riskini azaltır;
registry okuma/yazma arasında dış müdahaleye karşı atomik karşılaştırmalı yazma
garantisi yoktur. Aynı hesap/ayrıcalıklı saldırganın ayar ve executable dosyalarını
değiştirmesi bu kullanıcı düzeyi mekanizmanın güvenlik sınırıdır.

## İkon ve doğrulama

`Resources/Sift.svg`, mevcut katman işaretinin Dark Espresso kaynağıdır.
`Sift.ico` 16, 20, 24, 32, 40, 48, 64, 128 ve 256 piksel PNG katmanlarını içerir;
pencere ve tray aynı kaynağı kullanır. `tools/Generate-SiftIcon.ps1` isteğe bağlı
varlık üreticisidir; build tarafından çalıştırılmaz ve mevcut ICO'yu ezmez.

Otomatik kaynak senaryoları [test grupları](testler.md) içindedir. Shell ve masaüstü
gerektiren şu kontroller ayrıca, yalnızca yeni izole TEMP dosyaları ve ayar/geçmiş
depolarıyla yapılmalıdır:

1. Varsayılan X gerçekten çıkar; tepsi tercihi kaydedilince X gizler, Aç/çift
   tıklama aynı pencereyi getirir. Modal onay açıkken gizlemeyi dene.
2. Açık izlemeyi gizle; yeni sahte PDF'yi izleme başladıktan sonra üret. Taşıma
   ve SHA-256/Undo geçmişini doğrula. İzleme kapalıyken aynı dosya taşınmamalı.
3. Duraklat, yeni dosya ekle, Devam Ettir'i reddet/kabul et. Yeni envanterin
   duraklamada gelen dosyayı dışladığını, kural değişiminin yeniden onay istediğini gör.
4. Otomatik, manuel veya Undo işlemi sırasında gerçek Çık iste; yeni işler
   başlamasın, tamamlanan işlem geçmişi kesinleşsin, bekleme mesajı ve ikon temizliği görülsün.
5. İkinci örnek ilk pencereyi açsın ve ikinci watcher oluşturmasın. Çıkıştan
   sonra yeniden açılabilsin. Explorer yeniden başlatma/çoklu DPI ayrıca kontrol edilsin.
6. Ayarları tekrar yükle; izleme her zaman kapalı olsun. Bozuk ayarı koruma,
   registry hata/taşınmış yol senaryolarını önce sahte depoyla dene. Gerçek HKCU
   başlangıç yazması ve gerçek Windows oturum kapatma ayrı manuel onay gerektirir.

Zorla sonlandırmada hayalet ikonun Explorer tarafından temizlenmesi gecikebilir.
Windows'un ön plana getirme ve bildirim politikaları nedeniyle görünürlük/fokus
isteklerinin tamamı garanti edilemez. Bunlar otomatik mantık testinin yerine
gerçek masaüstünde doğrulanmalıdır.
NotifyIcon'ın hazırlanması, Explorer'ın simgeyi kullanıcıya görünür bir yerde
göstermesini tam olarak kanıtlamaz; taşma alanı, Explorer yokluğu/yeniden başlatma
ve bildirim ilkeleri gerçek masaüstü kontrolünün parçasıdır. İkinci örneğin Aç
sinyali pencereyi geri getirmek için ek bir yoldur. Görev Yöneticisi'nin bazı
kapatma istekleri Windows tarafından normal kullanıcı kapatması gibi bildirilebilir;
zorla süreç sonlandırmada uygulamanın bekleme/temizleme kodu garanti edilemez.
