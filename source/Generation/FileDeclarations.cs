#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using AlephMapper.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AlephMapper.Generation;

/// <summary>The types that a file declares, and the names that its code mentions.</summary>
internal sealed class FileDeclarations
{
    private static readonly ConditionalWeakTable<SyntaxTree, FileDeclarations> Files = new();

    // The compiler or the generator uses members with these names although the code does not mention them.
    internal static readonly HashSet<string> ImplicitlyUsedNames =
    [
        "Add", "Cast", "Count", "Current", "Deconstruct", "Dispose", "DisposeAsync", "Equals", "GetAsyncEnumerator", "GetAwaiter", "GetEnumerator",
        "GetHashCode", "GetPinnableReference", "GetResult", "GroupBy", "GroupJoin", "IsCompleted", "Join", "Length", "MoveNext", "MoveNextAsync",
        "OnCompleted", "OrderBy", "OrderByDescending", "Select", "SelectMany", "Slice", "ThenBy", "ThenByDescending", "ToString", "Where"
    ];

    private readonly CompilationUnitSyntax _root;
    private readonly Lazy<string[]> _names;
    private readonly Lazy<string[]> _headerNames;

    private FileDeclarations(SyntaxTree tree)
    {
        _root = (CompilationUnitSyntax)tree.GetRoot();
        _names = new(() => GetNames(_root.DescendantTokens(), all: true));
        _headerNames = new(() => GetNames(GetHeader().SelectMany(static node => node.DescendantTokens())));
        AddTypes(_root.Members, "", null);
        GlobalUsingNames = GetNames(_root.Usings.Where(static directive => directive.GlobalKeyword.RawKind != 0)
            .SelectMany(static directive => directive.DescendantTokens()));
    }

    public List<TypeDeclaration> Types { get; } = [];
    public string[] GlobalUsingNames { get; }

    /// <summary>All names in the file, including the bodies and strings such as the names of ignored members.</summary>
    public string[] Names => _names.Value;

    /// <summary>The names in the using directives and namespaces of the file.</summary>
    public string[] HeaderNames => _headerNames.Value;

    public static FileDeclarations Get(SyntaxTree tree) => Files.GetValue(tree, static key => new FileDeclarations(key));

    /// <summary>
    /// Adds everything that is declared differently in the other version of the file.
    /// Returns false if the difference can change the meaning of any code.
    /// </summary>
    public bool TryAddChanges(FileDeclarations other, List<ChangedDeclaration> changes)
    {
        if (GetNullableContext() is not { } context || context != other.GetNullableContext() ||
            GetHeaderText() != other.GetHeaderText()) return false;
        if (_root.Members.Any(SyntaxKind.GlobalStatement) != other._root.Members.Any(SyntaxKind.GlobalStatement)) changes.Add(new(["Program"], [], null));

        var before = GetTypesByKey();
        var after = other.GetTypesByKey();
        foreach (var key in before.Keys.Union(after.Keys))
        {
            before.TryGetValue(key, out var first);
            after.TryGetValue(key, out var second);
            if (first is not null && second is not null)
            {
                if (SyntaxFactory.AreEquivalent(first.GetOwnSyntax(), second.GetOwnSyntax(), topLevel: true)) continue;
                if (first.GetChangedMembers(second) is { } members)
                {
                    // Code uses an extension member without the name of its type.
                    var extensions = members.Where(name => first.ExtensionNames.Contains(name) || second.ExtensionNames.Contains(name)).ToArray();
                    if (extensions.Length > 0) changes.Add(new(extensions, [], null));
                    // A mapper must not repeat any member of its other parts.
                    changes.Add(new([.. first.LookupNames, .. second.LookupNames], first.ContainerNames, members));
                    if (first.IsPartial) changes.Add(new([first.Name], first.ContainerNames, null));
                    continue;
                }
            }

            foreach (var type in new[] { first, second })
            {
                if (type is null) continue;
                // The compiler itself uses types from these namespaces.
                if (type.Path.StartsWith("System.", StringComparison.Ordinal) || type.Path.StartsWith("Microsoft.", StringComparison.Ordinal) ||
                    type.HasOperatorExtension || type.ExtensionNames.Any(ImplicitlyUsedNames.Contains)) return false;
                changes.Add(new(type.LookupNames.ToArray(), type.ContainerNames, null));
            }
        }

        return true;
    }

    private Dictionary<string, TypeDeclaration> GetTypesByKey()
    {
        var types = new Dictionary<string, TypeDeclaration>();
        foreach (var type in Types)
        {
            var part = 0;
            while (types.ContainsKey(type.Path + "#" + part)) part++;
            types.Add(type.Path + "#" + part, type);
        }

        return types;
    }

