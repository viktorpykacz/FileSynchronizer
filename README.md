# 🔄 FileSynchronizer

Program dla systemu Windows do synchronizacji i tworzenia kopii zapasowych plików między folderami na komputerze a dyskami i pendrive'ami USB. Działa w bezpiecznym modelu dwufazowym znanym z GoodSync: najpierw pokazuje dokładny plan zmian, a dopiero po zatwierdzeniu modyfikuje pliki.

---

## ✨ Główne możliwości

1. **Dwie fazy pracy (Analiza → Plan → Wykonanie):**
   * **Krok 1 — `🔍 1. ANALIZUJ`:** program skanuje oba foldery bez dotykania plików, porównuje ich stan z historią i buduje czytelny **plan zmian** (kopiowanie w prawo/lewo, usuwanie, zachowanie obu wersji, konflikty, pliki identyczne) wraz z podsumowaniem liczby akcji i rozmiaru danych do przesłania.
   * **Krok 2 — `🔄 2. SYNCHRONIZUJ`:** po przejrzeniu planu (i ewentualnej korekcie decyzji w tabeli) program wykonuje zaplanowane operacje, pokazując pasek postępu oraz bieżącą prędkość transferu (`MB/s`), z możliwością przerwania w dowolnej chwili przyciskiem `⏹️ Anuluj`.
2. **Dwa tryby synchronizacji:**
   * **Kopia 1-kierunkowa (`Backup ➡️`):** przenosi nowe i zmienione pliki ze źródła (lewa strona) do celu (prawa strona). Z włączoną opcją *„🗑️ Usuwaj z celu pliki skasowane ze źródła (kopia lustrzana)”* utrzymuje w celu wierne odbicie źródła; po jej wyłączeniu tworzy kopię przyrostową i nigdy niczego z celu nie usuwa.
   * **Synchronizacja 2-kierunkowa (`🔄`):** propaguje nowe pliki, edycje i usunięcia w obie strony między oboma folderami oraz wykrywa konflikty, gdy ten sam plik zmieniono niezależnie w obu miejscach.
3. **Rozpoznawanie pendrive'ów niezależnie od litery dysku (`usb://`):**
   * Nośniki USB są identyfikowane po **numerze seryjnym woluminu** lub **etykiecie**, np. `usb://SERIAL:1A2B-3C4D/Kopia` albo `usb://LABEL:KOPIA/Dokumenty`.
   * Nawet jeśli Windows przypisze pendrive'owi inną literę dysku niż ostatnio, zadanie bez przeszkód odnajdzie właściwy nośnik. Wybranie folderu na pendrive przez **„Przeglądaj...”** lub kliknięcie **„Użyj jako Cel”** na liście **🔌 PODŁĄCZONE PENDRIVE'Y** automatycznie zapisuje ścieżkę w formacie `usb://`.
4. **⚡ Automatyczna synchronizacja po podłączeniu USB:**
   * Po zaznaczeniu w zadaniu opcji *„⚡ Uruchamiaj synchronizację automatycznie po wpięciu przypisanego USB”* aplikacja nasłuchuje podłączeń nośników w tle, sama uruchamia synchronizację po wykryciu właściwego pendrive'a i informuje powiadomieniem o jej zakończeniu.

### ⚙️ Ustawienia zadania

Wszystkie zmiany w formularzu zadania są zapisywane automatycznie od razu po edycji (zmiana ścieżek lub reguł porównywania unieważnia otwarty plan, aby nie uruchomić nieaktualnej analizy). Dodatkowe opcje znajdują się w rozwijanej sekcji **„⚙️ Ustawienia zaawansowane”**:

