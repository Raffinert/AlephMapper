#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using AlephMapper.Generation;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace AlephMapper.SyntaxRewriters;

internal sealed partial class InliningResolver
{
    public override SyntaxNode? VisitSwitchExpression(SwitchExpressionSyntax node)
    {
        if (options.Target == GenerationTarget.Update)
        {
            var original = (SwitchExpressionSyntax?)base.VisitSwitchExpression(node);
            return original?.WithSwitchKeyword(node.SwitchKeyword.WithLeadingTrivia(Space));
        }

        // Unlike a fallback branch, an unmatched C# switch expression throws. We cannot
        // represent that throw in an EF-translatable lambda, so refuse generation.
        if (!AlwaysMatches(node))
        {
            _context.UnsupportedSwitchPatterns.Add(new UnsupportedSwitchPatternInfo(node));
            return node;
        }

        var switchText = node.ToFullString();
        var multiline = switchText.IndexOf('\n') >= 0 || switchText.IndexOf('\r') >= 0;

        // Visit original bound nodes before stripping trivia; symbol-aware substitutions
        // need access to the original semantic model.
        var governing = VisitClean(node.GoverningExpression);
        // Helper inlining can turn an invocation into a lower-precedence expression.
        // A binary/conditional governing expression must be grouped before being
        // embedded in a pattern comparison, e.g. (a && b) == false, not a && b == false.
        governing = ParenthesizeCompositeExpression(governing);
        // The last arm is used when no other arm matches, so its pattern only declares variables.
        var last = node.Arms[node.Arms.Count - 1];
        if (LowerPattern(last.Pattern, governing) is not { } fallback)
        {
            _context.UnsupportedSwitchPatterns.Add(new UnsupportedSwitchPatternInfo(last.Pattern));
            return node;
        }

        foreach (var binding in fallback.Bindings) _switchPatternVariables.Push((binding.Key, binding.Value));
        ExpressionSyntax currentExpression = VisitSwitchArm(last.Expression);
        foreach (var _ in fallback.Bindings) _switchPatternVariables.Pop();

        foreach (var arm in node.Arms.Reverse().Skip(1))
        {
            var lowered = LowerPattern(arm.Pattern, governing);
            if (lowered is null)
            {
                _context.UnsupportedSwitchPatterns.Add(new UnsupportedSwitchPatternInfo(arm.Pattern));
                return node;
            }

            var condition = lowered.Condition;
            var pushedPatternVariables = 0;
            try
            {
                foreach (var binding in lowered.Bindings)
                {
                    _switchPatternVariables.Push((binding.Key, binding.Value));
                    pushedPatternVariables++;
                }

                var armExpression = VisitSwitchArm(arm.Expression);
                if (arm.WhenClause is not null)
                {
                    // A helper can inline to an OR/coalescing/conditional expression.
                    // Do not let a low-precedence guard escape the pattern's AND test.
                    var guard = ParenthesizeCompositeExpression(VisitClean(arm.WhenClause.Condition));
                    condition = PadBinaryOperator(BinaryExpression(
                        SyntaxKind.LogicalAndExpression, condition, guard));
                }

                currentExpression = CreateConditional(condition, armExpression, currentExpression, multiline);
            }
            finally
            {
                while (pushedPatternVariables-- > 0)
                    _switchPatternVariables.Pop();
            }
        }

        return currentExpression;
    }

    /// <summary>Whether one of the arms matches every value, so the switch does not throw.</summary>
    private bool AlwaysMatches(SwitchExpressionSyntax node)
    {
        if (node.Arms.Count == 0 || node.Arms[node.Arms.Count - 1] is not { WhenClause: null } last) return false;
        if (last.Pattern is DiscardPatternSyntax) return true;
        if (!CanQuerySemanticModel(node) || model.GetOperation(node) is not ISwitchExpressionOperation { IsExhaustive: true } operation)
            return false;

        // For the compiler, a switch that does not handle null is exhaustive and only has a warning.
        return operation.Value.Type is { IsValueType: true, OriginalDefinition.SpecialType: not SpecialType.System_Nullable_T } ||
               node.Arms.Any(static arm => arm.WhenClause is null && MatchesNull(arm.Pattern));

        static bool MatchesNull(PatternSyntax pattern) => pattern switch
        {
            ConstantPatternSyntax constant => constant.Expression.IsKind(SyntaxKind.NullLiteralExpression),
            VarPatternSyntax or DiscardPatternSyntax => true,
            ParenthesizedPatternSyntax parenthesized => MatchesNull(parenthesized.Pattern),
            BinaryPatternSyntax binary when binary.OperatorToken.IsKind(SyntaxKind.OrKeyword) => MatchesNull(binary.Left) || MatchesNull(binary.Right),
            _ => false
        };
    }

