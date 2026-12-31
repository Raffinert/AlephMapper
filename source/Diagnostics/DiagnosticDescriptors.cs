#nullable enable

using Microsoft.CodeAnalysis;

namespace AlephMapper.Diagnostics;

// Borrowed from: https://github.com/themidnightgospel/Imposter

public static class DiagnosticDescriptors
{
    private const string CrashIssueUrl =
        "https://github.com/Raffinert/AlephMapper/issues/new?labels=bug&title=Generator%20crash:%20AM0004";
    private const string DiagnosticDocsUrl =
        "https://github.com/Raffinert/AlephMapper/blob/main/docs/diagnostics.md#";

    public static readonly DiagnosticDescriptor UpdatableValueTypeReturn = new(
        "AM0001",
        "Updatable method with value type return type",
        "Updatable method '{0}' returns value type '{1}'. Value types are passed by value, so update semantics don't work as expected. Consider using a regular mapping method instead.",
        "AlephMapper",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor ProjectableCircularReferences = new(
        "AM0002",
        "Projectable method generation skipped due to circular references",
        "Expression method generation skipped for '{0}' due to circular references. Fix the circular dependencies to enable expression generation.",
        "AlephMapper",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor UpdatableCircularReferences = new(
        "AM0003",
        "Updatable method generation skipped due to circular references",
        "Updatable method generation skipped for '{0}' due to circular references. Fix the circular dependencies to enable Updatable method generation.",
        "AlephMapper",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor GeneratorCrash = new(
        "AM0004",
        "Generator crash",
        "Unhandled exception while generating mapping companions: '{0}'",
        "AlephMapper",
        DiagnosticSeverity.Error,
        true,
        description: "An unexpected exception bubbled out of the source generator.",
        helpLinkUri: CrashIssueUrl
    );

    public static readonly DiagnosticDescriptor InvalidAdaptType = new(
        "AM0005",
        "Invalid adapted source or destination type",
        "Adaptation for method '{0}' has an invalid source or destination type",
        "AlephMapper",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor AdaptSourceMemberMissing = new(
        "AM0006",
        "Required adapted source member is missing",
        "Cannot adapt '{0}': source member path '{1}' cannot be resolved on '{2}'",
        "AlephMapper",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor AdaptDestinationMemberMissing = new(
        "AM0007",
        "Required adapted destination member is missing or not writable",
        "Cannot adapt '{0}': destination member '{1}' is missing or not writable on '{2}'",
        "AlephMapper",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor AdaptIncompatibleType = new(
        "AM0008",
        "Adapted expression or assignment has an incompatible type",
        "Cannot adapt '{0}': adapted expression or assignment is not type-compatible for '{1}'",
        "AlephMapper",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor AdaptNameConflict = new(
        "AM0009",
        "Generated adapted method name or signature conflicts",
        "Cannot adapt '{0}': generated member name or signature '{1}' conflicts with an existing or generated member",
        "AlephMapper",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor AdaptUnsupportedSyntax = new(
        "AM0010",
        "Template contains unsupported adaptation syntax",
        "Cannot adapt '{0}': the template contains unsupported syntax '{1}'",
        "AlephMapper",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor AdaptExpressionWithoutName = new(
        "AM0011",
        "Expression generation requested without a generated name",
        "Cannot adapt '{0}': Name is required when Generate includes Expression",
        "AlephMapper",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor AdaptDuplicatePair = new(
        "AM0012",
        "Duplicate adaptation for the same explicit type pair",
        "Cannot adapt '{0}': duplicate adaptation for source '{1}' and destination '{2}'",
        "AlephMapper",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor AdaptCircularHelper = new(
        "AM0013",
        "Circular helper reference prevents adaptation",
        "Adaptation skipped for '{0}' due to circular helper references",
        "AlephMapper",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor AdaptOpenGenericType = new(
        "AM0014",
        "Adapted source or destination type is open generic",
        "Cannot adapt '{0}': adapted source or destination type must not be open generic",
        "AlephMapper",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor AdaptRebindingFailed = new(
        "AM0015",
        "Generated adapted method fails Roslyn rebinding",
        "Cannot adapt '{0}': generated adapted member failed compilation validation: {1}",
        "AlephMapper",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticDocsUrl + "am0015");

    public static readonly DiagnosticDescriptor UnsafeNullConditionalReceiver = new(
        "AM0016",
        "Null-conditional receiver cannot be safely rewritten",
        "Expression generation for '{0}' was skipped because null-conditional receiver '{1}' may be evaluated more than once",
        "AlephMapper",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Rewrite repeats the receiver in the null check and non-null branch. Use a member path or a LINQ query as the receiver to preserve C# evaluation semantics.");

    public static readonly DiagnosticDescriptor UnsupportedNullConditionalExpression = new(
        "AM0017",
        "Null-conditional access is unsupported in expression trees",
        "Expression generation for '{0}' was skipped because NullConditionalRewrite.None preserves unsupported null-conditional expression '{1}'",
        "AlephMapper",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Select NullConditionalRewrite.Ignore or NullConditionalRewrite.Rewrite to generate an expression-tree-compatible companion.");

    public static readonly DiagnosticDescriptor AdaptGenericMethodUnsupported = new(
        "AM0018",
        "Adaptation of generic mapping methods is unsupported",
        "Cannot adapt '{0}': Adapt does not support generic mapping methods. Use the generic Projectable or Updatable companion directly.",
        "AlephMapper",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UnsupportedSwitchPattern = new(
        "AM0019",
        "Switch expression cannot be lowered without changing semantics",
        "Companion generation for '{0}' skipped: unsupported or non-exhaustive switch pattern '{1}'",
        "AlephMapper",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticDocsUrl + "am0019");

    public static readonly DiagnosticDescriptor UnsupportedExtensionMember = new(
        "AM0020", "Extension member cannot generate companions",
        "Companion generation for extension member '{0}' skipped: {1}",
        "AlephMapper", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidMapperDeclaration = new(
        "AM0021", "Mapper declaration cannot contain generated companions",
        "Companion generation for '{0}' skipped: {1}", "AlephMapper", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor GeneratedMemberConflict = new(
        "AM0022", "Generated companion conflicts with another member",
        "Companion generation for '{0}' skipped: {1}", "AlephMapper", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UpdatableNotUpdatableInPlace = new(
        "AM0023",
        "Mapping cannot update an existing destination in place",
        "Update method generation for '{0}' skipped: {1}",
        "AlephMapper",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "The mapping sets state that only exists at construction time (constructor arguments, init-only or read-only members) or uses an initializer that cannot be replayed on an existing instance, so an update overload would silently drop or corrupt values.",
        helpLinkUri: DiagnosticDocsUrl + "am0023");

    public static readonly DiagnosticDescriptor InvalidGeneratedName = new(
        "AM0024",
        "Generated member name is not valid",
        "Name of '{0}' cannot be used: {1}",
        "AlephMapper",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticDocsUrl + "am0024");

    public static readonly DiagnosticDescriptor UnsupportedMappingMethod = new(
        "AM0025",
        "Method cannot be used as a mapping",
        "Companion generation for '{0}' skipped: {1}",
        "AlephMapper",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticDocsUrl + "am0025");

    public static readonly DiagnosticDescriptor InaccessibleInlinedMember = new(
        "AM0026",
        "Generated code cannot use a member",
        "Companion generation for '{0}' skipped: it uses '{1}', which is declared in a 'file' type, so the generated file cannot use it",
        "AlephMapper",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticDocsUrl + "am0026");

    public static readonly DiagnosticDescriptor UnsupportedExpressionTreeSyntax = new(
        "AM0027",
        "Syntax is not supported in expression trees",
        "Expression generation for '{0}' skipped: an expression tree cannot contain {1}",
        "AlephMapper",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticDocsUrl + "am0027");

    public static readonly DiagnosticDescriptor OpaqueHelperCall = new(
        "AM0028",
        "Helper that receives a whole object is not inlined",
        "The expression for '{0}' calls '{1}' with a whole '{2}', because the helper cannot be inlined: EF Core reads all columns of '{2}' and cannot translate the call",
        "AlephMapper",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticDocsUrl + "am0028");

    public static readonly DiagnosticDescriptor OpaqueProperty = new(
        "AM0029",
        "Calculated property is not inlined",
        "The expression for '{0}' reads '{1}', which is calculated in C# and cannot be inlined: EF Core loads the whole '{2}' to calculate it",
        "AlephMapper",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticDocsUrl + "am0029");

    public static DiagnosticDescriptor? GetById(string id) => id switch
    {
        "AM0001" => UpdatableValueTypeReturn,
        "AM0002" => ProjectableCircularReferences,
        "AM0003" => UpdatableCircularReferences,
        "AM0004" => GeneratorCrash,
        "AM0005" => InvalidAdaptType,
        "AM0006" => AdaptSourceMemberMissing,
        "AM0007" => AdaptDestinationMemberMissing,
        "AM0008" => AdaptIncompatibleType,
        "AM0009" => AdaptNameConflict,
        "AM0010" => AdaptUnsupportedSyntax,
        "AM0011" => AdaptExpressionWithoutName,
        "AM0012" => AdaptDuplicatePair,
        "AM0013" => AdaptCircularHelper,
        "AM0014" => AdaptOpenGenericType,
        "AM0015" => AdaptRebindingFailed,
        "AM0016" => UnsafeNullConditionalReceiver,
        "AM0017" => UnsupportedNullConditionalExpression,
        "AM0018" => AdaptGenericMethodUnsupported,
        "AM0019" => UnsupportedSwitchPattern,
        "AM0020" => UnsupportedExtensionMember,
        "AM0021" => InvalidMapperDeclaration,
        "AM0022" => GeneratedMemberConflict,
        "AM0023" => UpdatableNotUpdatableInPlace,
        "AM0024" => InvalidGeneratedName,
        "AM0025" => UnsupportedMappingMethod,
        "AM0026" => InaccessibleInlinedMember,
        "AM0027" => UnsupportedExpressionTreeSyntax,
        "AM0028" => OpaqueHelperCall,
        "AM0029" => OpaqueProperty,
        _ => null
    };
}