    private void AddTypes(SyntaxList<MemberDeclarationSyntax> members, string path, TypeDeclaration? container)
    {
        foreach (var member in members)
        {
            if (member is BaseNamespaceDeclarationSyntax @namespace)
            {
                AddTypes(@namespace.Members, path + @namespace.Name.WithoutTrivia() + ".", null);
                continue;
            }

            if (!TypeDeclaration.IsType(member)) continue;
            var type = new TypeDeclaration(this, member, path, container);
            Types.Add(type);
            if (member is TypeDeclarationSyntax declaration) AddTypes(declaration.Members, type.Path + ".", type);
        }
    }

    private IEnumerable<SyntaxNode> GetHeader()
    {
        foreach (var node in _root.Externs) yield return node;
        foreach (var node in _root.Usings) yield return node;
        foreach (var node in _root.AttributeLists) yield return node;
        foreach (var @namespace in _root.DescendantNodes(static node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
                     .OfType<BaseNamespaceDeclarationSyntax>())
        {
            yield return @namespace.Name;
            foreach (var node in @namespace.Externs) yield return node;
            foreach (var node in @namespace.Usings) yield return node;
        }
    }

    private string GetHeaderText() => string.Join("\n", GetHeader().Select(static node => node.ToString()));

    // A directive changes the meaning of the declarations after it. Only the usual one at the start of a file is compared.
    private string? GetNullableContext()
    {
        if (!_root.ContainsDirectives) return "";
        var first = _root.GetFirstToken(includeZeroWidth: true);
        var context = new StringBuilder();
        for (var directive = _root.GetFirstDirective(); directive is not null; directive = directive.GetNextDirective())
        {
            if (directive is not NullableDirectiveTriviaSyntax nullable) continue;
            if (nullable.ParentTrivia.Token != first) return null;
            context.Append(nullable.SettingToken.ValueText).Append(' ').Append(nullable.TargetToken.ValueText).Append(';');
        }

        return context.ToString();
    }

    /// <summary>Returns the names that the code refers to, or all names including the declared ones and those in strings.</summary>
    internal static string[] GetNames(IEnumerable<SyntaxToken> tokens, bool all = false)
    {
        var names = new HashSet<string>();
        foreach (var token in tokens)
        {
            if (token.IsKind(SyntaxKind.IdentifierToken))
            {
                if (all || token.Parent is SimpleNameSyntax) names.Add(token.ValueText);
            }
            else if (all && token.IsKind(SyntaxKind.StringLiteralToken))
            {
                names.UnionWith(token.ValueText.Split(' ', '.', ','));
            }
        }

        return names.ToArray();
    }
}

/// <summary>
/// A type that is declared differently. Code is affected if it mentions one of the names, all containing types, and one
/// of the members, unless the change affects code that uses the type without a changed member.
/// </summary>
internal sealed class ChangedDeclaration(string[] names, string[] containers, HashSet<string>? members)
{
    public string[] Names { get; } = names;

    public bool Affects(HashSet<string> mentioned) =>
        Names.Any(mentioned.Contains) && containers.All(mentioned.Contains) && members?.Overlaps(mentioned) != false;
}

/// <summary>One declaration of a type, without its nested types.</summary>
internal sealed class TypeDeclaration
{
    private readonly MemberDeclarationSyntax _syntax;
    private readonly Lazy<string[]> _names;

    public TypeDeclaration(FileDeclarations file, MemberDeclarationSyntax syntax, string path, TypeDeclaration? container)
    {
        File = file;
        _syntax = syntax;
        ContainerNames = container is null ? [] : [container.Name, .. container.ContainerNames];
        _names = new(GetMentionedNames);
        var (name, arity) = syntax switch
        {
            TypeDeclarationSyntax type => (type.Identifier.ValueText, type.TypeParameterList?.Parameters.Count ?? 0),
            DelegateDeclarationSyntax @delegate => (@delegate.Identifier.ValueText, @delegate.TypeParameterList?.Parameters.Count ?? 0),
            _ => (((BaseTypeDeclarationSyntax)syntax).Identifier.ValueText, 0)
        };
        Name = name;
        Path = path + name + "`" + arity;
        if (syntax is ClassDeclarationSyntax @class) AddExtensions(@class);
    }

    public FileDeclarations File { get; }
    public string Name { get; }

    /// <summary>The names of the containing types. Code that uses a nested type mentions them, or is inside of them.</summary>
    public string[] ContainerNames { get; }

    /// <summary>The name with the namespace and the containing types.</summary>
    public string Path { get; }

    public bool IsPartial => _syntax.Modifiers.Any(SyntaxKind.PartialKeyword);

    /// <summary>The extension members, which code can use without the name of the type.</summary>
    public List<string> ExtensionNames { get; } = [];
    public bool HasOperatorExtension { get; private set; }

    /// <summary>The names in the declaration, but not in the bodies.</summary>
    public string[] Names => _names.Value;

    /// <summary>The names with which code can refer to the type or to its extension members.</summary>
    public IEnumerable<string> LookupNames
    {
        get
        {
            yield return Name;
            if (Name.Length > 9 && Name.EndsWith("Attribute", StringComparison.Ordinal)) yield return Name.Substring(0, Name.Length - 9);
            foreach (var name in ExtensionNames) yield return name;
        }
    }

