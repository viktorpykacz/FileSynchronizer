# Plan: usprawnienia po przeglądzie aplikacji

Status: plan, 2026-12-17. Poprawki z przeglądu (12 błędów, m.in. utrata danych przy konfliktach w trybie 2-kierunkowym) są zrobione w katalogu roboczym i czekają na commit; to jest **warunek startu** dla zleceń Gemini (worktree widzi tylko zatwierdzony kod).

Stan 2026-12-17: zrobione A1, A2, A3, A4, B5, C1, C2, C3, C5 (148 testów od Gemini; 198 testów łącznie).

Stany: `[ ]` do zrobienia, `[~]` w trakcie (gałąź), `[?]` czeka na odbiór, `[x]` przyjęte na `main`. Wykonawca: **C** = Claude, **G** = Gemini (`tools/zlec-gemini.mjs`, zasady w `docs/orkiestracja.md`).

## Etap A: bezpieczeństwo danych
Najpierw to, co chroni pliki użytkownika. Wszystko w silniku, więc robi Claude.

| # | Stan | Wyk. | Zadanie | Pliki |
|---|---|---|---|---|
| A1 | [x] | C | **Jedna instancja aplikacji** (nazwany `Mutex`; druga instancja przywraca okno pierwszej). Dziś dwie instancje = dwa niezależne auto-synce tego samego zadania naraz, a blokada w silniku działa tylko w obrębie procesu. | `UI/Program.cs`, `UI/MainWindow.xaml.cs` |
| A6 | [ ] | C | **CLI a auto-sync UI**: CLI też uruchamia `UsbAutoSyncService`, więc CLI i UI razem nadal mogą synchronizować to samo zadanie naraz. Wspólny nazwany mutex „właściciela auto-sync” (CLI bez niego tylko ręczne zadania) albo blokada per zadanie między procesami. | `Cli/Program.cs`, `Services/UsbAutoSyncService.cs` |
| A2 | [x] | C | **Ochrona przed masowym usuwaniem w kopii 1-kierunkowej**: pusty folder źródłowy przy `DeleteOrphanFilesOnTarget` albo plan usuwający > 50% plików celu → ostrzeżenie w `SyncPlan.Warnings`, a w UI/auto-sync wymagane potwierdzenie (auto-sync pomija takie zadanie i powiadamia). | `Engine/SyncEngine.cs`, `Services/UsbAutoSyncService.cs`, `MainViewModel.cs`, testy |
| A3 | [x] | C | **Kosz zamiast trwałego usuwania**: usuwane i nadpisywane pliki trafiają do `.sync/Kosz/<data>/<ścieżka>` po tej samej stronie (wzorzec `.sync/*` jest już w wykluczeniach), z czyszczeniem po N dniach (ustawienie zadania, domyślnie 30). | `Engine/SyncEngine.cs`, `Models/SyncJob.cs`, testy |
| A4 | [x] | C | **Sprawdzenie wolnego miejsca** przed wykonaniem (`TotalBytesToTransfer` per strona vs `AvailableFreeSpace`), błąd zamiast zapełnienia pendrive'a w połowie. | `Engine/SyncEngine.cs`, testy |
| A5 | [ ] | C | Opcjonalna **weryfikacja po skopiowaniu** (xxHash64 źródła vs kopii tymczasowej przed podmianą). | `Engine/SyncEngine.cs`, `Models/SyncJob.cs` |

## Etap B: brakujące funkcje

| # | Stan | Wyk. | Zadanie | Pliki |
|---|---|---|---|---|
| B1 | [ ] | C | **Rozwiązywanie konfliktów w tabeli**: menu kontekstowe wiersza „Zachowaj lewą / prawą / pomiń” (ustawia `SyncItem.Action`), też zbiorczo dla zaznaczonych. Dziś konflikt można rozwiązać tylko ręcznie w Eksploratorze. | `MainWindow.xaml`, `SyncItemViewModel.cs`, `MainViewModel.cs` |
| B2 | [~] | C | **Polityka `KeepBoth`**: przegrywająca wersja zapisana jako `nazwa (konflikt 2026-12-17 1430).ext` obok, obie strony dostają obie wersje. | `Engine/SyncEngine.cs`, `Models/SyncEnums.cs`, testy |
| B3 | [ ] | C | **Ustawienia zadania w UI**: polityka konfliktów, metoda porównania, lista wykluczeń/włączeń (edytowalna lista), bezpieczna kopia. Dziś dostępne tylko przez edycję `jobs.json`. | `MainWindow.xaml`, `JobViewModel.cs` |
| B4 | [ ] | C | **Puste foldery**: tworzenie po drugiej stronie i usuwanie folderów, które opustoszały po synchronizacji. | `Engine/FileScanner.cs`, `Engine/SyncEngine.cs`, testy |
| B5 | [x] | G | **CLI bez interakcji** do Harmonogramu zadań Windows: `FileSynchronizer.Cli --run "<nazwa lub id>" [--yes] [--dry-run]`, kod wyjścia 0/1/2 (ok / błędy / konflikty). Parser argumentów jako osobna czysta klasa w Core + testy. | `Core/Services/CliArguments.cs` (nowy), `Cli/Program.cs`, `tests/.../CliArgumentsTests.cs` |
| B6 | [ ] | C | Filtr tabeli planu: „tylko akcje”, „tylko konflikty”, wyszukiwanie po ścieżce. | `MainWindow.xaml`, `MainViewModel.cs` |
| B7 | [ ] | C | Opcjonalny autostart z Windows zminimalizowany do zasobnika (HKCU\…\Run), przełącznik w UI. | `UI/…` |

