using FileSynchronizer.Core.Models;

namespace FileSynchronizer.Core.Services;

public enum CliMode { Interactive, Run, Help }

public static class CliExitCodes
{
    public const int Success = 0;               // wszystko zsynchronizowane (albo --dry-run bez błędów)
    public const int Errors = 1;                // błędy plików, błąd analizy (np. brak pendrive'a), za mało miejsca
    public const int Conflicts = 2;             // wykonano, ale zostały konflikty do ręcznego rozwiązania
    public const int Usage = 3;                 // złe argumenty
    public const int ConfirmationRequired = 4;  // plan wymaga potwierdzenia usuwania, a nie podano --yes
    public const int JobNotFound = 5;           // nie znaleziono zadania albo nazwa niejednoznaczna
}

public sealed record CliArguments(CliMode Mode, string? JobSelector, bool AssumeYes, bool DryRun, string? Error)
{
    public static string UsageText { get; } =
        """
        Użycie:
          FileSynchronizer.Cli
              Uruchamia interaktywne menu konsolowe.
          FileSynchronizer.Cli --run "<nazwa lub Id>" [--yes] [--dry-run]
              Uruchamia wskazane zadanie bez interakcji (np. z Harmonogramu zadań Windows).
          FileSynchronizer.Cli --help

        Opcje:
          --run <zadanie>   Nazwa zadania (bez rozróżniania wielkości liter) lub jego Id (GUID).
          --yes, -y         Automatycznie potwierdza masowe usuwanie plików bez pytania.
          --dry-run         Wykonuje tylko analizę i wypisuje plan zmian bez modyfikacji plików.
          --help, -h, /?    Wyświetla tę pomoc.

        Kody wyjścia:
          0 - Sukces (wszystko zsynchronizowane lub --dry-run zakończony bez błędów).
          1 - Błędy wykonania lub analizy (błędy plików, brak nośnika USB, za mało miejsca).
          2 - Wykonano synchronizację, ale pozostały nierozwiązane konflikty.
          3 - Nieprawidłowe argumenty wiersza poleceń.
          4 - Plan wymaga potwierdzenia usuwania plików, a nie podano opcji --yes.
          5 - Nie znaleziono zadania lub nazwa zadania jest niejednoznaczna.

        Przykłady:
          FileSynchronizer.Cli --run "Kopia USB" --yes
          FileSynchronizer.Cli --run "Kopia USB" --dry-run
        """;

    public static CliArguments Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Count == 0)
        {
            return new CliArguments(CliMode.Interactive, null, false, false, null);
        }

        foreach (var arg in args)
        {
            if (IsHelpOption(arg))
            {
                return new CliArguments(CliMode.Help, null, false, false, null);
            }
        }

        string? jobSelector = null;
        bool hasRun = false;
        bool assumeYes = false;
        bool dryRun = false;

        for (int i = 0; i < args.Count; i++)
        {
            var arg = args[i];

            if (string.Equals(arg, "--run", StringComparison.OrdinalIgnoreCase))
            {
                if (hasRun)
                {
                    return Invalid("Opcja --run może zostać podana tylko raz.");
                }

                if (i + 1 >= args.Count || args[i + 1].StartsWith('-'))
                {
                    return Invalid("Opcja --run wymaga podania nazwy lub identyfikatora zadania.");
                }

                var selector = args[++i];
                if (string.IsNullOrWhiteSpace(selector))
                {
                    return Invalid("Selektor zadania dla opcji --run nie może być pusty.");
                }

                jobSelector = selector;
                hasRun = true;
            }
            else if (string.Equals(arg, "--yes", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(arg, "-y", StringComparison.OrdinalIgnoreCase))
            {
                assumeYes = true;
            }
            else if (string.Equals(arg, "--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                dryRun = true;
            }
            else
            {
                return Invalid($"Nieznany argument: '{arg}'.");
            }
        }

        if (!hasRun)
        {
            return Invalid("Opcje --yes oraz --dry-run wymagają podania opcji --run <zadanie>.");
        }

        return new CliArguments(CliMode.Run, jobSelector, assumeYes, dryRun, null);
    }

    private static bool IsHelpOption(string arg) =>
        string.Equals(arg, "--help", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(arg, "-h", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(arg, "/?", StringComparison.OrdinalIgnoreCase);

    private static CliArguments Invalid(string error) =>
        new(CliMode.Help, null, false, false, error);
}

public static class JobSelector
{
    // Najpierw dokładne Id (Guid, dowolny format Guid.TryParse), potem nazwa bez rozróżniania wielkości liter
    // i bez spacji na końcach. Zwraca zadanie albo null z komunikatem błędu po polsku.
    public static SyncJob? Find(IEnumerable<SyncJob> jobs, string selector, out string? error)
    {
        ArgumentNullException.ThrowIfNull(jobs);

        if (string.IsNullOrWhiteSpace(selector))
        {
            error = "Selektor zadania nie może być pusty.";
            return null;
        }

        var trimmed = selector.Trim();
        var jobList = jobs as IReadOnlyList<SyncJob> ?? jobs.ToList();

        if (Guid.TryParse(trimmed, out var id))
        {
            var byId = jobList.FirstOrDefault(j => j.Id == id);
            if (byId != null)
            {
                error = null;
                return byId;
            }
        }

        var matches = jobList
            .Where(j => string.Equals(j.Name?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matches.Count == 1)
        {
            error = null;
            return matches[0];
        }

        if (matches.Count > 1)
        {
            error = $"Nazwa zadania '{trimmed}' jest niejednoznaczna (pasuje do {matches.Count} zadań). Użyj dokładnego Id (GUID).";
            return null;
        }

        error = $"Nie znaleziono zadania '{selector}'.";
        return null;
    }
}
