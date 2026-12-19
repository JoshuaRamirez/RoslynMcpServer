using System.Text.Json;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Query;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Query;

/// <summary>
/// Operation-level tests for <see cref="FindCallersOperation"/> optional <c>callerFile</c>
/// (restricts reported call sites to callers located in that file; peer of
/// <c>search_symbols</c> / <c>get_diagnostics</c> optional <c>sourceFile</c>), optional
/// <c>projectPath</c> (restricts reported call sites to one project; peer of <c>get_diagnostics</c> /
/// <c>search_symbols</c> / <c>find_references</c> <c>projectPath</c>), and optional
/// <c>namespaceFilter</c> (restricts reported call sites by call-site containing namespace; peer of
/// <c>find_references</c> / <c>find_implementations</c> / <c>search_symbols</c> <c>namespaceFilter</c>),
/// and optional <c>accessibilityFilter</c> (restricts by calling symbol DeclaredAccessibility; peer of
/// <c>find_implementations</c> / <c>get_type_hierarchy</c> / <c>search_symbols</c> <c>accessibilityFilter</c>),
/// and optional <c>nameFilter</c> (restricts by calling symbol simple name; peer of
/// <c>find_references</c> / <c>get_document_outline</c> / <c>get_symbol_info</c> /
/// <c>find_implementations</c> / <c>get_type_hierarchy</c> <c>nameFilter</c>),
/// and optional <c>kindFilter</c> (restricts by calling symbol kind; peer of
/// <c>find_implementations</c> / <c>get_type_hierarchy</c> / <c>search_symbols</c> <c>kindFilter</c>),
/// and optional <c>staticFilter</c> (restricts by calling symbol <c>IsStatic</c>; peer of
/// <c>get_symbol_info</c> / <c>get_document_outline</c> / <c>search_symbols</c> <c>staticFilter</c>).
/// </summary>
public partial class FindCallersOperationTests
{
    // Target.Run is declared in Target.cs and called twice from CallerA.cs and once from CallerB.cs.
    // Empty.cs has no callers.
    private const string TargetSource = """
        public class Target
        {
            public void Run() { }
        }
        """;

    private const string CallerASource = """
        public class CallerA
        {
            public void First(Target t) { t.Run(); }
            public void Second(Target t) { t.Run(); }
        }
        """;

    private const string CallerBSource = """
        public class CallerB
        {
            public void Third(Target t) { t.Run(); }
        }
        """;

    private const string EmptySource = """
        public class Unrelated
        {
            public void Nothing() { }
        }
        """;

    [Fact]
    public void CallerFile_DefaultsToNull()
    {
        var @params = new FindCallersParams { SourceFile = "/tmp/x.cs", SymbolName = "Foo" };
        Assert.Null(@params.CallerFile);
    }

    [SkippableFact]
    public async Task FindCallers_OmittedCallerFile_ReturnsCallersFromAllFiles()
    {
        await using var workspace = await TempWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run"
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(3, result.Data.Callers.Count);
        Assert.Equal(3, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
        Assert.Equal(2, result.Data.Callers.Count(c => SamePath(c.File, workspace.PathOf("CallerA.cs"))));
        Assert.Equal(1, result.Data.Callers.Count(c => SamePath(c.File, workspace.PathOf("CallerB.cs"))));
    }

    [SkippableFact]
    public async Task FindCallers_CallerFile_FiltersToThatFile()
    {
        await using var workspace = await TempWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            CallerFile = workspace.PathOf("CallerA.cs")
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(2, result.Data.Callers.Count);
        Assert.All(result.Data.Callers, c => Assert.True(SamePath(c.File, workspace.PathOf("CallerA.cs"))));
        Assert.Equal(new[] { "First", "Second" }, result.Data.Callers.Select(c => c.CallerName).OrderBy(n => n));
        Assert.Equal(2, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
        Assert.Equal("Run", result.Data.SymbolName);
    }

    [SkippableFact]
    public async Task FindCallers_CallerFileOtherFile_FiltersToThatFile()
    {
        await using var workspace = await TempWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            Line = 3,
            Column = 17,
            CallerFile = workspace.PathOf("CallerB.cs")
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        var only = Assert.Single(result.Data.Callers);
        Assert.Equal("Third", only.CallerName);
        Assert.True(SamePath(only.File, workspace.PathOf("CallerB.cs")));
        Assert.Equal(1, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task FindCallers_CallerFileWithNoCallers_ReturnsEmptySuccess()
    {
        await using var workspace = await TempWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            CallerFile = workspace.PathOf("Empty.cs")
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Empty(result.Data.Callers);
        Assert.Equal(0, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task FindCallers_CallerFileWithMaxResults_CapsFilteredSet()
    {
        await using var workspace = await TempWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            CallerFile = workspace.PathOf("CallerA.cs"),
            MaxResults = 1
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        var only = Assert.Single(result.Data.Callers);
        Assert.True(SamePath(only.File, workspace.PathOf("CallerA.cs")));
        // TotalCount reflects the filtered set (2 in CallerA.cs), not the solution-wide 3.
        Assert.Equal(2, result.Data.TotalCount);
        Assert.True(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task FindCallers_CallerFileWithMaxResultsAboveFilteredCount_NotTruncated()
    {
        await using var workspace = await TempWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            CallerFile = workspace.PathOf("CallerB.cs"),
            MaxResults = 2
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Single(result.Data.Callers);
        Assert.Equal(1, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task FindCallers_NonexistentCallerFile_ReturnsSourceFileNotFound()
    {
        await using var workspace = await TempWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            CallerFile = workspace.PathOf("DoesNotExist.cs")
        }));

        Assert.Equal(ErrorCodes.SourceFileNotFound, ex.ErrorCode);
    }

    [SkippableFact]
    public async Task FindCallers_RelativeCallerFile_ReturnsInvalidSourcePath()
    {
        await using var workspace = await TempWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            CallerFile = "CallerA.cs"
        }));

        Assert.Equal(ErrorCodes.InvalidSourcePath, ex.ErrorCode);
    }

    [SkippableFact]
    public async Task FindCallers_NonCsCallerFile_ReturnsInvalidSourcePath()
    {
        await using var workspace = await TempWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);
        var textFile = workspace.PathOf("notes.txt");
        await File.WriteAllTextAsync(textFile, "not C#");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            CallerFile = textFile
        }));

        Assert.Equal(ErrorCodes.InvalidSourcePath, ex.ErrorCode);
    }

    [SkippableFact]
    public async Task FindCallers_AliasedCallerFilePath_StillMatchesCallSites()
    {
        await using var workspace = await TempWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);
        Directory.CreateDirectory(workspace.PathOf("sub"));
        var aliased = Path.Combine(workspace.DirectoryPath, "sub", "..", "CallerA.cs");

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            CallerFile = aliased
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(2, result.Data.Callers.Count);
        Assert.All(result.Data.Callers, c => Assert.True(SamePath(c.File, workspace.PathOf("CallerA.cs"))));
        Assert.Equal(2, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task FindCallers_CaseOnlyDifferentCallerFile_StillMatchesCallSites()
    {
        await using var workspace = await TempWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);
        var caseVariant = workspace.PathOf("CALLERA.cs");

        // On case-insensitive volumes (Windows / default macOS) the upper-cased path already
        // resolves to CallerA.cs. On case-sensitive volumes (Linux) callerFile must exist to pass
        // validation (same as search_symbols sourceFile), so create a call-free stub at the
        // case-variant path; the documented OrdinalIgnoreCase comparison must still match
        // CallerA.cs's call sites, which a case-sensitive key comparison would drop.
        if (!File.Exists(caseVariant))
            await File.WriteAllTextAsync(caseVariant, "// case-variant stub with no callers");

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            CallerFile = caseVariant
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(2, result.Data.Callers.Count);
        Assert.All(result.Data.Callers, c => Assert.True(SamePath(c.File, workspace.PathOf("CallerA.cs"))));
        Assert.Equal(new[] { "First", "Second" }, result.Data.Callers.Select(c => c.CallerName).OrderBy(n => n));
        Assert.Equal(2, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    #region projectPath

    // Two-project scenario: Lib/Target.cs declares Lib.Target.Run and calls it once (Self, line 6);
    // App (which references Lib) calls it twice in UserA.cs (First line 5, Second line 6) and once in
    // UserB.cs (Third line 5). Solution-wide: 4 call sites.
    private const string LibTargetSource = """
        namespace Lib
        {
            public class Target
            {
                public void Run() { }
                public void Self() { Run(); }
            }
        }
        """;

    private const string AppUserASource = """
        namespace App
        {
            public class UserA
            {
                public void First(Lib.Target t) { t.Run(); }
                public void Second(Lib.Target t) { t.Run(); }
            }
        }
        """;

    private const string AppUserBSource = """
        namespace App
        {
            public class UserB
            {
                public void Third(Lib.Target t) { t.Run(); }
            }
        }
        """;

    [Fact]
    public void ProjectPath_DefaultsToNull()
    {
        var @params = new FindCallersParams { SourceFile = "/tmp/x.cs", SymbolName = "Foo" };
        Assert.Null(@params.ProjectPath);
    }

    [SkippableFact]
    public async Task Validate_ProjectPathRelative_ThrowsInvalidSourcePath()
    {
        await using var workspace = await TempWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            ProjectPath = Path.Combine("Lib", "Lib.csproj")
        }));

