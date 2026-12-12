# 🪨 Stone Launcher

Lekki, open-source'owy launcher do gry **Minecraft** napisany w C# (.NET 8) z interfejsem Avalonia dla systemu **Windows**. Stworzony z myślą o prostocie i wygodzie – bez konieczności ręcznego pobierania i wrzucania modów z przeglądarki.

## 💻 Wymagania systemowe

* **System operacyjny:** Windows 10 lub Windows 11 (wyłącznie architektura **64-bit** / `x64`).
* **Dodatkowe oprogramowanie:** Brak wymogu ręcznej instalacji środowiska .NET (plik wydawany jako samodzielny); wymagana Java (zależnie od wersji Minecrafta, np. Java 17 / 21 dla nowszych wydań).

## ✨ Główne funkcje

* **Obsługa wielu wersji i loaderów:** Pełne wsparcie dla **Vanilla**, **Fabric**, **Forge** oraz **NeoForge**.
* **Wbudowany Modrinth:** Przeglądaj i wyszukuj mody bezpośrednio wewnątrz launchera.
* **Automatyczne dopasowanie:** Wyszukiwarka sama filtruje wyniki na podstawie wybranej przez Ciebie wersji Minecrafta oraz modloadera.
* **Instalacja jednym kliknięciem:** Kliknięcie **Pobierz** automatycznie pobiera właściwy plik `.jar` bezpośrednio do folderu `mods`.
* **Gotowy do uruchomienia:** Wydawany jako samodzielny plik wykonywalny bez konieczności ręcznej instalacji środowiska .NET – **`StoneLauncher.exe`** dla Windowsa.

## 📥 Instalacja

### Windows
1. Przejdź do zakładki [**Releases**](https://github.com/Alanabrelek/Stone-Launcher/releases) (lub artefaktów kompilacji w GitHub Actions).
2. Pobierz najnowszy plik **`StoneLauncher.exe`**.
3. Uruchom pobrany plik (nie wymaga instalatora).

## 🔒 Bezpieczeństwo i weryfikacja pliku

Każde oficjalne wydanie **Stone Launchera** jest budowane automatycznie przez **GitHub Actions** bezpośrednio z publicznego kodu źródłowego w tym repozytorium.

* **Podpis cyfrowy (Windows):** Plik `StoneLauncher.exe` jest podpisany certyfikatem wystawionym na twórcę **`Alanabrelek`**, co gwarantuje, że plik nie został zmodyfikowany po kompilacji.
  > *Uwaga:* Ponieważ certyfikat został wygenerowany samodzielnie (self-signed), system Windows SmartScreen może wyświetlić ostrzeżenie przy pierwszym uruchomieniu. Aby uruchomić launcher, kliknij **Więcej informacji → Uruchom mimo to**.
* **GitHub Build Provenance (Attestations):** Możesz kryptograficznie potwierdzić, że pobrane pliki pochodzą prosto z oficjalnego repozytorium, używając [GitHub CLI](https://github.com):
  ```bash
  gh attestation verify StoneLauncher.exe --owner Alanabrelek
  ```

## 🛠️ Budowanie ze źródła

Wymagania: **.NET 8 SDK** oraz system **Windows** (`win-x64`).

### Windows (`win-x64`)
```bash
git clone [https://github.com/Alanabrelek/Stone-Launcher.git](https://github.com/Alanabrelek/Stone-Launcher.git)
cd Stone-Launcher
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ./publish/win-x64
```

## 📄 Licencja

Projekt jest udostępniany na licencji **MIT** – szczegóły w pliku [LICENSE](LICENSE).
