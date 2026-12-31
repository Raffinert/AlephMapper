#nullable enable

using AlephMapper.Helpers;
using AlephMapper.Models;
using AlephMapper.SyntaxRewriters;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace AlephMapper.Generation;

internal static class MappingAnalysisFactory
{
    public static MappingAnalysis? Create(
        SemanticModel semanticModel,
        MethodDeclarationSyntax methodDeclaration,
        CancellationToken cancellationToken)
    {
        if (MapperDeclarationValidator.AsMapperDeclaration(methodDeclaration.Parent) is null ||
            semanticModel.GetDeclaredSymbol(methodDeclaration, cancellationToken) is not
                { IsStatic: true, Parameters.Length: > 0, ContainingType: { } classSymbol } methodSymbol ||
            IsServerFunction(methodSymbol))
        {
            return null;
        }

        var body = ExtractBody(methodDeclaration);
        // A helper that only throws is a marker that a LINQ provider replaces, so it must stay a call.
        if (body is null || (body is ThrowExpressionSyntax && !IsMarked(methodSymbol)))
        {
            return null;
        }

        return new MappingAnalysis(
            classSymbol,
            methodSymbol,
            methodSymbol.Name,
            methodSymbol.Parameters,
            methodSymbol.ReturnType,
            body,
            semanticModel,
            HasAttribute(classSymbol, methodSymbol, typeof(ProjectableAttribute).FullName),
            HasAttribute(classSymbol, methodSymbol, typeof(UpdatableAttribute).FullName),
            GetNullStrategy(methodSymbol) ?? GetNullStrategy(classSymbol) ?? NullConditionalRewrite.Auto,
            GetProjectionName(methodSymbol, classSymbol, methodSymbol.Parameters[0].Type, methodSymbol.ReturnType),
            GetCollectionPropertiesPolicy(methodSymbol) ?? GetCollectionPropertiesPolicy(classSymbol) ?? CollectionPropertiesPolicy.Skip,
            GetIgnoredMembers(methodSymbol) ?? GetIgnoredMembers(classSymbol) ?? [],
            ExtractUsingDirectives(methodDeclaration),
            GetAdaptations(methodSymbol));
    }

    /// <summary>
    /// Whether the type is written for mappings. The static methods of other types are inlined as well, but they are
    /// ordinary code: when a body cannot be used in the generated code, the call is kept.
    /// </summary>
    internal static bool IsMapper(INamedTypeSymbol type) =>
        type.IsStatic || RoslynCompatibility.IsExtensionType(type) || HasMappingAttribute(type) ||
        type.GetMembers().Any(static member => member is IMethodSymbol && HasMappingAttribute(member));

    internal static bool IsMarked(IMethodSymbol method) => HasMappingAttribute(method) || HasMappingAttribute(method.ContainingType);

    /// <summary>Whether EF Core or EF6 replaces a call of the method with a database function.</summary>
    private static bool IsServerFunction(IMethodSymbol method) => !IsMarked(method) &&
        method.GetAttributes().Any(static attribute => attribute.AttributeClass?.Name == "DbFunctionAttribute");

    internal static bool HasMappingAttribute(ISymbol symbol) =>
        SymbolHelpers.HasAttribute(symbol, typeof(ProjectableAttribute).FullName) ||
        SymbolHelpers.HasAttribute(symbol, typeof(UpdatableAttribute).FullName) ||
        SymbolHelpers.HasAttribute(symbol, typeof(AdaptAttribute).FullName);

    /// <summary>Explains why <see cref="Create"/> ignores a static method that has a mapping attribute.</summary>
    internal static string? UnsupportedMethodReason(IMethodSymbol method, CancellationToken cancellationToken)
    {
        if (method.Parameters.Length == 0) return MapperDeclarationValidator.RequiredSourceParameter;
        var declarations = (method.PartialImplementationPart ?? method).DeclaringSyntaxReferences;
        return declarations.Any(reference => reference.ReadSyntax(cancellationToken) is MethodDeclarationSyntax declaration &&
                                             ExtractBody(declaration) is not null)
            ? null
            : MapperDeclarationValidator.RequiredBody;
    }

