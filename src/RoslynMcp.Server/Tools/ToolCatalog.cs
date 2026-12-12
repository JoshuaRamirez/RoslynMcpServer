using RoslynMcp.Core.Workspace;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// The tools the server lists. Edit tools are wrapped in <see cref="TidyToolHandler"/>, so they take <c>tidy</c>.
/// </summary>
public static class ToolCatalog
{
    /// <summary>
    /// Registers every served tool.
    /// </summary>
    /// <param name="registry">Registry to fill.</param>
    /// <param name="provider">Workspace provider for the tools.</param>
    /// <param name="sessions">Warm-session manager for the transaction and predicate-query tools.</param>
    public static void RegisterAll(ToolRegistry registry, IWorkspaceProvider provider, SolutionSessionManager sessions)
    {
        void Edit(IToolHandler tool) => registry.Register(new TidyToolHandler(tool));

        // Diagnostics
        registry.Register(new DiagnoseTool(provider, registry.GetToolNames));

        // Navigation and query
        registry.Register(ConsolidatedTools.FindReferences(provider));
        registry.Register(new GoToDefinitionTool(provider));
        registry.Register(new GetSymbolInfoTool(provider));
        registry.Register(new FindImplementationsTool(provider));
        registry.Register(new SearchSymbolsTool(provider));
        registry.Register(new GetTypeHierarchyTool(provider));
        registry.Register(new GetDocumentOutlineTool(provider));
        registry.Register(new RoslynQuerySymbolsTool(sessions));

        // Analysis
        registry.Register(new GetDiagnosticsTool(provider));
        registry.Register(new GetCodeMetricsTool(provider));
        registry.Register(ConsolidatedTools.AnalyzeFlow(provider));

        // Hygiene (not tidied: they are the tidy steps)
        registry.Register(new OrganizeUsingsTool(provider));
        registry.Register(new FormatDocumentTool(provider));

        // Rename and move
        Edit(new RenameSymbolTool(provider));
        Edit(new RenameNamespaceTool(provider));
        registry.Register(new RenameFileToMatchTypeTool(provider));
        Edit(new MoveTypeToFileTool(provider));
        Edit(new MoveTypeToNamespaceTool(provider));

        // Extract and introduce
        Edit(new ExtractMethodTool(provider));
        Edit(new ExtractVariableTool(provider));
        Edit(new ExtractConstantTool(provider));
        Edit(new ExtractInterfaceTool(provider));
        Edit(new ExtractBaseClassTool(provider));
        Edit(new IntroduceFieldTool(provider));
        Edit(new IntroduceParameterTool(provider));

        // Inline and delete
        Edit(ConsolidatedTools.InlineSymbol(provider));
        Edit(new SafeDeleteTool(provider));

        // Signatures
        Edit(new ChangeSignatureTool(provider));
        Edit(new AddParameterTool(provider));
        Edit(new RemoveParameterTool(provider));
        Edit(new ReorderParametersTool(provider));
        Edit(new ChangeReturnTypeTool(provider));
        Edit(ConsolidatedTools.SetStatic(provider));

        // Types and hierarchy
        Edit(new EncapsulateFieldTool(provider));
        Edit(new PullMembersUpTool(provider));
        Edit(new PushMembersDownTool(provider));
        Edit(new UseBaseTypeTool(provider));
        Edit(ConsolidatedTools.ImplementMembers(provider));

        // Generate
        Edit(new GenerateConstructorTool(provider));
        Edit(new GenerateOverridesTool(provider));
        Edit(new GenerateEqualsHashCodeTool(provider));
        Edit(new GenerateToStringTool(provider));
        Edit(new GeneratePropertyTool(provider));
        Edit(new GenerateMethodStubTool(provider));
        Edit(new AddNullChecksTool(provider));

        // Convert and rewrite
        Edit(new ConvertToAsyncTool(provider));
        Edit(new ConvertExpressionBodyTool(provider));
        Edit(new ConvertToBlockBodyTool(provider));
        Edit(new ConvertPropertyTool(provider));
        Edit(ConsolidatedTools.ConvertToNamedType(provider));
        Edit(ConsolidatedTools.ConvertStatement(provider));
        Edit(ConsolidatedTools.EditBraces(provider));
        Edit(new SimplifyNameTool(provider));

        // Multi-step transactions on a warm session (own result shape; not tidied)
        registry.Register(new RoslynTransactionTool(sessions));
    }
}
