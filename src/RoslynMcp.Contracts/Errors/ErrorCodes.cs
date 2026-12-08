namespace RoslynMcp.Contracts.Errors;

/// <summary>
/// Machine-readable error codes for refactoring operations.
/// Organized by category: 1xxx=Input, 2xxx=Resource, 3xxx=Semantic, 4xxx=System, 5xxx=Environment.
/// </summary>
public static class ErrorCodes
{
    // ============================================
    // Input Validation Errors (1xxx)
    // ============================================

    /// <summary>Source file path is malformed.</summary>
    public const string InvalidSourcePath = "1001";

    /// <summary>Target file path is malformed.</summary>
    public const string InvalidTargetPath = "1002";

    /// <summary>Symbol name contains invalid characters.</summary>
    public const string InvalidSymbolName = "1003";

    /// <summary>Namespace format is invalid.</summary>
    public const string InvalidNamespace = "1004";

    /// <summary>Required parameter not provided.</summary>
    public const string MissingRequiredParam = "1005";

    /// <summary>Line number out of valid range.</summary>
    public const string InvalidLineNumber = "1006";

    /// <summary>Column number out of valid range.</summary>
    public const string InvalidColumnNumber = "1007";

    /// <summary>Selection start must be before end.</summary>
    public const string InvalidSelectionRange = "1008";

    /// <summary>New name is invalid for this symbol type.</summary>
    public const string InvalidNewName = "1009";

    /// <summary>Parameter type is not valid C# type.</summary>
    public const string InvalidParameterType = "1010";

    /// <summary>Parameter position out of range.</summary>
    public const string InvalidParameterPosition = "1011";

    /// <summary>Member list contains invalid member names.</summary>
    public const string InvalidMemberList = "1012";

    /// <summary>Default value does not match parameter type.</summary>
    public const string InvalidDefaultValue = "1013";

    /// <summary>Visibility modifier is not valid.</summary>
    public const string InvalidVisibility = "1014";

    /// <summary>Return type is not valid C# type.</summary>
    public const string InvalidReturnType = "1015";

    /// <summary>Selection range is empty.</summary>
    public const string EmptySelection = "1016";

    // ============================================
    // Resource Errors (2xxx)
    // ============================================

    /// <summary>Source file does not exist.</summary>
    public const string SourceFileNotFound = "2001";

    /// <summary>Source file not part of loaded solution.</summary>
    public const string SourceNotInWorkspace = "2002";

    /// <summary>No symbol found at specified location.</summary>
    public const string SymbolNotFound = "2003";

    /// <summary>Multiple symbols match; provide line number.</summary>
    public const string SymbolAmbiguous = "2004";

    /// <summary>No solution currently loaded.</summary>
    public const string WorkspaceNotLoaded = "2005";

    /// <summary>No method found at specified location.</summary>
    public const string MethodNotFound = "2006";

    /// <summary>No variable found at specified location.</summary>
    public const string VariableNotFound = "2007";

    /// <summary>No field found at specified location.</summary>
    public const string FieldNotFound = "2008";

    /// <summary>Interface not found in workspace.</summary>
    public const string InterfaceNotFound = "2009";

    /// <summary>Base class not found.</summary>
    public const string BaseClassNotFound = "2010";

    /// <summary>No derived classes found.</summary>
    public const string DerivedClassesNotFound = "2011";

    /// <summary>Member not found in type.</summary>
    public const string MemberNotFound = "2012";

    /// <summary>No expression found at selection.</summary>
    public const string ExpressionNotFound = "2013";

    /// <summary>No statement found at selection.</summary>
    public const string StatementNotFound = "2014";

    /// <summary>Type not found at specified location.</summary>
    public const string TypeNotFound = "2015";

    /// <summary>Parameter not found.</summary>
    public const string ParameterNotFound = "2016";

    /// <summary>No constructor found.</summary>
    public const string ConstructorNotFound = "2017";

    /// <summary>No overridable member found.</summary>
    public const string OverrideTargetNotFound = "2018";

    /// <summary>No implementations found for symbol.</summary>
    public const string NoImplementationsFound = "2019";

    /// <summary>Symbol kind not valid for requested query.</summary>
    public const string InvalidSymbolKind = "2020";

    // ============================================
    // Semantic Errors (3xxx)
    // ============================================

