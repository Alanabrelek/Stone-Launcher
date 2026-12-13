# Stone Launcher

Lekki launcher do gry Minecraft stworzony przez **Alanabrelek** w oparciu o **.NET 8** oraz **WPF** (zgodny z **Windows 10 / 11 x64**), z automatycznym zarządzaniem środowiskiem **Java (17 / 21)**, obsługą loaderów modów oraz wbudowaną wyszukiwarką modów **Modrinth**.

---

## Pobieranie i instalacja (Releases)

Gotową skompilowaną wersję launchera pobierzesz bezpośrednio z zakładki **[Releases](https://github.com/Alanabrelek/Stone-Launcher/releases)** (lub jako paczkę `StoneLauncher-win-x64` z najnowszych wydań w repozytorium):

1. Wejdź w sekcję **Releases** po prawej stronie repozytorium GitHub.
2. Pobierz najnowsze archiwum dla Windows (`StoneLauncher-win-x64.zip` lub plik `StoneLauncher.exe`).
3. Wypakuj zawartość do wybranego folderu (np. na Pulpit lub do `C:\Gry\StoneLauncher`).
4. Uruchom **`StoneLauncher.exe`** — launcher automatycznie utworzy folder danych gry `.stone_minecraft` i skonfiguruje wymagane pliki.

---

## Główne funkcje

* **Obsługa wersji i loaderów:** automatyczna synchronizacja listy wersji z serwerami Mojang oraz wsparcie dla **Vanilla**, **Forge**, **NeoForge** i **Fabric**.
* **Automatyczne zarządzanie Javą:** launcher samodzielnie dobiera i pobiera właściwą wersję środowiska **Java 17** lub **Java 21** pod wybraną wersję Minecrafta (z możliwością wskazania własnego pliku `javaw.exe` / `java.exe`).
* **Wbudowana przeglądarka Modrinth:** wyszukiwanie i pobieranie modów jednym kliknięciem bezpośrednio do katalogu `.stone_minecraft\mods` z dopasowaniem pod aktywny loader i wersję gry.
* **Szybkie łączenie z serwerem:** możliwość wpisania adresu serwera (np. `play.example.pl:25565`), aby dołączyć do niego od razu po uruchomieniu gry.
* **Konfiguracja profilu i pamięci RAM:** wygodny suwak przydziału pamięci RAM (od 1024 MB do 12288 MB), ustawienie nicku gracza oraz podgląd logów uruchamiania na żywo.

---

## Wymagania

* **System operacyjny:** Windows 10 lub Windows 11 (architektura `x64`)
* **Środowisko uruchomieniowe:** Java 17 lub Java 21 (pobierana automatycznie przez launcher lub wskazana ręcznie w ustawieniach)
* **Narzędzia weryfikacji (opcjonalnie):** **GitHub CLI** (`gh`) oraz wbudowane w Windows narzędzie `certutil`
* **Do budowy ze źródeł:** SDK **.NET 8** (z obsługą Windows Desktop / WPF) oraz **Git**

---

## Poradnik krok po kroku: przejście do folderu, instalacja `gh`, logowanie i weryfikacja `StoneLauncher.exe`

### 1. Przejście do folderu z plikiem `StoneLauncher.exe`

Zanim uruchomisz weryfikację, upewnij się, że w Wierszu polecenia (`CMD`) znajdujesz się w folderze, w którym leży `StoneLauncher.exe` (np. po wypakowaniu na Pulpit):

```cmd
cd Desktop
dir

 * Jeśli plik leży w podfolderze na Pulpicie, wejdź do niego komendą cd nazwa_folderu.
 * Jeśli plik znajduje się na innym dysku niż bieżący, użyj cd /d D:\sciezka\do\folderu.
 * Sprawdź na liście dir, czy plik StoneLauncher.exe jest widoczny w bieżącym katalogu.
2. Instalacja GitHub CLI (gh)
Jeśli nie masz jeszcze zainstalowanego narzędzia GitHub CLI (gh), wpisz w CMD:
winget install --id GitHub.cli

 * Jeśli winget zapyta o akceptację regulaminu źródła (msstore), wpisz y i zatwierdź klawiszem Enter.
 * Po zakończeniu instalacji zamknij stare okno CMD i otwórz nowe, aby wczytało świeżą zmienną środowiskową PATH.
Sprawdź, czy gh działa:
gh --version

3. Logowanie do konta GitHub
Jeśli gh prosi o zalogowanie lub token, uruchom:
gh auth login

 * Wybierz GitHub.com oraz preferowany protokół (np. HTTPS).
 * Otwórz podany link w przeglądarce lub wpisz jednorazowy kod wygenerowany w CMD na stronie autoryzacji urządzenia.
 * Potwierdź dostęp dla GitHub CLI na swoim koncie (Alanabrelek).
Sprawdź status logowania w CMD:
gh auth status

4. Weryfikacja poświadczenia (gh attestation verify)
Będąc w folderze z plikiem StoneLauncher.exe, uruchom weryfikację poświadczenia:
gh attestation verify StoneLauncher.exe --owner Alanabrelek

> Uwaga: Weryfikacja gh attestation verify zadziała dla plików posiadających wygenerowane poświadczenie (attestation) w GitHub Actions. Jeśli plik był podpisywany lokalnie certyfikatem (np. plikiem .pfx) lub nie ma wygenerowanego poświadczenia w chmurze, możesz dodatkowo zweryfikować jego integralność sumą kontrolną SHA-256.
> 
5. Weryfikacja sumy kontrolnej SHA-256 (certutil)
Aby sprawdzić hasz SHA-256 pliku StoneLauncher.exe bezpośrednio w CMD, wpisz:
certutil -hashfile StoneLauncher.exe SHA256

Porównaj wypisany ciąg znaków szesnastkowych z oczekiwaną sumą SHA-256 opublikowaną przy wydaniu.
Uruchomienie i budowanie ze źródeł (.NET 8 / WPF)
 * Sklonuj repozytorium i wejdź do jego katalogu:
git clone [https://github.com/Alanabrelek/Stone-Launcher.git](https://github.com/Alanabrelek/Stone-Launcher.git)
cd Stone-Launcher

 * Sprawdź zainstalowane SDK .NET 8:
dotnet --info

 * Przywróć zależności i zbuduj aplikację w trybie Release:
dotnet restore
dotnet build -c Release

Rozwiązywanie najczęstszych problemów
 * 'gh' is not recognized as an internal or external command — GitHub CLI nie jest jeszcze zainstalowane albo wpisujesz polecenie w tym samym oknie CMD, które było otwarte przed instalacją. Zamknij CMD, otwórz nowe okno i wpisz gh --version.
 * To get started with GitHub CLI, please run: gh auth login — nie jesteś jeszcze zalogowany w gh. Wykonaj gh auth login i dokończ autoryzację w przeglądarce.
 * open StoneLauncher.exe: Nie można odnaleźć określonego pliku — nie jesteś w folderze z plikiem StoneLauncher.exe. Przejdź do właściwego katalogu poleceniem cd (np. cd Desktop) i sprawdź obecność pliku komendą dir.
 * Brak poświadczenia dla pliku w gh attestation verify — sprawdź, czy dla tego wydania wygenerowano poświadczenie w workflow; w razie potrzeby użyj certutil -hashfile StoneLauncher.exe SHA256.
Licencja
Projekt jest udostępniany na licencji MIT — szczegóły znajdują się w pliku LICENSE.

