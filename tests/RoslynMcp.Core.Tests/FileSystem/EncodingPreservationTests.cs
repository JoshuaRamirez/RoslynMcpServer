using System.Text;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.FileSystem;
using RoslynMcp.Core.Refactoring.Format;
using RoslynMcp.Core.Refactoring.Rename;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.FileSystem;

/// <summary>
/// Files written back to disk after an edit keep their original encoding and byte order mark:
/// a file without a BOM gets none, and a file with one keeps it.
/// </summary>
public class EncodingPreservationTests : IDisposable
{
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    private const string RenameSource = """
        namespace TestApp;

        public class C
        {
            public int Age = 1;
        }
        """;

    private const string UnformattedSource = """
        namespace TestApp{
        public class Foo{
        public void Bar(){
        var x=1+2;
        }
        }
        }
        """;

    private readonly string _tempDir;

    public EncodingPreservationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"EncodingPreservationTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* best effort */ }
    }

    [SkippableFact]
    public async Task RenameSymbol_FileWithoutBom_WritesNoBom()
    {
        await using var workspace = await TempWorkspace.CreateAsync(RenameSource, withBom: false);

        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "Age",
            NewName = "Years"
        });

        Assert.True(result.Success, result.Error?.Message);
        var bytes = await File.ReadAllBytesAsync(workspace.SourcePath);
        Assert.False(StartsWithUtf8Bom(bytes), "rename_symbol added a UTF-8 BOM to a file that had none.");
        Assert.Contains("public int Years = 1;", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task RenameSymbol_FileWithBom_KeepsBom()
    {
        await using var workspace = await TempWorkspace.CreateAsync(RenameSource, withBom: true);

        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "Age",
            NewName = "Years"
        });

        Assert.True(result.Success, result.Error?.Message);
        var bytes = await File.ReadAllBytesAsync(workspace.SourcePath);
        Assert.True(StartsWithUtf8Bom(bytes), "rename_symbol dropped the file's UTF-8 BOM.");
        Assert.False(StartsWithUtf8Bom(bytes.AsSpan(3).ToArray()), "rename_symbol wrote a second BOM.");
        Assert.Contains("public int Years = 1;", Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task FormatDocument_FileWithoutBom_WritesNoBom()
    {
        await using var workspace = await TempWorkspace.CreateAsync(UnformattedSource, withBom: false);

        var result = await new FormatDocumentOperation(workspace.Context).ExecuteAsync(new FormatDocumentParams
        {
            SourceFile = workspace.SourcePath
        });

        Assert.True(result.Success);
        var bytes = await File.ReadAllBytesAsync(workspace.SourcePath);
        Assert.False(StartsWithUtf8Bom(bytes), "format_document added a UTF-8 BOM to a file that had none.");
        Assert.Contains("var x = 1 + 2;", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task FormatDocument_FileWithBom_KeepsBom()
    {
        await using var workspace = await TempWorkspace.CreateAsync(UnformattedSource, withBom: true);

        var result = await new FormatDocumentOperation(workspace.Context).ExecuteAsync(new FormatDocumentParams
        {
            SourceFile = workspace.SourcePath
        });

        Assert.True(result.Success);
        var bytes = await File.ReadAllBytesAsync(workspace.SourcePath);
        Assert.True(StartsWithUtf8Bom(bytes), "format_document dropped the file's UTF-8 BOM.");
        Assert.False(StartsWithUtf8Bom(bytes.AsSpan(3).ToArray()), "format_document wrote a second BOM.");
    }

    [SkippableFact]
    public async Task RenameFileToMatchType_ProjectFileWithBom_KeepsBom()
    {
        await using var workspace = await TempWorkspace.CreateWithExplicitCompileItemsAsync(projectWithBom: true);

        var result = await new RenameFileToMatchTypeOperation(workspace.Context).ExecuteAsync(new RenameFileToMatchTypeParams
        {
            SourceFile = workspace.SourcePath
        });

        Assert.True(result.Success, result.Error?.Message);
        var bytes = await File.ReadAllBytesAsync(workspace.ProjectPath);
        Assert.True(StartsWithUtf8Bom(bytes), "rename_file_to_match_type dropped the project file's UTF-8 BOM.");
        Assert.Contains("Foo.cs", Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task RenameFileToMatchType_ProjectFileWithoutBom_WritesNoBom()
    {
        await using var workspace = await TempWorkspace.CreateWithExplicitCompileItemsAsync(projectWithBom: false);

        var result = await new RenameFileToMatchTypeOperation(workspace.Context).ExecuteAsync(new RenameFileToMatchTypeParams
        {
            SourceFile = workspace.SourcePath
        });

        Assert.True(result.Success, result.Error?.Message);
        var bytes = await File.ReadAllBytesAsync(workspace.ProjectPath);
        Assert.False(StartsWithUtf8Bom(bytes), "rename_file_to_match_type added a UTF-8 BOM to the project file.");
        Assert.Contains("Foo.cs", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AtomicFileWriter_ExistingFileWithoutBom_WritesNoBom()
    {
        var path = Path.Combine(_tempDir, "NoBom.cs");
        await File.WriteAllBytesAsync(path, Encoding.UTF8.GetBytes("old"));

        await new AtomicFileWriter().WriteAsync(path, "new é");

        Assert.Equal(Encoding.UTF8.GetBytes("new é"), await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task AtomicFileWriter_ExistingFileWithBom_KeepsBom()
    {
        var path = Path.Combine(_tempDir, "Bom.cs");
        await File.WriteAllBytesAsync(path, [.. Utf8Bom, .. Encoding.UTF8.GetBytes("old")]);

        byte[] expected = [.. Utf8Bom, .. Encoding.UTF8.GetBytes("new é")];

        await new AtomicFileWriter().WriteAsync(path, "new é");

        Assert.Equal(expected, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task AtomicFileWriter_ExistingUtf16File_KeepsUtf16WithBom()
    {
        var path = Path.Combine(_tempDir, "Utf16.cs");
        var utf16 = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
        await File.WriteAllBytesAsync(path, [.. utf16.GetPreamble(), .. utf16.GetBytes("old")]);

        byte[] expected = [.. utf16.GetPreamble(), .. utf16.GetBytes("new é")];

        await new AtomicFileWriter().WriteAsync(path, "new é");

        Assert.Equal(expected, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task AtomicFileWriter_NewFile_WritesNoBom()
    {
        var path = Path.Combine(_tempDir, "New.cs");

        await new AtomicFileWriter().WriteAsync(path, "class New { }");

        Assert.Equal(Encoding.UTF8.GetBytes("class New { }"), await File.ReadAllBytesAsync(path));
    }

    private static bool StartsWithUtf8Bom(byte[] bytes) =>
        bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string ProjectPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static Task<TempWorkspace> CreateAsync(string source, bool withBom) =>
            CreateCoreAsync(
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
                    <ImplicitUsings>disable</ImplicitUsings>
                  </PropertyGroup>
                </Project>
                """,
                projectWithBom: false,
                fileName: "Program.cs",
                source: source,
                sourceWithBom: withBom);

        public static Task<TempWorkspace> CreateWithExplicitCompileItemsAsync(bool projectWithBom) =>
            CreateCoreAsync(
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
                    <EnableDefaultItems>false</EnableDefaultItems>
                    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
                  </PropertyGroup>
                  <ItemGroup>
                    <Compile Include="Bar.cs" />
                  </ItemGroup>
                </Project>
                """,
                projectWithBom,
                fileName: "Bar.cs",
                source: "namespace TestApp;\n\npublic class Foo\n{\n}\n",
                sourceWithBom: false);

        private static async Task<TempWorkspace> CreateCoreAsync(
            string projectXml,
            bool projectWithBom,
            string fileName,
            string source,
            bool sourceWithBom)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpEncoding_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var projectPath = Path.Combine(directory, "TestApp.csproj");
            var sourcePath = Path.Combine(directory, fileName);
            await File.WriteAllBytesAsync(projectPath, Encode(projectXml, projectWithBom));
            await File.WriteAllBytesAsync(sourcePath, Encode(source, sourceWithBom));

            try
            {
                var context = await new MSBuildWorkspaceProvider().CreateContextAsync(projectPath);
                if (context.GetDocumentByPath(sourcePath) == null)
                {
                    context.Dispose();
                    throw new InvalidOperationException($"Workspace loaded but did not include {sourcePath}.");
                }

                return new TempWorkspace
                {
                    DirectoryPath = directory,
                    ProjectPath = projectPath,
                    SourcePath = sourcePath,
                    Context = context
                };
            }
            catch (Exception ex) when (ex is not SkipException)
            {
                try { Directory.Delete(directory, recursive: true); } catch { /* ignore */ }
                throw;
            }
        }

        private static byte[] Encode(string text, bool withBom)
        {
            var body = Encoding.UTF8.GetBytes(text);
            return withBom ? [.. Utf8Bom, .. body] : body;
        }

        public ValueTask DisposeAsync()
        {
            Context.Dispose();
            try { Directory.Delete(DirectoryPath, recursive: true); } catch { /* ignore */ }
            return ValueTask.CompletedTask;
        }
    }
}