    /// <summary>Symbol type cannot be moved (method, field, etc.).</summary>
    public const string SymbolNotMoveable = "3001";

    /// <summary>Nested types cannot be moved independently.</summary>
    public const string SymbolIsNested = "3002";

    /// <summary>Target location already has type with same name.</summary>
    public const string NameCollision = "3003";

    /// <summary>Source and target are the same.</summary>
    public const string SameLocation = "3004";

    /// <summary>Move would create circular dependency.</summary>
    public const string CircularReference = "3005";

    /// <summary>Move would break accessibility constraints.</summary>
    public const string BreaksAccessibility = "3006";

    // --------------------------------------------
    // Rename Errors (3010-3018)
    // --------------------------------------------

    /// <summary>New name conflicts with existing symbol in scope.</summary>
    public const string NameConflictScope = "3010";

    /// <summary>New name is a C# reserved keyword.</summary>
    public const string ReservedKeyword = "3011";

    /// <summary>New name hides inherited member.</summary>
    public const string HidesBaseMember = "3012";

    /// <summary>New name conflicts with type parameter.</summary>
    public const string ConflictsWithTypeParameter = "3013";

    /// <summary>Rename would create ambiguous overloads.</summary>
    public const string RenameWouldBreakOverload = "3014";

    /// <summary>Constructors cannot be renamed directly.</summary>
    public const string CannotRenameConstructor = "3015";

    /// <summary>Destructors cannot be renamed directly.</summary>
    public const string CannotRenameDestructor = "3016";

    /// <summary>Operators cannot be renamed.</summary>
    public const string CannotRenameOperator = "3017";

    /// <summary>Cannot rename symbols from external assemblies.</summary>
    public const string CannotRenameExternal = "3018";

    /// <summary>Destination file already exists.</summary>
    public const string TargetFileExists = "3019";

    // --------------------------------------------
    // Conversion Errors (3020-3029)
    // --------------------------------------------

    /// <summary>Syntax cannot be converted in the requested direction.</summary>
    public const string CannotConvert = "3020";

    // --------------------------------------------
    // Extract Errors (3030-3039)
    // --------------------------------------------

    /// <summary>Selection does not form valid extractable code.</summary>
    public const string InvalidSelection = "3030";

    /// <summary>Selection contains yield statements.</summary>
    public const string ContainsYield = "3031";

    /// <summary>Selection has unresolvable control flow.</summary>
    public const string UnresolvableControlFlow = "3032";

    /// <summary>Selection crosses incompatible scopes.</summary>
    public const string SelectionCrossesScopes = "3033";

    /// <summary>Selection has multiple entry points.</summary>
    public const string MultipleEntryPoints = "3034";

    /// <summary>Selection has multiple exit points.</summary>
    public const string MultipleExitPoints = "3035";

    /// <summary>Type has no extractable members.</summary>
    public const string NoExtractableMembers = "3036";

    /// <summary>Expression is not a compile-time constant.</summary>
    public const string NotCompileTimeConstant = "3037";

    /// <summary>Expression has side effects.</summary>
    public const string ExpressionHasSideEffects = "3038";

    /// <summary>Selection captures ref local.</summary>
    public const string CapturesRefLocal = "3039";

    // --------------------------------------------
    // Generate Errors (3060-3065)
    // --------------------------------------------

    /// <summary>No fields or properties available for generation.</summary>
    public const string NoMembersToGenerate = "3055";

    /// <summary>Type already has the requested override (Equals, GetHashCode, ToString).</summary>
    public const string AlreadyHasOverride = "3056";

    /// <summary>Constructor with same signature exists.</summary>
    public const string ConstructorExists = "3060";

    /// <summary>Interface member already implemented.</summary>
    public const string MemberAlreadyImplemented = "3061";

    /// <summary>Override already exists.</summary>
    public const string OverrideAlreadyExists = "3062";

    /// <summary>No overridable members.</summary>
    public const string NoOverridableMembers = "3063";

    /// <summary>Cannot add constructor to static class.</summary>
    public const string TypeIsStatic = "3064";

    /// <summary>Interface member conflicts.</summary>
    public const string InterfaceMemberConflict = "3065";

    // --------------------------------------------
    // Extract Interface/Base Class Errors (3070-3079)
    // --------------------------------------------

