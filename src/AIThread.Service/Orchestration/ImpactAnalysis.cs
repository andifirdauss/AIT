using System.Text;
using System.Text.RegularExpressions;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Common.Memory;
using AIThread.Data.Context;
using AIThread.Service.Interfaces;
using AIThread.Service.Memory;
using AIThread.Service.UnitTests;
using AIThread.Service.Workspace;
using AIThread.Service.Workspace.Structure;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

// Reverse links only. The map and the test catalog come from the thread (potentially a shared store);
// scans belong to this clone. Never send source, signatures, raw call targets or test descriptions to the report.
public static class ImpactAnalysis
{
    private const int MaxTargets = 5, MaxCallers = 8, MaxLinks = 120, MaxFiles = 12_000;
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    private static readonly Regex Request = Words(@"(?:analisis|analisa|analisislah|analisis singkat|cek|periksa|petakan|jelaskan|kajian|apa(?: saja)?|bagaimana)\s+(?:dampak|impact)(?:nya)?|(?:apa saja|apa|siapa saja|mana saja) yang terdampak|impact[- ](?:analysis|assessment)|(?:analy[sz]e|assess|check|review|map|explain|evaluate) (?:the )?(?:potential )?impact|what(?:'s| is| would be| will be) (?:the )?impact|what (?:would|will) (?:be affected|break)|what is affected");
    private static readonly Regex Change = Words(@"ubah(?:kan)?|ganti|perbaiki|sesuaikan|tambah(?:kan)?|buat(?:kan)?|hapus(?:kan)?|hilangkan|pindahkan|migrasi(?:kan)?|rombak|terapkan|hitung ulang|naikkan|turunkan|change|modify|replace|fix|update|adjust|implement|add|create|remove|delete|drop|purge|truncate|migrate|alter|rename|refactor|rewrite|recalculate|revoke|disable|enable|breaking");
    private static readonly Regex Money = Words(@"insentif|incentives?|komisi|commissions?|gaji|penggajian|salary|salaries|payroll|payouts?|upah|bonus|diskon|discounts?|harga|pricing|prices?|fees?|pajak|tax(?:es)?|tagihan|billing|invoices?|pembayaran|payments?|saldo|balances?|refunds?|keuangan|financial");
    private static readonly Regex Data = Words(@"migrasi(?:kan)?|migrat(?:e|ions?)|truncate|purge|drop|schema|skema|(?:hapus(?:kan)?|delete|remove|alter)\s+(?:semua |all |old |lama |the )?(?:data|rows?|baris|records?|tabel|tables?|kolom|columns?|akun|accounts?|users?|pengguna)");
    private static readonly Regex Security = Words(@"auth|authentication|authorization|autentikasi|otentikasi|otorisasi|hak akses|izin akses|permissions?|privileges?|akses pengguna|rbac|roles?|passwords?|kata sandi|oauth|jwt|sso|login");
    private static readonly Regex Contract = Words(@"breaking(?: changes?)?|api contracts?|kontrak api|api (?:responses?|schema|version|signature|endpoints?|payload|fields?)|(?:respons|response|versi|skema|signature|payload|field) api|(?:ubah|change|hapus|remove|rename|delete|ganti) (?:the )?(?:endpoint|api)|public api");
    private static readonly Regex Cosmetic = Words(@"typo|salah ketik|warna|colou?r|font|padding|margin|spelling|indentation|indentasi");
    private static readonly Regex Multiple = Words(@"lintas[- ]modul|antar[- ]?modul|beberapa modul|cross[- ]modules?|multiple modules|multi[- ]modul(?:e)?|(?:api|backend) (?:and|dan|\+|&) (?:ui|frontend)|(?:ui|frontend) (?:and|dan|\+|&) (?:api|backend)");