    private ExpressionSyntax VisitSwitchArm(ExpressionSyntax original)
    {
        var expression = VisitClean(original);
        if (original is not ThrowExpressionSyntax && CanQuerySemanticModel(original))
        {
            var info = model.GetTypeInfo(original);
            if (info.ConvertedType is { } converted &&
                !SymbolEqualityComparer.Default.Equals(info.Type, converted))
                expression = CastExpression(ParseTypeName(TypeName(converted)), ParenthesizedExpression(expression));
        }
        return expression;
    }

    public override SyntaxNode? VisitIsPatternExpression(IsPatternExpressionSyntax node)
    {
        if (RewriteNullTestOfTypeParameter(node) is { } nullTest) return nullTest;
        if (options.Target == GenerationTarget.Update) return base.VisitIsPatternExpression(node);
        var lowered = LowerPattern(node.Pattern, ParenthesizeCompositeExpression(VisitClean(node.Expression)));
        // A variable is replaced with the value that it has, so reading the value again must give the same result.
        if (lowered is null || lowered.Bindings.Values.Any(static value => !NullConditionalAnalyzer.CanSafelyRepeat(value)))
        {
            _context.UnsupportedSwitchPatterns.Add(new UnsupportedSwitchPatternInfo(node.Pattern));
            return node;
        }
        // The pattern is visited before the code that can use its variables.
        foreach (var binding in lowered.Bindings) _patternVariables[binding.Key] = binding.Value;
        return ParenthesizeCompositeExpression(lowered.Condition);
    }

    /// <summary>
    /// The parser cannot tell the constant in <c>x is Status.Active</c> from a type, so it is not a pattern in the
    /// syntax tree. Only the bound operation shows that it is one, and an expression tree cannot contain it.
    /// </summary>
    private bool TryLowerIsConstant(BinaryExpressionSyntax node, out ExpressionSyntax lowered)
    {
        lowered = node;
        if (!node.IsKind(SyntaxKind.IsExpression) || !CanQuerySemanticModel(node) ||
            model.GetOperation(node) is not IIsPatternOperation { Pattern: IConstantPatternOperation pattern })
            return false;

        var comparison = ConvertConstant(node.Right, pattern, ParenthesizeCompositeExpression(VisitClean(node.Left)));
        if (comparison is null)
            _context.UnsupportedSwitchPatterns.Add(new UnsupportedSwitchPatternInfo(node));
        else
            lowered = ParenthesizeCompositeExpression(comparison);
        return true;
    }

    public override SyntaxNode? VisitThrowExpression(ThrowExpressionSyntax node)
    {
        if (CurrentTarget != GenerationTarget.Expression) return base.VisitThrowExpression(node);

        var cause = node.Parent switch
        {
            SwitchExpressionArmSyntax { Parent: SwitchExpressionSyntax @switch } => @switch.GoverningExpression,
            ConditionalExpressionSyntax conditional => conditional.Condition,
            BinaryExpressionSyntax binary => binary.Left,
            _ => null
        };
        if (cause is null || !CanQuerySemanticModel(node) || ResultType() is not { TypeKind: not TypeKind.Error } type)
        {
            _context.UnsupportedSwitchPatterns.Add(new UnsupportedSwitchPatternInfo(node));
            return base.VisitThrowExpression(node);
        }

        return CreateThrowCall(VisitClean(cause), node.Expression, type);

        ITypeSymbol? ResultType()
        {
            var info = model.GetTypeInfo(node.Parent is SwitchExpressionArmSyntax arm ? arm.Parent! : node.Parent!);
            return info.Type ?? info.ConvertedType;
        }
    }

    private sealed class PatternLoweringResult(ExpressionSyntax condition,
        IReadOnlyDictionary<ISymbol, ExpressionSyntax> bindings)
    {
        public ExpressionSyntax Condition { get; } = condition;
        public IReadOnlyDictionary<ISymbol, ExpressionSyntax> Bindings { get; } = bindings;
    }

