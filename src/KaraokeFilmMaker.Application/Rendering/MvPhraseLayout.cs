using System.Globalization;
using KaraokeFilmMaker.Domain.Lyrics;

namespace KaraokeFilmMaker.Application.Rendering;

public static class MvPhraseLayout
{
    // Offsets stay in the original lyric so ruby and timing can follow the same words.
    public static IReadOnlyList<TextRange> Split(string text, IReadOnlyList<RubyGroup> groups, Random random, int variation)
    {
        var starts = StringInfo.ParseCombiningCharacters(text);
        var candidates = new List<(int Index, double Preference)>();
        for (int i = 1; i < starts.Length; i++)
        {
            int offset = starts[i];
            char left = text[offset - 1], right = text[offset];
            if (char.IsWhiteSpace(right) || char.IsPunctuation(right) || IsWord(left) && IsWord(right)) continue;
            // An aggregate reading covering an entire sentence is not a word boundary.
            if (groups.Any(g => g.Annotation.Length > 0 && (g.Range.Length < text.Length || g.Range.Length <= 5
                || g.Text.All(IsHan)) && g.Range.Start < offset && offset < g.Range.EndExclusive)) continue;
            double preference = char.IsWhiteSpace(left) || char.IsPunctuation(left) ? 3.5 :
                left is 'は' or 'を' or 'が' or 'に' or 'へ' or 'で' ? 2 :
                left is 'の' or 'と' ? .4 : IsKana(left) && IsKana(right) ? -2 : IsHan(left) && IsHan(right) ? -4 : 0;
            candidates.Add((i, preference));
        }
        (int minCount, int maxCount) = starts.Length switch { < 4 => (1, 1), < 7 => (1, 2), < 12 => (2, 3), _ => (2, 4) };
        maxCount = Math.Min(maxCount, candidates.Count + 1);
        minCount = Math.Min(minCount, maxCount);
        int count = minCount + variation % (maxCount - minCount + 1);
        var cuts = new List<int> { 0 };
        int first = 0, previousIndex = 0;
        for (int part = 1; part < count; part++)
        {
            int best = first;
            double min = double.PositiveInfinity;
            double idealLength = (starts.Length - previousIndex) / (double)(count - part + 1);
            double target = previousIndex + idealLength * (.72 + .56 * random.NextDouble());
            // Reserve one legal cut for each remaining row.
            for (int i = first; i <= candidates.Count - (count - part); i++)
            {
                var candidate = candidates[i];
                double cost = Math.Abs(candidate.Index - target) - candidate.Preference + random.NextDouble() * 1.6;
                if (candidate.Index == previousIndex + 1 || candidate.Index == starts.Length - 1) cost += 3;
                if (cost < min) { min = cost; best = i; }
            }
            previousIndex = candidates[best].Index;
            cuts.Add(starts[previousIndex]);
            first = best + 1;
        }
        cuts.Add(text.Length);
        List<TextRange> result = [];
        for (int i = 1; i < cuts.Count; i++)
        {
            int start = cuts[i - 1], end = cuts[i];
            while (start < end && char.IsWhiteSpace(text[start])) start++;
            while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
            if (end > start) result.Add(new(start, end - start));
        }
        return result;
    }

    private static bool IsWord(char c) => (c < 0x300 && char.IsLetterOrDigit(c)) || c is '\'' or '’' or '-';
    private static bool IsKana(char c) => c is >= 'ぁ' and <= 'ヿ';
    private static bool IsHan(char c) => c is >= '\u3400' and <= '\u9fff';
}
