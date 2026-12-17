// Zlecenie zadania dla Antigravity CLI (agy, Gemini) w osobnym git worktree. Zasady: docs/orkiestracja.md
// node tools/zlec-gemini.mjs --zadanie C1 --opis tools/zlecenia/C1.md --pliki "tests/FileSynchronizer.Core.Tests/ConflictPolicyTests.cs"
//   [--model gemini-4-carbon-high] [--poprawki 1] [--limit 30m] [--min-limit 15]
// node tools/zlec-gemini.mjs --zadanie C1 --sprzataj   (po odbiorze)
import { spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, readFileSync, writeFileSync, appendFileSync, rmSync } from 'node:fs';
import { homedir } from 'node:os';
import { join, basename } from 'node:path';

const args = Object.fromEntries(process.argv.slice(2).reduce((acc, a, i, all) =>
    a.startsWith('--') ? [...acc, [a.slice(2), all[i + 1]?.startsWith('--') || all[i + 1] === undefined ? 'tak' : all[i + 1]]] : acc, []));
const fail = msg => { console.error('BŁĄD: ' + msg); process.exit(1); };
for (const k of args.sprzataj ? ['zadanie'] : ['zadanie', 'opis', 'pliki']) if (!args[k]) fail(`brak --${k}`);
if (!/^[\w.-]+$/.test(args.zadanie)) fail('nazwa zadania: tylko litery, cyfry, kropka, myślnik');

// dotnet z angielskimi komunikatami, bez telemetrii i ekranu powitalnego - wynik czyta skrypt
const env = { ...process.env, DOTNET_CLI_UI_LANGUAGE: 'en', DOTNET_CLI_TELEMETRY_OPTOUT: '1', DOTNET_NOLOGO: '1' };
const run = (cmd, argv, opts = {}) => {
    const r = spawnSync(cmd, argv, { encoding: 'utf8', maxBuffer: 64 << 20, shell: false, env, ...opts });
    return { code: r.status ?? 1, out: (r.stdout || '') + (r.stderr || ''), error: r.error };
};
const git = (cwd, ...a) => run('git', ['-c', 'safe.directory=*', '-C', cwd, ...a]);
const root = git('.', 'rev-parse', '--show-toplevel').out.trim();
if (!root) fail('to nie jest repozytorium git');

// Po odbiorze: --sprzataj usuwa worktree i gałąź. Piaskownica agy zostawia w nich blokadę usuwania (ACL), stąd icacls.
if (args.sprzataj) {
    const wt = join(homedir(), '.agy-worktrees', basename(root), args.zadanie), meta = join(root, '.git', 'worktrees', args.zadanie);
    for (const d of [wt, meta]) if (existsSync(d)) { run('icacls', [d, '/reset', '/T', '/C', '/Q']); run('attrib', ['-R', join(d, '*'), '/S', '/D']); }
    console.log(git(root, 'worktree', 'remove', '--force', wt).out.trim() || 'worktree usunięty');
    if (existsSync(meta)) rmSync(meta, { recursive: true, force: true });
    git(root, 'worktree', 'prune');
    console.log(git(root, 'branch', '-D', `agy/${args.zadanie}`).out.trim());
    process.exit(0);
}

const model = args.model || 'gemini-4-carbon-high', minLimit = +(args['min-limit'] || 15), retries = +(args.poprawki ?? 1);
const allowed = args.pliki.split(',').map(s => s.trim().replace(/\\/g, '/')).filter(Boolean);
const globRe = g => new RegExp('^' + g.replace(/[.+^${}()|[\]\\]/g, '\\$&').replace(/\*\*/g, '\u0000').replace(/\*/g, '[^/]*').replace(/\u0000/g, '.*') + '$', 'i');
const isAllowed = f => allowed.some(g => globRe(g).test(f));