| Ustawienie w oknie programu | Domyślnie | Opis |
| :--- | :--- | :--- |
| **Tryb działania** | `Kopia 1-kierunkowa (Backup ➡️)` | Kierunek pracy: jednostronna kopia zapasowa lub synchronizacja dwukierunkowa. |
| **⚡ Uruchamiaj synchronizację automatycznie po wpięciu przypisanego USB** | Wyłączone | Automatyczny start zadania w tle po podłączeniu powiązanego nośnika USB. |
| **🗑️ Usuwaj z celu pliki skasowane ze źródła (kopia lustrzana)** | Włączone | Dostępne w kopii 1-kierunkowej; usuwa z folderu docelowego pliki nieobecne już w źródle. |
| **♻️ Kosz zamiast trwałego usuwania** | Włączone | Przenosi usuwane i nadpisywane pliki do folderu `.sync\Kosz` zamiast kasować je bezpowrotnie. |
| **Gdy plik zmienił się po obu stronach** | `Pytaj (rozstrzygam w tabeli)` | Sposób rozwiązywania konfliktów w trybie dwukierunkowym. |
| **Porównywanie plików** | `Rozmiar i data (szybko)` | `Rozmiar i data (szybko)`, `Rozmiar i data, przy różnej dacie suma kontrolna` lub `Zawsze suma kontrolna (wolno, najdokładniej)` (xxHash64). |
| **Bezpieczne kopiowanie (przez plik tymczasowy)** | Włączone | Zapisuje dane do pliku tymczasowego i podmienia oryginał dopiero po ukończeniu zapisu. |
| **Sprawdzaj kopię sumą kontrolną (wolniej)** | Wyłączone | Po zapisaniu odczytuje kopię z nośnika i porównuje jej sumę xxHash64 ze źródłem (wymaga bezpiecznego kopiowania). |
| **Synchronizuj też puste foldery** | Włączone | Tworzy puste katalogi po drugiej stronie i usuwa katalogi skasowane, gdy nie ma w nich plików. |
| **Przechowuj pliki w koszu przez (dni, 0 = zawsze)** | `30` | Liczba dni przechowywania poprzednich wersji i usuniętych plików w `.sync\Kosz` (`0` wyłącza czyszczenie). |
| **Wykluczenia** | `*.tmp`, `~$*`, `Thumbs.db`, `desktop.ini`, `.sync/*`, `.git/*`, `$RECYCLE.BIN/*`, `System Volume Information/*` | Wzorce plików i folderów pomijanych podczas skanowania (jeden wzorzec w linii). |
| **Tylko te pliki** | *(puste — wszystkie)* | Opcjonalna lista wzorców zawężająca synchronizację wyłącznie do pasujących plików. |

---

## 🕒 Jak działa historia synchronizacji