    private static Regex Words(string pattern) => new(@"\b(?:" + pattern + @")\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static bool Requested(string prompt) => Request.IsMatch(prompt);

    public static bool Needed(PlannerInput input)
    {
        var text = input.Request.Prompt;
        if (Requested(text)) return true;
        if (!Change.IsMatch(text)) return false;
        if (Data.IsMatch(text) || Contract.IsMatch(text) || Multiple.IsMatch(text)) return true;
        if (Cosmetic.IsMatch(text)) return false;
        if (input.LabelsFromSession is null && input.CodeMap?.Select(m => m.Module).Distinct(IgnoreCase).Skip(1).Any() == true) return true;
        var terms = RiskTerms(input);
        return Money.IsMatch(terms) || Security.IsMatch(terms);
    }

    // Keep phrases intact, but also recognize identifiers such as PayrollService and PermissionPolicy.
    private static string RiskTerms(PlannerInput input)
    {
        var text = input.Request.Prompt;
        if (input.LabelsFromSession is null && input.CodeMap is { Count: > 0 } map)
            text += " " + string.Join(' ', map.Select(m => m.Module).Distinct(IgnoreCase).Take(8));
        return text + " " + string.Join(' ', MemoryLabels.Tokens(text));
    }

    public static async Task<string> BuildAsync(PlannerInput input, ICodeStructureService structure,
        IDbContextFactory<AIThreadDbContext> dbFactory, CancellationToken cancellationToken)
    {
        var snapshot = await structure.GetSnapshotAsync(input.Project.ProjectId, cancellationToken);
        var analysis = new Analysis(input, snapshot, cancellationToken);
        var targets = analysis.Targets();
        var links = new List<Link>();
        if (targets.Count > 0)
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            var frontier = targets;
            for (var depth = 1; depth <= 2 && frontier.Count > 0; depth++)
            {
                var callers = await analysis.CallersAsync(db, frontier, depth);
                if (callers.Count == 0) callers = await analysis.ReferencesAsync(frontier, depth);
                links.AddRange(callers);
                // A file-level reference outside a function has no known caller to follow further.
                frontier = callers.Where(c => c.From.Symbol is not null).Select(c => c.From).ToList();
            }
        }
        return analysis.Report(targets, links);
    }

    private sealed record Site(string Path, string? Symbol, int Line);
    private sealed record Link(Site From, Site To, int Depth, bool Recorded);

    // Include one-line declarations, which are not eligible for a background function scan.
    private static IEnumerable<(string Symbol, OutlineMember Member)> Members(StructureFile file)
    {
        if (file.Outline is not { } outline) yield break;
        foreach (var type in outline.Types)
            foreach (var member in type.Members)
                yield return (FunctionSpans.SymbolOf(type.Name, type.Container, member.Name), member);
        foreach (var function in outline.Functions) yield return (function.Name, function);
    }

    private static string Name(string symbol) => symbol[(symbol.LastIndexOf('.') + 1)..];

    private sealed class Analysis(PlannerInput input, StructureSnapshot snapshot, CancellationToken token)
    {
        private readonly Dictionary<string, string> _modules = (input.CodeMap ?? []).DistinctBy(m => m.Path, IgnoreCase)
            .ToDictionary(m => m.Path, m => m.Module, IgnoreCase);
        private readonly HashSet<(string Path, string? Symbol)> _seen = [];
        private bool _limited = snapshot.Truncated;
        private bool _searched;