// Pliki, w których spotyka się cała aplikacja albo od których zależy bezpieczeństwo danych, zmienia tylko Claude.
const claudeOnly = [
    /^(CLAUDE|AGENTS|GEMINI)\.md$/i, /^\.cursorrules$/i, /^\.github\//i, /^docs\/orkiestracja\.md$/i, /^tools\//i,
    /\.(sln|csproj|props|targets)$/i, /\.xaml$/i,
    /^src\/FileSynchronizer\.Core\/Engine\/SyncEngine\.cs$/i, /^src\/FileSynchronizer\.Core\/State\//i,
    /^src\/FileSynchronizer\.UI\/ViewModels\/MainViewModel\.cs$/i
];
const forbidden = allowed.filter(f => claudeOnly.some(re => re.test(f)));
if (forbidden.length) fail(`tych plików nie zleca się wykonawcy (docs/orkiestracja.md): ${forbidden.join(', ')}`);

// 1. Limit Gemini
const usage = run('agy', ['usage'], { timeout: 30000 }).out;
const left = [...usage.matchAll(/Gemini Models\s+(?:Weekly|Five Hour) Limit Remaining\s+(\d+)%/g)].map(m => +m[1]);
if (!left.length) fail('nie udało się odczytać limitu z „agy usage”:\n' + usage.slice(0, 400));
if (Math.min(...left) < minLimit) fail(`limit Gemini: zostało ${Math.min(...left)}%, próg ${minLimit}%`);

// 2. Worktree z ostatniego commita
const base = git(root, 'rev-parse', 'HEAD').out.trim(), branch = `agy/${args.zadanie}`;
const dirty = git(root, 'status', '--porcelain', '--untracked-files=no').out.trim();
if (dirty) console.log('UWAGA: niezatwierdzone zmiany w głównym folderze nie trafią do worktree.');
const home = join(homedir(), '.agy-worktrees', basename(root)); mkdirSync(home, { recursive: true });
const wt = join(home, args.zadanie), log = wt + '.zapis.txt', report = wt + '.raport.md', results = wt + '.testy';
if (existsSync(wt)) fail(`worktree już istnieje: ${wt}`);
const add = git(root, 'worktree', 'add', '-b', branch, wt, base);
if (add.code) fail(add.out);

// Pakiety NuGet pobiera skrypt, zanim wykonawca zacznie (piaskownica agy nie ma dostępu poza worktree).
const restore = run('dotnet', ['restore'], { cwd: wt, timeout: 10 * 60000 });
if (restore.code) fail('dotnet restore w worktree nie przeszło:\n' + restore.out.slice(-1500));

// 3. Praca wykonawcy
const rules = readFileSync(join(root, 'tools/agy/zasady-zlecenia.md'), 'utf8');
const task = readFileSync(join(root, args.opis), 'utf8');
// agy dopuszcza polecenia tylko w dokładnym brzmieniu; dostęp poza worktree wyłączony na czas zlecenia
const commands = ['dotnet build --no-restore', 'dotnet test --no-restore', 'git status', 'git diff'];
const settings = JSON.stringify({ allowNonWorkspaceAccess: false, permissions: { allow: commands.map(c => `command(${c})`) } });
const files = `\n\n## Pliki, które wolno zmienić\n${allowed.map(f => '- `' + f + '`').join('\n')}\n\n## Polecenia, które możesz uruchomić (dokładnie w tym brzmieniu, inne zostaną odrzucone)\n${commands.map(c => '- `' + c + '`').join('\n')}\n`;
const agy = (prompt, cont) => {
    const a = ['-p', prompt, '--mode', 'accept-edits', '--sandbox', '--model', model, '--print-timeout', args.limit || '30m', '--settings', settings, ...(cont ? ['--continue'] : [])];
    const t0 = Date.now(), r = run('agy', a, { cwd: wt, timeout: 45 * 60000 });
    appendFileSync(log, `\n===== ${new Date().toISOString()} (${Math.round((Date.now() - t0) / 1000)} s, kod ${r.code})\n${prompt}\n----- odpowiedź\n${r.out}\n`);
    return r.out.trim();
};