    internal static string? ExtensionUnsupportedReason(ISymbol member, bool requirePartial = true)
    {
        var type = member.ContainingType;
        var receiver = RoslynCompatibility.GetExtensionReceiver(type);
        if (member.IsStatic || receiver is null) return "static members or unnamed receivers are unsupported";
        if (type.TypeParameters.Length != 0 || member is IMethodSymbol { IsGenericMethod: true })
            return "generic extension blocks and methods are not supported yet";
        if (receiver.RefKind != RefKind.None || receiver.Type.IsRefLikeType)
            return "ref/in/out or ref-like receivers cannot be projected";
        if (member is IMethodSymbol { IsAsync: true }) return "async methods are unsupported";
        if (requirePartial && !MapperDeclarationValidator.IsEligible(type.ContainingType))
            return MapperDeclarationValidator.IneligibleReason(type.ContainingType);
        if (member is IMethodSymbol method && (method.ReturnsVoid || method.ReturnsByRef || method.ReturnsByRefReadonly ||
            method.Parameters.Any(p => p.RefKind != RefKind.None)))
            return "void/ref returns and ref parameters are unsupported";
        if (member is IPropertySymbol property && (property.ReturnsByRef || property.ReturnsByRefReadonly || property.SetMethod is not null))
            return "only value-returning getter-only properties are supported";
        var syntax = member.DeclaringSyntaxReferences.FirstOrDefault()?.ReadSyntax();
        if (syntax is null || ExtractBody(syntax) is null) return MapperDeclarationValidator.RequiredBody;
        if (syntax.DescendantNodes().OfType<QueryExpressionSyntax>().Any())
            return "query syntax is unsupported in extension bodies; use LINQ method syntax";
        if (syntax.DescendantNodes().OfType<AnonymousFunctionExpressionSyntax>().Any(lambda => lambda.Body is BlockSyntax || lambda.AsyncKeyword.IsKind(SyntaxKind.AsyncKeyword)))
            return "block-bodied or async anonymous functions cannot be projected";
        return null;
    }

    internal static MappingAnalysis? CreateExtension(SemanticModel model, SyntaxNode syntax, CancellationToken token)
    {
        if (!RoslynCompatibility.IsExtensionMember(syntax) || model.GetDeclaredSymbol(syntax, token) is not { } member ||
            ExtensionUnsupportedReason(member, SymbolHelpers.HasAttribute(member, typeof(ProjectableAttribute).FullName) ||
                SymbolHelpers.HasAttribute(member.ContainingType.ContainingType, typeof(ProjectableAttribute).FullName)) is not null) return null;
        var receiver = RoslynCompatibility.GetExtensionReceiver(member.ContainingType)!;
        var outer = member.ContainingType.ContainingType;
        var method = member as IMethodSymbol ?? ((IPropertySymbol)member).GetMethod!;
        var body = ExtractBody(syntax)!;
        return new MappingAnalysis(outer, method, member.Name,
            new[] { receiver }.Concat(method.Parameters).ToArray(), method.ReturnType, body, model,
            SymbolHelpers.HasAttribute(member, typeof(ProjectableAttribute).FullName) || SymbolHelpers.HasAttribute(outer, typeof(ProjectableAttribute).FullName),
            member is IMethodSymbol && SymbolHelpers.HasAttribute(member, typeof(UpdatableAttribute).FullName),
            GetNullStrategy(member) ?? GetNullStrategy(outer) ?? NullConditionalRewrite.Auto,
            GetProjectionName(member, outer, receiver.Type, method.ReturnType),
            member is IMethodSymbol ? GetCollectionPropertiesPolicy(member) ?? CollectionPropertiesPolicy.Skip : CollectionPropertiesPolicy.Skip,
            GetIgnoredMembers(member) ?? [],
            ExtractUsingDirectives(syntax), member is IMethodSymbol ? GetAdaptations(method) : [], member, receiver);
    }

    /// <summary>Analyzes a calculated property of an object that a mapping reads.</summary>
    internal static MappingAnalysis? CreateProperty(SemanticModel model, PropertyDeclarationSyntax syntax, IPropertySymbol property) =>
        ExtractBody(syntax) is { } body && ComputedProperty.CanInline(property, body, model)
            ? new MappingAnalysis(property.ContainingType, property.GetMethod!, property.Name, [], property.Type, body, model,
                false, false, NullConditionalRewrite.Auto, "", CollectionPropertiesPolicy.Skip, [], ExtractUsingDirectives(syntax), [], property)
            : null;

    private static bool HasAttribute(INamedTypeSymbol classSymbol, IMethodSymbol methodSymbol, string attributeName)
    {
        return SymbolHelpers.HasAttribute(classSymbol, attributeName) ||
               SymbolHelpers.HasAttribute(methodSymbol, attributeName);
    }

    private static IReadOnlyList<AdaptationAnalysis> GetAdaptations(IMethodSymbol methodSymbol)
    {
        var adaptations = new List<AdaptationAnalysis>();
        foreach (var attribute in methodSymbol.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() != typeof(AdaptAttribute).FullName ||
                attribute.ConstructorArguments.Length < 2 ||
                attribute.ConstructorArguments[0].Value is not INamedTypeSymbol sourceType ||
                attribute.ConstructorArguments[1].Value is not INamedTypeSymbol destinationType)
            {
                continue;
            }

            string? name = null;
            var generation = AdaptGeneration.Map | AdaptGeneration.Expression;
            var nullStrategy = NullConditionalRewrite.Auto;
            foreach (var namedArgument in attribute.NamedArguments)
            {
                if (namedArgument.Key == nameof(AdaptAttribute.Name))
                {
                    name = namedArgument.Value.Value as string;
                }
                else if (namedArgument.Key == nameof(AdaptAttribute.Generate) && namedArgument.Value.Value is int generationValue)
                {
                    generation = (AdaptGeneration)generationValue;
                }
                else if (namedArgument.Key == nameof(AdaptAttribute.NullConditionalRewrite) && namedArgument.Value.Value is int nullStrategyValue)
                {
                    nullStrategy = (NullConditionalRewrite)nullStrategyValue;
                }
            }

            adaptations.Add(new AdaptationAnalysis(
                sourceType,
                destinationType,
                name,
                generation,
                nullStrategy,
                SourceLocationModel.FromSyntax(attribute.ApplicationSyntaxReference)));
        }