    private PatternLoweringResult? LowerPattern(PatternSyntax pattern, ExpressionSyntax input)
    {
        var bindings = new Dictionary<ISymbol, ExpressionSyntax>(SymbolEqualityComparer.Default);
        var condition = ConvertPattern(pattern, input, bindings);
        return condition is null ? null : new PatternLoweringResult(condition, bindings);
    }

    private ExpressionSyntax? ConvertDeclaration(DeclarationPatternSyntax pattern, ExpressionSyntax input,
        Dictionary<ISymbol, ExpressionSyntax> bindings)
    {
        if (pattern.Designation is SingleVariableDesignationSyntax designation)
        {
            if (!CanQuerySemanticModel(designation) || model.GetDeclaredSymbol(designation) is not ILocalSymbol local)
                return null;
            bindings.Add(local, ParenthesizedExpression(CastExpression(pattern.Type, input)));
        }
        return PadBinaryOperator(BinaryExpression(SyntaxKind.IsExpression, input, pattern.Type));
    }

    private ExpressionSyntax? ConvertPattern(PatternSyntax pattern, ExpressionSyntax governing,
        Dictionary<ISymbol, ExpressionSyntax> bindings) =>
        pattern switch
        {
            ConstantPatternSyntax constant => ConvertConstantPattern(constant, governing),

            // 'is T' preserves inheritance and handles null, unlike GetType() == typeof(T).
            DeclarationPatternSyntax declaration => ConvertDeclaration(declaration, governing, bindings),

            TypePatternSyntax type => PadBinaryOperator(BinaryExpression(
                SyntaxKind.IsExpression, governing, type.Type)),

            VarPatternSyntax variable => BindDesignation(variable.Designation, governing, bindings)
                ? LiteralExpression(SyntaxKind.TrueLiteralExpression) : null,

            ListPatternSyntax list => ConvertList(list, governing, bindings),

            RecursivePatternSyntax recursive => ConvertRecursive(recursive, governing, bindings),

            RelationalPatternSyntax relational => ConvertRelationalPattern(relational, governing),

            ParenthesizedPatternSyntax parenthesized =>
                ConvertPattern(parenthesized.Pattern, governing, bindings),

            BinaryPatternSyntax binary when
                binary.OperatorToken.IsKind(SyntaxKind.AndKeyword) ||
                binary.OperatorToken.IsKind(SyntaxKind.OrKeyword) =>
                ConvertBinaryPattern(binary, governing, bindings),

            UnaryPatternSyntax unary when unary.OperatorToken.IsKind(SyntaxKind.NotKeyword) =>
                ConvertNotPattern(unary, governing, bindings),

            DiscardPatternSyntax => LiteralExpression(SyntaxKind.TrueLiteralExpression),

            _ => null
        };

    private bool BindDesignation(VariableDesignationSyntax? designation, ExpressionSyntax input,
        Dictionary<ISymbol, ExpressionSyntax> bindings)
    {
        if (designation is null or DiscardDesignationSyntax) return true;
        if (designation is not SingleVariableDesignationSyntax single ||
            !CanQuerySemanticModel(single) || model.GetDeclaredSymbol(single) is not ILocalSymbol local)
            return false;
        bindings.Add(local, input);
        return true;
    }

    private static ExpressionSyntax And(ExpressionSyntax left, ExpressionSyntax right) =>
        ParenthesizedExpression(PadBinaryOperator(BinaryExpression(SyntaxKind.LogicalAndExpression, left, right)));

    private ExpressionSyntax NonNull(ExpressionSyntax input) =>
        PadBinaryOperator(BinaryExpression(SyntaxKind.NotEqualsExpression,
            ParenthesizedExpression(CastExpression(ParseTypeName(options.NullablePolicy.AnnotationsEnabled ? "object?" : "object"), input)),
            LiteralExpression(SyntaxKind.NullLiteralExpression)));

    private ExpressionSyntax? ConvertRecursive(RecursivePatternSyntax pattern, ExpressionSyntax input,
        Dictionary<ISymbol, ExpressionSyntax> bindings)
    {
        if (!CanQuerySemanticModel(pattern) || model.GetOperation(pattern) is not IRecursivePatternOperation operation)
            return null;
        return ConvertRecursiveOperation(operation, pattern.Type, pattern.Designation, input, bindings);
    }