// Sprawdzenie robi skrypt: lista plików, kompilacja, testy (wynik z pliku .trx, nie z deklaracji).
const checks = () => {
    git(wt, 'add', '-A');
    const changed = git(wt, 'diff', '--cached', '--name-only', base).out.split('\n').filter(Boolean);
    const build = run('dotnet', ['build', '--no-restore', '-nologo', '-clp:ErrorsOnly'], { cwd: wt, timeout: 10 * 60000 });
    const buildErrors = build.code ? build.out.split('\n').filter(l => /error/i.test(l)).map(l => l.replace(wt, '').trim()).slice(0, 15) : [];
    if (buildErrors.length || build.code) return { changed, outside: changed.filter(f => !isAllowed(f)), buildErrors: buildErrors.length ? buildErrors : [build.out.slice(-800)], pass: 0, fail: NaN, failed: [], tail: '' };

    rmSync(results, { recursive: true, force: true });
    const t = run('dotnet', ['test', '--no-build', '--logger', 'trx;LogFileName=wynik.trx', '--results-directory', results], { cwd: wt, timeout: 15 * 60000 });
    const trxPath = join(results, 'wynik.trx'), trx = existsSync(trxPath) ? readFileSync(trxPath, 'utf8') : '';
    const counter = k => +(trx.match(new RegExp(`<Counters[^>]*\\s${k}="(\\d+)"`))?.[1] ?? NaN);
    const failed = [...trx.matchAll(/<UnitTestResult[^>]*testName="([^"]+)"[^>]*outcome="Failed"/g)].map(m => m[1]).slice(0, 15);
    const tail = t.out.split('\n').filter(l => /Failed |Assert|Expected|Actual|at .*\.cs:line/.test(l)).slice(0, 40).join('\n');
    return { changed, outside: changed.filter(f => !isAllowed(f)), buildErrors: [], pass: counter('passed'), fail: trx ? counter('failed') : NaN, failed, tail: trx ? tail : t.out.slice(-1500) };
};
const broken = c => c.buildErrors.length > 0 || !(c.fail === 0);

let answer = agy(rules + '\n\n' + task + files), c = checks();
for (let i = 0; i < retries && broken(c) && !c.outside.length; i++) {
    answer = agy(`Sprawdzenie po Twojej pracy nie przeszło. Popraw tylko pliki z listy i zakończ raportem.\n\nBłędy kompilacji:\n${c.buildErrors.join('\n') || 'brak'}\n\nNieudane testy:\n${c.failed.join('\n') || 'brak'}\n\n${c.tail}`, true);
    c = checks();
}

// 4. Commit na gałęzi wykonawcy i raport
const ok = !c.outside.length && !broken(c) && c.changed.length > 0;
if (c.changed.length) git(wt, '-c', 'user.name=Antigravity (Gemini)', '-c', 'user.email=agy@localhost', 'commit', '-q', '--no-verify', '-m', `agy ${args.zadanie}: ${ok ? 'do odbioru' : 'NIEUDANE'}`);
const summary = [
    `# Zlecenie ${args.zadanie}: ${ok ? 'DO ODBIORU' : 'NIEUDANE'}`,
    `gałąź ${branch}, worktree ${wt}, model ${model}`,
    `zmienione pliki: ${c.changed.join(', ') || 'brak'}`,
    ...(c.outside.length ? [`POZA LISTĄ: ${c.outside.join(', ')}`] : []),
    ...(c.buildErrors.length ? ['kompilacja: ' + c.buildErrors.join('; ')] : []),
    `testy: ${c.pass} przechodzi, ${c.fail} nie` + (c.failed.length ? ` (${c.failed.join('; ')})` : ''),
    `odbiór: git diff main...${branch}`,
    '', '## Raport wykonawcy', answer.split('\n').slice(-25).join('\n').slice(0, 3000)
].join('\n');
writeFileSync(report, summary);
console.log(summary + `\n\npełny zapis: ${log}`);
process.exit(ok ? 0 : 2);
