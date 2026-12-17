# Współpraca Claude Code i Antigravity CLI (Gemini)

Dwa agenty pracują nad tym samym repozytorium. Claude Code prowadzi pracę, Antigravity CLI (`agy`, modele Gemini) wykonuje zlecone zadania. Celem jest oszczędzanie limitów obu narzędzi bez psucia sobie nawzajem pracy. Ten sam układ działa w projekcie 3DHomeBuildAndView; tutaj sprawdzeniem jest kompilacja i `dotnet test`.

## Role

| Claude Code (prowadzący) | Antigravity CLI (wykonawca) |
|---|---|
| rozmowa z użytkownikiem, decyzje, plan etapu | zadania z gotowym opisem: nowe testy, nowa czysta klasa w Core, helper |
| `SyncEngine.cs`, `State/`, `MainViewModel.cs`, XAML, `.csproj`/`.sln` i wszystko, co łączy moduły | powtarzalne zmiany w wielu plikach według wzoru |
| odbiór każdego zlecenia: zmiany, testy, aplikacja | przeszukanie lub streszczenie dużych plików i logów |
| commity na `main` i scalanie gałęzi | dokumentacja według podanego zakresu, drugi przegląd zmian |

Drobnej poprawki w pliku, który Claude ma już przed sobą, nie zleca się: opis i odbiór kosztują więcej niż sama zmiana. Zlecenie opłaca się, gdy wykonawca przeczyta lub napisze dużo więcej, niż zajmie opis i sprawdzenie wyniku.

## Żeby agenty nie psuły sobie pracy

1. **Osobne miejsca.** `agy` nigdy nie pracuje w głównym folderze. Każde zlecenie dostaje własny `git worktree` w `%USERPROFILE%\.agy-worktrees\FileSynchronizer\<zadanie>` (poza OneDrive) na gałęzi `agy/<zadanie>`, zrobiony z ostatniego commita (`tools/zlec-gemini.mjs`). Główny folder należy do Claude i użytkownika.
2. **Przed zleceniem jest commit.** Worktree widzi tylko zatwierdzone pliki. Zmiany, których wykonawca ma użyć, najpierw idą do commita.
3. **Lista plików.** Zlecenie wymienia pliki, które wolno zmienić. Skrypt porównuje to z rzeczywistymi zmianami i oznacza zlecenie jako nieudane, jeśli wykonawca ruszył coś innego. Nie ufamy deklaracji, tylko `git diff`.
4. **Jeden pisarz na plik.** Dwa zlecenia działające jednocześnie nie mogą mieć wspólnego pliku. Skrypt odmawia zlecenia, jeśli lista zawiera plik zarezerwowany dla Claude: instrukcje agentów, `tools/`, `.sln`/`.csproj`, `*.xaml`, `Engine/SyncEngine.cs`, `State/`, `MainViewModel.cs`. To w nich spotyka się cała aplikacja albo od nich zależy bezpieczeństwo plików użytkownika.
5. **Scala tylko Claude.** Wykonawca nie robi commitów na `main`, nie scala i nie wypycha. Commit na gałęzi `agy/…` robi skrypt. Claude czyta zmiany (`git diff main...agy/<zadanie>`), uruchamia testy i dopiero wtedy przenosi je na `main` jednym commitem.
6. **Wynik sprawdza skrypt.** Po pracy wykonawcy skrypt sam robi `dotnet build` i `dotnet test` (wynik z pliku `.trx`). Raport wykonawcy o tym, że „testy przechodzą”, niczego nie dowodzi.

## Stan prac

Plan etapu w `docs/plany/` jest jedynym miejscem, w którym zapisuje się stan zadań. Każde zadanie ma tam numer, wykonawcę, listę plików i stan:
`[ ]` do zrobienia, `[~]` w trakcie (z nazwą gałęzi), `[?]` czeka na odbiór, `[x]` przyjęte na `main`. Stan zmienia Claude; tylko `[x]` oznacza, że zadanie jest gotowe.

## Zlecenie

`node tools/zlec-gemini.mjs --zadanie C1 --opis tools/zlecenia/C1.md --pliki "tests/FileSynchronizer.Core.Tests/ConflictPolicyTests.cs"`

Skrypt:
1. odmawia, jeśli lista plików zawiera plik zarezerwowany dla Claude albo gdy limit Gemini (`agy usage`) spadł poniżej 15%,
2. tworzy worktree i gałąź, robi w nim `dotnet restore` (piaskownica `agy` nie ma dostępu do sieci ani do `~/.nuget` poza worktree),
3. do opisu dopisuje wspólne zasady z `tools/agy/zasady-zlecenia.md` i uruchamia `agy` bez okna, w trybie edycji, w piaskownicy i bez `--dangerously-skip-permissions`; wolno mu uruchomić tylko `dotnet build --no-restore`, `dotnet test --no-restore`, `git status`, `git diff`,
4. sprawdza listę plików, kompilację i testy; jeśli coś nie przejdzie, oddaje wykonawcy wynik (domyślnie raz, `--poprawki`),
5. robi commit na gałęzi i wypisuje krótki raport; pełny zapis rozmowy zostaje w `<worktree>.zapis.txt`, raport w `<worktree>.raport.md`.

Po odbiorze `--zadanie <id> --sprzataj` usuwa worktree i gałąź (piaskownica `agy` zostawia na nich blokadę usuwania, którą skrypt zdejmuje).

Opis zlecenia (`tools/zlecenia/<zadanie>.md`) zawiera:
- cel w jednym zdaniu i miejsce w planie etapu,
- wejście i wyjście: nazwy klas i metod, sygnatury, kształt danych,
- wzór do naśladowania (istniejący plik i metoda),
- czego nie robić,
- testy, które mają powstać, z konkretnymi sprawdzeniami.

## Limity i przekazanie pracy

- Claude nie czyta pełnych zapisów pracy wykonawcy, tylko raport skryptu i zmiany.
- Gdy Claude kończy się limit: zatrzymuje się po skończonym kroku, zapisuje stan zadań w planie etapu i podaje gotowe polecenie `tools/zlec-gemini.mjs` dla następnego zadania. Gemini może je wykonać, ale nadal na własnej gałęzi; odbiór czeka na Claude.
- Gdy kończy się limit Gemini: skrypt odmawia zlecenia i Claude robi zadanie sam albo czeka.

## Prywatność

Kod wysyłany do Gemini trafia do Google. W repozytorium nie ma danych użytkownika: zadania i historia synchronizacji leżą w `%AppData%\FileSynchronizer\`, poza worktree. W opisach zleceń nie podaje się prawdziwych ścieżek, nazw pendrive'ów, numerów seryjnych ani danych logowania.