        // The cached snapshot can outlive a deletion, edit or link replacement. Never follow a link outside the scope.
        private bool Current(StructureFile file, out string full)
        {
            full = Path.GetFullPath(file.Path, input.Scope.Root);
            if (file.ThirdParty || !CallSiteSearch.IsReadable(input.Scope, full)) return false;
            try
            {
                var info = new FileInfo(full);
                if (info.Exists && info.Length == file.Length && info.LastWriteTimeUtc == file.Modified) return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            _limited = true;
            return false;
        }

        public List<Site> Targets()
        {
            var prompt = input.Request.Prompt;
            var (paths, _) = CodeMapHeuristics.References(prompt);
            var named = (input.Files ?? []).Concat(paths).Select(p => p.Replace('\\', '/'))
                .Select(p => p.StartsWith("./", StringComparison.Ordinal) ? p[2..] : p).ToHashSet(IgnoreCase);
            var basenames = named.Where(p => !p.Contains('/') && !snapshot.Files.ContainsKey(p)).ToHashSet(IgnoreCase);
            var terms = MemoryLabels.Tokens(prompt).Except(Noise).Take(20).ToHashSet(IgnoreCase);
            if (terms.Contains("insentif")) terms.Add("incentive");
            if (terms.Contains("bulanan")) terms.Add("monthly");
            if (terms.Contains("gaji")) terms.Add("payroll");
            if (named.Count == 0 && terms.Count == 0 && _modules.Count == 0) return [];

            int Score(string value)
            {
                if (terms.Contains(value)) return 10;
                foreach (var term in terms)
                    if (value.Contains(term, StringComparison.OrdinalIgnoreCase)) return MemoryLabels.Tokens(value).Count(terms.Contains);
                return 0;
            }

            var ranked = new List<(int Score, Site Site)>();
            var visited = 0;
            foreach (var file in snapshot.Files.Values)
            {
                token.ThrowIfCancellationRequested();
                if (file.ThirdParty || named.Count > 0 && !named.Contains(file.Path) && !basenames.Contains(Path.GetFileName(file.Path))) continue;
                var mapped = _modules.TryGetValue(file.Path, out var module);
                if (++visited > MaxFiles && !mapped) { _limited = true; continue; }
                if (!CodeMapHeuristics.IsMappable(file.Path)) continue;
                var score = named.Count > 0 ? 100 : Score(Path.GetFileNameWithoutExtension(file.Path));
                // With no named files, the caller may have found the module through a registered alias.
                if (mapped) score += Math.Max(1, Score(module!));
                if (file.Outline is { } outline)
                    foreach (var type in outline.Types) score = Math.Max(score, Score(type.Name));
                var best = 0;
                Site? site = null;
                foreach (var (symbol, member) in Members(file))
                {
                    var match = Score(member.Name);
                    if (match == 0 || match < best) continue;
                    // Tied names: keep the whole file rather than invent a single target.
                    site = match == best ? null : new(file.Path, symbol, member.Line);
                    best = match;
                }
                if (score + best == 0 || named.Count == 0 && CodeMapHeuristics.Layer(file.Path) == MemoryLayer.Test) continue;
                if (!Current(file, out _)) continue;
                ranked.Add((score + best, site ?? new(file.Path, null, 0)));
            }
            if (ranked.Count == 0) return [];
            var top = ranked.Max(r => r.Score);
            var matches = ranked.Where(r => named.Count > 0 || r.Score == top).OrderByDescending(r => r.Score).ThenBy(r => r.Site.Path, IgnoreCase)
                .Take(MaxTargets).Select(r => r.Site).ToList();
            if (matches.Count < ranked.Count) _limited = true;
            foreach (var site in matches) _seen.Add((site.Path, site.Symbol));
            return matches;
        }

        private static readonly string[] Noise = ["impact", "analysis", "analyze", "analyse", "what", "affected", "dampak", "dampaknya", "terdampak", "analisis", "analisa", "apa", "saja", "jika", "kalau", "file", "fungsi", "function", "method", "class", "service", "module", "modul", "code", "kode", "perubahan", "perhitungan", "target", "fix", "delete", "remove", "hapus"];

        public async Task<List<Link>> CallersAsync(AIThreadDbContext db, List<Site> frontier, int depth)
        {
            var paths = frontier.Select(f => f.Path).Distinct(IgnoreCase).ToArray();
            var query = db.CodeFunctionCalls.AsNoTracking()
                .Where(c => c.CodeFunctionScan!.ProjectId == input.Project.ProjectId && c.CodeFunctionScan.Status == FunctionScanStatus.Done
                    && c.ResolvedPath != null && paths.Contains(c.ResolvedPath));
            if (frontier.All(f => f.Symbol is not null))
            {
                var symbols = frontier.Select(f => f.Symbol!).ToArray();
                query = query.Where(c => c.ResolvedSymbol != null && symbols.Contains(c.ResolvedSymbol));
            }
            var rows = await query.OrderBy(c => c.CodeFunctionScan!.Path).ThenBy(c => c.Line).ThenBy(c => c.ResolvedSymbol)
                .Select(c => new { Path = c.CodeFunctionScan!.Path, c.CodeFunctionScan.Symbol, c.Line, c.ResolvedPath, c.ResolvedSymbol })
                .Take(MaxLinks + 1).ToListAsync(token);
            if (rows.Count > MaxLinks) _limited = true;
            var links = new List<Link>();
            foreach (var row in rows.Take(MaxLinks))
            {
                var to = frontier.FirstOrDefault(t => IgnoreCase.Equals(t.Path, row.ResolvedPath) && (t.Symbol is null || t.Symbol == row.ResolvedSymbol));
                if (to is null || !snapshot.Files.TryGetValue(row.Path, out var file) || !Current(file, out _)) continue;
                if (!Members(file).Any(m => m.Symbol == row.Symbol && m.Member.Line <= row.Line && row.Line <= m.Member.EndLine)) continue;
                if (to.Symbol is null && row.ResolvedSymbol is { } target && snapshot.Files[to.Path].Outline is not null)
                {
                    if (!Members(snapshot.Files[to.Path]).Any(m => m.Symbol == target)) continue;
                    to = to with { Symbol = target };
                }
                if (_seen.Contains((file.Path, null)) || !_seen.Add((file.Path, row.Symbol))) continue;
                if (links.Count == MaxCallers) { _limited = true; break; }
                links.Add(new(new(file.Path, row.Symbol, row.Line), to, depth, true));
            }
            return links;
        }

        // Syntax references are only candidates, never stored as scan results. Bound work even for a cold project.
        public async Task<List<Link>> ReferencesAsync(List<Site> frontier, int depth)
        {
            _searched = true;
            var names = new Dictionary<string, Site>(StringComparer.Ordinal);
            foreach (var site in frontier)
            {
                if (site.Symbol is { } symbol) names.TryAdd(Name(symbol), site);
                else if (snapshot.Files[site.Path].Outline is { } outline)
                {
                    foreach (var type in outline.Types) names.TryAdd(type.Name, site);
                    foreach (var (member, declaration) in Members(snapshot.Files[site.Path]))
                        names.TryAdd(declaration.Name, site with { Symbol = member });
                }
            }
            // An unqualified reference to a name declared in several files cannot identify this target.
            var wanted = names.Where(n => n.Key.Length >= 3 && !snapshot.Symbols.Callables(n.Key).Any(c => !IgnoreCase.Equals(c.Path, n.Value.Path))
                && !snapshot.Symbols.Types(n.Key).Any(t => !IgnoreCase.Equals(t.Path, n.Value.Path))).Take(8).ToArray();
            if (wanted.Length < names.Count) _limited = true;
            if (wanted.Length == 0) return [];
            var links = new List<Link>();
            var remaining = 2 * 1024 * 1024L;
            var files = 0;
            foreach (var file in snapshot.Files.Values)
            {
                token.ThrowIfCancellationRequested();
                if (file.ThirdParty || file.Language is not (OutlineLanguages.CSharp or OutlineLanguages.JavaScript or OutlineLanguages.TypeScript)
                    || frontier.Any(t => IgnoreCase.Equals(t.Path, file.Path)) || _seen.Contains((file.Path, null))) continue;
                if (++files > 180) { _limited = true; break; }
                if (file.Length > 128 * 1024 || remaining < file.Length) { _limited = true; continue; }
                if (!Current(file, out var full)) continue;
                remaining -= file.Length;
                string content;
                try { content = await File.ReadAllTextAsync(full, token); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _limited = true; continue; }
                foreach (var (name, to) in wanted)
                {
                    if (!content.Contains(name, StringComparison.Ordinal)) continue;
                    var line = file.Language == OutlineLanguages.CSharp
                        ? CSharpSymbols.FindReferences(content, name).FirstOrDefault(r => !r.IsDeclaration)?.Line
                        : TreeSitterSymbols.FindCallLines(Path.GetExtension(file.Path), content, name, token)?.FirstOrDefault();
                    if (line is not > 0) continue;
                    var caller = Members(file).FirstOrDefault(m => m.Member.Line <= line && line <= m.Member.EndLine).Symbol;
                    if (_seen.Contains((file.Path, null)) || !_seen.Add((file.Path, caller))) continue;
                    if (links.Count == MaxCallers) { _limited = true; return links; }
                    links.Add(new(new(file.Path, caller, line.Value), to, depth, false));
                    break;
                }
            }
            return links;
        }

        private static string Code(string value) => "`" + value.Replace('`', '\'').Replace('\n', ' ').Replace('\r', ' ') + "`";

        private static string Location(Site site) => Code(site.Path + (site.Line > 0 ? $":{site.Line}" : "") + (site.Symbol is null ? "" : $" · {site.Symbol}"));

        public string Report(List<Site> targets, List<Link> links)
        {
            var text = new StringBuilder();
            if (targets.Count == 0)
                text.AppendLine(Lang.T("Belum ditemukan target yang cocok. File, fungsi, atau modul mana yang dimaksud?", "No matching target found. Which file, function or module should be checked?"));
            else
            {
                var sites = targets.Concat(links.Select(l => l.From)).ToList();
                var paths = sites.Select(s => s.Path).ToHashSet(IgnoreCase);
                var mapped = paths.Where(_modules.ContainsKey).Select(p => _modules[p]).ToHashSet(IgnoreCase);
                var inferred = paths.Where(p => !_modules.ContainsKey(p)).Select(CodeMapHeuristics.ModuleStem).OfType<string>().Except(mapped, IgnoreCase).ToList();
                foreach (var site in targets)
                {
                    IEnumerable<string> members = site.Symbol is null ? Members(snapshot.Files[site.Path]).Take(3).Select(m => Code(m.Symbol)) : [];
                    Row(Lang.T("Kandidat target", "Target candidate"), string.Join(" · ", members.Prepend(Location(site))), 1250);
                }
                if (mapped.Count > 0) Row(Lang.T("Modul (peta)", "Modules (map)"), string.Join(", ", mapped.Order(IgnoreCase).Select(Code)), 1450);
                if (inferred.Count > 0) Row(Lang.T("Dugaan modul dari path", "Possible modules by path"), string.Join(", ", inferred.Order(IgnoreCase).Select(Code)), 1650);
                Row(Lang.T("Kandidat uji aktif", "Candidate active tests"), Tests(paths, sites, mapped), 1850);
                foreach (var link in links)
                {
                    var level = link.Depth == 1 ? Lang.T("Langsung", "Direct") : Lang.T("Tidak langsung", "Indirect");
                    var source = link.Recorded ? Lang.T("panggilan tercatat", "recorded call") : Lang.T("kandidat referensi", "candidate reference");
                    if (link.Recorded && link.Depth == 2 && links.Any(l => !l.Recorded && l.From.Path == link.To.Path))
                        source = Lang.T("panggilan tercatat ke kandidat", "recorded call to a candidate");
                    Row($"{level} ({source})", Location(link.From) + Lang.T(" ke ", " to ") + Code(link.To.Symbol ?? link.To.Path), 2500);
                }
                if (links.Count == 0) text.AppendLine(Lang.T("Belum ditemukan pemanggil. Ini bukan bukti tidak ada dampak.", "No callers found. This does not rule out impact."));
            }
            text.AppendLine(Questions(RiskTerms(input)));
            text.Append(Lang.T("Batas: dua tingkat; hasil pindai bisa usang. Kemiripan nama bukan bukti dependensi.", "Limits: two levels; scans may be stale. Name matches do not prove a dependency."));
            if (_searched) text.Append(Lang.T(" Pencarian referensi terbatas pada C#/JS/TS.", " Reference search covers C#/JS/TS only."));
            if (_limited) text.Append(Lang.T(" Sebagian hasil atau file dilewati.", " Some results or files were omitted."));
            return text.ToString();

            void Row(string label, string value, int budget)
            {
                if (text.Length + label.Length + value.Length + 8 > budget) { _limited = true; return; }
                text.Append("- ").Append(label).Append(": ").AppendLine(value);
            }
        }

        private string Tests(HashSet<string> paths, List<Site> sites, HashSet<string> modules)
        {
            var tests = input.UnitTests is { } session && session.Project.Key == input.Project.Key ? session.Tests : input.ImpactTests;
            if (tests is null || string.IsNullOrEmpty(input.Project.Key))
                return Lang.T("Katalog tidak tersedia.", "Catalog unavailable.");
            var symbols = sites.Select(s => s.Symbol).OfType<string>().ToHashSet(IgnoreCase);
            foreach (var path in sites.Where(s => s.Symbol is null).Select(s => s.Path))
                foreach (var member in Members(snapshot.Files[path])) symbols.Add(member.Symbol);
            var names = symbols.Select(Name).ToHashSet(IgnoreCase);
            bool MatchesFile(string path)
            {
                path = path.Replace('\\', '/');
                return paths.Contains(path.StartsWith("./", StringComparison.Ordinal) ? path[2..] : path);
            }
            var numbers = tests.Where(t => t.State == UnitTestState.Active && t.ProjectKey == input.Project.Key && (MatchesFile(t.TestFile)
                || UnitTestText.Lines(t.TargetFiles).Any(MatchesFile)
                || UnitTestText.Lines(t.TargetSymbols).Any(s => symbols.Contains(s) || names.Contains(s)) || (t.Module is not null && modules.Contains(t.Module))))
                .Select(t => t.Number).Distinct().Order().Take(13).ToList();
            if (numbers.Count > 12) _limited = true;
            return numbers.Count == 0 ? Lang.T("Belum ada yang cocok.", "No matches.") : string.Join(", ", numbers.Take(12).Select(UnitTestCase.FormatNumber));
        }
    }