    /// <summary>Interface with same name already exists.</summary>
    public const string InterfaceAlreadyExists = "3070";

    /// <summary>Cannot extract from static type.</summary>
    public const string CannotExtractFromStatic = "3071";

    /// <summary>Member is not public and cannot be extracted to interface.</summary>
    public const string MemberNotPublic = "3072";

    /// <summary>Type already has a base class other than Object.</summary>
    public const string TypeAlreadyHasBase = "3073";

    /// <summary>Member cannot be moved to base class.</summary>
    public const string MemberNotMoveable = "3074";

    // --------------------------------------------
    // Async Conversion Errors (3080-3089)
    // --------------------------------------------

    /// <summary>Method is already async.</summary>
    public const string AlreadyAsync = "3080";

    /// <summary>Method has no awaitable calls to convert.</summary>
    public const string NoAsyncCalls = "3081";

    /// <summary>Cannot convert iterator method to async.</summary>
    public const string CannotConvertIterator = "3082";

    /// <summary>
    /// An inserted <c>await</c> would sit inside a <c>using</c> statement/declaration
    /// holding a ref-like resource, or inside a <c>foreach</c> over a ref-like
    /// collection or ref-struct enumerator (CS4007). #3358
    /// </summary>
    public const string AwaitInsideRefLikeScope = "3083";

    // --------------------------------------------
    // Inline/Variable Errors (3090-3099)
    // --------------------------------------------

    /// <summary>Variable has multiple assignments.</summary>
    public const string MultipleAssignments = "3090";

    /// <summary>Variable is used in ref/out context.</summary>
    public const string UsedInRefContext = "3091";

    /// <summary>Expression type is void.</summary>
    public const string ExpressionIsVoid = "3092";

    /// <summary>Cannot inline expression with side effects.</summary>
    public const string CannotInlineSideEffects = "3093";

    /// <summary>Recursive methods cannot be inlined.</summary>
    public const string MethodIsRecursive = "3094";

    /// <summary>Virtual, override, or abstract methods cannot be inlined.</summary>
    public const string MethodIsVirtual = "3095";

    /// <summary>Method has no body (abstract, extern, partial declaration, or interface member).</summary>
    public const string MethodHasNoBody = "3096";

    /// <summary>No call sites found for the method.</summary>
    public const string NoCallSitesFound = "3097";

    /// <summary>Method body contains preprocessor directives that cannot be safely inlined.</summary>
    public const string CannotInlineDirectives = "3098";

    /// <summary>Field is not a const or compile-time constant (inline spec 3055 NOT_A_CONSTANT).</summary>
    public const string NotAConstant = "3055";

    /// <summary>Removing a public API constant would break ABI (inline spec 3056 PUBLIC_API_CONSTANT).</summary>
    public const string PublicApiConstant = "3056";

    /// <summary>Constant is used in an attribute argument (inline spec 3059 CONSTANT_IN_ATTRIBUTE).</summary>
    public const string ConstantInAttribute = "3059";

    // --------------------------------------------
    // Region/Range Errors (3100-3109)
    // --------------------------------------------

    /// <summary>Start/end line range is invalid for data or control flow analysis.</summary>
    public const string InvalidRegion = "3100";

    // --------------------------------------------
    // Hierarchy Errors (3105-3110)
    // --------------------------------------------

    /// <summary>Member depends on derived-only members that are not being pulled.</summary>
    public const string MemberDependsOnDerived = "3105";

    /// <summary>Target base class is sealed.</summary>
    public const string BaseClassIsSealed = "3106";

    /// <summary>Type has no base class or interface to pull members to.</summary>
    public const string NoCommonBase = "3107";

    /// <summary>Member name or signature already exists on the target type.</summary>
    public const string ConflictsWithExistingMember = "3108";

    /// <summary>Base class or interface is not editable (external assembly).</summary>
    public const string BaseClassNotEditable = "3109";

    /// <summary>Member cannot be declared on an interface (field, constructor, static, or non-public).</summary>
    public const string MemberNotInterfaceCompatible = "3110";

    /// <summary>Derived class or interface is not editable (external assembly).</summary>
    public const string DerivedClassNotEditable = "3111";

    /// <summary>Member is required by an interface or abstract contract and cannot be removed from the base.</summary>
    public const string MemberRequiredByContract = "3112";

