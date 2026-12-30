namespace AlephMapper.Generation;

/// <summary>Resolves the <c>Name</c> of <c>[Projectable]</c> and <c>[Adapt]</c>, where <c>{0}</c> is the name of the mapping.</summary>
internal static class GeneratedName
{
    public const string DefaultExpression = "{0}Expression";

    private const string Placeholder = "{0}";

    public static bool HasPlaceholder(string name) => name.Contains(Placeholder);

    // Other braces are kept, so a mistake in the placeholder is reported as an invalid name.
    public static string Resolve(string name, string mappingName) => name.Replace(Placeholder, mappingName);
}
