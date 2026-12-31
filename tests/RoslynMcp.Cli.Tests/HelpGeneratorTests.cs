using RoslynMcp.Cli;
using Xunit;

namespace RoslynMcp.Cli.Tests;

public class HelpGeneratorTests
{
    [Fact]
    public void GenerateGlobalHelp_ContainsUsage()
    {
        var registry = ToolRegistry.BuildDefault();
        var help = HelpGenerator.GenerateGlobalHelp(registry);
        Assert.Contains("USAGE:", help);
        Assert.Contains("roslyn-cli", help);
    }

    [Fact]
    public void GenerateGlobalHelp_Lists66Tools()
    {
        var registry = ToolRegistry.BuildDefault();
        var help = HelpGenerator.GenerateGlobalHelp(registry);
        Assert.Contains("Total: 68 tools", help);
        Assert.Contains("pull-members-up", help);
        Assert.Contains("push-members-down", help);
        Assert.Contains("use-base-type", help);
        Assert.Contains("introduce-field", help);
        Assert.Contains("safe-delete", help);
        Assert.Contains("make-static", help);
        Assert.Contains("make-non-static", help);
        Assert.Contains("convert-to-block-body", help);
        Assert.Contains("invert-if", help);
        Assert.Contains("add-braces", help);
        Assert.Contains("remove-braces", help);
        Assert.Contains("simplify-name", help);
        Assert.Contains("generate-property", help);
        Assert.Contains("generate-method-stub", help);
        Assert.Contains("implement-abstract", help);
        Assert.Contains("inline-constant", help);
        Assert.Contains("add-parameter", help);
        Assert.Contains("remove-parameter", help);
        Assert.Contains("reorder-parameters", help);
        Assert.Contains("change-return-type", help);
        Assert.Contains("convert-anonymous-to-class", help);
        Assert.Contains("convert-tuple-to-struct", help);
        Assert.Contains("rename-file-to-match-type", help);
        Assert.Contains("rename-namespace", help);
    }

    [Fact]
    public void GenerateGlobalHelp_ContainsCategories()
    {
        var registry = ToolRegistry.BuildDefault();
        var help = HelpGenerator.GenerateGlobalHelp(registry);
        Assert.Contains("REFACTORING", help);
        Assert.Contains("QUERY", help);
        Assert.Contains("DIAGNOSTIC", help);
    }

