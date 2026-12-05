using System;
using System.Collections.Generic;
using System.Linq;

namespace SoD2MapViewer
{
    public sealed record L10nKeyAuditResult(
        IReadOnlyList<string> MissingInDe,
        IReadOnlyList<string> MissingInEn,
        IReadOnlyList<string> UnusedKeys);

    public static class L10nKeyAudit
    {
        public static L10nKeyAuditResult Evaluate(
            IReadOnlyDictionary<string, string>? de,
            IReadOnlyDictionary<string, string>? en,
            IReadOnlyList<string>? usedKeys)
        {
            var deKeys = de?.Keys ?? Array.Empty<string>();
            var enKeys = en?.Keys ?? Array.Empty<string>();

            var deSet = new HashSet<string>(deKeys.Where(k => k is not null), StringComparer.Ordinal);
            var enSet = new HashSet<string>(enKeys.Where(k => k is not null), StringComparer.Ordinal);

            var used = (usedKeys ?? Array.Empty<string>())
                .Where(k => k is not null)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(k => k, StringComparer.Ordinal)
                .ToArray();

            var usedSet = new HashSet<string>(used, StringComparer.Ordinal);

            var missingInDe = used.Where(k => !deSet.Contains(k)).ToArray();
            var missingInEn = used.Where(k => !enSet.Contains(k)).ToArray();

            var unused = deSet
                .Union(enSet, StringComparer.Ordinal)
                .Where(k => !usedSet.Contains(k))
                .OrderBy(k => k, StringComparer.Ordinal)
                .ToArray();

            return new L10nKeyAuditResult(missingInDe, missingInEn, unused);
        }
    }
}