## Etap C: jakość, testy, porządki
Tu jest najwięcej pracy dla Gemini: dużo pisania według istniejącego wzoru, łatwe do sprawdzenia.

| # | Stan | Wyk. | Zadanie | Pliki |
|---|---|---|---|---|
| C1 | [x] | G | **Testy polityk konfliktów i metod porównania** (dziś nieprzetestowane). Opis: `tools/zlecenia/C1.md`. | `tests/.../ConflictPolicyTests.cs`, `tests/.../CompareMethodTests.cs` |
| C2 | [x] | G | Testy `UsbPathResolver.TryConvertPathToUsbUri` / `GetFriendlyDisplayPath`, `PatternMatcher` (wzorce `**`, `?`, foldery zagnieżdżone, `$RECYCLE.BIN/*`) i `JobManager` (wczytanie, uszkodzony plik → kopia `.corrupt-*`). | nowe pliki w `tests/` |
| C3 | [x] | G | Testy wykonania: anulowanie w trakcie (zapisana historia dla skopiowanych), plik tylko do odczytu w celu, brak pozostałości `.synctmp_` po błędzie, zachowanie znaczników czasu. | nowy plik w `tests/` |
| C4 | [~] C gotowe, G: agy/C4 | C→G | **Logowanie zamiast pustych `catch`**: Claude dodaje mały interfejs logowania w Core i podpina go w UI (`App.Log`) i CLI; Gemini według wzoru zamienia ~15 pustych `catch { }` w Core na wpis do logu. | C: `Core/Diagnostics/SyncLog.cs`, UI/CLI, `SyncEngine.cs`, `State/`; G: `UsbDeviceWatcher`, `UsbPathResolver`, `FileScanner`, `SyncTrash`, `JobManager` (`tools/zlecenia/C4.md`) |
| C5 | [x] | G | Jedna funkcja `FormatBytes` w Core (`Models/ByteFormatter.cs`) zamiast trzech kopii; poprawka zakresu (> 1024 TB). | G: `Models/ByteFormatter.cs`, `DriveDeviceInfo.cs`, `Common/Converters.cs`, test; C: `Cli/Program.cs`, `MainViewModel.cs` po odbiorze |
| C6 | [ ] | C | Wspólna kompozycja serwisów (`SyncServices.Create()` w Core) zamiast ręcznego składania w `MainViewModel` i `Cli/Program.cs`. | Core, `MainViewModel.cs`, `Cli/Program.cs` |
| C7 | [ ] | C | GitHub Actions: `dotnet build` + `dotnet test` na `windows-latest` dla PR i `main`. | `.github/workflows/ci.yml` |
| C8 | [ ] | C | Wydajność dużych folderów: hashowanie równoległe (ograniczone do 2–4 wątków, osobno na dysk), progres skanowania co N plików zamiast co folder. | `Engine/…` |

## Etap D: dokumentacja

| # | Stan | Wyk. | Zadanie | Pliki |
|---|---|---|---|---|
| D1 | [ ] | G | README: opis zabezpieczeń (konflikty, pusty pendrive, kosz po A3), CLI `--run` po B5, sekcja „Jak działa historia synchronizacji”. Po zakończeniu A i B. | `README.md` |

## Kolejność
1. Commit obecnych poprawek (warunek dla zleceń).
2. Równolegle: Claude robi **A1 → A2 → A4**, Gemini dostaje **C1**, potem **C2** i **C3** (różne pliki, więc mogą iść jednocześnie).
3. **A3, B1, B2, B3** — rdzeń funkcjonalny, Claude.
4. **B5, C5, C4 (część G)** — Gemini według wzorów; **C6, C7** — Claude.
5. **B4, B6, B7, C8, A5**, na końcu **D1**.

## Poza zakresem
Synchronizacja przez sieć/chmurę, szyfrowanie kopii, synchronizacja więcej niż dwóch folderów w jednym zadaniu.