    private ExpressionSyntax? ConvertRecursiveOperation(IRecursivePatternOperation operation, TypeSyntax? type,
        VariableDesignationSyntax? designation, ExpressionSyntax input, Dictionary<ISymbol, ExpressionSyntax> bindings)
    {
        var matched = input;
        ExpressionSyntax condition;
        if (type is not null)
        {
            condition = PadBinaryOperator(BinaryExpression(SyntaxKind.IsExpression, input, type));
            matched = ParenthesizedExpression(CastExpression(type, input));
        }
        else condition = operation.InputType.IsValueType &&
            operation.InputType.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T
                ? LiteralExpression(SyntaxKind.TrueLiteralExpression) : NonNull(input);
        if (type is null && operation.InputType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            matched = MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, matched, IdentifierName("Value"));
        if (!operation.DeconstructionSubpatterns.IsEmpty)
        {
            if (operation.MatchedType is not INamedTypeSymbol { IsRecord: true } record ||
                operation.DeconstructSymbol is not IMethodSymbol { IsImplicitlyDeclared: true } deconstruct ||
                deconstruct.Parameters.Length != operation.DeconstructionSubpatterns.Length)
                return null;
            for (var i = 0; i < deconstruct.Parameters.Length; i++)
            {
                var parameter = deconstruct.Parameters[i];
                var property = record.GetMembers(parameter.Name).OfType<IPropertySymbol>().SingleOrDefault();
                // Only compiler-synthesized positional properties have parameter syntax.
                // A user-written getter can differ from the selected Deconstruct behavior.
                if (property is null || property.IsStatic || property.GetMethod is null ||
                    !property.DeclaringSyntaxReferences.Any(r => r.ReadSyntax() is ParameterSyntax) ||
                    property.DeclaringSyntaxReferences.Any(r => r.ReadSyntax() is not ParameterSyntax) ||
                    !SymbolEqualityComparer.Default.Equals(property.Type, parameter.Type) ||
                    operation.DeconstructionSubpatterns[i].Syntax is not PatternSyntax nested)
                    return null;
                var member = MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, matched,
                    IdentifierName(Identifier("@" + property.Name)));
                var lowered = ConvertPattern(nested, member, bindings);
                if (lowered is null) return null;
                condition = And(condition, lowered);
            }
        }
        foreach (var property in operation.PropertySubpatterns)
        {
            var path = PropertyPath(property.Member, matched, ref condition);
            if (path is null) return null;
            var lowered = property.Pattern is IRecursivePatternOperation implicitRecursive && property.Pattern.Syntax is not RecursivePatternSyntax
                ? ConvertRecursiveOperation(implicitRecursive, null, null, path, bindings)
                : property.Pattern.Syntax is PatternSyntax nested ? ConvertPattern(nested, path, bindings) : null;
            if (lowered is null) return null;
            condition = And(condition, lowered);
        }
        return BindDesignation(designation, matched, bindings) ? condition : null;
    }

    // The bound operation supplies extended member chains, including inherited and
    // hidden members. Each intermediate receiver is guarded before its next access.
    private ExpressionSyntax? PropertyPath(IOperation operation, ExpressionSyntax root, ref ExpressionSyntax condition)
    {
        ISymbol symbol;
        IOperation? instance;
        switch (operation)
        {
            case IPropertyReferenceOperation property when !property.Property.IsIndexer && property.Property.GetMethod is not null &&
                !property.Property.ReturnsByRef && !property.Property.ReturnsByRefReadonly:
                symbol = property.Property; instance = property.Instance; break;
            case IFieldReferenceOperation field:
                symbol = field.Field; instance = field.Instance; break;
            default: return null;
        }
        var receiver = root;
        if (instance is not null && instance is not IInstanceReferenceOperation)
        {
            receiver = PropertyPath(instance, root, ref condition);
            if (receiver is null) return null;
            condition = And(condition, NonNull(receiver));
        }
        return MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, receiver,
            IdentifierName(Identifier("@" + symbol.Name)));
    }

    private ExpressionSyntax? ConvertList(ListPatternSyntax pattern, ExpressionSyntax input,
        Dictionary<ISymbol, ExpressionSyntax> bindings)
    {
        if (!CanQuerySemanticModel(pattern) || model.GetOperation(pattern) is not IListPatternOperation operation)
            return null;
        var isArray = operation.InputType is IArrayTypeSymbol { Rank: 1, IsSZArray: true };
        var isList = operation.InputType is INamedTypeSymbol named && named.OriginalDefinition.Name == "List" &&
            named.ContainingNamespace.ToDisplayString() == "System.Collections.Generic" &&
            operation.LengthSymbol is IPropertySymbol { Name: "Count" } &&
            operation.IndexerSymbol is IPropertySymbol indexer && indexer.Parameters.Length == 1 &&
            indexer.Parameters[0].Type.SpecialType == SpecialType.System_Int32;
        if (!isArray && !isList) return null;
        var sliceIndex = -1;
        for (var i = 0; i < pattern.Patterns.Count; i++)
        {
            if (pattern.Patterns[i] is not SlicePatternSyntax slice) continue;
            if (sliceIndex >= 0 || slice.Pattern is not null) return null;
            sliceIndex = i;
        }
        var length = MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, input,
            IdentifierName(isArray ? "Length" : "Count"));
        var fixedCount = pattern.Patterns.Count - (sliceIndex >= 0 ? 1 : 0);
        var condition = And(NonNull(input), PadBinaryOperator(BinaryExpression(
            sliceIndex >= 0 ? SyntaxKind.GreaterThanOrEqualExpression : SyntaxKind.EqualsExpression,
            length, LiteralExpression(SyntaxKind.NumericLiteralExpression, Literal(fixedCount)))));
        for (var i = 0; i < pattern.Patterns.Count; i++)
        {
            if (i == sliceIndex) continue;
            ExpressionSyntax index = LiteralExpression(SyntaxKind.NumericLiteralExpression, Literal(i));
            if (sliceIndex >= 0 && i > sliceIndex)
                index = PadBinaryOperator(BinaryExpression(SyntaxKind.SubtractExpression, length,
                    LiteralExpression(SyntaxKind.NumericLiteralExpression, Literal(pattern.Patterns.Count - i))));
            var element = ElementAccessExpression(input,
                BracketedArgumentList(SingletonSeparatedList(Argument(index))));
            var lowered = ConvertPattern(pattern.Patterns[i], element, bindings);
            if (lowered is null) return null;
            condition = And(condition, lowered);
        }
        return BindDesignation(pattern.Designation, input, bindings) ? condition : null;
    }

    private static bool IsScalarPatternInput(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            type = nullable.TypeArguments[0];
        return type.TypeKind == TypeKind.Enum || type.SpecialType is
            SpecialType.System_Boolean or SpecialType.System_Char or SpecialType.System_String or
            SpecialType.System_SByte or SpecialType.System_Byte or SpecialType.System_Int16 or SpecialType.System_UInt16 or
            SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64 or
            SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal or
            SpecialType.System_IntPtr or SpecialType.System_UIntPtr;
    }

    private ExpressionSyntax? ConvertConstantPattern(ConstantPatternSyntax constant, ExpressionSyntax governing) =>
        ConvertConstant(constant.Expression,
            CanQuerySemanticModel(constant) ? model.GetOperation(constant) as IConstantPatternOperation : null, governing);

    private ExpressionSyntax? ConvertConstant(
        ExpressionSyntax constant, IConstantPatternOperation? operation, ExpressionSyntax governing)
    {
        // C# constant patterns match NaN, whereas == returns false for NaN.
        // An expression-tree comparison using == cannot represent that test
        // without special lowering, so report AM0019 instead of silently
        // reversing 'not NaN' (or skipping a matching NaN arm).
        if (CanQuerySemanticModel(constant))
        {
            var value = model.GetConstantValue(constant);
            if (value.HasValue &&
                (value.Value is double d && double.IsNaN(d) ||
                 value.Value is float f && float.IsNaN(f)))
                return null;
        }

        // A type-only pattern may be parsed as a constant until semantic binding.
        if (CanQuerySemanticModel(constant) && model.GetSymbolInfo(constant).Symbol is ITypeSymbol type)
            return PadBinaryOperator(BinaryExpression(SyntaxKind.IsExpression, governing,
                ParseTypeName(QualifiedName(type))));

        var compared = governing;
        if (!constant.IsKind(SyntaxKind.NullLiteralExpression) && operation is not null &&
            !IsScalarPatternInput(operation.InputType))
            return null;
        if (constant.IsKind(SyntaxKind.NullLiteralExpression))
        {
            // A C# null pattern doesn't invoke an overloaded == operator.
            // Compare boxed values using reference equality semantics.
            compared = ParenthesizedExpression(
                CastExpression(ParseTypeName(options.NullablePolicy.AnnotationsEnabled ? "object?" : "object"), governing));
        }

        return PadBinaryOperator(BinaryExpression(
            SyntaxKind.EqualsExpression, compared,
            CanQuerySemanticModel(constant) && TryRewriteExpandedDependency(constant, model.GetSymbolInfo(constant).Symbol, out var inlinedConstant)
                ? inlinedConstant
                : VisitClean(constant)));
    }

    private ExpressionSyntax? ConvertBinaryPattern(BinaryPatternSyntax binary, ExpressionSyntax governing,
        Dictionary<ISymbol, ExpressionSyntax> bindings)
    {
        var left = ConvertPattern(binary.Left, governing, bindings);
        var rightInput = governing;
        if (binary.OperatorToken.IsKind(SyntaxKind.AndKeyword) && CanQuerySemanticModel(binary.Left) &&
            model.GetOperation(binary.Left) is IPatternOperation leftOperation &&
            !SymbolEqualityComparer.Default.Equals(leftOperation.InputType, leftOperation.NarrowedType))
            rightInput = ParenthesizedExpression(CastExpression(
                ParseTypeName(TypeName(leftOperation.NarrowedType)), governing));
        var right = ConvertPattern(binary.Right, rightInput, bindings);
        if (left is null || right is null)
            return null;

        var kind = binary.OperatorToken.IsKind(SyntaxKind.AndKeyword)
            ? SyntaxKind.LogicalAndExpression
            : SyntaxKind.LogicalOrExpression;
        return ParenthesizedExpression(PadBinaryOperator(BinaryExpression(kind, left, right)));
    }

    private ExpressionSyntax? ConvertNotPattern(UnaryPatternSyntax unary, ExpressionSyntax governing,
        Dictionary<ISymbol, ExpressionSyntax> bindings)
    {
        var operand = ConvertPattern(unary.Pattern, governing, bindings);
        return operand is null ? null
            : PrefixUnaryExpression(SyntaxKind.LogicalNotExpression, ParenthesizedExpression(operand));
    }

    private ExpressionSyntax? ConvertRelationalPattern(RelationalPatternSyntax relational, ExpressionSyntax governing)
    {
        if (!CanQuerySemanticModel(relational) || model.GetOperation(relational) is not IRelationalPatternOperation op ||
            !IsScalarPatternInput(op.InputType))
            return null;
        var kind = relational.OperatorToken.Kind() switch
        {
            SyntaxKind.LessThanToken => SyntaxKind.LessThanExpression,
            SyntaxKind.LessThanEqualsToken => SyntaxKind.LessThanOrEqualExpression,
            SyntaxKind.GreaterThanToken => SyntaxKind.GreaterThanExpression,
            SyntaxKind.GreaterThanEqualsToken => SyntaxKind.GreaterThanOrEqualExpression,
            _ => SyntaxKind.None
        };
        return kind == SyntaxKind.None ? null
            : PadBinaryOperator(BinaryExpression(kind, governing, VisitClean(relational.Expression)));
    }

    private ExpressionSyntax VisitClean(ExpressionSyntax expression)
    {
        var rewritten = (ExpressionSyntax?)Visit(expression);
        return (rewritten ?? expression).WithoutTrivia();
    }

    // A lowered helper call can be an entire expression rather than the original
    // invocation. Group it whenever it is embedded as a child of another operator,
    // preserving its original precedence in both switch governing and guard contexts.
    private static ExpressionSyntax ParenthesizeCompositeExpression(ExpressionSyntax expression) =>
        expression is BinaryExpressionSyntax or ConditionalExpressionSyntax or
            AssignmentExpressionSyntax or IsPatternExpressionSyntax or SwitchExpressionSyntax
                ? ParenthesizedExpression(expression)
                : expression;

    private static ConditionalExpressionSyntax CreateConditional(
        ExpressionSyntax condition, ExpressionSyntax whenTrue, ExpressionSyntax whenFalse, bool multiline)
    {
        var kind = multiline
            ? GeneratedSyntaxAnnotations.MultilineConditional
            : GeneratedSyntaxAnnotations.SingleLineConditional;
        return ConditionalExpression(condition, whenTrue, whenFalse)
            .WithAdditionalAnnotations(new SyntaxAnnotation(kind));
    }

    private static BinaryExpressionSyntax PadBinaryOperator(BinaryExpressionSyntax expression)
    {
        var token = expression.OperatorToken;
        return expression.WithOperatorToken(Token(TriviaList(Space), token.Kind(), TriviaList(Space)));
    }
}

internal sealed class UnsupportedSwitchPatternInfo(SyntaxNode syntax)
{
    public string Text { get; } = syntax.ToString();
    public Location Location { get; } = syntax.GetLocation();
}
#nullable restore
