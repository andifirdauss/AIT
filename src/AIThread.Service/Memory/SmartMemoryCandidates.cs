using System.Globalization;
using System.Text.RegularExpressions;
using AIThread.Common.DTOs;

namespace AIThread.Service.Memory;

// Compare claims, not just labels. These are suggestions for a reader, never automatic changes.
internal static partial class SmartMemoryCandidates
{
    private sealed record Claim(Guid Id, string Text, HashSet<string> Terms, string[] Values, bool Negative);

    [GeneratedRegex(@"(?:rp\.?\s*)?[0-9]+(?:[.,][0-9]+)*(?:\s*(?:juta|million|jt|ribu|thousand|miliar|billion)\b|%)?|[\p{L}]+|>=|<=|>|<", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    [GeneratedRegex(@"(?:\r?\n|[.!?;]\s+)+")]
    private static partial Regex Sentences();

    [GeneratedRegex(@"^\s*(?:[-*]|\d+[.)]\s)\s*")]
    private static partial Regex ListPrefix();

    private static string Number(string raw)
    {
        var amount = raw.Replace(" ", "").Replace("rp", "").TrimStart('.');
        var end = amount.Length;
        while (end > 0 && !char.IsDigit(amount[end - 1])) end--;
        var digits = amount[..end];
        var suffix = amount[digits.Length..];
        var multiplier = suffix switch
        {
            "juta" or "jt" or "million" => 1000000m,
            "miliar" or "billion" => 1000000000m,
            "ribu" or "thousand" => 1000m,
            _ => 1m
        };
        var separator = Math.Max(digits.LastIndexOf(','), digits.LastIndexOf('.'));
        if (separator >= 0)
        {
            var whole = digits[..separator].Replace(".", "").Replace(",", "");
            digits = whole + (digits.Length - separator == 4 && whole != "0" ? "" : ".") + digits[(separator + 1)..];
        }
        return decimal.TryParse(digits, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) && n <= decimal.MaxValue / multiplier
            ? (n * multiplier).ToString("G29", CultureInfo.InvariantCulture) + (suffix == "%" ? "%" : "") : raw;
    }

    private static Claim Parse(Guid id, string text)
    {
        var terms = new HashSet<string>(StringComparer.Ordinal);
        var values = new List<string>();
        var negative = false;
        foreach (Match match in Words().Matches(ListPrefix().Replace(text.ToLowerInvariant(), "")))
        {
            var word = match.Value;
            if (char.IsDigit(word[0]) || word.StartsWith("rp", StringComparison.Ordinal) && word.Any(char.IsDigit))
            {
                values.Add(Number(word));
                continue;
            }
            switch (word)
            {
                case "not" or "never" or "no" or "tidak" or "tak" or "bukan" or "jangan" or "tanpa" or "without":
                    negative = !negative;
                    continue;
                case "cannot" or "forbidden" or "prohibited" or "denied" or "dilarang" or "ditolak" or "disallowed" or "disabled" or "nonaktif":
                    negative = !negative;
                    break;
            }
            var canonical = word switch
            {
                "the" or "a" or "an" or "to" or "from" or "by" or "is" or "are" or "be" or "for" or "of" or "on" or "in" or "does" or "do" or "with"
                    or "di" or "oleh" or "dari" or "untuk" or "yang" or "dengan" or "adalah" or "setiap" or "semua" or "all" => null,
                "approve" or "approved" or "approves" or "approval" or "persetujuan" or "disetujui" or "menyetujui" => "approval",
                "manajer" or "manager" => "manager",
                "transaction" or "transactions" or "transaksi" => "transaction",
                "user" or "users" or "pengguna" => "user",
                "order" or "orders" or "pesanan" => "order",
                "invoice" or "invoices" or "tagihan" or "faktur" => "invoice",
                "password" or "sandi" => "password",
                "payment" or "payments" or "pembayaran" => "payment",
                "delete" or "deleting" or "deleted" or "hapus" or "menghapus" or "dihapus" => "delete",
                "can" or "may" or "cannot" or "allowed" or "allow" or "allows" or "permitted" or "boleh" or "dapat" or "bisa" or "diizinkan" or "diperbolehkan"
                    or "forbidden" or "prohibited" or "denied" or "dilarang" or "ditolak" or "disallowed" or "disabled" or "nonaktif" or "enabled" or "aktif" => "allowed",
                "wajib" or "harus" or "memerlukan" or "perlu" or "membutuhkan" or "dibutuhkan" or "diperlukan" or "requires" or "require" or "required" or "must" or "needs" or "mandatory" => "required",
                "over" or "above" or "atas" or "melebihi" or ">" => ">",
                "under" or "below" or "bawah" or "<" => "<",
                "minimum" or "minimal" or "min" => "min",
                "maximum" or "maksimal" or "max" => "max",
                "days" or "day" or "hari" => "day",
                "hours" or "hour" or "jam" => "hour",
                "minutes" or "minute" or "menit" => "minute",
                "characters" or "character" or "karakter" => "character",
                _ => word
            };
            if (canonical is null) continue;
            terms.Add(canonical);
        }
        return new Claim(id, text, terms, values.ToArray(), negative);
    }

    public static IReadOnlyList<MemoryCandidate> Find(IReadOnlyList<MemoryAssessment> items, CancellationToken cancellationToken)
    {
        var pairs = new Dictionary<(Guid, Guid), MemoryCandidate>();
        foreach (var group in items.Where(a => a.Evidence.RetiredAt is null).GroupBy(a => (a.Item.Module?.ToUpperInvariant(), a.Item.Area?.ToUpperInvariant())))
        {
            var index = new Dictionary<string, List<Claim>>(StringComparer.Ordinal);
            // A repeated claim only needs one representative in the postings. Every copy still gets a review pair.
            var representatives = new HashSet<string>(StringComparer.Ordinal);
            foreach (var assessment in group)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = assessment.Item;
                foreach (var sentence in Sentences().Split(item.Description))
                {
                    var text = sentence.Trim();
                    if (text.Length == 0 || text.StartsWith("**") && text.EndsWith("**") || text.StartsWith("- `") || text.StartsWith("### ") && text.Contains('—')) continue;
                    if (text.StartsWith("**Fitur:** ") || text.StartsWith("**Feature:** ")) text = text[(text.IndexOf(' ') + 1)..];
                    if (text.TrimEnd('.') is "Belum diuji" or "Not tested" or "Belum terverifikasi sepenuhnya" or "Not fully verified" ||
                        text.StartsWith("Cuplikan dari ", StringComparison.Ordinal) || text.StartsWith("Excerpts from ", StringComparison.Ordinal)) continue;
                    var claim = Parse(item.Id, text);
                    if (claim.Terms.Count < 2 && (claim.Terms.Count == 0 || claim.Values.Length == 0)) continue;
                    // A high-overlap pair must share a token in this prefix. Start with the rarest postings.
                    var visited = new HashSet<Claim>(ReferenceEqualityComparer.Instance);
                    foreach (var term in claim.Terms.OrderBy(t => index.GetValueOrDefault(t)?.Count ?? 0).Take(1 + claim.Terms.Count / 3))
                    {
                        if (!index.TryGetValue(term, out var others)) continue;
                        foreach (var previous in others)
                        {
                            if (previous.Id == item.Id || !visited.Add(previous)) continue;
                            if (previous.Terms.Count * 3 < claim.Terms.Count * 2 || claim.Terms.Count * 3 < previous.Terms.Count * 2) continue;
                            var common = previous.Terms.Count(claim.Terms.Contains);
                            if (common < 2 && (common == 0 || previous.Values.Length == 0 || claim.Values.Length == 0)) continue;
                            var similarity = (double)common / (claim.Terms.Count + previous.Terms.Count - common);
                            if (similarity < 2d / 3) continue;
                            if (previous.Terms.Contains(">") && claim.Terms.Contains("<") || previous.Terms.Contains("<") && claim.Terms.Contains(">") ||
                                previous.Terms.Contains("min") && claim.Terms.Contains("max") || previous.Terms.Contains("max") && claim.Terms.Contains("min")) continue;
                            // A changed subject, unit or condition is not evidence that two otherwise similar rules disagree.
                            if (common < previous.Terms.Count && common < claim.Terms.Count) continue;
                            var reason = previous.Negative != claim.Negative ? "polarity"
                                : previous.Values.SequenceEqual(claim.Values) ? "duplicate"
                                : previous.Values.Length == claim.Values.Length ? "numeric" : null;
                            if (reason is null) continue;
                            var key = (previous.Id, item.Id);
                            if (pairs.TryGetValue(key, out var old) && (old.Reason != "duplicate" && reason == "duplicate" ||
                                (old.Reason == "duplicate") == (reason == "duplicate") && old.Similarity >= similarity)) continue;
                            pairs[key] = new MemoryCandidate(previous.Id, item.Id, reason, similarity, previous.Text, claim.Text);
                        }
                    }
                    var signature = string.Join(' ', claim.Terms.Order(StringComparer.Ordinal)) + ":" + claim.Negative + ":" + string.Join(' ', claim.Values);
                    if (!representatives.Add(signature)) continue;
                    foreach (var term in claim.Terms)
                    {
                        if (!index.TryGetValue(term, out var postings)) index.Add(term, postings = []);
                        postings.Add(claim);
                    }
                }
            }
        }
        return pairs.Values.OrderBy(p => p.Reason == "duplicate").ThenByDescending(p => p.Similarity).ToList();
    }
}