    private static string Questions(string prompt)
    {
        var questions = new List<string>();
        if (Money.IsMatch(prompt)) questions.Add(Lang.T("Kapan aturan berlaku? Apakah periode yang sudah ditutup ikut dihitung ulang? Uji pembulatan dan nilai tepat di ambang target.", "When does the rule take effect? Should closed periods be recalculated? Test rounding and values at the target threshold."));
        if (Data.IsMatch(prompt)) questions.Add(Lang.T("Baris mana yang berubah? Pastikan cadangan dan uji pemulihan sebelum migrasi atau penghapusan.", "Which rows change? Confirm backups and test recovery before migration or deletion."));
        if (Security.IsMatch(prompt)) questions.Add(Lang.T("Peran mana yang diizinkan? Uji akses yang diizinkan dan ditolak.", "Which roles are allowed? Test both allowed and denied access."));
        if (Contract.IsMatch(prompt) || Multiple.IsMatch(prompt)) questions.Add(Lang.T("Klien dan modul mana yang perlu tetap kompatibel? Uji kontrak lama dan baru.", "Which clients and modules must stay compatible? Test old and new contracts."));
        if (questions.Count == 0) questions.Add(Lang.T("Perilaku lama apa yang wajib dipertahankan? Periksa pemanggil dinamis dan uji regresi.", "Which behavior must be preserved? Check dynamic callers and regression tests."));
        return Lang.T("Perlu dipastikan: ", "To clarify: ") + string.Join(" ", questions);
    }
}
