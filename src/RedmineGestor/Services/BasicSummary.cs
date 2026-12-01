using System.Text.RegularExpressions;

namespace RedmineGestor.Services;

/// <summary>
/// Resumen sin inteligencia artificial: elige las frases del documento que más repiten sus palabras importantes y las
/// muestra en el orden en que aparecen. No reescribe ni interpreta; sirve para orientarse cuando no hay Claude. Todo
/// ocurre en la PC: el texto no se envía a ningún lado.
/// </summary>
public static class BasicSummary
{
    private static readonly HashSet<string> Common = new(StringComparer.Ordinal)
    {
        "para", "como", "pero", "porque", "cuando", "donde", "desde", "hasta", "entre", "sobre", "este", "esta", "estos",
        "estas", "esos", "esas", "aquel", "cada", "todo", "toda", "todos", "todas", "otro", "otra", "otros", "otras",
        "puede", "pueden", "debe", "deben", "debera", "deberá", "sera", "será", "serán", "tiene", "tienen", "solo", "sólo",
        "también", "tambien", "además", "ademas", "según", "segun", "mismo", "misma", "dicho", "dicha", "forma", "parte",
        "with", "that", "this", "from", "have", "will",
    };

    public static string Make(string text, string length)
    {
        int wanted = length switch { "compacto" => 3, "medio" => 6, _ => 12 };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sentences = Regex.Split(text, @"(?<=[.!?])\s+|[\r\n\t]+")
            .Select(s => Regex.Replace(s, @"\s{2,}", " ").Trim())
            .Select(s => Regex.Replace(s, @"^[•·▪●\-–*\s]+", "")) // la viñeta la pone el resumen
            .Where(s => s.Length is >= 40 and <= 400 && Words(s).Count >= 5 && seen.Add(s))
            .ToList();
        if (sentences.Count == 0) throw new InvalidOperationException("El documento no tiene frases suficientes para un resumen básico.");

        var frequency = sentences.SelectMany(Words).GroupBy(w => w).ToDictionary(g => g.Key, g => g.Count());
        var chosen = sentences
            .Select((sentence, index) =>
            {
                var words = Words(sentence);
                double score = words.Distinct().Sum(w => frequency[w]) / Math.Sqrt(words.Count);
                if (index < Math.Max(3, sentences.Count / 10)) score *= 1.3; // el comienzo suele decir de qué trata
                return (sentence, index, score);
            })
            .OrderByDescending(s => s.score).Take(wanted).OrderBy(s => s.index)
            .Select(s => s.sentence);

        var body = length == "compacto" ? string.Join(" ", chosen) : string.Join("\n", chosen.Select(s => "• " + s));
        return "Resumen básico, sin IA: son frases tomadas del propio documento.\n\n" + body;
    }

    private static List<string> Words(string sentence)
        => Regex.Matches(sentence.ToLowerInvariant(), @"\p{L}{4,}").Select(m => m.Value).Where(w => !Common.Contains(w)).ToList();
}