        Assert.Equal(ErrorCodes.InvalidSourcePath, ex.ErrorCode);
        Assert.Equal("projectPath must be an absolute path.", ex.Message);
    }

    [SkippableTheory]
    [InlineData("C:Lib.csproj")]
    [InlineData("\\Lib\\Lib.csproj")]
    public async Task Validate_ProjectPathDriveOrRootRelative_ThrowsInvalidSourcePath(string projectPath)
    {
        // Windows drive-relative / root-relative forms pass Path.IsPathRooted but are not fully
        // qualified; on non-Windows they are plain relative paths. Both must be InvalidSourcePath.
        await using var workspace = await TempWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            ProjectPath = projectPath
        }));

        Assert.Equal(ErrorCodes.InvalidSourcePath, ex.ErrorCode);
        Assert.Equal("projectPath must be an absolute path.", ex.Message);
    }

    [SkippableFact]
    public async Task Validate_ProjectPathNotCsproj_ThrowsInvalidSourcePath()
    {
        await using var workspace = await TempWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            ProjectPath = workspace.PathOf("Target.cs")
        }));

        Assert.Equal(ErrorCodes.InvalidSourcePath, ex.ErrorCode);
        Assert.Equal("projectPath must be a .csproj file.", ex.Message);
    }

    [SkippableFact]
    public async Task FindCallers_ProjectPathNotInWorkspace_ThrowsSourceNotInWorkspace()
    {
        await using var workspace = await TwoProjectWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);
        var missing = Path.Combine(workspace.DirectoryPath, "Other", "Other.csproj");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.LibTargetPath,
            SymbolName = "Run",
            ProjectPath = missing
        }));

        Assert.Equal(ErrorCodes.SourceNotInWorkspace, ex.ErrorCode);
        Assert.Equal($"Project not found in workspace: {missing}", ex.Message);
    }

    [SkippableFact]
    public async Task FindCallers_ProjectPathOmittedOrBlank_ReturnsEveryProject()
    {
        await using var workspace = await TwoProjectWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);

        var omitted = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.LibTargetPath,
            SymbolName = "Run"
        });
        var blank = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.LibTargetPath,
            SymbolName = "Run",
            ProjectPath = "  "
        });

        Assert.True(omitted.Success);
        Assert.True(blank.Success);
        Assert.Equal(4, omitted.Data!.TotalCount);
        Assert.Equal(4, omitted.Data.Callers.Count);
        Assert.False(omitted.Data.Truncated);
        Assert.Equal(1, omitted.Data.Callers.Count(c => SamePath(c.File, workspace.LibTargetPath)));
        Assert.Equal(2, omitted.Data.Callers.Count(c => SamePath(c.File, workspace.AppUserAPath)));
        Assert.Equal(1, omitted.Data.Callers.Count(c => SamePath(c.File, workspace.AppUserBPath)));
        Assert.Equal(SortedCallSites(omitted.Data.Callers), SortedCallSites(blank.Data!.Callers));
        Assert.Equal(omitted.Data.TotalCount, blank.Data.TotalCount);
    }

    [SkippableFact]
    public async Task FindCallers_ProjectPath_RestrictsToThatProject()
    {
        await using var workspace = await TwoProjectWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);

        // sourceFile (Lib) still locates the symbol; projectPath (App) only scopes reported call sites.
        var app = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.LibTargetPath,
            SymbolName = "Run",
            ProjectPath = workspace.AppProjectPath
        });

        Assert.True(app.Success);
        Assert.Equal("Run", app.Data!.SymbolName);
        Assert.Equal(3, app.Data.Callers.Count);
        Assert.Equal(3, app.Data.TotalCount);
        Assert.False(app.Data.Truncated);
        Assert.Equal(new[] { "First", "Second", "Third" }, app.Data.Callers.Select(c => c.CallerName).OrderBy(n => n));
        Assert.All(app.Data.Callers, c => Assert.True(
            SamePath(c.File, workspace.AppUserAPath) || SamePath(c.File, workspace.AppUserBPath)));

        var lib = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.LibTargetPath,
            SymbolName = "Run",
            ProjectPath = workspace.LibProjectPath
        });

        Assert.True(lib.Success);
        var only = Assert.Single(lib.Data!.Callers);
        Assert.Equal("Self", only.CallerName);
        Assert.True(SamePath(only.File, workspace.LibTargetPath));
        Assert.Equal(6, only.Line);
        Assert.Equal(1, lib.Data.TotalCount);
        Assert.False(lib.Data.Truncated);
    }

    [SkippableFact]
    public async Task FindCallers_ProjectPathWithCallerFile_AndsTheScopes()
    {
        await using var workspace = await TwoProjectWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);

        var sameProject = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.LibTargetPath,
            SymbolName = "Run",
            ProjectPath = workspace.AppProjectPath,
            CallerFile = workspace.AppUserAPath
        });

        Assert.True(sameProject.Success);
        Assert.Equal(2, sameProject.Data!.Callers.Count);
        Assert.All(sameProject.Data.Callers, c => Assert.True(SamePath(c.File, workspace.AppUserAPath)));
        Assert.Equal(new[] { "First", "Second" }, sameProject.Data.Callers.Select(c => c.CallerName).OrderBy(n => n));
        Assert.Equal(2, sameProject.Data.TotalCount);
        Assert.False(sameProject.Data.Truncated);

        var otherProject = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.LibTargetPath,
            SymbolName = "Run",
            ProjectPath = workspace.LibProjectPath,
            CallerFile = workspace.AppUserAPath
        });

        Assert.True(otherProject.Success);
        Assert.Empty(otherProject.Data!.Callers);
        Assert.Equal(0, otherProject.Data.TotalCount);
        Assert.False(otherProject.Data.Truncated);
    }

    [SkippableFact]
    public async Task FindCallers_ProjectPathWithMaxResults_CapsAfterProjectFilter()
    {
        await using var workspace = await TwoProjectWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);

        var capped = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.LibTargetPath,
            SymbolName = "Run",
            ProjectPath = workspace.AppProjectPath,
            MaxResults = 2
        });

        Assert.True(capped.Success);
        Assert.Equal(2, capped.Data!.Callers.Count);
        // TotalCount reflects the project-scoped set (3 in App), not the solution-wide 4.
        Assert.Equal(3, capped.Data.TotalCount);
        Assert.True(capped.Data.Truncated);
        Assert.DoesNotContain(capped.Data.Callers, c => SamePath(c.File, workspace.LibTargetPath));

        var notCapped = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.LibTargetPath,
            SymbolName = "Run",
            ProjectPath = workspace.AppProjectPath,
            MaxResults = 3
        });

        Assert.True(notCapped.Success);
        Assert.Equal(3, notCapped.Data!.Callers.Count);
        Assert.Equal(3, notCapped.Data.TotalCount);
        Assert.False(notCapped.Data.Truncated);
    }

    [SkippableFact]
    public async Task FindCallers_ProjectPathWithCallerFileAndMaxResults_CapsFilteredSet()
    {
        await using var workspace = await TwoProjectWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.LibTargetPath,
            SymbolName = "Run",
            ProjectPath = workspace.AppProjectPath,
            CallerFile = workspace.AppUserAPath,
            MaxResults = 1
        });

        Assert.True(result.Success);
        var only = Assert.Single(result.Data!.Callers);
        Assert.True(SamePath(only.File, workspace.AppUserAPath));
        Assert.Equal(2, result.Data.TotalCount);
        Assert.True(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task FindCallers_ProjectPathDifferentCasing_MatchesOnlyOnCaseInsensitiveVolume()
    {
        await using var workspace = await TwoProjectWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);
        var wrongCased = Path.Combine(Path.GetDirectoryName(workspace.AppProjectPath)!, "APP.CSPROJ");
        var caseInsensitiveVolume = File.Exists(wrongCased);

        var @params = new FindCallersParams
        {
            SourceFile = workspace.LibTargetPath,
            SymbolName = "Run",
            ProjectPath = wrongCased
        };

        if (caseInsensitiveVolume)
        {
            // Windows / default macOS: the wrong-cased alias is the same physical project.
            var result = await operation.ExecuteAsync(@params);
            Assert.True(result.Success);
            Assert.Equal(3, result.Data!.TotalCount);
            Assert.DoesNotContain(result.Data.Callers, c => SamePath(c.File, workspace.LibTargetPath));
        }
        else
        {
            // Case-sensitive volume (Linux): APP.CSPROJ is a different, nonexistent project.
            var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(@params));
            Assert.Equal(ErrorCodes.SourceNotInWorkspace, ex.ErrorCode);
        }
    }

    [SkippableFact]
    public async Task FindCallers_ProjectPathLinkedFile_KeepsOnlyThatProjectsDocument()
    {
        // Linked.cs is compiled into both Lib and App, so its call to Run is reported once per
        // project document; projectPath keeps only the copy whose document belongs to that project.
        await using var workspace = await TwoProjectWorkspace.CreateAsync(linkedSource: """
            namespace Shared
            {
                internal class Linker
                {
                    public void Go(Lib.Target t) { t.Run(); }
                }
            }
            """);
        var operation = new FindCallersOperation(workspace.Context);

        var app = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.LibTargetPath,
            SymbolName = "Run",
            ProjectPath = workspace.AppProjectPath
        });

        Assert.True(app.Success);
        Assert.Equal(4, app.Data!.TotalCount);
        var appLinked = Assert.Single(app.Data.Callers, c => SamePath(c.File, workspace.LinkedPath!));
        Assert.Equal("Go", appLinked.CallerName);
        Assert.Equal(5, appLinked.Line);
        Assert.DoesNotContain(app.Data.Callers, c => SamePath(c.File, workspace.LibTargetPath));

        var lib = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.LibTargetPath,
            SymbolName = "Run",
            ProjectPath = workspace.LibProjectPath
        });

        Assert.True(lib.Success);
        Assert.Equal(2, lib.Data!.TotalCount);
        Assert.Single(lib.Data.Callers, c => SamePath(c.File, workspace.LinkedPath!));
        Assert.Single(lib.Data.Callers, c => c.CallerName == "Self");
    }

    [SkippableFact]
    public async Task FindCallers_ProjectPathSingleProject_MatchesOmitted()
    {
        await using var workspace = await TempWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);

        var omitted = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run"
        });
        var scoped = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            ProjectPath = workspace.ProjectPath
        });

        Assert.True(omitted.Success);
        Assert.True(scoped.Success);
        Assert.Equal(3, scoped.Data!.TotalCount);
        Assert.Equal(omitted.Data!.TotalCount, scoped.Data.TotalCount);
        Assert.Equal(SortedCallSites(omitted.Data.Callers), SortedCallSites(scoped.Data.Callers));
    }

    #endregion

    #region namespaceFilter

    // namespaceFilter scenario (one project): Target.Run is declared in App.Core (Target.cs) and
    // called once there (Self, line 6); Services.cs calls it in block namespace App.Services (line 5)
    // and, inside a lambda, in nested block namespace App.Services.Orders (line 12); Extra.cs in
    // file-scoped App.ServicesExtra (line 5, prefix but not nested); Lower.cs in app.services (line 5,
    // differs only by case); Global.cs in the global namespace (line 3). Solution-wide: 6 call sites
    // (find_callers does not report the declaration).
    private static readonly Dictionary<string, string> NamespaceSources = new()
    {
        ["Target.cs"] = """
            namespace App.Core
            {
                public class Target
                {
                    public void Run() { }
                    public void Self() { Run(); }
                }
            }
            """,
        ["Services.cs"] = """
            namespace App.Services
            {
                public class OrderService
                {
                    public void Place(App.Core.Target t) { t.Run(); }
                }
            }
            namespace App.Services.Orders
            {
                public class OrderHandler
                {
                    public void Handle(App.Core.Target t) { System.Action a = () => t.Run(); a(); }
                }
            }
            """,
        ["Extra.cs"] = """
            namespace App.ServicesExtra;

            public class Extra
            {
                public void Go(App.Core.Target t) { t.Run(); }
            }
            """,
        ["Lower.cs"] = """
            namespace app.services
            {
                public class Lower
                {
                    public void Go(App.Core.Target t) { t.Run(); }
                }
            }
            """,
        ["Global.cs"] = """
            public class GlobalUser
            {
                public void Go(App.Core.Target t) { t.Run(); }
            }
            """
    };

    private static List<(string File, int Line)> FileLines(IEnumerable<CallerInfo> callers) =>
        callers
            .Select(c => (Path.GetFileName(c.File), c.Line))
            .OrderBy(l => l.Item1, StringComparer.Ordinal)
            .ThenBy(l => l.Line)
            .ToList();

    [Fact]
    public void NamespaceFilter_DefaultsToNull()
    {
        var @params = new FindCallersParams { SourceFile = "/tmp/x.cs", SymbolName = "Foo" };
        Assert.Null(@params.NamespaceFilter);
    }

    [SkippableTheory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("global::")]
    [InlineData("  global::  ")]
    public async Task FindCallers_NamespaceFilterBlankOrRoot_MatchesOmitted(string namespaceFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceSources);
        var operation = new FindCallersOperation(workspace.Context);

        var omitted = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run"
        });
        var filtered = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            NamespaceFilter = namespaceFilter
        });

        Assert.True(omitted.Success);
        Assert.True(filtered.Success);
        Assert.Equal(6, omitted.Data!.TotalCount);
        Assert.Equal(6, filtered.Data!.TotalCount);
        Assert.False(filtered.Data.Truncated);
        Assert.Equal(SortedCallSites(omitted.Data.Callers), SortedCallSites(filtered.Data.Callers));
    }

    [SkippableTheory]
    [InlineData("App.Services")]
    [InlineData("  App.Services  ")]
    [InlineData("global::App.Services")]
    [InlineData(" global::App.Services ")]
    public async Task FindCallers_NamespaceFilter_KeepsSitesInEqualOrNestedNamespace(string namespaceFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceSources);
        var operation = new FindCallersOperation(workspace.Context);

        // sourceFile (App.Core) still locates the symbol; the filter scopes call sites only.
        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            NamespaceFilter = namespaceFilter
        });

        Assert.True(result.Success);
        Assert.Equal("Run", result.Data!.SymbolName);
        // App.Services (line 5) + nested App.Services.Orders lambda (line 12); not App.ServicesExtra,
        // app.services, the global namespace, or the App.Core Self usage.
        Assert.Equal(
            new List<(string, int)> { ("Services.cs", 5), ("Services.cs", 12) },
            FileLines(result.Data.Callers));
        Assert.Equal(2, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task FindCallers_NamespaceFilterNestedBlock_KeepsOnlyInnerNamespaceSites()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceSources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            NamespaceFilter = "App.Services.Orders"
        });

        Assert.True(result.Success);
        var only = Assert.Single(result.Data!.Callers);
        Assert.True(SamePath(only.File, workspace.PathOf("Services.cs")));
        Assert.Equal(12, only.Line);
        Assert.Equal(1, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task FindCallers_NamespaceFilterRoot_IncludesNestedButNotGlobalOrOtherCase()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceSources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            NamespaceFilter = "App"
        });

        Assert.True(result.Success);
        Assert.Equal(
            new List<(string, int)>
            {
                ("Extra.cs", 5), ("Services.cs", 5), ("Services.cs", 12), ("Target.cs", 6)
            },
            FileLines(result.Data!.Callers));
        Assert.Equal(4, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData("App.ServicesExtra", "Extra.cs", 5)]
    [InlineData("app.services", "Lower.cs", 5)]
    public async Task FindCallers_NamespaceFilter_IsOrdinalAndHonorsFileScopedNamespaces(
        string namespaceFilter, string expectedFile, int expectedLine)
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceSources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            NamespaceFilter = namespaceFilter
        });

        Assert.True(result.Success);
        var only = Assert.Single(result.Data!.Callers);
        Assert.True(SamePath(only.File, workspace.PathOf(expectedFile)));
        Assert.Equal(expectedLine, only.Line);
        Assert.Equal(1, result.Data.TotalCount);
    }

    [SkippableTheory]
    [InlineData("App.Serv")]
    [InlineData("App.Services.Orders.Deep")]
    [InlineData("Nope")]
    [InlineData("APP")]
    public async Task FindCallers_NamespaceFilterNoMatch_ReturnsEmptySuccess(string namespaceFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceSources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            NamespaceFilter = namespaceFilter
        });

        Assert.True(result.Success);
        Assert.Empty(result.Data!.Callers);
        Assert.Equal(0, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task FindCallers_NamespaceFilterWithCallerFile_AndsTheScopes()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceSources);
        var operation = new FindCallersOperation(workspace.Context);

        var sameFile = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            NamespaceFilter = "App",
            CallerFile = workspace.PathOf("Services.cs")
        });

        Assert.True(sameFile.Success);
        Assert.Equal(
            new List<(string, int)> { ("Services.cs", 5), ("Services.cs", 12) },
            FileLines(sameFile.Data!.Callers));
        Assert.Equal(2, sameFile.Data.TotalCount);

        var otherFile = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            NamespaceFilter = "App.Services",
            CallerFile = workspace.PathOf("Extra.cs")
        });

        Assert.True(otherFile.Success);
        Assert.Empty(otherFile.Data!.Callers);
        Assert.Equal(0, otherFile.Data.TotalCount);
        Assert.False(otherFile.Data.Truncated);
    }

    [SkippableFact]
    public async Task FindCallers_NamespaceFilterWithMaxResults_CapsAfterNamespaceFilter()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceSources);
        var operation = new FindCallersOperation(workspace.Context);

        var capped = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            NamespaceFilter = "App",
            MaxResults = 2
        });

        Assert.True(capped.Success);
        Assert.Equal(2, capped.Data!.Callers.Count);
        // TotalCount reflects the namespace-filtered set (4 under App), not the solution-wide 6.
        Assert.Equal(4, capped.Data.TotalCount);
        Assert.True(capped.Data.Truncated);
        Assert.DoesNotContain(capped.Data.Callers, c =>
            SamePath(c.File, workspace.PathOf("Global.cs")) || SamePath(c.File, workspace.PathOf("Lower.cs")));

        var notCapped = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            NamespaceFilter = "App.Services",
            MaxResults = 2
        });

        Assert.True(notCapped.Success);
        Assert.Equal(2, notCapped.Data!.Callers.Count);
        Assert.Equal(2, notCapped.Data.TotalCount);
        Assert.False(notCapped.Data.Truncated);
    }

    [SkippableFact]
    public async Task FindCallers_NamespaceFilterWithProjectPath_AndsTheScopes()
    {
        await using var workspace = await TwoProjectWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);

        var lib = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.LibTargetPath,
            SymbolName = "Run",
            NamespaceFilter = "Lib",
            ProjectPath = workspace.LibProjectPath
        });

        Assert.True(lib.Success);
        Assert.Equal(1, lib.Data!.TotalCount);
        Assert.Equal("Self", Assert.Single(lib.Data.Callers).CallerName);

        var app = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.LibTargetPath,
            SymbolName = "Run",
            NamespaceFilter = "App"
        });

        Assert.True(app.Success);
        Assert.Equal(3, app.Data!.TotalCount);
        Assert.All(app.Data.Callers, c => Assert.True(
            SamePath(c.File, workspace.AppUserAPath) || SamePath(c.File, workspace.AppUserBPath)));

        var mismatch = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.LibTargetPath,
            SymbolName = "Run",
            NamespaceFilter = "Lib",
            ProjectPath = workspace.AppProjectPath
        });

        Assert.True(mismatch.Success);
        Assert.Empty(mismatch.Data!.Callers);
        Assert.Equal(0, mismatch.Data.TotalCount);
        Assert.False(mismatch.Data.Truncated);
    }

    #endregion

    #region AccessibilityFilter

    private static readonly Dictionary<string, string> AccessibilitySources = new()
    {
        ["Target.cs"] = """
            namespace App;
            public class Target
            {
                public void Run() { }
            }
            """,
        ["Host.cs"] = """
            namespace App;
            public class Host
            {
                public void Pub(Target t) { t.Run(); }
                internal void Int(Target t) { t.Run(); }
                protected void Prot(Target t) { t.Run(); }
                private void Priv(Target t) { t.Run(); }
                protected internal void ProtInt(Target t) { t.Run(); }
                private protected void PrivProt(Target t) { t.Run(); }
                void DefaultPriv(Target t) { t.Run(); }
            }
            """,
        ["Services.cs"] = """
            namespace App.Services;
            public class ServiceCaller
            {
                public void Place(App.Target t) { t.Run(); }
                private void Hidden(App.Target t) { t.Run(); }
            }
            """,
        ["OtherFile.cs"] = """
            namespace App;
            public class OtherHost
            {
                public void Elsewhere(Target t) { t.Run(); }
                internal void ElsewhereInt(Target t) { t.Run(); }
            }
            """
    };

    private static readonly string[] AllAccessibilityCallerNames =
    [
        "DefaultPriv", "Elsewhere", "ElsewhereInt", "Hidden", "Int", "Place", "Priv", "PrivProt",
        "Prot", "ProtInt", "Pub"
    ];

    [Fact]
    public void AccessibilityFilter_DefaultsToNull()
    {
        var @params = new FindCallersParams { SourceFile = "/tmp/x.cs", SymbolName = "Foo" };
        Assert.Null(@params.AccessibilityFilter);
    }

    [SkippableTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task FindCallers_OmittedOrBlankAccessibilityFilter_ReturnsEveryAccessibility(
        string? accessibilityFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessibilitySources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            AccessibilityFilter = accessibilityFilter
        });

        Assert.True(result.Success);
        Assert.Equal(AllAccessibilityCallerNames, SortedCallerNames(result.Data!.Callers));
        Assert.Equal(AllAccessibilityCallerNames.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData("public", new[] { "Elsewhere", "Place", "Pub" })]
    [InlineData("internal", new[] { "ElsewhereInt", "Int" })]
    [InlineData("protected", new[] { "Prot" })]
    [InlineData("private", new[] { "DefaultPriv", "Hidden", "Priv" })]
    [InlineData("protected internal", new[] { "ProtInt" })]
    [InlineData("private protected", new[] { "PrivProt" })]
    public async Task FindCallers_AccessibilityFilter_SelectsExactlyEachDeclaredAccessibility(
        string accessibilityFilter, string[] expected)
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessibilitySources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            AccessibilityFilter = accessibilityFilter
        });

        Assert.True(result.Success, accessibilityFilter);
        Assert.Equal(expected, SortedCallerNames(result.Data!.Callers));
        Assert.Equal(expected.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData("PUBLIC", "public")]
    [InlineData("  Private  ", "private")]
    [InlineData("Protected   Internal", "protected internal")]
    [InlineData("internal protected", "protected internal")]
    [InlineData("protected private", "private protected")]
    public async Task FindCallers_AccessibilityFilter_IsCaseInsensitiveAndAcceptsEitherModifierOrder(
        string accessibilityFilter, string canonical)
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessibilitySources);
        var operation = new FindCallersOperation(workspace.Context);

        var filtered = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            AccessibilityFilter = accessibilityFilter
        });
        var expected = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            AccessibilityFilter = canonical
        });

        Assert.True(filtered.Success);
        Assert.True(expected.Success);
        Assert.Equal(SortedCallerNames(expected.Data!.Callers), SortedCallerNames(filtered.Data!.Callers));
    }

    [SkippableTheory]
    [InlineData("friend")]
    [InlineData("ProtectedOrInternal")]
    [InlineData("public, internal")]
    public async Task FindCallers_UnknownAccessibilityFilter_ThrowsInvalidVisibility(
        string accessibilityFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessibilitySources);
        var operation = new FindCallersOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new FindCallersParams
            {
                SourceFile = workspace.PathOf("Target.cs"),
                SymbolName = "Run",
                AccessibilityFilter = accessibilityFilter
            }));

        Assert.Equal(ErrorCodes.InvalidVisibility, ex.ErrorCode);
        Assert.StartsWith($"Invalid accessibilityFilter '{accessibilityFilter}'. Valid values: ", ex.Message);
    }

    [SkippableFact]
    public async Task FindCallers_AccessibilityFilterCombinedWithCallerFile_RequiresBoth()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessibilitySources);
        var operation = new FindCallersOperation(workspace.Context);

        var inHost = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            AccessibilityFilter = "public",
            CallerFile = workspace.PathOf("Host.cs")
        });
        var inOther = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            AccessibilityFilter = "public",
            CallerFile = workspace.PathOf("OtherFile.cs")
        });

        Assert.True(inHost.Success);
        Assert.Equal(new[] { "Pub" }, SortedCallerNames(inHost.Data!.Callers));
        Assert.Equal(1, inHost.Data.TotalCount);

        Assert.True(inOther.Success);
        Assert.Equal(new[] { "Elsewhere" }, SortedCallerNames(inOther.Data!.Callers));
        Assert.Equal(1, inOther.Data.TotalCount);
        Assert.False(inOther.Data.Truncated);
    }

    [SkippableFact]
    public async Task FindCallers_AccessibilityFilterCombinedWithNamespaceFilter_RequiresBoth()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessibilitySources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            AccessibilityFilter = "public",
            NamespaceFilter = "App.Services"
        });

        Assert.True(result.Success);
        Assert.Equal(new[] { "Place" }, SortedCallerNames(result.Data!.Callers));
        Assert.Equal(1, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task FindCallers_AccessibilityFilterThenMaxResults_TruncatesFilteredSet()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessibilitySources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            AccessibilityFilter = "public",
            MaxResults = 2
        });

        Assert.True(result.Success);
        Assert.Equal(2, result.Data!.Callers.Count);
        Assert.Equal(3, result.Data.TotalCount);
        Assert.True(result.Data.Truncated);
        Assert.All(result.Data.Callers, c =>
            Assert.Contains(c.CallerName, new[] { "Elsewhere", "Place", "Pub" }));
    }

    [SkippableFact]
    public async Task FindCallers_AccessibilityFilterWithNoMatch_ReturnsEmptySuccess()
    {
        await using var workspace = await TempWorkspace.CreateAsync(new Dictionary<string, string>
        {
            ["Target.cs"] = "public class Target { public void Run() { } }",
            ["OnlyPublic.cs"] = "public class OnlyPub { public void Go(Target t) { t.Run(); } }"
        });
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            AccessibilityFilter = "private"
        });

        Assert.True(result.Success);
        Assert.Empty(result.Data!.Callers);
        Assert.Equal(0, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    private static List<string> SortedCallerNames(IEnumerable<CallerInfo> callers) =>
        callers.Select(c => c.CallerName).OrderBy(n => n, StringComparer.Ordinal).ToList();

    #endregion

    #region NameFilter

    // Calling-symbol NameFilter: Target.Run is called from members with distinct simple names
    // (Handle / Audit / HandleReport / Total / Go / Helper). Judged on CallingSymbol.Name only.
    private static readonly Dictionary<string, string> NameSources = new()
    {
        ["Target.cs"] = """
            namespace App;
            public class Target
            {
                public void Run() { }
            }
            """,
        ["Handlers.cs"] = """
            namespace App.Handlers;
            public class OrderHandler
            {
                public void Handle(App.Target t) { t.Run(); }
                private void Audit(App.Target t) { t.Run(); }
            }
            public class Reporter
            {
                public void HandleReport(App.Target t) { t.Run(); }
                public int Total { get { new App.Target().Run(); return 0; } }
            }
            """,
        ["Other.cs"] = """
            namespace App;
            public class Consumer
            {
                public void Go(Target t) { t.Run(); }
                private void Helper(Target t) { t.Run(); }
            }
            """
    };

    private static readonly string[] AllNameCallerNames =
    [
        "Audit", "Go", "Handle", "HandleReport", "Helper", "Total"
    ];

    [Fact]
    public void NameFilter_DefaultsToNull()
    {
        var @params = new FindCallersParams { SourceFile = "/tmp/x.cs", SymbolName = "Foo" };
        Assert.Null(@params.NameFilter);
    }

    [SkippableTheory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task FindCallers_BlankNameFilter_MatchesOmitted(string nameFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(NameSources);
        var operation = new FindCallersOperation(workspace.Context);

        var omitted = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run"
        });
        var filtered = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            NameFilter = nameFilter
        });

        Assert.True(omitted.Success);
        Assert.True(filtered.Success);
        Assert.Equal(AllNameCallerNames, SortedCallerNames(omitted.Data!.Callers));
        Assert.Equal(AllNameCallerNames, SortedCallerNames(filtered.Data!.Callers));
        Assert.Equal(AllNameCallerNames.Length, filtered.Data.TotalCount);
        Assert.False(filtered.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData("Handle", new[] { "Handle", "HandleReport" })]
    [InlineData("handle", new[] { "Handle", "HandleReport" })]
    [InlineData("  HANDLE  ", new[] { "Handle", "HandleReport" })]
    [InlineData("Report", new[] { "HandleReport" })]
    [InlineData("Audit", new[] { "Audit" })]
    [InlineData("Helper", new[] { "Helper" })]
    [InlineData("Total", new[] { "Total" })]
    // A call inside a property getter body is reported (and matched) as the property itself,
    // so the accessor metadata name get_Total never appears and never matches.
    [InlineData("get_", new string[] { })]
    [InlineData("Go", new[] { "Go" })]
    [InlineData("H", new[] { "Handle", "HandleReport", "Helper" })]
    public async Task FindCallers_NameFilter_SelectsSitesByCallingSymbolName(string nameFilter, string[] expected)
    {
        await using var workspace = await TempWorkspace.CreateAsync(NameSources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            NameFilter = nameFilter
        });

        Assert.True(result.Success, nameFilter);
        Assert.Equal(expected, SortedCallerNames(result.Data!.Callers));
        Assert.Equal(expected.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData("OrderHandler")]
    [InlineData("Target")]
    [InlineData("Han*")]
    [InlineData("Hand le")]
    [InlineData("NoSuchName")]
    public async Task FindCallers_NameFilterNoMatch_ReturnsEmptySuccess(string nameFilter)
    {
        // Containing-type names are not matched; value is a literal substring (no glob; inner
        // whitespace kept).
        await using var workspace = await TempWorkspace.CreateAsync(NameSources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            NameFilter = nameFilter
        });

        Assert.True(result.Success, nameFilter);
        Assert.Empty(result.Data!.Callers);
        Assert.Equal(0, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task FindCallers_NameFilterWithMaxResults_CapsAfterNameFilter()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NameSources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            NameFilter = "H",
            MaxResults = 2
        });

        Assert.True(result.Success);
        Assert.Equal(2, result.Data!.Callers.Count);
        Assert.Equal(3, result.Data.TotalCount);
        Assert.True(result.Data.Truncated);
        Assert.All(result.Data.Callers, c =>
            Assert.Contains(c.CallerName, new[] { "Handle", "HandleReport", "Helper" }));
    }

    [SkippableTheory]
    [InlineData("public", "Handle", new[] { "Handle", "HandleReport" })]
    [InlineData("private", "Handle", new string[0])]
    [InlineData("private", "H", new[] { "Helper" })]
    [InlineData("public", "Total", new[] { "Total" })]
    [InlineData("private", "Audit", new[] { "Audit" })]
    [InlineData("public", "Audit", new string[0])]
    public async Task FindCallers_NameFilterWithAccessibilityFilter_AndsTheSiteFilters(
        string accessibilityFilter, string nameFilter, string[] expected)
    {
        await using var workspace = await TempWorkspace.CreateAsync(NameSources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            AccessibilityFilter = accessibilityFilter,
            NameFilter = nameFilter
        });

        Assert.True(result.Success);
        Assert.Equal(expected, SortedCallerNames(result.Data!.Callers));
        Assert.Equal(expected.Length, result.Data.TotalCount);
    }

    [SkippableTheory]
    [InlineData("App.Handlers", "H", new[] { "Handle", "HandleReport" })]
    [InlineData("App", "H", new[] { "Handle", "HandleReport", "Helper" })]
    [InlineData("App.Handlers", "Helper", new string[0])]
    public async Task FindCallers_NameFilterWithNamespaceFilter_AndsTheSiteFilters(
        string namespaceFilter, string nameFilter, string[] expected)
    {
        await using var workspace = await TempWorkspace.CreateAsync(NameSources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            NamespaceFilter = namespaceFilter,
            NameFilter = nameFilter
        });

        Assert.True(result.Success);
        Assert.Equal(expected, SortedCallerNames(result.Data!.Callers));
        Assert.Equal(expected.Length, result.Data.TotalCount);
    }

    #endregion

    #region KindFilter

    // Calling-symbol KindFilter: Target.Run is called from a field initializer (_seed), a
    // constructor (.ctor), methods (Handle / Helper), a block-bodied property getter (Total), and an
    // expression-bodied property (Count). Judged on SymbolKindMapper.Map(CallingSymbol) only.
    private static readonly Dictionary<string, string> KindSources = new()
    {
        ["Target.cs"] = """
            namespace App;
            public static class Target
            {
                public static int Run() => 0;
            }
            """,
        ["Callers.cs"] = """
            namespace App.Callers;
            public class Worker
            {
                private int _seed = App.Target.Run();
                public Worker() { App.Target.Run(); }
                public void Handle() { App.Target.Run(); }
                private int Helper() => App.Target.Run();
                public int Total { get { return App.Target.Run(); } }
                public int Count => App.Target.Run();
            }
            """
    };

    private static readonly string[] AllKindCallerNames =
    [
        ".ctor", "Count", "Handle", "Helper", "Total", "_seed"
    ];

    [Fact]
    public void KindFilter_DefaultsToNull()
    {
        var @params = new FindCallersParams { SourceFile = "/tmp/x.cs", SymbolName = "Foo" };
        Assert.Null(@params.KindFilter);
    }

    [SkippableTheory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task FindCallers_BlankKindFilter_MatchesOmitted(string kindFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(KindSources);
        var operation = new FindCallersOperation(workspace.Context);

        var omitted = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run"
        });
        var filtered = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            KindFilter = kindFilter
        });

        Assert.True(omitted.Success);
        Assert.True(filtered.Success);
        Assert.Equal(AllKindCallerNames, SortedCallerNames(omitted.Data!.Callers));
        Assert.Equal(AllKindCallerNames, SortedCallerNames(filtered.Data!.Callers));
        Assert.Equal(AllKindCallerNames.Length, filtered.Data.TotalCount);
        Assert.False(filtered.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData("Method", new[] { ".ctor", "Handle", "Helper" })]
    [InlineData("method", new[] { ".ctor", "Handle", "Helper" })]
    [InlineData("  PROPERTY  ", new[] { "Count", "Total" })]
    [InlineData("Property", new[] { "Count", "Total" })]
    [InlineData("Field", new[] { "_seed" })]
    [InlineData("Constant", new string[] { })]
    [InlineData("Event", new string[] { })]
    [InlineData("Struct", new string[] { })]
    [InlineData("Class", new string[] { })]
    [InlineData("Local", new string[] { })]
    [InlineData("Namespace", new string[] { })]
    public async Task FindCallers_KindFilter_SelectsSitesByCallingSymbolKind(string kindFilter, string[] expected)
    {
        await using var workspace = await TempWorkspace.CreateAsync(KindSources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            KindFilter = kindFilter
        });

        Assert.True(result.Success, kindFilter);
        Assert.Equal(expected, SortedCallerNames(result.Data!.Callers));
        Assert.Equal(expected.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData("Klass")]
    [InlineData("6")]
    [InlineData("Method, Property")]
    public async Task FindCallers_UnknownKindFilter_ThrowsInvalidSymbolKind(string kindFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(KindSources);
        var operation = new FindCallersOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new FindCallersParams
            {
                SourceFile = workspace.PathOf("Target.cs"),
                SymbolName = "Run",
                KindFilter = kindFilter
            }));

        Assert.Equal(ErrorCodes.InvalidSymbolKind, ex.ErrorCode);
        Assert.StartsWith($"Invalid kindFilter '{kindFilter}'. Valid values: ", ex.Message);
    }

    [SkippableFact]
    public async Task FindCallers_KindFilterWithMaxResults_CapsAfterKindFilter()
    {
        await using var workspace = await TempWorkspace.CreateAsync(KindSources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            KindFilter = "Method",
            MaxResults = 2
        });

        Assert.True(result.Success);
        Assert.Equal(2, result.Data!.Callers.Count);
        Assert.Equal(3, result.Data.TotalCount);
        Assert.True(result.Data.Truncated);
        Assert.All(result.Data.Callers, c =>
            Assert.Contains(c.CallerName, new[] { ".ctor", "Handle", "Helper" }));
    }

    [SkippableTheory]
    [InlineData("Method", "H", new[] { "Handle", "Helper" })]
    [InlineData("Property", "Co", new[] { "Count" })]
    [InlineData("Field", "seed", new[] { "_seed" })]
    [InlineData("Field", "H", new string[0])]
    public async Task FindCallers_KindFilterWithNameFilter_AndsTheSiteFilters(
        string kindFilter, string nameFilter, string[] expected)
    {
        await using var workspace = await TempWorkspace.CreateAsync(KindSources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            KindFilter = kindFilter,
            NameFilter = nameFilter
        });

        Assert.True(result.Success);
        Assert.Equal(expected, SortedCallerNames(result.Data!.Callers));
        Assert.Equal(expected.Length, result.Data.TotalCount);
    }

    [SkippableTheory]
    [InlineData("private", "Method", new[] { "Helper" })]
    [InlineData("public", "Method", new[] { ".ctor", "Handle" })]
    [InlineData("private", "Field", new[] { "_seed" })]
    [InlineData("public", "Field", new string[0])]
    [InlineData("public", "Property", new[] { "Count", "Total" })]
    public async Task FindCallers_KindFilterWithAccessibilityFilter_AndsTheSiteFilters(
        string accessibilityFilter, string kindFilter, string[] expected)
    {
        await using var workspace = await TempWorkspace.CreateAsync(KindSources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            AccessibilityFilter = accessibilityFilter,
            KindFilter = kindFilter
        });

        Assert.True(result.Success);
        Assert.Equal(expected, SortedCallerNames(result.Data!.Callers));
        Assert.Equal(expected.Length, result.Data.TotalCount);
    }

    [SkippableTheory]
    [InlineData("App.Callers", "Property", new[] { "Count", "Total" })]
    [InlineData("App.Other", "Method", new string[0])]
    public async Task FindCallers_KindFilterWithNamespaceFilter_AndsTheSiteFilters(
        string namespaceFilter, string kindFilter, string[] expected)
    {
        await using var workspace = await TempWorkspace.CreateAsync(KindSources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            NamespaceFilter = namespaceFilter,
            KindFilter = kindFilter
        });

        Assert.True(result.Success);
        Assert.Equal(expected, SortedCallerNames(result.Data!.Callers));
        Assert.Equal(expected.Length, result.Data.TotalCount);
    }

    // Auto-property / field-like event initializers (#2956): same sources as the find_references
    // peer. CallerName is the declared property or event (Retries), not <Retries>k__BackingField.
    private static readonly Dictionary<string, string> BackingFieldKindSources = new()
    {
        ["Calc.cs"] = """
            using System;
            namespace App;
            public static class Calc
            {
                public static int Tick() => 1;
                public static Action Noop() => () => { };
            }
            """,
        ["Settings.cs"] = """
            using System;
            namespace App;
            public class Settings
            {
                public int Retries { get; set; } = Calc.Tick();
                public int Timeout { get; init; } = Calc.Tick();
                public event Action Changed = Calc.Noop();
                public int Field = Calc.Tick();
                public int Body() => Calc.Tick();
            }
            """
    };

    [SkippableTheory]
    [InlineData("Property", new[] { "Retries", "Timeout" })]
    [InlineData("property", new[] { "Retries", "Timeout" })]
    [InlineData("Field", new[] { "Field" })]
    [InlineData("Method", new[] { "Body" })]
    [InlineData("Event", new string[0])]
    [InlineData("Constant", new string[0])]
    public async Task FindCallers_KindFilter_AutoPropertyInitializerIsJudgedAsProperty(
        string kindFilter, string[] expected)
    {
        await using var workspace = await TempWorkspace.CreateAsync(BackingFieldKindSources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Calc.cs"),
            SymbolName = "Tick",
            KindFilter = kindFilter
        });

        Assert.True(result.Success, kindFilter);
        Assert.Equal(expected, SortedCallerNames(result.Data!.Callers));
        Assert.Equal(expected.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
        Assert.DoesNotContain(result.Data.Callers, c => c.CallerName.Contains("k__BackingField", StringComparison.Ordinal));
    }

    [SkippableTheory]
    [InlineData("Event", new[] { "Changed" })]
    [InlineData("event", new[] { "Changed" })]
    [InlineData("Field", new string[0])]
    [InlineData("Property", new string[0])]
    [InlineData("Method", new string[0])]
    public async Task FindCallers_KindFilter_FieldLikeEventInitializerIsJudgedAsEvent(
        string kindFilter, string[] expected)
    {
        await using var workspace = await TempWorkspace.CreateAsync(BackingFieldKindSources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Calc.cs"),
            SymbolName = "Noop",
            KindFilter = kindFilter
        });

        Assert.True(result.Success, kindFilter);
        Assert.Equal(expected, SortedCallerNames(result.Data!.Callers));
        Assert.Equal(expected.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task FindCallers_AutoPropertyInitializer_ReportsPropertyNameAndQualifiedName()
    {
        await using var workspace = await TempWorkspace.CreateAsync(BackingFieldKindSources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Calc.cs"),
            SymbolName = "Tick",
            KindFilter = "Property",
            NameFilter = "Retries"
        });
        var byBackingFieldName = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Calc.cs"),
            SymbolName = "Tick",
            NameFilter = "k__BackingField"
        });

        Assert.True(result.Success);
        var retries = Assert.Single(result.Data!.Callers);
        Assert.Equal("Retries", retries.CallerName);
        Assert.Equal("App.Settings.Retries", retries.CallerFullyQualifiedName);
        Assert.True(byBackingFieldName.Success);
        Assert.Empty(byBackingFieldName.Data!.Callers);
        Assert.Equal(0, byBackingFieldName.Data.TotalCount);
    }

    #endregion

    #region StaticFilter

    // Calling-symbol StaticFilter: Target.Run is called from static and instance field initializers,
    // a static and an instance constructor, static and instance methods, static and instance
    // expression-bodied properties, and an operator. Judged on CallingSymbol.IsStatic only.
    private static readonly Dictionary<string, string> StaticSources = new()
    {
        ["Target.cs"] = """
            namespace App;
            public static class Target
            {
                public static int Run() => 0;
            }
            """,
        ["Callers.cs"] = """
            namespace App.Callers;
            public class Mixer
            {
                private static int s_seed = App.Target.Run();
                private int _seed = App.Target.Run();
                static Mixer() { App.Target.Run(); }
                public Mixer() { App.Target.Run(); }
                public static void StaticHandle() { App.Target.Run(); }
                public void Handle() { App.Target.Run(); }
                public static int StaticTotal => App.Target.Run();
                public int Total => App.Target.Run();
                public static Mixer operator +(Mixer a, Mixer b) { App.Target.Run(); return a; }
            }
            """
    };

    private static readonly string[] StaticCallerNames =
    [
        ".cctor", "StaticHandle", "StaticTotal", "op_Addition", "s_seed"
    ];

    private static readonly string[] InstanceCallerNames =
    [
        ".ctor", "Handle", "Total", "_seed"
    ];

    private static string[] SortedNames(IEnumerable<string> names) =>
        names.OrderBy(n => n, StringComparer.Ordinal).ToArray();

    [Fact]
    public void StaticFilter_DefaultsToNull()
    {
        var @params = new FindCallersParams { SourceFile = "/tmp/x.cs", SymbolName = "Foo" };
        Assert.Null(@params.StaticFilter);
    }

    [SkippableFact]
    public async Task FindCallers_OmittedStaticFilter_ReturnsStaticAndInstanceCallers()
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticSources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run"
        });

        Assert.True(result.Success);
        var expected = SortedNames(StaticCallerNames.Concat(InstanceCallerNames));
        Assert.Equal(expected, SortedCallerNames(result.Data!.Callers));
        Assert.Equal(expected.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FindCallers_StaticFilter_SelectsSitesByCallingSymbolIsStatic(bool staticFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticSources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            StaticFilter = staticFilter
        });

        Assert.True(result.Success);
        var expected = SortedNames(staticFilter ? StaticCallerNames : InstanceCallerNames);
        Assert.Equal(expected, SortedCallerNames(result.Data!.Callers));
        Assert.Equal(expected.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData(true, "Method", new[] { ".cctor", "StaticHandle", "op_Addition" })]
    [InlineData(false, "Method", new[] { ".ctor", "Handle" })]
    [InlineData(true, "Property", new[] { "StaticTotal" })]
    [InlineData(false, "Property", new[] { "Total" })]
    [InlineData(true, "Field", new[] { "s_seed" })]
    [InlineData(false, "Field", new[] { "_seed" })]
    public async Task FindCallers_StaticFilterWithKindFilter_AndsTheSiteFilters(
        bool staticFilter, string kindFilter, string[] expected)
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticSources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            StaticFilter = staticFilter,
            KindFilter = kindFilter
        });

        Assert.True(result.Success);
        Assert.Equal(expected, SortedCallerNames(result.Data!.Callers));
        Assert.Equal(expected.Length, result.Data.TotalCount);
    }

    [SkippableTheory]
    [InlineData(true, "private", new[] { ".cctor", "s_seed" })]
    [InlineData(false, "public", new[] { ".ctor", "Handle", "Total" })]
    [InlineData(true, "Handle", new[] { "StaticHandle" })]
    public async Task FindCallers_StaticFilterWithAccessibilityOrNameFilter_AndsTheSiteFilters(
        bool staticFilter, string filter, string[] expected)
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticSources);
        var operation = new FindCallersOperation(workspace.Context);
        var isAccessibility = filter is "private" or "public";

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            StaticFilter = staticFilter,
            AccessibilityFilter = isAccessibility ? filter : null,
            NameFilter = isAccessibility ? null : filter
        });

        Assert.True(result.Success);
        Assert.Equal(expected, SortedCallerNames(result.Data!.Callers));
        Assert.Equal(expected.Length, result.Data.TotalCount);
    }

    [SkippableFact]
    public async Task FindCallers_StaticFilterWithMaxResults_CapsAfterStaticFilter()
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticSources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            StaticFilter = true,
            MaxResults = 2
        });

        Assert.True(result.Success);
        Assert.Equal(2, result.Data!.Callers.Count);
        Assert.Equal(StaticCallerNames.Length, result.Data.TotalCount);
        Assert.True(result.Data.Truncated);
        Assert.All(result.Data.Callers, c => Assert.Contains(c.CallerName, StaticCallerNames));
    }

    [SkippableFact]
    public async Task FindCallers_AllCallingSymbolFiltersWithMaxResults_AndsThenCaps()
    {
        // accessibilityFilter + kindFilter + nameFilter + staticFilter all judge the same calling symbol and are
        // ANDed before maxResults: public static methods whose name contains "a" are StaticHandle and op_Addition
        // (.cctor is private, StaticTotal is a property, Handle is instance).
        await using var workspace = await TempWorkspace.CreateAsync(StaticSources);
        var operation = new FindCallersOperation(workspace.Context);

        var uncapped = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            AccessibilityFilter = "public",
            KindFilter = "Method",
            NameFilter = " A ",
            StaticFilter = true
        });

        Assert.True(uncapped.Success);
        Assert.Equal(new[] { "StaticHandle", "op_Addition" }, SortedCallerNames(uncapped.Data!.Callers));
        Assert.Equal(2, uncapped.Data.TotalCount);
        Assert.False(uncapped.Data.Truncated);

        var capped = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            AccessibilityFilter = "public",
            KindFilter = "Method",
            NameFilter = " A ",
            StaticFilter = true,
            MaxResults = 1
        });

        Assert.True(capped.Success);
        Assert.Single(capped.Data!.Callers);
        Assert.Equal(2, capped.Data.TotalCount);
        Assert.True(capped.Data.Truncated);
        Assert.Contains(capped.Data.Callers[0].CallerName, new[] { "StaticHandle", "op_Addition" });
    }

    [SkippableTheory]
    [InlineData(false, "Static", null)]
    [InlineData(true, null, "Constant")]
    public async Task FindCallers_StaticFilterWithNoMatch_ReturnsEmptySuccess(
        bool staticFilter, string? nameFilter, string? kindFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticSources);
        var operation = new FindCallersOperation(workspace.Context);

        // No instance caller is named *Static*; no static caller is a const.
        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            StaticFilter = staticFilter,
            NameFilter = nameFilter,
            KindFilter = kindFilter
        });

        Assert.True(result.Success);
        Assert.Empty(result.Data!.Callers);
        Assert.Equal(0, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    // Edge callers for StaticFilter: the StaticSources files plus Edges.cs (local functions, lambdas,
    // a finalizer, an indexer, custom event accessors, auto-property initializers, nested-type members,
    // and a const-to-const reference) and Program.cs (top-level statements, enclosed by <Main>$).
    private static readonly Dictionary<string, string> StaticEdgeSources = new(StaticSources)
    {
        ["Edges.cs"] = """
            namespace App.Edges;
            public class Edge
            {
                public static void StaticWithLocals()
                {
                    int InstanceLocal() => App.Target.Run();
                    static int StaticLocal() => App.Target.Run();
                    InstanceLocal();
                    StaticLocal();
                }
                public static void StaticWithLambda()
                {
                    System.Func<int> f = () => App.Target.Run();
                    System.Func<int> g = static () => App.Target.Run();
                }
                public void InstanceWithLambda()
                {
                    System.Func<int> f = () => App.Target.Run();
                    System.Func<int> g = static () => App.Target.Run();
                }
                ~Edge() { App.Target.Run(); }
                public int this[int i] => App.Target.Run();
                public event System.Action? Changed { add { App.Target.Run(); } remove { } }
                public static event System.Action? StaticChanged { add { App.Target.Run(); } remove { } }
                public static int AutoProp { get; } = App.Target.Run();
                public int InstanceAutoProp { get; } = App.Target.Run();
                public class Inner
                {
                    public void InnerInstance() { App.Target.Run(); }
                    public static void InnerStatic() { App.Target.Run(); }
                }
            }
            public static class Limits
            {
                public const int Base = 1;
                public const int Derived = Base + 1;
            }
            public class LimitUser
            {
                public int UsesBase() => Limits.Base;
            }
            """,
        ["Program.cs"] = """
            App.Target.Run();
            """
    };

    // Static edge callers of Target.Run in Edges.cs (lambda sites report the enclosing member, once per site).
    private static readonly string[] StaticEdgeCallerNames =
    [
        "AutoProp", "InnerStatic", "StaticChanged", "StaticLocal",
        "StaticWithLambda", "StaticWithLambda"
    ];

    private static readonly string[] InstanceEdgeCallerNames =
    [
        "Changed", "Finalize", "InnerInstance", "InstanceAutoProp", "InstanceLocal",
        "InstanceWithLambda", "InstanceWithLambda", "this[]"
    ];

    [SkippableTheory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FindCallers_StaticFilter_JudgesEdgeCallersOnTheReportedCallingSymbol(bool? staticFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticEdgeSources);
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            CallerFile = workspace.PathOf("Edges.cs"),
            StaticFilter = staticFilter
        });

        // - A non-static local function inside a static method is its own calling symbol (instance);
        //   a static local function is static.
        // - Lambdas (static or not) report the enclosing member and are judged on it.
        // - A finalizer reports Finalize (instance); an indexer reports this[] and is judged on the indexer.
        // - A custom event accessor reports the event and is judged on it.
        // - An auto-property initializer reports the property and is judged on it.
        // - Nested-type members are judged on their own staticness.
        Assert.True(result.Success);
        var expected = SortedNames(staticFilter switch
        {
            true => StaticEdgeCallerNames,
            false => InstanceEdgeCallerNames,
            null => StaticEdgeCallerNames.Concat(InstanceEdgeCallerNames)
        });
        Assert.Equal(expected, SortedCallerNames(result.Data!.Callers));
        Assert.Equal(expected.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData(null, new[] { "Derived", "UsesBase" })]
    [InlineData(true, new[] { "Derived" })]
    [InlineData(false, new[] { "UsesBase" })]
    public async Task FindCallers_StaticFilter_ConstInitializerReferencingConstIsStatic(
        bool? staticFilter, string[] expected)
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticEdgeSources);
        var operation = new FindCallersOperation(workspace.Context);

        // Limits.Derived = Base + 1: the referencing site is the const Derived, which Roslyn reports as static.
        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Edges.cs"),
            SymbolName = "Base",
            StaticFilter = staticFilter
        });

        Assert.True(result.Success);
        Assert.Equal(expected, SortedCallerNames(result.Data!.Callers));
        Assert.Equal(expected.Length, result.Data.TotalCount);
    }

    [SkippableTheory]
    [InlineData(null, new[] { "<Main>$" })]
    [InlineData(true, new[] { "<Main>$" })]
    [InlineData(false, new string[0])]
    public async Task FindCallers_StaticFilter_TopLevelStatementsAreJudgedOnStaticMain(
        bool? staticFilter, string[] expected)
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticEdgeSources);
        var operation = new FindCallersOperation(workspace.Context);

        // Top-level statements are enclosed by the synthesized static entry point <Main>$.
        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            CallerFile = workspace.PathOf("Program.cs"),
            StaticFilter = staticFilter
        });

        Assert.True(result.Success);
        Assert.Equal(expected, SortedCallerNames(result.Data!.Callers));
        Assert.Equal(expected.Length, result.Data.TotalCount);
    }

    #endregion

    // Roslyn does not guarantee caller order across runs, so compare call sites as sorted sets.
    private static List<(string File, int Line, int Column, string CallerName)> SortedCallSites(
        IEnumerable<CallerInfo> callers) =>
        callers
            .Select(c => (c.File, c.Line, c.Column, c.CallerName))
            .OrderBy(c => c.File, StringComparer.Ordinal)
            .ThenBy(c => c.Line)
            .ThenBy(c => c.Column)
            .ThenBy(c => c.CallerName, StringComparer.Ordinal)
            .ToList();

    // #3044: SymbolFinder makes no ordering promise, so Callers are sorted by file / line / column before
    // maxResults keeps the first N.
    private static Dictionary<string, string> EightCallSiteSources()
    {
        var files = new Dictionary<string, string> { ["Util.cs"] = "namespace Demo;\npublic static class Util\n{\n    public static int Twice(int x) => x * 2;\n}\n" };
        foreach (var name in new[] { "Hotel", "Delta", "Charlie", "Foxtrot", "Golf", "Echo", "Alpha", "Bravo" })
            files[name + ".cs"] = $"namespace Demo;\npublic class {name}\n{{\n    public int Run() => Util.Twice(1) + Util.Twice(2);\n}}\n";
        return files;
    }

    private static string[] SortedCallSiteKeys(IEnumerable<(string File, int Line, int Column)> sites) =>
        sites.OrderBy(s => s.File, StringComparer.Ordinal).ThenBy(s => s.Line).ThenBy(s => s.Column)
            .Select(s => $"{Path.GetFileName(s.File)}:{s.Line}:{s.Column}").ToArray();

    [SkippableFact]
    public async Task FindCallers_ReturnsCallersSortedByFileThenLineThenColumn()
    {
        await using var workspace = await TempWorkspace.CreateAsync(EightCallSiteSources());

        for (var run = 0; run < 3; run++)
        {
            var result = await new FindCallersOperation(workspace.Context).ExecuteAsync(new FindCallersParams
            {
                SourceFile = workspace.PathOf("Util.cs"),
                SymbolName = "Twice"
            });

            Assert.True(result.Success, result.Error?.Message);
            var actual = result.Data!.Callers.Select(s => $"{Path.GetFileName(s.File)}:{s.Line}:{s.Column}").ToArray();
            Assert.Equal(16, actual.Length);
            Assert.Equal(SortedCallSiteKeys(result.Data.Callers.Select(s => (s.File, s.Line, s.Column))), actual);
            Assert.StartsWith("Alpha.cs:", actual[0]);
            Assert.StartsWith("Hotel.cs:", actual[^1]);
        }
    }

    [SkippableFact]
    public async Task FindCallers_MaxResults_ReturnsFirstCallersInSortedOrder()
    {
        await using var workspace = await TempWorkspace.CreateAsync(EightCallSiteSources());

        for (var run = 0; run < 3; run++)
        {
            var result = await new FindCallersOperation(workspace.Context).ExecuteAsync(new FindCallersParams
            {
                SourceFile = workspace.PathOf("Util.cs"),
                SymbolName = "Twice",
                MaxResults = 3
            });

            Assert.True(result.Success, result.Error?.Message);
            Assert.Equal(new[] { "Alpha.cs:4:30", "Alpha.cs:4:46", "Bravo.cs:4:30" },
                result.Data!.Callers.Select(s => $"{Path.GetFileName(s.File)}:{s.Line}:{s.Column}"));
            Assert.Equal(16, result.Data.TotalCount);
            Assert.True(result.Data.Truncated);
        }
    }

    [Fact]
    public void Summary_DefaultsToNull()
    {
        var @params = new FindCallersParams { SourceFile = "/tmp/x.cs", SymbolName = "Foo" };
        Assert.Null(@params.Summary);
    }

    [SkippableFact]
    public async Task Summary_CountsPerFile_MostFirstThenPath_NoRows()
    {
        await using var workspace = await TempWorkspace.CreateAsync(new Dictionary<string, string>
        {
            ["Target.cs"] = TargetSource,
            ["CallerA.cs"] = CallerASource,
            ["CallerB.cs"] = CallerBSource,
            ["CallerC.cs"] = """
                public class CallerC
                {
                    public void Fourth(Target t) { t.Run(); }
                }
                """,
            ["Empty.cs"] = EmptySource
        });
        var operation = new FindCallersOperation(workspace.Context);
        var sourceFile = workspace.PathOf("Target.cs");

        var rows = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = sourceFile,
            SymbolName = "Run"
        });
        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = sourceFile,
            SymbolName = "Run",
            Summary = true
        });

        Assert.True(rows.Success, rows.Error?.Message);
        Assert.True(result.Success, result.Error?.Message);
        var data = result.Data!;
        Assert.Empty(data.Callers);
        Assert.Equal(4, data.TotalCount);
        Assert.Equal(rows.Data!.TotalCount, data.TotalCount);
        Assert.False(data.Truncated);

        var files = data.Files!;
        Assert.Equal(3, data.FileCount);
        Assert.Equal(files.Count, data.FileCount);
        Assert.Equal(data.TotalCount, files.Sum(f => f.Count));

        // Most call sites first: CallerA.cs (2) precedes CallerB.cs (1) and CallerC.cs (1).
        Assert.True(SamePath(files[0].File, workspace.PathOf("CallerA.cs")));
        Assert.Equal(2, files[0].Count);
        Assert.All(files.Skip(1), f => Assert.Equal(1, f.Count));

        // Ties ordered by file path (ordinal).
        var tied = files.Skip(1).Select(f => f.File).ToList();
        Assert.Equal(tied.OrderBy(f => f, StringComparer.Ordinal), tied);
        Assert.True(SamePath(files[1].File, workspace.PathOf("CallerB.cs")));
        Assert.True(SamePath(files[2].File, workspace.PathOf("CallerC.cs")));

        // Per-file counts and first line/column agree with the full row list.
        var byFile = rows.Data.Callers.GroupBy(c => c.File, StringComparer.Ordinal).ToList();
        Assert.Equal(byFile.Count, files.Count);
        foreach (var group in byFile)
        {
            var entry = Assert.Single(files, f => f.File == group.Key);
            var first = group
                .OrderBy(c => c.Line)
                .ThenBy(c => c.Column)
                .ThenBy(c => c.CallerFullyQualifiedName, StringComparer.Ordinal)
                .First();
            Assert.Equal(group.Count(), entry.Count);
            Assert.Equal(first.Line, entry.Line);
            Assert.Equal(first.Column, entry.Column);
        }
    }

    [SkippableFact]
    public async Task Summary_IgnoresMaxResults()
    {
        await using var workspace = await TempWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            MaxResults = 1,
            Summary = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var data = result.Data!;
        Assert.Empty(data.Callers);
        Assert.Equal(3, data.TotalCount);
        Assert.False(data.Truncated);
        Assert.Equal(2, data.FileCount);
        Assert.Equal(3, data.Files!.Sum(f => f.Count));
    }

    [SkippableFact]
    public async Task Summary_AppliesFilters()
    {
        await using var workspace = await TempWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);
        var sourceFile = workspace.PathOf("Target.cs");

        var named = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = sourceFile,
            SymbolName = "Run",
            NameFilter = "First",
            Summary = true
        });
        Assert.True(named.Success, named.Error?.Message);
        Assert.Empty(named.Data!.Callers);
        Assert.Equal(1, named.Data.TotalCount);
        Assert.Equal(1, named.Data.FileCount);
        var namedFile = Assert.Single(named.Data.Files!);
        Assert.True(SamePath(namedFile.File, workspace.PathOf("CallerA.cs")));
        Assert.Equal(1, namedFile.Count);

        var inFile = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = sourceFile,
            SymbolName = "Run",
            CallerFile = workspace.PathOf("CallerB.cs"),
            Summary = true
        });
        Assert.True(inFile.Success, inFile.Error?.Message);
        Assert.Empty(inFile.Data!.Callers);
        Assert.Equal(1, inFile.Data.TotalCount);
        Assert.Equal(1, inFile.Data.FileCount);
        var only = Assert.Single(inFile.Data.Files!);
        Assert.True(SamePath(only.File, workspace.PathOf("CallerB.cs")));
        Assert.Equal(1, only.Count);
    }

    [SkippableFact]
    public async Task Summary_NoMatch_GivesEmptyFiles()
    {
        await using var workspace = await TempWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Target.cs"),
            SymbolName = "Run",
            NameFilter = "NoSuchCaller",
            Summary = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var data = result.Data!;
        Assert.Equal(0, data.TotalCount);
        Assert.False(data.Truncated);
        Assert.Empty(data.Callers);
        Assert.NotNull(data.Files);
        Assert.Empty(data.Files);
        Assert.Equal(0, data.FileCount);
    }

    [SkippableFact]
    public async Task Summary_OmittedOrFalse_KeepsRows_AndSerializesWithoutSummaryFields()
    {
        await using var workspace = await TempWorkspace.CreateAsync();
        var operation = new FindCallersOperation(workspace.Context);
        var jsonOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        foreach (var flag in new bool?[] { null, false })
        {
            var result = await operation.ExecuteAsync(new FindCallersParams
            {
                SourceFile = workspace.PathOf("Target.cs"),
                SymbolName = "Run",
                Summary = flag
            });

            Assert.True(result.Success, result.Error?.Message);
            var data = result.Data!;
            Assert.Equal(3, data.Callers.Count);
            Assert.Null(data.Files);
            Assert.Null(data.FileCount);

            var text = JsonSerializer.Serialize(data, jsonOptions);
            Assert.DoesNotContain("\"files\"", text, StringComparison.Ordinal);
            Assert.DoesNotContain("\"fileCount\"", text, StringComparison.Ordinal);
        }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public string PathOf(string fileName) => Path.Combine(DirectoryPath, fileName);

        public string ProjectPath => Path.Combine(DirectoryPath, "TestApp.csproj");

        public static Task<TempWorkspace> CreateAsync() =>
            CreateAsync(new Dictionary<string, string>
            {
                ["Target.cs"] = TargetSource,
                ["CallerA.cs"] = CallerASource,
                ["CallerB.cs"] = CallerBSource,
                ["Empty.cs"] = EmptySource
            });

        public static async Task<TempWorkspace> CreateAsync(IReadOnlyDictionary<string, string> files)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpFindCallers_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            var projectPath = Path.Combine(directory, "TestApp.csproj");
            await File.WriteAllTextAsync(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
                  </PropertyGroup>
                </Project>
                """);

            foreach (var (name, source) in files)
                await File.WriteAllTextAsync(Path.Combine(directory, name), source);

            try
            {
                var provider = new MSBuildWorkspaceProvider();
                var context = await provider.CreateContextAsync(projectPath);
                foreach (var name in files.Keys)
                {
                    if (context.GetDocumentByPath(Path.Combine(directory, name)) == null)
                    {
                        context.Dispose();
                        throw new InvalidOperationException($"Workspace loaded but did not include {name}.");
                    }
                }

                return new TempWorkspace
                {
                    DirectoryPath = directory,
                    Context = context
                };
            }
            catch (Exception ex) when (ex is not SkipException)
            {
                try
                {
                    Directory.Delete(directory, recursive: true);
                }
                catch
                {
                    // ignore cleanup failures
                }

                Skip.If(true, $"Workspace load failed: {ex.Message}");
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            Context.Dispose();
            await Task.Run(() =>
            {
                try
                {
                    Directory.Delete(DirectoryPath, recursive: true);
                }
                catch
                {
                    // ignore locked temp files
                }
            });
        }
    }

    private sealed class TwoProjectWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string LibProjectPath { get; init; }
        public required string AppProjectPath { get; init; }
        public required string LibTargetPath { get; init; }
        public required string AppUserAPath { get; init; }
        public required string AppUserBPath { get; init; }
        public string? LinkedPath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TwoProjectWorkspace> CreateAsync(string? linkedSource = null)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpFindCallersXP_" + Guid.NewGuid().ToString("N"));
            var libDir = Path.Combine(directory, "Lib");
            var appDir = Path.Combine(directory, "App");
            Directory.CreateDirectory(libDir);
            Directory.CreateDirectory(appDir);

            var libProject = Path.Combine(libDir, "Lib.csproj");
            var appProject = Path.Combine(appDir, "App.csproj");
            var libTarget = Path.Combine(libDir, "Target.cs");
            var appUserA = Path.Combine(appDir, "UserA.cs");
            var appUserB = Path.Combine(appDir, "UserB.cs");

            // Optional source file outside both project directories, linked into both projects, so the
            // same file is a document in two projects.
            string? linkedPath = null;
            var linkedItem = linkedSource == null
                ? string.Empty
                : """<ItemGroup><Compile Include="..\Linked\Linked.cs" /></ItemGroup>""";
            if (linkedSource != null)
            {
                var linkedDir = Path.Combine(directory, "Linked");
                Directory.CreateDirectory(linkedDir);
                linkedPath = Path.Combine(linkedDir, "Linked.cs");
                await File.WriteAllTextAsync(linkedPath, linkedSource);
            }

            await File.WriteAllTextAsync(libProject, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
                  </PropertyGroup>
                  {linkedItem}
                </Project>
                """);
            await File.WriteAllTextAsync(appProject, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="..\Lib\Lib.csproj" />
                  </ItemGroup>
                  {linkedItem}
                </Project>
                """);
            await File.WriteAllTextAsync(libTarget, LibTargetSource);
            await File.WriteAllTextAsync(appUserA, AppUserASource);
            await File.WriteAllTextAsync(appUserB, AppUserBSource);

            var solutionPath = Path.Combine(directory, "TestApp.sln");
            await File.WriteAllTextAsync(solutionPath, """
                Microsoft Visual Studio Solution File, Format Version 12.00
                # Visual Studio Version 17
                Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Lib", "Lib\Lib.csproj", "{11111111-1111-1111-1111-111111111111}"
                EndProject
                Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "App", "App\App.csproj", "{22222222-2222-2222-2222-222222222222}"
                EndProject
                Global
                	GlobalSection(SolutionConfigurationPlatforms) = preSolution
                		Debug|Any CPU = Debug|Any CPU
                	EndGlobalSection
                	GlobalSection(ProjectConfigurationPlatforms) = postSolution
                		{11111111-1111-1111-1111-111111111111}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
                		{11111111-1111-1111-1111-111111111111}.Debug|Any CPU.Build.0 = Debug|Any CPU
                		{22222222-2222-2222-2222-222222222222}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
                		{22222222-2222-2222-2222-222222222222}.Debug|Any CPU.Build.0 = Debug|Any CPU
                	EndGlobalSection
                EndGlobal
                """);

            try
            {
                var provider = new MSBuildWorkspaceProvider();
                var context = await provider.CreateContextAsync(solutionPath);
                if (context.GetDocumentByPath(libTarget) == null ||
                    context.GetDocumentByPath(appUserA) == null ||
                    context.GetDocumentByPath(appUserB) == null)
                {
                    context.Dispose();
                    throw new InvalidOperationException("Workspace loaded but did not include Lib/App sources.");
                }

                return new TwoProjectWorkspace
                {
                    DirectoryPath = directory,
                    LibProjectPath = libProject,
                    AppProjectPath = appProject,
                    LibTargetPath = libTarget,
                    AppUserAPath = appUserA,
                    AppUserBPath = appUserB,
                    LinkedPath = linkedPath,
                    Context = context
                };
            }
            catch (Exception ex) when (ex is not SkipException)
            {
                try
                {
                    Directory.Delete(directory, recursive: true);
                }
                catch
                {
                    // ignore cleanup failures
                }

                Skip.If(true, $"Workspace load failed: {ex.Message}");
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            Context.Dispose();
            await Task.Run(() =>
            {
                try
                {
                    Directory.Delete(DirectoryPath, recursive: true);
                }
                catch
                {
                    // ignore locked temp files
                }
            });
        }
    }
}
