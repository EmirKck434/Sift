`IRuleRepository`, kural yükleme ve kaydetme sözleşmesidir.
`JsonRuleRepository`, System.Text.Json kullanarak kuralları
`%LocalAppData%\Sift\rules.json` altında saklar.
JSON I/O adımları `IJsonFileStore` üzerinden geçer. Üretimde `JsonFileStore`,
testlerde geçici kökü doğrulayan çalışma alanı uygulaması kullanılır.
MySQL desteği ileride aynı arayüzün ayrı bir uygulaması olarak eklenebilir.