        return adaptations;
    }

    private static string GetProjectionName(ISymbol member, INamedTypeSymbol mapper, ITypeSymbol source, ITypeSymbol destination)
    {
        var name = GetProjectableArgument(member, nameof(ProjectableAttribute.Name)) as string;
        if (string.IsNullOrWhiteSpace(name))
        {
            name = GetProjectableArgument(mapper, nameof(ProjectableAttribute.Name)) as string;
            if (name is null || !GeneratedName.HasPlaceholder(name))
            {
                name = GeneratedName.DefaultExpression;
            }
        }

        return GeneratedName.Resolve(name!, member.Name, source, destination);
    }

    private static object? GetProjectableArgument(ISymbol symbol, string argumentName) =>
        SymbolHelpers.GetAttributeArgumentValue(symbol, typeof(ProjectableAttribute).FullName, argumentName);

    private static NullConditionalRewrite? GetNullStrategy(ISymbol symbol)
    {
        var value = GetProjectableArgument(symbol, nameof(ProjectableAttribute.NullConditionalRewrite));
        return value is int intValue ? (NullConditionalRewrite)intValue : null;
    }

    private static CollectionPropertiesPolicy? GetCollectionPropertiesPolicy(ISymbol symbol)
    {
        var value = SymbolHelpers.GetAttributeArgumentValue(
            symbol,
            typeof(UpdatableAttribute).FullName,
            nameof(UpdatableAttribute.CollectionProperties));
        return value is int intValue ? (CollectionPropertiesPolicy)intValue : null;
    }

    internal static IReadOnlyCollection<string>? GetIgnoredMembers(ISymbol symbol)
    {
        var ignored = symbol.GetAttributes()
            .FirstOrDefault(static attribute => attribute.AttributeClass?.ToDisplayString() == typeof(UpdatableAttribute).FullName)?
            .NamedArguments.FirstOrDefault(static argument => argument.Key == nameof(UpdatableAttribute.Ignore)).Value;
        return ignored is { Kind: TypedConstantKind.Array, IsNull: false }
            ? ignored.Value.Values.Select(static name => name.Value as string).OfType<string>().ToArray()
            : null;
    }

    /// <summary>
    /// Returns the expression of an <c>=> expression</c> or <c>{ return expression; }</c> body, or a block that has the
    /// same meaning as one expression. An async body is ignored, because <c>await</c> is allowed neither in an expression tree nor in the generated methods.
    /// </summary>
    internal static SyntaxNode? ExtractBody(SyntaxNode member)
    {
        return member switch
        {
            MethodDeclarationSyntax method => method.Modifiers.Any(SyntaxKind.AsyncKeyword) ? null : Extract(method.ExpressionBody, method.Body),
            PropertyDeclarationSyntax { ExpressionBody: { } expression } => Extract(expression, null),
            PropertyDeclarationSyntax { AccessorList: { } accessors } => accessors.Accessors
                .Where(static accessor => accessor.IsKind(SyntaxKind.GetAccessorDeclaration))
                .Select(static accessor => Extract(accessor.ExpressionBody, accessor.Body)).FirstOrDefault(),
            _ => null
        };

        static SyntaxNode? Extract(ArrowExpressionClauseSyntax? expressionBody, BlockSyntax? block) =>
            expressionBody is { Expression: not RefExpressionSyntax } ? expressionBody.Expression
            : block is { Statements.Count: 1 } && block.Statements[0] is ReturnStatementSyntax { Expression: { } value and not RefExpressionSyntax } ? value
            : block is not null && SimpleBlock.IsSupported(block) ? block
            : null;
    }

    private static IReadOnlyList<string> ExtractUsingDirectives(SyntaxNode node)
    {
        if (node.SyntaxTree.GetRoot() is not CompilationUnitSyntax compilationUnit)
        {
            return [];
        }

        var usings = new HashSet<string>();
        foreach (var usingDirective in compilationUnit.Usings)
        {
            AddUsing(usings, usingDirective);
        }

        foreach (var namespaceDeclaration in node.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse())
        {
            foreach (var usingDirective in namespaceDeclaration.Usings)
            {
                AddUsing(usings, usingDirective);
            }
        }

        return usings.OrderBy(static value => value).ToList();
    }

    private static void AddUsing(ISet<string> usings, UsingDirectiveSyntax usingDirective)
    {
        // Alias and static references are resolved to their bound symbols by the
        // inliner. Re-emitting either directive in a file shared by partial
        // declarations can change the binding of another mapping.
        if (usingDirective.Alias is null && !usingDirective.StaticKeyword.IsKind(SyntaxKind.StaticKeyword) &&
            usingDirective.Name is { } name)
        {
            usings.Add(name.ToString());
        }
    }
}
