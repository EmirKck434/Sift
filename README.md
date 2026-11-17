# Sift

Rule-based file organizer built with C# and Windows Forms

## Teknoloji

- C#
- .NET 10 SDK
- Windows Forms (Windows)

## Gelistirme ortami

.NET 10 SDK, Git ve VS Code gereklidir. SDK secimi global.json ile yapilir.

```powershell
dotnet --version
code .
```

Uygulama projesi henuz olusturulmadi. Sonraki asamada gereksinimler ve proje yapisi belirlenerek Windows Forms uygulamasi olusturulacak.

## Ekip calismasi

Ana branch `main` olarak kullanilir. Her gorev icin main uzerinden ayri bir branch acilir:

```powershell
git switch main
git pull --ff-only
git switch -c feature/gorev-adi
# Degisiklikler commit edildikten sonra:
git push -u origin feature/gorev-adi
```

Degisiklikler pull request ile main branch'ine birlestirilir. Henuz ekip daveti veya branch koruma kurali eklenmedi.