Po każdym przebiegu synchronizacji program zapisuje migawkę stanu (snapshot) dla danego zadania w folderze `%AppData%\FileSynchronizer\snapshots\`.

* **Po co jest historia:** pamięta stan obu folderów z końca ostatniej synchronizacji (które pliki i katalogi istniały po każdej ze stron, ich rozmiar oraz czas modyfikacji). Dzięki temu w synchronizacji dwukierunkowej program potrafi odróżnić plik **usunięty** po jednej stronie od pliku **nowo dodanego** po drugiej stronie oraz sprawdzić, czy plik zmienił się tylko w jednym miejscu, czy niezależnie w obu.
* **Zmiana folderów zadania:** migawka przechowuje skonfigurowane ścieżki obu stron zadania. Jeżeli zmienisz folder źródłowy lub docelowy na inny, dotychczasowa historia zostaje pominięta, aby zawartość nowego folderu nie została błędnie porównana ze stanem poprzedniej lokalizacji.
* **Konflikty i pominięte pliki nie tracą historii:** dla plików, które nie zostały zsynchronizowane w danym przebiegu (nierozstrzygnięte konflikty, pozycje pominięte przez użytkownika, błędy odczytu/zapisu oraz pliki pozostałe po kliknięciu *Anuluj*), program przenosi do nowej migawki ich **dotychczasowy wpis z historii**. Dzięki temu konflikt wraca przy następnej analizie i nie zostanie w kolejnym przebiegu mylnie uznany za jednostronną zmianę, co chroni przed cichym nadpisaniem lub usunięciem pliku.

---

## 🛡️ Zabezpieczenia

* **Ochrona przed pustym lub obcym pendrive'em:** w trybie dwukierunkowym, jeśli jedna ze stron okaże się podczas skanowania całkowicie pusta, a z historii wynika, że wcześniej były tam pliki, program **ignoruje historię i zgłasza ostrzeżenie w planie**. Wpięcie pustego, niesformatowanego lub pomylonego nośnika nie wywoła masowego kasowania plików po drugiej stronie.
* **Potwierdzanie dużych usunięć:** gdy plan zakłada usunięcie **wszystkich plików** danej strony albo **co najmniej 10 plików stanowiących ponad 50%** plików tej strony, wykonanie jest blokowane do czasu wyraźnego potwierdzenia (osobne okno potwierdzenia w aplikacji, wpisanie `USUN` w interaktywnym menu konsolowym lub flaga `--yes` w trybie `--run`). Automatyczna synchronizacja USB takie zadanie zatrzymuje i wyświetla powiadomienie o błędzie.
* **Sprawdzanie wolnego miejsca przed startem:** program oblicza szczytowe zapotrzebowanie na miejsce na każdym z dysków po kolei dla wszystkich zaplanowanych operacji (uwzględniając to, że kopiowanie przez plik tymczasowy wymaga miejsca na cały nowy plik obok starego, a przy włączonym koszu usuwanie i nadpisywanie nie zwalnia przestrzeni). Brak wolnego miejsca jest sygnalizowany ostrzeżeniem już po analizie i blokuje uruchomienie synchronizacji, zanim dysk zapełni się w połowie pracy.
* **Kosz `<folder>\.sync\Kosz\<data_godzina>\`:** przy włączonej opcji kosza pliki usuwane oraz zastępowane starsze wersje plików trafiają do katalogu `.sync\Kosz\<rrrr-MM-dd_GGmmss>\` po tej samej stronie (np. `D:\Dokumenty\.sync\Kosz\2026-12-17_143000\Raport.docx`) z zachowaniem struktury podfolderów. Stara wersja nadpisywanego pliku trafia do kosza dopiero po pełnym zapisaniu nowej (i wraca na miejsce, gdyby podmiana się nie powiodła). Folder `.sync` jest zawsze pomijany przez skaner, a podkatalogi starsze niż ustawiona liczba dni retencji są automatycznie sprzątane przy kolejnych przebiegach.
* **Bezpieczne kopiowanie przez plik tymczasowy:** nowy plik jest zapisywany najpierw pod nazwą tymczasową (`.synctmp_...`), otrzymuje oryginalne daty utworzenia i modyfikacji, a dopiero po kompletnym zapisie atomowo zastępuje plik docelowy. Nagłe wypięcie pendrive'a w trakcie transferu nie uszkodzi poprzedniej wersji pliku (ewentualne niedokończone pliki `.synctmp_*` są ignorowane przy skanowaniu).
* **Opcjonalna weryfikacja sumą kontrolną:** po włączeniu opcji *„Sprawdzaj kopię sumą kontrolną (wolniej)”* program liczy sumę **xxHash64** kopiowanego źródła, a po zapisaniu pliku tymczasowego odczytuje go z powrotem z nośnika docelowego i porównuje obie sumy przed podmianą pliku. Pozwala to wykryć błędy zapisu na uszkodzonych lub przekłamujących pamięciach USB.
* **Blokady między procesami i jeden proces auto-sync:** to samo zadanie nie może zostać uruchomione jednocześnie w dwóch procesach (np. w oknie aplikacji, z wiersza poleceń i z Harmonogramu zadań Windows) — chroni je blokada systemowa zwalniana automatycznie przez Windows nawet po awarii procesu. W sesji użytkownika działa też tylko jedna instancja okna aplikacji, a usługa automatycznej synchronizacji USB jest aktywna wyłącznie w jednym procesie naraz.
* **Tolerancja 2 sekund dla dat na FAT/exFAT:** systemy plików FAT32 i exFAT stosowane na pendrive'ach zaokrąglają czas modyfikacji plików do 2 sekund. Program uwzględnia **2-sekundową tolerancję** przy porównywaniu dat, dzięki czemu te same pliki nie są fałszywie oznaczane jako zmienione.

---

## ⚖️ Konflikty i decyzje w planie

W trybie **Synchronizacja 2-kierunkowa** konflikt pojawia się wtedy, gdy ten sam plik został zmieniony po obu stronach od ostatniej synchronizacji (albo gdy zadanie nie ma jeszcze historii, a pliki po obu stronach różnią się od siebie).

### Polityki rozwiązywania konfliktów
Domyślne zachowanie dla zadania wybiera się w **⚙️ Ustawienia zaawansowane** → **„Gdy plik zmienił się po obu stronach”**:

* **Pytaj (rozstrzygam w tabeli)** *(domyślnie)* — oznacza plik jako `⚠️ Konflikt` i czeka na decyzję użytkownika; niezmieniony konflikt zostaje pominięty przy wykonaniu i wraca w następnym przebiegu.
* **Nowszy plik wygrywa** — plik o nowszej dacie modyfikacji nadpisuje starszy.
* **Zachowaj obie wersje** — nowsza wersja pliku (w razie identycznej daty: wersja z lewej strony) zachowuje oryginalną nazwę po obu stronach, natomiast starsza wersja zostaje przemianowana na `nazwa (konflikt rrrr-MM-dd GGmm).ext` (np. `Budzet (konflikt 2026-12-17 1430).xlsx`) i skopiowana na drugą stronę, dzięki czemu obie strony otrzymują komplet obu wersji bez utraty zmian. Gdy plik zmieniono po jednej stronie, a skasowano po drugiej, zachowywana jest wersja zmodyfikowana.
* **Lewa strona (źródło) wygrywa** — zawsze przenosi wersję z lewego folderu na prawy.
* **Prawa strona (cel) wygrywa** — zawsze przenosi wersję z prawego folderu na lewy.

### Ręczne decyzje w tabeli planu (menu kontekstowe)
Po wykonaniu analizy, a przed kliknięciem `🔄 2. SYNCHRONIZUJ`, możesz kliknąć prawym przyciskiem myszy dowolny nieidentyczny plik (lub zaznaczyć wiele wierszy naraz z klawiszem `Ctrl` / `Shift`) i wybrać z menu kontekstowego:

* **Zachowaj lewą wersję (źródło)** — skopiuje lewy plik na prawo (a jeśli po lewej plik nie istnieje, usunie prawy).
* **Zachowaj prawą wersję (cel)** — skopiuje prawy plik na lewo (a jeśli po prawej plik nie istnieje, usunie lewy).
* **Zachowaj obie (starsza jako kopia konfliktu)** — zachowa obie wersje z dopiskiem `(konflikt rrrr-MM-dd GGmm)` dla starszej (gdy plik istnieje po obu stronach).
* **Pomiń w tej synchronizacji** — nie wykona żadnej operacji na pliku w tym przebiegu i zachowa jego poprzednią historię do następnej analizy.
* **Przywróć propozycję analizy** — cofa ręczną zmianę do pierwotnej akcji wyliczonej przez analizę.

### Filtrowanie i wyszukiwanie w planie
Nad tabelą porównawczą dostępny jest pasek filtrowania pozwalający szybko przejrzeć duże plany:
* lista widoku: **Wszystkie pliki**, **Bez identycznych**, **Tylko do wykonania**, **Tylko konflikty**,
* wyszukiwarka **„🔎 Szukaj po ścieżce...”** filtrująca wiersze na żywo po fragmencie nazwy lub podfolderu wraz z licznikiem widocznych pozycji (*„Pokazano X z Y”*).

---

## 📁 Foldery

Gdy w ustawieniach zaawansowanych włączona jest opcja **„Synchronizuj też puste foldery”** (domyślnie aktywna):

* **Tworzenie pustych folderów:** nowe katalogi utworzone po jednej stronie — nawet jeśli nie zawierają jeszcze żadnych plików — są odtwarzane po drugiej stronie (z wyjątkiem zadań korzystających z filtrów *„Tylko te pliki”*).
* **Usuwanie skasowanych folderów:** katalogi usunięte po jednej stronie (oraz nadmiarowe katalogi w celu przy jednokierunkowej kopii lustrzanej) są usuwane po drugiej stronie po zakończeniu wszystkich operacji na plikach, począwszy od najgłębiej zagnieżdżonych, **wyłącznie wtedy, gdy nie pozostał w nich żaden plik**. Jeśli wewnątrz znajduje się np. plik wykluczony lub pominięty, folder zostaje bezpiecznie zachowany.

Opcję można w dowolnym momencie wyłączyć w sekcji **⚙️ Ustawienia zaawansowane** danego zadania.

---

## 💻 Tryb wiersza poleceń

Narzędzie `FileSynchronizer.Cli` działa na tej samej liście zadań, historii i blokadach co aplikacja okienkowa. Uruchomione bez argumentów otwiera interaktywne menu konsolowe; uruchomione z opcją `--run` wykonuje wskazane zadanie całkowicie bez interakcji (nie zadaje pytań i nie uruchamia w tle nasłuchiwania auto-sync USB).

### Składnia `--run`

```powershell
dotnet run --project src/FileSynchronizer.Cli -- --run "<nazwa lub id>" [--yes] [--dry-run]
```

(W przypadku zbudowanego pliku wykonywalnego: `FileSynchronizer.Cli.exe --run "<nazwa lub id>" [--yes] [--dry-run]`).

* `--run <zadanie>` — nazwa zadania (wielkość liter nie ma znaczenia) lub jego dokładny identyfikator GUID.
* `--yes`, `-y` — automatycznie potwierdza duże usuwanie plików bez przerywania przebiegu.
* `--dry-run` — wykonuje tylko analizę i wypisuje podsumowanie oraz listę zaplanowanych akcji bez modyfikowania plików.
* `--help`, `-h`, `/?` — wyświetla pomoc i opis argumentów.

### Kody wyjścia (`CliExitCodes`)

| Kod | Nazwa w `CliExitCodes` | Znaczenie |
| :---: | :--- | :--- |
| `0` | `Success` | Sukces — wszystko zsynchronizowane (lub tryb `--dry-run` zakończony bez błędów). |
| `1` | `Errors` | Błędy analizy lub wykonania (błędy plików, niepodłączony pendrive USB, brak wolnego miejsca, zadanie uruchomione już w innym procesie). |
| `2` | `Conflicts` | Synchronizację wykonano, ale pozostały nierozwiązane konflikty wymagające ręcznej decyzji. |
| `3` | `Usage` | Nieprawidłowe argumenty wiersza poleceń. |
| `4` | `ConfirmationRequired` | Plan wymaga potwierdzenia masowego usuwania plików, a nie przekazano opcji `--yes`. |
| `5` | `JobNotFound` | Nie znaleziono zadania o podanej nazwie/Id albo nazwa pasuje do więcej niż jednego zadania (należy użyć Id GUID). |

### Przykład dla Harmonogramu zadań Windows

Aby uruchamiać kopię zapasową automatycznie o wybranej godzinie w **Harmonogramie zadań Windows** (*Akcja → Uruchom program*):

* **Program/skrypt:** `C:\Programy\FileSynchronizer\FileSynchronizer.Cli.exe`
* **Dodaj argumenty:** `--run "Kopia Dokumentów"` *(dodaj `--yes`, jeśli zadanie ma prawo automatycznie wykonywać również masowe usunięcia)*

To samo zadanie można zarejestrować jednym poleceniem (codziennie o 20:00):

```powershell
schtasks /Create /SC DAILY /TN "FileSynchronizer - Kopia Dokumentów" /TR "\"C:\Programy\FileSynchronizer\FileSynchronizer.Cli.exe\" --run \"Kopia Dokumentów\"" /ST 20:00
```

Przykładowa konfiguracja ścieżek takiego zadania: źródło `D:\Dokumenty`, cel `usb://SERIAL:1A2B-3C4D/Kopia`.