    [Fact]
    public void GenerateToolHelp_ContainsToolName()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("rename-symbol")!;
        var help = HelpGenerator.GenerateToolHelp(tool);
        Assert.Contains("rename-symbol", help);
        Assert.Contains("Rename any C# symbol", help);
    }

    [Fact]
    public void GenerateToolHelp_ContainsUsage()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("find-references")!;
        var help = HelpGenerator.GenerateToolHelp(tool);
        Assert.Contains("USAGE:", help);
        Assert.Contains("find-references", help);
    }

    [Theory]
    [InlineData("SourceFile", "source-file")]
    [InlineData("SymbolName", "symbol-name")]
    [InlineData("Line", "line")]
    [InlineData("NewName", "new-name")]
    [InlineData("SeverityFilter", "severity-filter")]
    public void PascalToKebab_ConvertsCorrectly(string pascal, string expected)
    {
        Assert.Equal(expected, HelpGenerator.PascalToKebab(pascal));
    }

    [Fact]
    public void PascalToKebab_EmptyString_ReturnsEmpty()
    {
        Assert.Equal("", HelpGenerator.PascalToKebab(""));
    }

    [Theory]
    [InlineData("XMLPath", "xml-path")]
    [InlineData("IP", "ip")]
    [InlineData("SQLQuery", "sql-query")]
    [InlineData("HTMLParser", "html-parser")]
    [InlineData("IOStream", "io-stream")]
    [InlineData("XMLFile", "xml-file")]
    public void PascalToKebab_ConsecutiveCapitals_HandlesAcronyms(string pascal, string expected)
    {
        Assert.Equal(expected, HelpGenerator.PascalToKebab(pascal));
    }

    [Fact]
    public void GenerateToolHelp_FormatDocument_ShowsPreview()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("format-document")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("format-document", help);
        Assert.Contains("preview", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("without applying", tool.Description, StringComparison.OrdinalIgnoreCase);

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_FormatDocument_ShowsAllFiles()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("format-document")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("format-document", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_AnalyzeControlFlow_ShowsStartAndEndColumn()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("analyze-control-flow")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("analyze-control-flow", help);
        Assert.Contains("--start-line", help);
        Assert.Contains("--end-line", help);
        Assert.Contains("--start-column", help);
        Assert.Contains("--end-column", help);
        Assert.Contains("startColumn", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("endColumn", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("whole-line", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];
        Assert.Contains("--start-line", requiredSection);
        Assert.Contains("--end-line", requiredSection);
        Assert.DoesNotContain("--start-column", requiredSection);
        Assert.DoesNotContain("--end-column", requiredSection);
        Assert.Contains("--start-column", optionalSection);
        Assert.Contains("--end-column", optionalSection);
        Assert.Contains("int?", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_AnalyzeDataFlow_ShowsStartAndEndColumn()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("analyze-data-flow")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("analyze-data-flow", help);
        Assert.Contains("--start-line", help);
        Assert.Contains("--end-line", help);
        Assert.Contains("--start-column", help);
        Assert.Contains("--end-column", help);
        Assert.Contains("startColumn", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("endColumn", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("whole-line", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];
        Assert.Contains("--start-line", requiredSection);
        Assert.Contains("--end-line", requiredSection);
        Assert.DoesNotContain("--start-column", requiredSection);
        Assert.DoesNotContain("--end-column", requiredSection);
        Assert.Contains("--start-column", optionalSection);
        Assert.Contains("--end-column", optionalSection);
        Assert.Contains("int?", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_IntroduceParameter_ShowsColumn()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("introduce-parameter")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("introduce-parameter", help);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("FirstOrDefault", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile, variableName, and line are required", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];
        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--variable-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_IntroduceField_ShowsAllFiles()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("introduce-field")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("introduce-field", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile, startLine, startColumn, endLine, endColumn, and fieldName are required", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];
        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--start-line", optionalSection);
        Assert.Contains("--start-column", optionalSection);
        Assert.Contains("--end-line", optionalSection);
        Assert.Contains("--end-column", optionalSection);
        Assert.Contains("--field-name", optionalSection);
        Assert.Contains("--is-readonly", optionalSection);
        Assert.Contains("--is-static", optionalSection);
        Assert.Contains("--initialize-in-constructor", optionalSection);
        Assert.Contains("--replace-all", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_ExtractConstant_ShowsAllFiles()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("extract-constant")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("extract-constant", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile, startLine, startColumn, endLine, endColumn, and constantName are required", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];
        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--start-line", optionalSection);
        Assert.Contains("--start-column", optionalSection);
        Assert.Contains("--end-line", optionalSection);
        Assert.Contains("--end-column", optionalSection);
        Assert.Contains("--constant-name", optionalSection);
        Assert.Contains("--visibility", optionalSection);
        Assert.Contains("--replace-all", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_ExtractMethod_ShowsAllFiles()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("extract-method")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("extract-method", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile, startLine, startColumn, endLine, endColumn, and methodName are required", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];
        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--start-line", optionalSection);
        Assert.Contains("--start-column", optionalSection);
        Assert.Contains("--end-line", optionalSection);
        Assert.Contains("--end-column", optionalSection);
        Assert.Contains("--method-name", optionalSection);
        Assert.Contains("--visibility", optionalSection);
        Assert.Contains("--make-static", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_ExtractVariable_ShowsAllFiles()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("extract-variable")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("extract-variable", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile, startLine, startColumn, endLine, endColumn, and variableName are required", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];
        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--start-line", optionalSection);
        Assert.Contains("--start-column", optionalSection);
        Assert.Contains("--end-line", optionalSection);
        Assert.Contains("--end-column", optionalSection);
        Assert.Contains("--variable-name", optionalSection);
        Assert.Contains("--use-var", optionalSection);
        Assert.Contains("--replace-all", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_ExtractInterface_ShowsSeparateFile()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("extract-interface")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("--separate-file", help);
        Assert.Contains("--all-files", help);
        Assert.Contains("--line", help);
        Assert.Contains("--column", help);
        Assert.Contains("line", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("FirstOrDefault", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile, typeName, and interfaceName are required", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];
        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--type-name", optionalSection);
        Assert.Contains("--interface-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--separate-file", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_ExtractBaseClass_ShowsSeparateFile()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("extract-base-class")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("--separate-file", help);
        Assert.Contains("--all-files", help);
        Assert.Contains("--line", help);
        Assert.Contains("--column", help);
        Assert.Contains("line", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("FirstOrDefault", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile, typeName, baseClassName, and members are required", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];
        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--type-name", optionalSection);
        Assert.Contains("--base-class-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--separate-file", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_PullMembersUp_ShowsLine()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("pull-members-up")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("pull-members-up", help);
        Assert.Contains("--all-files", help);
        Assert.Contains("--line", help);
        Assert.Contains("--column", help);
        Assert.Contains("line", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("FirstOrDefault", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile, typeName, and members are required", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];
        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--type-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--target-base-type", optionalSection);
        Assert.Contains("--make-abstract", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_PushMembersDown_ShowsLine()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("push-members-down")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("push-members-down", help);
        Assert.Contains("--all-files", help);
        Assert.Contains("--line", help);
        Assert.Contains("--column", help);
        Assert.Contains("line", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("FirstOrDefault", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile, typeName, and members are required", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];
        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--type-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--target-derived-types", optionalSection);
        Assert.Contains("--leave-abstract", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_UseBaseType_ShowsLine()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("use-base-type")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("use-base-type", help);
        Assert.Contains("--line", help);
        Assert.Contains("--column", help);
        Assert.Contains("line", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("FirstOrDefault", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile and typeName are required", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--type-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--target-base-type", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_MoveTypeToFile_ShowsColumn()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("move-type-to-file")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("move-type-to-file", help);
        Assert.Contains("--line", help);
        Assert.Contains("--column", help);
        Assert.Contains("line", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("omitted-line", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile, symbolName, and targetFile are required", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--symbol-name", optionalSection);
        Assert.Contains("--target-file", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--create-target-file", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_MoveTypeToNamespace_ShowsColumn()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("move-type-to-namespace")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("move-type-to-namespace", help);
        Assert.Contains("--line", help);
        Assert.Contains("--column", help);
        Assert.Contains("line", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("omitted-line", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile and symbolName are required", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--target-namespace", requiredSection);
        Assert.DoesNotContain("--source-file", requiredSection);
        Assert.DoesNotContain("--symbol-name", requiredSection);
        Assert.DoesNotContain("--all-files", requiredSection);
        Assert.DoesNotContain("--line", requiredSection);
        Assert.DoesNotContain("--column", requiredSection);
        Assert.DoesNotContain("--update-file-location", requiredSection);
        Assert.DoesNotContain("--preview", requiredSection);

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--symbol-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--update-file-location", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_GetCodeMetrics_ShowsColumn()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-code-metrics")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("get-code-metrics", help);
        Assert.Contains("--line", help);
        Assert.Contains("--column", help);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("omitted-line", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");

        var optionalSection = optionalIdx >= 0 ? help[optionalIdx..] : help;
        var requiredSection = requiredIdx >= 0 && optionalIdx > requiredIdx
            ? help[requiredIdx..optionalIdx]
            : string.Empty;

        Assert.DoesNotContain("--column", requiredSection);
        Assert.DoesNotContain("--line", requiredSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--line", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_GenerateEqualsHashCode_ShowsImplementIEquatable()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("generate-equals-hashcode")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("generate-equals-hashcode", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--type-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--fields", optionalSection);
        Assert.Contains("--implement-i-equatable", help);
        Assert.Contains("--generate-operators", help);
        Assert.Contains("--replace-existing", help);
        Assert.Contains("--use-hash-code-combine", help);
        Assert.Contains("--include-properties", help);
        Assert.Contains("--call-super", help);
        Assert.Contains("--include-inherited-members", help);
        Assert.Contains("line", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("FirstOrDefault", tool.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GenerateToolHelp_GenerateToString_ShowsIncludeInheritedMembers()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("generate-tostring")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("generate-tostring", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("--include-inherited-members", help);
        Assert.Contains("--include-properties", help);
        Assert.Contains("--format", help);
        Assert.Contains("--replace-existing", help);
        Assert.Contains("--call-super", help);
        Assert.Contains("--line", help);
        Assert.Contains("--column", help);
        Assert.Contains("line", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("FirstOrDefault", tool.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GenerateToolHelp_ShowsParamsAsKebabCase()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("rename-symbol")!;
        var help = HelpGenerator.GenerateToolHelp(tool);
        // RenameSymbolParams should have source-file and new-name
        Assert.Contains("--source-file", help);
        Assert.Contains("--new-name", help);
    }

    [Fact]
    public void GenerateToolHelp_RequiredKeywordParams_ShownAsRequired()
    {
        // RenameSymbolParams keeps required SymbolName + NewName; SourceFile is nullable
        // so allFiles can omit it and appears under OPTIONAL with --all-files.
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("rename-symbol")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("REQUIRED:", help);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];
        Assert.DoesNotContain("--source-file", requiredSection);
        Assert.Contains("--symbol-name", requiredSection);
        Assert.Contains("--new-name", requiredSection);
        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_RenameSymbol_ShowsAllFiles()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("rename-symbol")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("rename-symbol", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--symbol-name", help);
        Assert.Contains("--new-name", help);
    }

    [Fact]
    public void GenerateToolHelp_GenerateToString_IncludePropertiesIsOptional_RequiredStringsStayRequired()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("generate-tostring")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--type-name", optionalSection);
        Assert.DoesNotContain("--include-properties", help[..optionalIdx]);
        Assert.DoesNotContain("--call-super", help[..optionalIdx]);
        Assert.DoesNotContain("--line", help[..optionalIdx]);
        Assert.DoesNotContain("--column", help[..optionalIdx]);

        Assert.Contains("--include-properties", optionalSection);
        Assert.Contains("--call-super", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GenerateToolHelp_GenerateConstructor_IncludePropertiesIsOptional_RequiredStringsStayRequired()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("generate-constructor")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("generate-constructor", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--type-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--include-properties", optionalSection);
        Assert.Contains("--include-inherited-members", optionalSection);
        Assert.Contains("--replace-existing", optionalSection);
        Assert.Contains("--visibility", optionalSection);
        Assert.Contains("--copy-constructor", optionalSection);
        Assert.Contains("--class-base-copy", optionalSection);
        Assert.Contains("--call-base", optionalSection);
        Assert.Contains("record class", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("line", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("FirstOrDefault", tool.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GenerateToolHelp_GenerateProperty_ReplaceExistingIsOptional()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("generate-property")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--type-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--replace-existing", optionalSection);
        Assert.Contains("--init-only", optionalSection);
        Assert.Contains("--preview", optionalSection);
        Assert.Contains("replaceExisting", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("line", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("FirstOrDefault", tool.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GenerateToolHelp_GenerateOverrides_ReplaceExistingIsOptional()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("generate-overrides")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--type-name", optionalSection);
        Assert.Contains("--replace-existing", optionalSection);
        Assert.Contains("--call-base", optionalSection);
        Assert.Contains("--members", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("replaceExisting", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("callBase", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("base.Prop", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("line", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("FirstOrDefault", tool.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GenerateToolHelp_ImplementInterface_LineIsOptional()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("implement-interface")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--type-name", optionalSection);
        Assert.Contains("--interface-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--replace-existing", optionalSection);
        Assert.Contains("--throw-not-implemented", optionalSection);
        Assert.Contains("--preview", optionalSection);
        Assert.Contains("line", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("FirstOrDefault", tool.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GenerateToolHelp_GenerateMethodStub_ShowsAllFiles()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("generate-method-stub")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("generate-method-stub", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--method-name", optionalSection);
        Assert.Contains("--throw-not-implemented", optionalSection);
        Assert.Contains("--generate-async", optionalSection);
        Assert.Contains("--visibility", optionalSection);
        Assert.Contains("--replace-existing", optionalSection);
        Assert.Contains("--preview", optionalSection);
        Assert.Contains("throwNotImplemented", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("replaceExisting", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("line", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("methodName", tool.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GenerateToolHelp_ImplementAbstract_ThrowNotImplementedIsOptional()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("implement-abstract")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("implement-abstract", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--type-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--throw-not-implemented", optionalSection);
        Assert.Contains("--members", optionalSection);
        Assert.Contains("--replace-existing", optionalSection);
        Assert.Contains("--preview", optionalSection);
        Assert.Contains("throwNotImplemented", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("replaceExisting", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("line", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("FirstOrDefault", tool.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GenerateToolHelp_RemoveBraces_ShowsAllFiles()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("remove-braces")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("remove-braces", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("limit the walk", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("covers that column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("exclusive-end", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--scope", optionalSection);
        Assert.Contains("--type-name", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_EncapsulateField_ShowsUpdateReferences()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("encapsulate-field")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("encapsulate-field", help);
        Assert.Contains("--line", help);
        Assert.Contains("--column", help);
        Assert.Contains("line", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("FirstOrDefault", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("updateReferences", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("limit the walk", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--field-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--update-references", optionalSection);
        Assert.Contains("--property-name", optionalSection);
        Assert.Contains("--read-only", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_AddNullChecks_ShowsColumn()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("add-null-checks")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("add-null-checks", help);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("limit the walk", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--method-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--style", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_ChangeSignature_ShowsColumn()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("change-signature")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("change-signature", help);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        // parameters stays required; sourceFile/methodName become optional with allFiles.
        Assert.Contains("--parameters", requiredSection);
        Assert.DoesNotContain("--source-file", requiredSection);
        Assert.DoesNotContain("--method-name", requiredSection);
        Assert.DoesNotContain("--column", requiredSection);
        Assert.DoesNotContain("--line", requiredSection);
        Assert.DoesNotContain("--preview", requiredSection);
        Assert.DoesNotContain("--all-files", requiredSection);

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--method-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--preview", optionalSection);
        Assert.Contains("--all-files", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_AddParameter_ShowsColumn()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("add-parameter")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("add-parameter", help);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("smallest method", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("start-line", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        // parameterName / parameterType stay required; sourceFile/methodName become optional with allFiles.
        Assert.Contains("--parameter-name", requiredSection);
        Assert.Contains("--parameter-type", requiredSection);
        Assert.DoesNotContain("--source-file", requiredSection);
        Assert.DoesNotContain("--method-name", requiredSection);
        Assert.DoesNotContain("--column", requiredSection);
        Assert.DoesNotContain("--line", requiredSection);
        Assert.DoesNotContain("--preview", requiredSection);
        Assert.DoesNotContain("--all-files", requiredSection);

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--method-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--preview", optionalSection);
        Assert.Contains("--all-files", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_AddParameter_ShowsAllFiles()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("add-parameter")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("add-parameter", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--parameter-name", help);
        Assert.Contains("--parameter-type", help);
    }

    [Fact]
    public void GenerateToolHelp_RemoveParameter_ShowsColumn()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("remove-parameter")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("remove-parameter", help);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("smallest method", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("start-line", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        // parameterName stays required; sourceFile/methodName become optional with allFiles.
        Assert.Contains("--parameter-name", requiredSection);
        Assert.DoesNotContain("--source-file", requiredSection);
        Assert.DoesNotContain("--method-name", requiredSection);
        Assert.DoesNotContain("--column", requiredSection);
        Assert.DoesNotContain("--line", requiredSection);
        Assert.DoesNotContain("--preview", requiredSection);
        Assert.DoesNotContain("--force", requiredSection);
        Assert.DoesNotContain("--all-files", requiredSection);

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--method-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--force", optionalSection);
        Assert.Contains("--preview", optionalSection);
        Assert.Contains("--all-files", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_RemoveParameter_ShowsAllFiles()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("remove-parameter")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("remove-parameter", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--parameter-name", help);
    }

    [Fact]
    public void GenerateToolHelp_ReorderParameters_ShowsColumn()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("reorder-parameters")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("reorder-parameters", help);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("smallest method", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("start-line", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        // newOrder stays required; sourceFile/methodName become optional with allFiles.
        Assert.Contains("--new-order", requiredSection);
        Assert.DoesNotContain("--source-file", requiredSection);
        Assert.DoesNotContain("--method-name", requiredSection);
        Assert.DoesNotContain("--column", requiredSection);
        Assert.DoesNotContain("--line", requiredSection);
        Assert.DoesNotContain("--preview", requiredSection);
        Assert.DoesNotContain("--all-files", requiredSection);

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--method-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--preview", optionalSection);
        Assert.Contains("--all-files", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_ReorderParameters_ShowsAllFiles()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("reorder-parameters")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("reorder-parameters", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--new-order", help);
    }

    [Fact]
    public void GenerateToolHelp_InlineMethod_ShowsColumn()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("inline-method")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("inline-method", help);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile and methodName are required", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--method-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_RenameNamespace_ShowsColumn()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("rename-namespace")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("rename-namespace", help);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("smallest namespace", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("optional line pick", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("omitted-line path", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile and namespaceName are required", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--new-name", requiredSection);
        Assert.DoesNotContain("--source-file", requiredSection);
        Assert.DoesNotContain("--namespace-name", requiredSection);
        Assert.DoesNotContain("--column", requiredSection);
        Assert.DoesNotContain("--line", requiredSection);
        Assert.DoesNotContain("--preview", requiredSection);

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--namespace-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--preview", optionalSection);
        Assert.Contains("--update-folders", optionalSection);
        Assert.Contains("--all-files", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_RenameNamespace_ShowsAllFiles()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("rename-namespace")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("rename-namespace", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--new-name", help);
    }

    [Fact]
    public void GenerateToolHelp_ChangeReturnType_ShowsColumn()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("change-return-type")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("change-return-type", help);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("smallest method", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("start-line", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        // newReturnType stays required; sourceFile/methodName become optional with allFiles.
        Assert.Contains("--new-return-type", requiredSection);
        Assert.DoesNotContain("--source-file", requiredSection);
        Assert.DoesNotContain("--method-name", requiredSection);
        Assert.DoesNotContain("--column", requiredSection);
        Assert.DoesNotContain("--line", requiredSection);
        Assert.DoesNotContain("--preview", requiredSection);
        Assert.DoesNotContain("--all-files", requiredSection);

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--method-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--preview", optionalSection);
        Assert.Contains("--convert-return-statements", optionalSection);
        Assert.Contains("--all-files", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_ConvertToAsync_ShowsUpdateCallersAndRenameToAsync()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("convert-to-async")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("convert-to-async", help);
        Assert.Contains("updateCallers", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("limit the walk", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--method-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--rename-to-async", optionalSection);
        Assert.Contains("--update-callers", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_MakeStatic_ShowsAllFiles()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("make-static")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("make-static", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--start-line", optionalSection);
        Assert.Contains("--start-column", optionalSection);
        Assert.Contains("--end-line", optionalSection);
        Assert.Contains("--end-column", optionalSection);
        Assert.Contains("--symbol-name", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_SafeDelete_ShowsAllFiles()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("safe-delete")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("safe-delete", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile and selection", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];
        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--start-line", optionalSection);
        Assert.Contains("--start-column", optionalSection);
        Assert.Contains("--end-line", optionalSection);
        Assert.Contains("--end-column", optionalSection);
        Assert.Contains("--symbol-name", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_MakeNonStatic_ShowsAllFiles()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("make-non-static")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("make-non-static", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--start-line", optionalSection);
        Assert.Contains("--start-column", optionalSection);
        Assert.Contains("--end-line", optionalSection);
        Assert.Contains("--end-column", optionalSection);
        Assert.Contains("--symbol-name", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_ConvertToBlockBody_ShowsColumnAndAllFiles()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("convert-to-block-body")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("convert-to-block-body", help);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);

        // sourceFile is optional when allFiles is true; Params has no required members.
        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--member-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_ConvertExpressionBody_ShowsColumnAndDirection()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("convert-expression-body")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("convert-expression-body", help);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("limit the walk", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        Assert.DoesNotContain("--source-file", requiredSection);
        Assert.Contains("--direction", requiredSection);
        Assert.DoesNotContain("--column", requiredSection);
        Assert.DoesNotContain("--member-name", requiredSection);
        Assert.DoesNotContain("--line", requiredSection);
        Assert.DoesNotContain("--preview", requiredSection);
        Assert.DoesNotContain("--all-files", requiredSection);

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--member-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_ConvertForeachLinq_ShowsPreferQuerySyntaxAndColumn()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("convert-foreach-linq")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("convert-foreach-linq", help);
        Assert.Contains("preferQuerySyntax", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("covers that column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("exclusive-end", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("limit the walk", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--prefer-query-syntax", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_ConvertAnonymousToClass_ShowsExclusiveEndColumn()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("convert-anonymous-to-class")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("convert-anonymous-to-class", help);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("covers that column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("exclusive-end", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("line pick", tool.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GenerateToolHelp_ConvertTupleToStruct_ShowsExclusiveEndColumn()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("convert-tuple-to-struct")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("convert-tuple-to-struct", help);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("covers that column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("exclusive-end", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("line pick", tool.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GenerateToolHelp_ConvertToInterpolatedString_ShowsColumn()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("convert-to-interpolated-string")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("convert-to-interpolated-string", help);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("limit the walk", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_ConvertProperty_ShowsColumn()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("convert-property")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("convert-property", help);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("limit the walk", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        Assert.DoesNotContain("--source-file", requiredSection);
        Assert.Contains("--direction", requiredSection);
        Assert.DoesNotContain("--column", requiredSection);
        Assert.DoesNotContain("--property-name", requiredSection);
        Assert.DoesNotContain("--line", requiredSection);
        Assert.DoesNotContain("--preview", requiredSection);
        Assert.DoesNotContain("--all-files", requiredSection);

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--property-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_InvertIf_ShowsAllFiles()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("invert-if")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("invert-if", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("limit the walk", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("covers that column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("exclusive-end", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_ConvertToPatternMatching_ShowsColumn()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("convert-to-pattern-matching")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("convert-to-pattern-matching", help);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("limit the walk", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_InlineVariable_ShowsColumn()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("inline-variable")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("inline-variable", help);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile and variableName are required", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--variable-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_InlineConstant_ShowsLineAndColumn()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("inline-constant")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("inline-constant", help);
        Assert.Contains("line", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SymbolAmbiguous", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("omitted-line", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--constant-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--type-name", optionalSection);
        Assert.Contains("--remove-constant", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_AddBraces_ShowsAllFiles()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("add-braces")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("add-braces", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("limit the walk", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("covers that column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("exclusive-end", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--scope", optionalSection);
        Assert.Contains("--type-name", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_SimplifyName_ShowsAllFiles()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("simplify-name")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("simplify-name", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("limit the walk", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("covers that column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("exclusive-end", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--scope", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_SortUsings_ShowsAllFiles()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("sort-usings")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("sort-usings", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--system-first", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_RenameFileToMatchType_ShowsAllFiles()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("rename-file-to-match-type")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("rename-file-to-match-type", help);
        Assert.Contains("allFiles", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sourceFile optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("limit the walk", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("column", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("smallest type", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("optional line pick", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("omitted-line path", tool.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(help.IndexOf("REQUIRED:") < 0, "sourceFile is optional when allFiles is true; no required params");

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", optionalSection);
        Assert.Contains("--all-files", optionalSection);
        Assert.Contains("--type-name", optionalSection);
        Assert.Contains("--line", optionalSection);
        Assert.Contains("--column", optionalSection);
        Assert.Contains("--preview", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_SearchSymbols_ShowsCaseSensitive()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("search-symbols")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("search-symbols", help);
        Assert.Contains("caseSensitive", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("default false", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");
        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--query", requiredSection);
        Assert.DoesNotContain("--case-sensitive", requiredSection);
        Assert.Contains("--case-sensitive", optionalSection);
        Assert.Contains("--kind-filter", optionalSection);
        Assert.Contains("--max-results", optionalSection);
        Assert.Contains("--source-file", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_FindCallers_ShowsCallerFile()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("find-callers")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("find-callers", help);
        Assert.Contains("callerFile (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");
        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", requiredSection);
        Assert.DoesNotContain("--caller-file", requiredSection);
        Assert.Contains("--caller-file", optionalSection);
        Assert.Contains("--max-results", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_FindImplementations_ShowsProjectPath()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("find-implementations")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("projectPath (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--project-path", help[requiredIdx..optionalIdx]);
        Assert.Contains("--project-path", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_FindImplementations_ShowsTransitive()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("find-implementations")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("transitive (optional, default true)", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("direct implementers", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--transitive", help[requiredIdx..optionalIdx]);
        Assert.Contains("--transitive", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_FindImplementations_ShowsNamespaceFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("find-implementations")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("namespaceFilter (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--namespace-filter", help[requiredIdx..optionalIdx]);
        Assert.Contains("--namespace-filter", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_FindImplementations_ShowsAccessibilityFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("find-implementations")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("accessibilityFilter", tool.Description, StringComparison.Ordinal);
        Assert.Contains("declared accessibility", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--accessibility-filter", help[requiredIdx..optionalIdx]);
        Assert.Contains("--accessibility-filter", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_FindImplementations_ShowsKindFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("find-implementations")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("kindFilter", tool.Description, StringComparison.Ordinal);
        Assert.Contains("symbol kind", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--kind-filter", help[requiredIdx..optionalIdx]);
        Assert.Contains("--kind-filter", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_FindImplementations_ShowsNameFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("find-implementations")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("nameFilter", tool.Description, StringComparison.Ordinal);
        Assert.Contains("case-insensitive substring", tool.Description, StringComparison.Ordinal);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--name-filter", help[requiredIdx..optionalIdx]);
        Assert.Contains("--name-filter", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_FindCallers_ShowsProjectPath()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("find-callers")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("projectPath (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--project-path", help[requiredIdx..optionalIdx]);
        Assert.Contains("--project-path", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_FindReferences_ShowsReferenceFile()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("find-references")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("find-references", help);
        Assert.Contains("referenceFile (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");
        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", requiredSection);
        Assert.DoesNotContain("--reference-file", requiredSection);
        Assert.Contains("--reference-file", optionalSection);
        Assert.Contains("--include-declaration", optionalSection);
        Assert.Contains("--max-results", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_FindReferences_ShowsProjectPath()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("find-references")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("projectPath (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--project-path", help[requiredIdx..optionalIdx]);
        Assert.Contains("--project-path", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_FindReferences_ShowsNamespaceFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("find-references")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("namespaceFilter (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--namespace-filter", help[requiredIdx..optionalIdx]);
        Assert.Contains("--namespace-filter", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_FindReferences_ShowsAccessibilityFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("find-references")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("accessibilityFilter", tool.Description, StringComparison.Ordinal);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--accessibility-filter", help[requiredIdx..optionalIdx]);
        Assert.Contains("--accessibility-filter", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_FindReferences_ShowsNameFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("find-references")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("nameFilter", tool.Description, StringComparison.Ordinal);
        Assert.Contains("case-insensitive substring", tool.Description, StringComparison.Ordinal);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--name-filter", help[requiredIdx..optionalIdx]);
        Assert.Contains("--name-filter", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_FindReferences_ShowsKindFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("find-references")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("kindFilter", tool.Description, StringComparison.Ordinal);
        Assert.Contains("property/event accessors are Method", tool.Description, StringComparison.Ordinal);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--kind-filter", help[requiredIdx..optionalIdx]);
        Assert.Contains("--kind-filter", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_FindCallers_ShowsNamespaceFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("find-callers")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("namespaceFilter (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--namespace-filter", help[requiredIdx..optionalIdx]);
        Assert.Contains("--namespace-filter", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_FindCallers_ShowsAccessibilityFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("find-callers")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("accessibilityFilter", tool.Description, StringComparison.Ordinal);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--accessibility-filter", help[requiredIdx..optionalIdx]);
        Assert.Contains("--accessibility-filter", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_FindCallers_ShowsNameFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("find-callers")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("nameFilter", tool.Description, StringComparison.Ordinal);
        Assert.Contains("case-insensitive substring", tool.Description, StringComparison.Ordinal);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--name-filter", help[requiredIdx..optionalIdx]);
        Assert.Contains("--name-filter", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_FindCallers_ShowsKindFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("find-callers")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("kindFilter", tool.Description, StringComparison.Ordinal);
        Assert.Contains("a property accessor body is Property", tool.Description, StringComparison.Ordinal);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--kind-filter", help[requiredIdx..optionalIdx]);
        Assert.Contains("--kind-filter", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_FindImplementations_ShowsImplementationFile()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("find-implementations")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("find-implementations", help);
        Assert.Contains("implementationFile (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");
        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", requiredSection);
        Assert.DoesNotContain("--implementation-file", requiredSection);
        Assert.Contains("--implementation-file", optionalSection);
        Assert.Contains("--max-results", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_GetTypeHierarchy_ShowsDerivedFile()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-type-hierarchy")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("get-type-hierarchy", help);
        Assert.Contains("derivedFile (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");
        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", requiredSection);
        Assert.DoesNotContain("--derived-file", requiredSection);
        Assert.Contains("--derived-file", optionalSection);
        Assert.Contains("--max-results", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_GetTypeHierarchy_ShowsProjectPath()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-type-hierarchy")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("projectPath (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--project-path", help[requiredIdx..optionalIdx]);
        Assert.Contains("--project-path", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_GetTypeHierarchy_ShowsTransitive()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-type-hierarchy")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("transitive (optional, default true)", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("direct subclasses", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--transitive", help[requiredIdx..optionalIdx]);
        Assert.Contains("--transitive", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_GetTypeHierarchy_ShowsNamespaceFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-type-hierarchy")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("namespaceFilter (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--namespace-filter", help[requiredIdx..optionalIdx]);
        Assert.Contains("--namespace-filter", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_GetTypeHierarchy_ShowsAccessibilityFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-type-hierarchy")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("accessibilityFilter (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("declared accessibility", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--accessibility-filter", help[requiredIdx..optionalIdx]);
        Assert.Contains("--accessibility-filter", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_GetTypeHierarchy_ShowsKindFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-type-hierarchy")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("kindFilter (optional", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("symbol kind", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--kind-filter", help[requiredIdx..optionalIdx]);
        Assert.Contains("--kind-filter", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_GetTypeHierarchy_ShowsNameFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-type-hierarchy")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("nameFilter", tool.Description, StringComparison.Ordinal);
        Assert.Contains("case-insensitive substring", tool.Description, StringComparison.Ordinal);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--name-filter", help[requiredIdx..optionalIdx]);
        Assert.Contains("--name-filter", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_GetDiagnostics_ShowsExcludeDiagnosticIds()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-diagnostics")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("get-diagnostics", help);
        Assert.Contains("excludeDiagnosticIds (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var requiredIdx = help.IndexOf("REQUIRED:");
        if (requiredIdx >= 0)
            Assert.DoesNotContain("--exclude-diagnostic-ids", help[requiredIdx..optionalIdx]);

        var optionalSection = help[optionalIdx..];
        Assert.Contains("--exclude-diagnostic-ids", optionalSection);
        Assert.Contains("--diagnostic-ids", optionalSection);
        Assert.Contains("string[]", optionalSection);
        Assert.Contains("comma-separated or JSON array", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_GetDiagnostics_ShowsProjectPath()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-diagnostics")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("projectPath (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var requiredIdx = help.IndexOf("REQUIRED:");
        if (requiredIdx >= 0)
            Assert.DoesNotContain("--project-path", help[requiredIdx..optionalIdx]);

        Assert.Contains("--project-path", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_GetDiagnostics_ShowsNamespaceFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-diagnostics")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("namespaceFilter (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var requiredIdx = help.IndexOf("REQUIRED:");
        if (requiredIdx >= 0)
            Assert.DoesNotContain("--namespace-filter", help[requiredIdx..optionalIdx]);

        Assert.Contains("--namespace-filter", help[optionalIdx..]);
    }


    [Fact]
    public void GenerateToolHelp_GetDiagnostics_ShowsAccessibilityFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-diagnostics")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("accessibilityFilter", tool.Description, StringComparison.Ordinal);
        Assert.Contains("DeclaredAccessibility", tool.Description, StringComparison.Ordinal);

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var requiredIdx = help.IndexOf("REQUIRED:");
        if (requiredIdx >= 0)
            Assert.DoesNotContain("--accessibility-filter", help[requiredIdx..optionalIdx]);

        Assert.Contains("--accessibility-filter", help[optionalIdx..]);
    }


    [Fact]
    public void GenerateToolHelp_GetDiagnostics_ShowsMessageFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-diagnostics")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("messageFilter", tool.Description, StringComparison.Ordinal);
        Assert.Contains("case-insensitive substring", tool.Description, StringComparison.Ordinal);

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var requiredIdx = help.IndexOf("REQUIRED:");
        if (requiredIdx >= 0)
            Assert.DoesNotContain("--message-filter", help[requiredIdx..optionalIdx]);

        Assert.Contains("--message-filter", help[optionalIdx..]);
    }


    [Fact]
    public void GenerateToolHelp_GetDiagnostics_ShowsNameFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-diagnostics")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("nameFilter", tool.Description, StringComparison.Ordinal);
        Assert.Contains("ISymbol.Name", tool.Description, StringComparison.Ordinal);

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var requiredIdx = help.IndexOf("REQUIRED:");
        if (requiredIdx >= 0)
            Assert.DoesNotContain("--name-filter", help[requiredIdx..optionalIdx]);

        Assert.Contains("--name-filter", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_GetDiagnostics_ShowsKindFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-diagnostics")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("kindFilter", tool.Description, StringComparison.Ordinal);
        Assert.Contains("SymbolKindMapper", tool.Description, StringComparison.Ordinal);

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var requiredIdx = help.IndexOf("REQUIRED:");
        if (requiredIdx >= 0)
            Assert.DoesNotContain("--kind-filter", help[requiredIdx..optionalIdx]);

        Assert.Contains("--kind-filter", help[optionalIdx..]);
    }


    [Fact]
    public void GenerateToolHelp_GetSymbolInfo_ShowsMaxResults()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-symbol-info")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("get-symbol-info", help);
        Assert.Contains("maxResults (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");
        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", requiredSection);
        Assert.DoesNotContain("--max-results", requiredSection);
        Assert.Contains("--max-results", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_GetSymbolInfo_ShowsKindFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-symbol-info")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("get-symbol-info", help);
        Assert.Contains("kindFilter (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");
        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", requiredSection);
        Assert.DoesNotContain("--kind-filter", requiredSection);
        Assert.Contains("--kind-filter", optionalSection);
        Assert.Contains("--max-results", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_GetSymbolInfo_ShowsAccessibilityFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-symbol-info")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("accessibilityFilter (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");
        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        Assert.DoesNotContain("--accessibility-filter", requiredSection);
        Assert.Contains("--accessibility-filter", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_GetSymbolInfo_ShowsNameFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-symbol-info")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("nameFilter (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");
        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        Assert.DoesNotContain("--name-filter", requiredSection);
        Assert.Contains("--name-filter", optionalSection);
    }


    [Fact]
    public void GenerateToolHelp_GetSymbolInfo_ShowsNamespaceFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-symbol-info")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("namespaceFilter (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");
        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        Assert.DoesNotContain("--namespace-filter", requiredSection);
        Assert.Contains("--namespace-filter", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_GoToDefinition_ShowsDefinitionFile()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("go-to-definition")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("go-to-definition", help);
        Assert.Contains("definitionFile (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");
        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", requiredSection);
        Assert.DoesNotContain("--definition-file", requiredSection);
        Assert.Contains("--definition-file", optionalSection);
        Assert.Contains("--max-results", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_GoToDefinition_ShowsProjectPath()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("go-to-definition")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("projectPath (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--project-path", help[requiredIdx..optionalIdx]);
        Assert.Contains("--project-path", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_SearchSymbols_ShowsExactMatch()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("search-symbols")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("search-symbols", help);
        Assert.Contains("exactMatch", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("whole symbol name", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");
        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--query", requiredSection);
        Assert.DoesNotContain("--exact-match", requiredSection);
        Assert.Contains("--exact-match", optionalSection);
        Assert.Contains("--case-sensitive", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_SearchSymbols_ShowsNamespaceFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("search-symbols")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("search-symbols", help);
        Assert.Contains("namespaceFilter", tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("nested", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");
        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--query", requiredSection);
        Assert.DoesNotContain("--namespace-filter", requiredSection);
        Assert.Contains("--namespace-filter", optionalSection);
        Assert.Contains("--exact-match", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_SearchSymbols_ShowsProjectPath()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("search-symbols")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("projectPath (optional)", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--project-path", help[requiredIdx..optionalIdx]);
        Assert.Contains("--project-path", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_GetDocumentOutline_ShowsKindFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-document-outline")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("get-document-outline", help);
        Assert.Contains("kindFilter", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");
        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--source-file", requiredSection);
        Assert.DoesNotContain("--kind-filter", requiredSection);
        Assert.Contains("--kind-filter", optionalSection);
        Assert.Contains("--max-depth", optionalSection);
        Assert.Contains("--max-results", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_GetDocumentOutline_ShowsNameFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-document-outline")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("nameFilter", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");
        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        Assert.DoesNotContain("--name-filter", requiredSection);
        Assert.Contains("--name-filter", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_SearchSymbols_ShowsAccessibilityFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("search-symbols")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("search-symbols", help);
        Assert.Contains("accessibilityFilter", tool.Description, StringComparison.Ordinal);
        Assert.Contains("declared accessibility", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");
        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        Assert.Contains("--query", requiredSection);
        Assert.DoesNotContain("--accessibility-filter", requiredSection);
        Assert.Contains("--accessibility-filter", optionalSection);
        Assert.Contains("--namespace-filter", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_GetDocumentOutline_ShowsAccessibilityFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-document-outline")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("accessibilityFilter", tool.Description, StringComparison.Ordinal);
        Assert.Contains("declared accessibility", tool.Description, StringComparison.OrdinalIgnoreCase);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");
        var requiredSection = help[requiredIdx..optionalIdx];
        var optionalSection = help[optionalIdx..];

        Assert.DoesNotContain("--accessibility-filter", requiredSection);
        Assert.Contains("--accessibility-filter", optionalSection);
        Assert.Contains("--name-filter", optionalSection);
    }

    [Fact]
    public void GenerateToolHelp_GetDocumentOutline_ShowsNamespaceFilter()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-document-outline")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("namespaceFilter (optional)", tool.Description, StringComparison.Ordinal);
        Assert.Contains("namespace entries match on the namespace itself", tool.Description, StringComparison.Ordinal);

        var requiredIdx = help.IndexOf("REQUIRED:");
        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(requiredIdx >= 0, "REQUIRED section should exist");
        Assert.True(optionalIdx > requiredIdx, "OPTIONAL section should follow REQUIRED");

        Assert.DoesNotContain("--namespace-filter", help[requiredIdx..optionalIdx]);
        Assert.Contains("--namespace-filter", help[optionalIdx..]);
        Assert.Contains("--accessibility-filter", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_GetDiagnostics_ShowsSummary()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-diagnostics")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("summary (optional", tool.Description, StringComparison.Ordinal);
        Assert.Contains("SeverityCounts", tool.Description, StringComparison.Ordinal);

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var requiredIdx = help.IndexOf("REQUIRED:");
        if (requiredIdx >= 0)
            Assert.DoesNotContain("--summary", help[requiredIdx..optionalIdx]);

        Assert.Contains("--summary", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_FindReferences_ShowsSummary()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("find-references")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("summary (optional boolean, --summary)", tool.Description, StringComparison.Ordinal);
        Assert.Contains("definitionCount", tool.Description, StringComparison.Ordinal);

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        var requiredIdx = help.IndexOf("REQUIRED:");
        if (requiredIdx >= 0)
            Assert.DoesNotContain("--summary", help[requiredIdx..optionalIdx]);

        Assert.Contains("--summary", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_SearchSymbols_ShowsSummary()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("search-symbols")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("summary (optional boolean, --summary", tool.Description, StringComparison.Ordinal);
        Assert.Contains("kindCount", tool.Description, StringComparison.Ordinal);

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        Assert.Contains("--summary", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_FindImplementations_ShowsSummary()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("find-implementations")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("summary (optional boolean, --summary", tool.Description, StringComparison.Ordinal);
        Assert.Contains("metadataCount", tool.Description, StringComparison.Ordinal);

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        Assert.Contains("--summary", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_FindCallers_ShowsSummary()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("find-callers")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("summary (optional boolean, --summary", tool.Description, StringComparison.Ordinal);
        Assert.Contains("fileCount", tool.Description, StringComparison.Ordinal);

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        Assert.Contains("--summary", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_GetTypeHierarchy_ShowsSummary()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-type-hierarchy")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("summary (optional boolean, --summary", tool.Description, StringComparison.Ordinal);
        Assert.Contains("metadataCount", tool.Description, StringComparison.Ordinal);

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        Assert.Contains("--summary", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_GetDocumentOutline_ShowsSummary()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-document-outline")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("summary (optional boolean, --summary", tool.Description, StringComparison.Ordinal);
        Assert.Contains("kindCount", tool.Description, StringComparison.Ordinal);

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        Assert.Contains("--summary", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_GetSymbolInfo_ShowsSummary()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("get-symbol-info")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("summary (optional boolean, --summary", tool.Description, StringComparison.Ordinal);
        Assert.Contains("kindCount", tool.Description, StringComparison.Ordinal);

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        Assert.Contains("--summary", help[optionalIdx..]);
    }

    [Fact]
    public void GenerateToolHelp_GoToDefinition_ShowsSummary()
    {
        var registry = ToolRegistry.BuildDefault();
        var tool = registry.GetTool("go-to-definition")!;
        var help = HelpGenerator.GenerateToolHelp(tool);

        Assert.Contains("summary (optional boolean, --summary", tool.Description, StringComparison.Ordinal);
        Assert.Contains("metadataCount", tool.Description, StringComparison.Ordinal);

        var optionalIdx = help.IndexOf("OPTIONAL:");
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        Assert.Contains("--summary", help[optionalIdx..]);
    }
}
