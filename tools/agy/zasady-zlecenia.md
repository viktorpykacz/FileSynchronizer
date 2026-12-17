# Zasady każdego zlecenia

Pracujesz jako wykonawca w osobnej kopii repozytorium FileSynchronizer (git worktree). Prowadzi Claude Code: on odbiera wynik i decyduje, co trafi do głównej gałęzi.

- Najpierw przeczytaj `AGENTS.md` i fragmenty `CLAUDE.md` potrzebne do zadania, potem pliki wymienione w zleceniu.
- Zmieniaj i twórz **tylko** pliki z listy „Pliki, które wolno zmienić”. Zmiana innego pliku unieważnia całe zlecenie. Jeśli zadania nie da się zrobić bez innego pliku, nie zmieniaj go, tylko napisz to w raporcie.
- Nie rób commitów, nie zmieniaj gałęzi, nie scalaj i nie wypychaj. Nie dodawaj pakietów NuGet ani projektów i nie zmieniaj plików `.csproj` / `.sln`.
- Nie czytaj ani nie otwieraj niczego poza tym folderem.
- Kod: C# 13, .NET 9, przestrzenie nazw na poziomie pliku (`namespace FileSynchronizer.X;`), nullable włączone, bez operatora `!`. Operacje długie przyjmują `CancellationToken`. Komunikaty dla użytkownika po polsku; styl jak w istniejących plikach.
- Testy: xUnit w `tests/FileSynchronizer.Core.Tests`. Każda klasa testów pracuje w unikalnym folderze `%TEMP%\FileSyncTests_<guid>` i usuwa go w `Dispose()`. Używaj `MockUsbDeviceWatcher` (z `SyncEngineTests.cs`) i `JsonSyncStateStore` wskazującego na folder testu, nigdy prawdziwego `%AppData%`.
- Nie zgaduj tego, czego zlecenie nie określa. Wybierz najprostsze rozwiązanie i nazwij je w raporcie.
- Przed końcem uruchom `dotnet build --no-restore` i `dotnet test --no-restore` i popraw błędy, za które odpowiadasz. Jeśli piaskownica nie pozwoli ich uruchomić, napisz to w raporcie: skrypt i tak sprawdzi wynik.

Ostatnia wiadomość to raport, najwyżej 15 linii:
1. Zrobione: jedno zdanie.
2. Pliki: lista.
3. Testy: liczba przechodzących i nieprzechodzących.
4. Decyzje i założenia, których zlecenie nie przesądzało.
5. Wątpliwości lub to, czego nie zrobiłeś.