---

## 🪟 Uruchamianie z Windows

* W prawym górnym rogu okna aplikacji znajduje się pole wyboru **„Uruchamiaj z Windows”**.
* Po jego włączeniu program zapisuje w rejestrze bieżącego użytkownika (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`) polecenie uruchamiające aplikację z argumentem `--tray`.
* Uruchomiony z parametrem `--tray` program startuje po zalogowaniu **ukryty w zasobniku systemowym (trayu)** bez otwierania okna na pulpicie i od razu czuwa nad podłączanymi pendrive'ami, wyświetlając powiadomienia systemowe po automatycznej synchronizacji.
* Kliknięcie przycisku zamykania okna (`X`) również chowa program do zasobnika systemowego zamiast przerywać czuwanie USB (całkowite zamknięcie aplikacji jest dostępne z menu ikony w zasobniku, a ponowne uruchomienie skrótu przywołuje otwartą instancję na ekran).

---

## 🚀 Uruchomienie

Wymagany system **Windows** oraz środowisko **.NET 9 SDK** (`net9.0-windows`). Polecenia uruchamia się z głównego katalogu repozytorium:

### Aplikacja okienkowa (WPF)
```powershell
dotnet run --project src/FileSynchronizer.UI
```
*(można też uruchomić skrypt `Uruchom_FileSynchronizer.bat`)*

### Aplikacja konsolowa (CLI)
```powershell
# Interaktywne menu konsolowe
dotnet run --project src/FileSynchronizer.Cli

# Przebieg bezobsługowy (np. sam podgląd planu)
dotnet run --project src/FileSynchronizer.Cli -- --run "Kopia Dokumentów" --dry-run
```

### Kompilacja i testy jednostkowe
```powershell
dotnet build
dotnet test
```

---

## 📂 Struktura projektu

```
FileSynchronizer/
├── FileSynchronizer.sln
├── Uruchom_FileSynchronizer.bat        # Skrypt uruchamiający aplikację okienkową
├── src/
│   ├── FileSynchronizer.Core/          # Silnik synchronizacji, obsługa USB, kosz, historia, blokady, parser CLI
│   ├── FileSynchronizer.UI/            # Aplikacja desktopowa WPF (ciemny motyw, MVVM, zasobnik systemowy, autostart)
│   └── FileSynchronizer.Cli/           # Narzędzie wiersza poleceń (menu interaktywne oraz tryb --run)
└── tests/
    └── FileSynchronizer.Core.Tests/    # Testy jednostkowe silnika i usług (xUnit)
```

---

## 🗂️ Gdzie są dane

Konfiguracja, historia oraz dzienniki diagnostyczne są przechowywane w profilu użytkownika w katalogu `%AppData%\FileSynchronizer\`:

| Plik / katalog | Przeznaczenie |
| :--- | :--- |
| `jobs.json` | Lista zapisanych zadań synchronizacji i ich ustawień (w razie uszkodzenia pliku tworzona jest kopia `jobs.json.corrupt-<czas>`). |
| `snapshots\` | Pliki `{id-zadania}.json` z historią ostatniego zsynchronizowanego stanu każdego zadania. |
| `locks\` | Pliki blokad międzyprocesowych (`job-{id}.lock` dla aktywnych zadań oraz `autosync.lock` dla usługi nasłuchiwania USB), usuwane automatycznie po zwolnieniu przez proces. |
| `app.log` | Dziennik diagnostyczny aplikacji okienkowej i silnika synchronizacji (obok pomocniczego `app_startup.log` ze startu okna). |
| `cli.log` | Dziennik diagnostyczny narzędzia wiersza poleceń `FileSynchronizer.Cli`. |

Dodatkowo wewnątrz samych synchronizowanych folderów (np. `D:\Dokumenty\.sync\Kosz\` oraz na pendrive'ie), gdy w zadaniu włączony jest kosz, tworzony jest pomijany przy skanowaniu katalog `.sync\Kosz\<rrrr-MM-dd_GGmmss>\` z usuniętymi i nadpisanymi plikami z poszczególnych przebiegów.
