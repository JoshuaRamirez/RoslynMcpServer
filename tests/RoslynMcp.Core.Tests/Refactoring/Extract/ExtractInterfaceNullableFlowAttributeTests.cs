using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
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
        await using var workspace = await TempWorkspace.CreateAsync(ExtractSource);
        var result = await new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Cache",
            InterfaceName = "ICache",
            AddInterfaceToType = true,
            SeparateFile = false
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        var iface = after[after.IndexOf("interface ICache", StringComparison.Ordinal)..after.IndexOf("class Cache", StringComparison.Ordinal)];
        Assert.Contains("NotNullWhen(true)", iface, StringComparison.Ordinal);
        Assert.Contains("NotNullIfNotNull", iface, StringComparison.Ordinal);
        Assert.Contains("AllowNull", iface, StringComparison.Ordinal);
        Assert.Contains("DisallowNull", iface, StringComparison.Ordinal);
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
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        var impl = after[after.IndexOf("class Cache", StringComparison.Ordinal)..];
        Assert.Contains("NotNullWhen(true)", impl, StringComparison.Ordinal);
        Assert.Contains("MaybeNull", impl, StringComparison.Ordinal);
        Assert.Contains("DisallowNull", impl, StringComparison.Ordinal);
    }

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