    public static bool IsType(MemberDeclarationSyntax member) =>
        member is (BaseTypeDeclarationSyntax or DelegateDeclarationSyntax) && !RoslynCompatibility.IsExtensionBlock(member);

    /// <summary>
    /// Returns the names of the changed members, or null if the change can affect code that uses the type without them,
    /// as a constructor or a required property does.
    /// </summary>
    public HashSet<string>? GetChangedMembers(TypeDeclaration other)
    {
        if (_syntax is not TypeDeclarationSyntax first || other._syntax is not TypeDeclarationSyntax second ||
            !IsOrdinaryClass(first) || !IsOrdinaryClass(second) ||
            !SyntaxFactory.AreEquivalent(first.WithMembers(default), second.WithMembers(default), topLevel: true) ||
            HasAttributes(first) != HasAttributes(second) ||
            !first.Modifiers.Any(SyntaxKind.StaticKeyword) && Math.Min(CountProperties(first), 2) != Math.Min(CountProperties(second), 2)) return null;

        var changed = new HashSet<string>();
        var before = first.Members.Where(IsOwnMember).ToLookup(GetMemberName);
        var after = second.Members.Where(IsOwnMember).ToLookup(GetMemberName);
        foreach (var name in before.Select(static group => group.Key).Union(after.Select(static group => group.Key)))
        {
            if (SyntaxFactory.AreEquivalent(SyntaxFactory.List(before[name]), SyntaxFactory.List(after[name]), topLevel: true)) continue;
            if (name.Length == 0 || FileDeclarations.ImplicitlyUsedNames.Contains(name) || before[name].Concat(after[name]).Any(IsRequired)) return null;
            changed.Add(name);
        }

        return changed;
    }

    // The parameters of a record declare members.
    private static bool IsOrdinaryClass(TypeDeclarationSyntax type) =>
        (type is ClassDeclarationSyntax || type.IsKind(SyntaxKind.RecordDeclaration)) && type.ParameterList is null;

    // A type is a mapper if any of its methods has an attribute for it.
    private static bool HasAttributes(TypeDeclarationSyntax type) => type.Members.Any(static member =>
        IsOwnMember(member) && member is not (PropertyDeclarationSyntax or FieldDeclarationSyntax) && member.AttributeLists.Count > 0);

    // A warning about a helper that receives a whole object depends on whether it has more than one public property.
    private static int CountProperties(TypeDeclarationSyntax type) => type.Members.OfType<PropertyDeclarationSyntax>().Count(static property =>
        property.Modifiers.Any(SyntaxKind.PublicKeyword) && !property.Modifiers.Any(SyntaxKind.StaticKeyword) &&
        (property.ExpressionBody is not null || property.AccessorList?.Accessors.Any(SyntaxKind.GetAccessorDeclaration) == true));

    private static bool IsOwnMember(MemberDeclarationSyntax member) => !IsType(member) && member is not IncompleteMemberSyntax;

    private static bool IsRequired(MemberDeclarationSyntax member) => member.Modifiers.Any(SyntaxKind.RequiredKeyword);

    // The empty name stands for members that code uses without a name, such as constructors and operators.
    private static string GetMemberName(MemberDeclarationSyntax member) => member switch
    {
        MethodDeclarationSyntax { ExplicitInterfaceSpecifier: null } method => method.Identifier.ValueText,
        PropertyDeclarationSyntax { ExplicitInterfaceSpecifier: null } property => property.Identifier.ValueText,
        FieldDeclarationSyntax { Declaration.Variables: { Count: 1 } variables } => variables[0].Identifier.ValueText,
        _ => ""
    };

    public SyntaxNode GetOwnSyntax() => _syntax is TypeDeclarationSyntax type && type.Members.Any(IsType)
        ? type.WithMembers(SyntaxFactory.List(type.Members.Where(static member => !IsType(member))))
        : _syntax;

    private void AddExtensions(ClassDeclarationSyntax type)
    {
        foreach (var member in type.Members)
            if (member is MethodDeclarationSyntax method && method.ParameterList.Parameters.FirstOrDefault() is { } parameter &&
                parameter.Modifiers.Any(SyntaxKind.ThisKeyword))
                ExtensionNames.Add(method.Identifier.ValueText);

        foreach (var member in RoslynCompatibility.GetExtensionMembers(type))
        {
            if (member is MethodDeclarationSyntax method) ExtensionNames.Add(method.Identifier.ValueText);
            else if (member is PropertyDeclarationSyntax property) ExtensionNames.Add(property.Identifier.ValueText);
            else HasOperatorExtension = true;
        }
    }

    private string[] GetMentionedNames()
    {
        var tokens = _syntax.DescendantTokens(node =>
            node == _syntax || node is not (BlockSyntax or ArrowExpressionClauseSyntax) && !(node is MemberDeclarationSyntax member && IsType(member)));
        return FileDeclarations.GetNames(tokens).Concat(File.HeaderNames).Distinct().ToArray();
    }
}