    /// <summary>No type-annotation references can be rewritten to the chosen base.</summary>
    public const string NoEligibleReferences = "3113";

    /// <summary>Candidate references use members that do not exist on the chosen base.</summary>
    public const string BaseCannotSatisfyUsedMembers = "3114";

    /// <summary>A document containing eligible references is not editable.</summary>
    public const string DocumentNotEditable = "3115";

    // --------------------------------------------
    // Introduce Field Errors (3116-3118)
    // --------------------------------------------

    /// <summary>Containing type cannot host the field, or the expression type is not a valid field type.</summary>
    public const string InvalidTargetType = "3116";

    /// <summary>Expression cannot be used as a field initializer.</summary>
    public const string ExpressionNotFieldInitializable = "3117";

    /// <summary>Expression captures local variable or parameter state.</summary>
    public const string ExpressionCapturesLocal = "3118";

    // --------------------------------------------
    // Safe Delete Errors (3119)
    // --------------------------------------------

    /// <summary>Cannot safely delete the symbol because remaining references exist.</summary>
    public const string MemberHasUsages = "3119";

    // --------------------------------------------
    // Make Static / Make Non-Static Errors (3120-3123)
    // --------------------------------------------

    /// <summary>Cannot make static because the method uses instance members.</summary>
    public const string UsesInstanceMembers = "3120";

    /// <summary>Member is already static.</summary>
    public const string AlreadyStatic = "3121";

    /// <summary>Member is already an instance member.</summary>
    public const string AlreadyInstance = "3122";

    /// <summary>Cannot make non-static because no valid instance receiver exists for a call site.</summary>
    public const string NoValidInstanceReceiver = "3123";

    // --------------------------------------------
    // Convert Body Errors (3124)
    // --------------------------------------------

    /// <summary>Member already uses a block body.</summary>
    public const string AlreadyBlockBody = "3124";

    // --------------------------------------------
    // Generate Method Stub Errors (3125)
    // --------------------------------------------

    /// <summary>Cannot infer a return type from the call-site usage; provide returnType.</summary>
    public const string CannotInferReturnType = "3125";

    /// <summary>No unimplemented abstract members remain on the selected type.</summary>
    public const string NoUnimplementedAbstractMembers = "3126";

    // --------------------------------------------
    // Signature Errors (3127-3135)
    // 3060-3066 and 3080-3089 are already shipped for generate/async.
    // --------------------------------------------

    /// <summary>Parameter with this name already exists on the method.</summary>
    public const string ParameterAlreadyExists = "3127";

    /// <summary>Required parameters cannot follow optional parameters.</summary>
    public const string RequiredAfterOptional = "3128";

    /// <summary>A params parameter must remain last in the parameter list.</summary>
    public const string ParamsNotLast = "3129";

    /// <summary>A method reference is not a supported invocation and cannot be updated (method group, delegate).</summary>
    public const string UnsupportedCallSite = "3130";

    /// <summary>Parameter is referenced in the method body and force is false.</summary>
    public const string ParameterUsedInBody = "3131";

    /// <summary>Modified signature matches an existing overload on the containing type.</summary>
    public const string SignatureMatchesOverload = "3132";

    /// <summary>New return type is not compatible with existing return statements.</summary>
    public const string ReturnTypeIncompatible = "3133";

    /// <summary>Return statements cannot be converted to the new type.</summary>
    public const string CannotConvertReturn = "3134";

    /// <summary>Async methods and Task/ValueTask return types are out of leftover scope.</summary>
    public const string AsyncReturnTypeUnsupported = "3135";

    /// <summary>Folder layout updates are not implemented for this operation.</summary>
    public const string FolderUpdateNotSupported = "3136";

    /// <summary>Destination folder already exists.</summary>
    public const string DestinationFolderExists = "3137";

    /// <summary>Folder path does not correspond to the namespace being renamed.</summary>
    public const string FolderDoesNotMatchNamespace = "3138";

    /// <summary>Destination folder would be nested inside the source folder.</summary>
    public const string DestinationNestedInSource = "3139";

    /// <summary>Matching folder contains a project file and cannot be moved.</summary>
    public const string FolderContainsProjectFile = "3140";

    /// <summary>Explicit Compile item uses a wildcard or list that cannot be updated for the folder move.</summary>
    public const string UnsupportedCompileItem = "3141";

