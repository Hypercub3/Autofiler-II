namespace Autofiler.Core.Services;

public static class ModelFilter
{
    public static bool Matches(string? modelName, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return true;

        if (string.IsNullOrEmpty(modelName))
            return false;

        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var term in terms)
        {
            if (modelName.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0)
                return false;
        }

        return true;
    }

    public static List<string> Filter(IEnumerable<string> models, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return models.ToList();

        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0)
            return models.ToList();

        return models
            .Where(m => !string.IsNullOrEmpty(m) &&
                        terms.All(t => m.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0))
            .ToList();
    }
}
