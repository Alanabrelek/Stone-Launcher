# Stone Launcher

Launcher stworzony przez **Alanabrelek** w oparciu o **.NET 8** oraz **Avalonia UI**, przeznaczony dla systemów **Windows 10 / 11 (x64)** i wymagający środowiska uruchomieniowego **Java 17 lub Java 21**.

---

## Wymagania

* **System operacyjny:** Windows 10 lub Windows 11 (architektura `x64`)
* **Środowisko uruchomieniowe:** Java 17 lub Java 21 (zainstalowana w systemie lub udostępniona dla launchera)
* **Narzędzia weryfikacji:** **GitHub CLI** (`gh`) oraz wbudowane w Windows narzędzie `certutil`
* **Do budowy ze źródeł:** SDK **.NET 8** oraz **Git**

---

## Poradnik krok po kroku: przejście do folderu, instalacja `gh`, logowanie i weryfikacja `StoneLauncher.exe`

### 1. Przejście do folderu z plikiem `StoneLauncher.exe`

Zanim uruchomisz weryfikację, upewnij się, że w Wierszu polecenia (`CMD`) znajdujesz się w folderze, w którym leży `StoneLauncher.exe` (np. po wypakowaniu na Pulpit):

```cmd
cd Desktop
dir
```

* Jeśli plik leży w podfolderze na Pulpicie, wejdź do niego komendą `cd nazwa_folderu`.
* Jeśli plik znajduje się na innym dysku niż bieżący, użyj `cd /d D:\sciezka\do\folderu`.
* Sprawdź na liście `dir`, czy plik `StoneLauncher.exe` jest widoczny w bieżącym katalogu.

### 2. Instalacja GitHub CLI (`gh`)

Jeśli nie masz jeszcze zainstalowanego narzędzia **GitHub CLI** (`gh`), wpisz w `CMD`:

```cmd
winget install --id GitHub.cli
```

* Jeśli `winget` zapyta o akceptację regulaminu źródła (`msstore`), wpisz `y` i zatwierdź klawiszem `Enter`.
* Po zakończeniu instalacji zamknij stare okno `CMD` i otwórz **nowe**, aby wczytało świeżą zmienną środowiskową `PATH`.

Sprawdź, czy `gh` działa:

```cmd
gh --version
```

### 3. Logowanie do konta GitHub

Jeśli `gh` prosi o zalogowanie lub token, uruchom:

```cmd
gh auth login
```

1. Wybierz **GitHub.com** oraz preferowany protokół (np. **HTTPS**).
2. Otwórz podany link w przeglądarce lub wpisz jednorazowy kod wygenerowany w `CMD` na stronie autoryzacji urządzenia.
3. Potwierdź dostęp dla **GitHub CLI** na swoim koncie (`Alanabrelek`).

Sprawdź status logowania w `CMD`:

```cmd
gh auth status
```

### 4. Weryfikacja poświadczenia (`gh attestation verify`)

Będąc w folderze z plikiem `StoneLauncher.exe`, uruchom weryfikację poświadczenia:

```cmd
gh attestation verify StoneLauncher.exe --owner Alanabrelek
```

> **Uwaga:** Weryfikacja `gh attestation verify` zadziała dla plików posiadających wygenerowane poświadczenie (attestation) w GitHub Actions. Jeśli plik był podpisywany lokalnie certyfikatem (np. plikiem `.pfx`) lub nie ma wygenerowanego poświadczenia w chmurze, możesz dodatkowo zweryfikować jego integralność sumą kontrolną SHA-256.

### 5. Weryfikacja sumy kontrolnej SHA-256 (`certutil`)

Aby sprawdzić hasz SHA-256 pliku `StoneLauncher.exe` bezpośrednio w `CMD`, wpisz:

```cmd
certutil -hashfile StoneLauncher.exe SHA256
```

Porównaj wypisany ciąg znaków szesnastkowych z oczekiwaną sumą SHA-256 opublikowaną przy wydaniu.

---

## Uruchomienie i budowanie ze źródeł (`.NET 8` / `Avalonia`)

1. Sklonuj repozytorium i wejdź do jego katalogu:

```cmd
git clone [https://github.com/Alanabrelek/Stone-Launcher.git](https://github.com/Alanabrelek/Stone-Launcher.git)
cd Stone-Launcher
```

2. Sprawdź zainstalowane SDK `.NET 8`:

```cmd
dotnet --info
```

3. Przywróć zależności i zbuduj aplikację w trybie `Release`:

```cmd
dotnet restore
dotnet build -c Release
```

---

## Rozwiązywanie najczęstszych problemów

* **`'gh' is not recognized as an internal or external command`** — GitHub CLI nie jest jeszcze zainstalowane albo wpisujesz polecenie w tym samym oknie `CMD`, które było otwarte przed instalacją. Zamknij `CMD`, otwórz nowe okno i wpisz `gh --version`.
* **`To get started with GitHub CLI, please run: gh auth login`** — nie jesteś jeszcze zalogowany w `gh`. Wykonaj `gh auth login` i dokończ autoryzację w przeglądarce.
* **`open StoneLauncher.exe: Nie można odnaleźć określonego pliku`** — nie jesteś w folderze z plikiem `StoneLauncher.exe`. Przejdź do właściwego katalogu poleceniem `cd` (np. `cd Desktop`) i sprawdź obecność pliku komendą `dir`.
* **Brak poświadczenia dla pliku w `gh attestation verify`** — sprawdź, czy dla tego wydania wygenerowano poświadczenie w workflow; w razie potrzeby użyj `certutil -hashfile StoneLauncher.exe SHA256`.

---

## Licencja

Projekt jest udostępniany na licencji **MIT** — szczegóły znajdują się w pliku `LICENSE`.
