using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Refactoring.Generate;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Extract;

/// <summary>
/// Regression tests for #3399: extract_interface / implement_interface drop
/// nullable flow attributes ([NotNullWhen], [NotNullIfNotNull], [MaybeNull],
/// [AllowNull], [DisallowNull]) from generated members.
/// </summary>
public class ExtractInterfaceNullableFlowAttributeTests
{
    private const string ExtractSource = """
        using System.Collections.Generic;
        using System.Diagnostics.CodeAnalysis;

        class Cache
        {
            readonly Dictionary<int, string> _d = new();
            public bool TryGet(int key, [NotNullWhen(true)] out string? value) => _d.TryGetValue(key, out value);
            [return: NotNullIfNotNull(nameof(fallback))]
            public string? Find(int key, string? fallback) => _d.TryGetValue(key, out var v) ? v : fallback;
            [AllowNull] public string Label { get; set => field = value ?? "none"; } = "none";
            public void Put(int key, [DisallowNull] string? value) => _d[key] = value;
        }
        """;

    private const string ImplementSource = """
        using System.Diagnostics.CodeAnalysis;
        interface ICache {
            bool TryGet(int key, [NotNullWhen(true)] out string? value);
            [return: MaybeNull] string Peek();
            void Put([DisallowNull] string? value);
        }
        class Cache : ICache { }
        """;

    [SkippableFact]
    public async Task ExtractInterface_CopiesNullableFlowAttributesOntoInterfaceMembers()
    {
        var iface = await ExtractInterfaceTextAsync(ExtractSource, "Cache", "ICache");

        Assert.Equal("""
            public interface ICache
            {
                bool TryGet(int key, [global::System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value);
                [return: global::System.Diagnostics.CodeAnalysis.NotNullIfNotNull("fallback")]
                string? Find(int key, string? fallback);
                [global::System.Diagnostics.CodeAnalysis.AllowNull]
                string Label { get; set; }

                void Put(int key, [global::System.Diagnostics.CodeAnalysis.DisallowNull] string? value);
            }
            """, iface, ignoreLineEndingDifferences: true);
    }

    [SkippableFact]
    public async Task ExtractInterface_CopiesNullableFlowAttributesOntoIndexers()
    {
        const string source = """
            using System.Diagnostics.CodeAnalysis;

            public class Store
            {
                [AllowNull] public string this[long l] { get => "x"; set { } }
                public string this[int i] { [return: MaybeNull] get; }
            }
            """;

        var iface = await ExtractInterfaceTextAsync(source, "Store", "IStore");

        Assert.Equal("""
            public interface IStore
            {
                [global::System.Diagnostics.CodeAnalysis.AllowNull]
                string this[long l] { get; set; }

                string this[int i] {[return: global::System.Diagnostics.CodeAnalysis.MaybeNull]
                    get; }
            }
            """, iface, ignoreLineEndingDifferences: true);
    }

    [SkippableFact]
    public async Task ExtractInterface_CopiesGetterLevelReturnAttributeOntoAccessor()
    {
        const string source = """
            using System.Diagnostics.CodeAnalysis;

            public class Store
            {
                public string P3 { [return: MaybeNull] get; set; }
            }
            """;

        var iface = await ExtractInterfaceTextAsync(source, "Store", "IStore");

        Assert.Equal("""
            public interface IStore
            {
                string P3 {[return: global::System.Diagnostics.CodeAnalysis.MaybeNull]
                    get; set; }
            }
            """, iface, ignoreLineEndingDifferences: true);
    }

    [SkippableFact]
    public async Task ExtractInterface_CopiesNullableFlowAttributesOnGenericMembers()
    {
        const string source = """
            using System.Diagnostics.CodeAnalysis;

            public class Box<T>
            {
                [MaybeNull] public T Current { get; set; }
                public bool TryGet<U>(int k, [MaybeNullWhen(false)] out U value) { value = default; return false; }
                [return: MaybeNull] public U Conv<U>(U u) => u;
            }
            """;

        var iface = await ExtractInterfaceTextAsync(source, "Box", "IBox");

        Assert.Equal("""
            public interface IBox<T>
            {
                [global::System.Diagnostics.CodeAnalysis.MaybeNull]
                T Current { get; set; }

                bool TryGet<U>(int k, [global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out U value);
                [return: global::System.Diagnostics.CodeAnalysis.MaybeNull]
                U Conv<U>(U u);
            }
            """, iface, ignoreLineEndingDifferences: true);
    }

    [SkippableFact]
    public async Task ImplementInterface_CopiesNullableFlowAttributesOntoStubs()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ImplementSource);
        var result = await new ImplementInterfaceOperation(workspace.Context).ExecuteAsync(new ImplementInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Cache",
            InterfaceName = "ICache"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        var impl = after[after.IndexOf("class Cache", StringComparison.Ordinal)..].Trim();

        Assert.Equal("""
            class Cache : ICache { 

            public bool TryGet(int key, [global::System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value)
            {
                throw new NotImplementedException();
            }


            [return: global::System.Diagnostics.CodeAnalysis.MaybeNull]
            public string Peek()
            {
                throw new NotImplementedException();
            }


            public void Put([global::System.Diagnostics.CodeAnalysis.DisallowNull] string? value)
            {
                throw new NotImplementedException();
            }
            }
            """, impl, ignoreLineEndingDifferences: true);
    }

    private static async Task<string> ExtractInterfaceTextAsync(string source, string typeName, string interfaceName)
    {
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var result = await new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = typeName,
            InterfaceName = interfaceName,
            AddInterfaceToType = true,
            SeparateFile = false
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));

        // The generated interface is the declaration whose identifier is
        // interfaceName; compare its exact text (targets and placement).
        var root = CSharpSyntaxTree.ParseText(after).GetRoot();
        var iface = root.DescendantNodes()
            .OfType<InterfaceDeclarationSyntax>()
            .Single(i => i.Identifier.ValueText == interfaceName);
        return iface.ToFullString().Trim();
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpIfaceNullable_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var projectPath = Path.Combine(directory, "TestApp.csproj");
            var sourcePath = Path.Combine(directory, "Program.cs");
            await File.WriteAllTextAsync(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
                    <LangVersion>latest</LangVersion>
                    <ImplicitUsings>disable</ImplicitUsings>
                    <GenerateAssemblyInfo>false</GenerateAssemblyInfo>
                    <GenerateTargetFrameworkAttribute>false</GenerateTargetFrameworkAttribute>
                  </PropertyGroup>
                </Project>
                """);
            await File.WriteAllTextAsync(sourcePath, source);

            try
            {
                var context = await new MSBuildWorkspaceProvider().CreateContextAsync(projectPath);
                if (context.GetDocumentByPath(sourcePath) == null)
                {
                    context.Dispose();
                    throw new InvalidOperationException("Workspace loaded but did not include " + sourcePath + ".");
                }

                return new TempWorkspace { DirectoryPath = directory, SourcePath = sourcePath, Context = context };
            }
            catch (Exception ex) when (ex is not SkipException)
            {
                try { Directory.Delete(directory, recursive: true); } catch { }
                Skip.If(true, "Workspace load failed: " + ex.Message);
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            Context.Dispose();
            await Task.Run(() =>
            {
                try { Directory.Delete(DirectoryPath, recursive: true); } catch { }
            });
        }
    }
}