    /// <summary>Cannot extract a nested type's base class to a separate file.</summary>
    public const string CannotExtractNestedToSeparateFile = "3142";

    /// <summary>generate_tostring format is not "interpolated" or "stringbuilder".</summary>
    public const string InvalidToStringFormat = "3143";

    /// <summary>Type already implements IEquatable&lt;T&gt; or already has a compatible typed Equals.</summary>
    public const string AlreadyImplementsIEquatable = "3144";

    /// <summary>Type already declares operator == or operator !=.</summary>
    public const string AlreadyHasEqualityOperators = "3145";

    /// <summary>callSuper was requested but the immediate base is System.Object or System.ValueType.</summary>
    public const string CallSuperOnObjectBase = "3146";

    /// <summary>callSuper was requested but the immediate base's Equals(object), GetHashCode, or ToString is abstract.</summary>
    public const string CallSuperOnAbstractBase = "3147";

    /// <summary>classBaseCopy was requested without copyConstructor.</summary>
    public const string ClassBaseCopyRequiresCopyConstructor = "3148";

    /// <summary>callBase was requested together with copyConstructor.</summary>
    public const string CallBaseConflictsWithCopyConstructor = "3149";

    /// <summary>callBase was requested but no accessible base constructor matches the generated parameters.</summary>
    public const string NoMatchingBaseConstructor = "3150";

    /// <summary>callBase found two equally matching accessible base constructors.</summary>
    public const string AmbiguousBaseConstructor = "3151";

    /// <summary>
    /// Two existing overrides share a name and none matches the selected signature.
    /// </summary>
    public const string OverrideExists = "3152";

    // --------------------------------------------
    // Invert If Errors (3153-3154)
    // --------------------------------------------

    /// <summary>No if statement found at the specified location (if keyword line / optional column).</summary>
    public const string NoIfStatementAtLocation = "3153";

    /// <summary>Condition cannot be safely inverted (for example it introduces a pattern or out variable).</summary>
    public const string ConditionNotInvertible = "3154";

    // --------------------------------------------
    // Add / Remove Braces Errors (3155-3158)
    // Spec UC-A5 / UC-A6 list 3119-3122; those codes already ship for
    // safe-delete / make-static. invert_if used 3153-3154 for the same reason.
    // --------------------------------------------

    /// <summary>No control statement found at the specified location (statement scope).</summary>
    public const string NoControlStatement = "3155";

    /// <summary>The targeted control statement already has braces (statement scope).</summary>
    public const string AlreadyHasBraces = "3156";

    /// <summary>The targeted control statement has no braces to remove (statement scope).</summary>
    public const string NoBracesToRemove = "3157";

    /// <summary>The targeted block does not contain exactly one statement (statement scope).</summary>
    public const string MultipleStatementsInBlock = "3158";

    // --------------------------------------------
    // Simplify Name Errors (3159)
    // Spec UC-A8 lists 3123; that code already ships as NoValidInstanceReceiver.
    // invert_if / add_braces / remove_braces used 3153-3158 for the same reason.
    // --------------------------------------------

    /// <summary>No names can be simplified in the requested scope.</summary>
    public const string NoSimplifiableNames = "3159";

    // ============================================
    // System Errors (4xxx)
    // ============================================

    /// <summary>Another operation in progress.</summary>
    public const string WorkspaceBusy = "4001";

    /// <summary>Cannot read/write files.</summary>
    public const string FilesystemError = "4002";

    /// <summary>Roslyn operation failed unexpectedly.</summary>
    public const string RoslynError = "4003";

    /// <summary>Changes would break compilation.</summary>
    public const string CompilationError = "4004";

    /// <summary>Operation exceeded time limit.</summary>
    public const string Timeout = "4005";

    // ============================================
    // Environment Errors (5xxx)
    // ============================================

    /// <summary>MSBuild not available.</summary>
    public const string MsBuildNotFound = "5001";

    /// <summary>Roslyn assemblies not loadable.</summary>
    public const string RoslynNotAvailable = "5002";

    /// <summary>.NET SDK not found.</summary>
    public const string SdkNotFound = "5003";

    /// <summary>Could not load solution.</summary>
    public const string SolutionLoadFailed = "5004";
}
