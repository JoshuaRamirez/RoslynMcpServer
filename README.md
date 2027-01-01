# Roslyn MCP Server

[![Build and Test](https://github.com/JoshuaRamirez/RoslynMcpServer/actions/workflows/build.yml/badge.svg)](https://github.com/JoshuaRamirez/RoslynMcpServer/actions/workflows/build.yml)
[![Code Quality](https://github.com/JoshuaRamirez/RoslynMcpServer/actions/workflows/quality.yml/badge.svg)](https://github.com/JoshuaRamirez/RoslynMcpServer/actions/workflows/quality.yml)
[![NuGet](https://img.shields.io/nuget/v/RoslynMcp.Server.svg)](https://www.nuget.org/packages/RoslynMcp.Server)
[![NuGet Downloads](https://img.shields.io/nuget/dt/RoslynMcp.Server.svg)](https://www.nuget.org/packages/RoslynMcp.Server)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)

Let AI assistants like Claude safely refactor your C# codebase using the same Roslyn compiler platform that powers Visual Studio.

Roslyn MCP Server is a [Model Context Protocol (MCP)](https://modelcontextprotocol.io) server that exposes **66 Roslyn-powered tools** to AI assistants and other MCP clients. It combines 37 refactoring operations, 5 code navigation tools, 6 analysis and metrics tools, 5 code generation tools, and 13 code conversion tools -- giving your AI deep code intelligence, comprehensive refactoring, and modern C# syntax transformations with full solution-wide reference tracking and preview support.

---

## Table of Contents

- [Why RoslynMcpServer?](#why-roslynmcpserver)
- [Prerequisites](#prerequisites)
- [Quick Start](#quick-start)
- [Standalone CLI](#standalone-cli)
- [Configuration](#configuration)
- [Available Tools](#available-tools)
- [Preview Mode](#preview-mode)
- [Troubleshooting](#troubleshooting)
- [NuGet Libraries](#nuget-libraries)
- [Contributing](#contributing)
- [License](#license)

---

## Why RoslynMcpServer?

- **55 tools** -- refactoring, navigation, analysis, generation, and conversion tools, the most comprehensive Roslyn MCP server available, with short schemas and edits that tidy their own usings and formatting
- **Preview mode on every operation** -- see exactly what will change before applying
- **Atomic file writes with rollback** -- if any file write fails, all changes are reverted
- **Solution-wide reference updates** -- renames and moves propagate across your entire solution
- **Single command install** -- `dotnet tool install -g RoslynMcp.Server`, no repo cloning needed
- **Cross-platform** -- works on Windows, Linux, and macOS

---

## Prerequisites

Before installing, make sure you have:

1. **.NET 9.0 SDK or later** -- [Download here](https://dotnet.microsoft.com/download/dotnet/9.0)
2. **A C# solution (`.sln` or `.slnx`) or project (`.csproj`) to work with**

Verify your .NET SDK version:

```bash
dotnet --version
```

The output should be `9.0.x` or higher.

---

## Quick Start

### 1. Install

```bash
dotnet tool install -g RoslynMcp.Server
```

### 2. Configure

Create a `.mcp.json` file in your project root (for Claude Code):

```json
{
  "mcpServers": {
    "roslyn-refactor": {
      "type": "stdio",
      "command": "roslyn-mcp",
      "args": []
    }
  }
}
```

Then restart Claude Code or run `/mcp` to connect.

### 3. Verify

Ask Claude:

> "Run the roslyn diagnose tool for my solution at C:/path/to/MySolution.sln"

You should see a health report with Roslyn version, MSBuild status, and workspace details.

### 4. Try It

Ask Claude:

> "Rename the class UserService to AccountService in C:/path/to/MySolution.sln"

Claude will use the `rename_symbol` tool to rename the class and update every reference across your entire solution.

---

## Standalone CLI

All 66 operations are also available as standalone CLI commands (one command per operation, under the pre-0.20 names in kebab-case) for use in scripts, CI/CD pipelines, and terminals without an AI assistant.

### Install

```bash
dotnet tool install -g RoslynMcp.Cli
```

### Usage

```bash
roslyn-cli <solution-path> <tool-name> [--option value ...]
roslyn-cli <tool-name> --help
roslyn-cli --help
```

### Examples

```bash
# Check environment health
roslyn-cli C:/path/to/MySolution.sln diagnose --format text

# Rename a symbol across the entire solution
roslyn-cli C:/path/to/MySolution.sln rename-symbol --source-file C:/path/to/Foo.cs --symbol-name Bar --new-name Baz

# Get compiler diagnostics (errors only), pipe to jq
roslyn-cli C:/path/to/MySolution.sln get-diagnostics --severity-filter Error | jq '.data'

# Count diagnostics per ID and severity instead of listing them
roslyn-cli C:/path/to/MySolution.sln get-diagnostics --summary

# Count symbols matching a name per kind instead of listing them
roslyn-cli C:/path/to/MySolution.sln search-symbols --query Service --summary

# Count references to a symbol per file instead of listing them
roslyn-cli C:/path/to/MySolution.sln find-references --source-file C:/path/to/Foo.cs --symbol-name Foo --summary

# Count implementations of an interface per file instead of listing them
roslyn-cli C:/path/to/MySolution.sln find-implementations --source-file C:/path/to/IFoo.cs --symbol-name IFoo --summary

# Count derived types of a base type per file instead of listing them
roslyn-cli C:/path/to/MySolution.sln get-type-hierarchy --source-file C:/path/to/Shape.cs --symbol-name Shape --summary

# Count the declarations in one file per kind instead of listing the outline tree
roslyn-cli C:/path/to/MySolution.sln get-document-outline --source-file C:/path/to/BigService.cs --summary

# Count a type's members per kind instead of listing them
roslyn-cli C:/path/to/MySolution.sln get-symbol-info --source-file C:/path/to/BigService.cs --symbol-name BigService --summary

# Preview a refactoring without applying
roslyn-cli C:/path/to/MySolution.sln extract-method --source-file Foo.cs --start-line 10 --end-line 20 --method-name DoWork --preview
```

Output is JSON by default (pipeable to `jq`). Use `--format text` for human-readable output. Exit codes: 0=success, 1=tool error, 2=CLI error, 3=environment error.

---

## Configuration

### Claude Code

Create `.mcp.json` in your project root:

```json
{
  "mcpServers": {
    "roslyn-refactor": {
      "type": "stdio",
      "command": "roslyn-mcp",
      "args": []
    }
  }
}
```

### Claude Desktop

Add to your `claude_desktop_config.json`:

```json
{
  "mcpServers": {
    "roslyn-refactor": {
      "command": "roslyn-mcp",
      "args": []
    }
  }
}
```

Config file locations:

| OS      | Path                                                        |
|---------|-------------------------------------------------------------|
| Windows | `%APPDATA%\Claude\claude_desktop_config.json`               |
| macOS   | `~/Library/Application Support/Claude/claude_desktop_config.json` |

---

## Available Tools

55 tools. All take `solutionPath` (absolute `.sln`, `.slnx` or `.csproj`). Edit tools take `preview` (return the changes without writing) and `tidy` (default `true`: after the edit, in the same call, add the usings the edit needs, remove the usings it made unused, sort the usings when they were sorted before, and format the lines the edit changed, leaving every other line as it was; `false` leaves them as the edit wrote them). Tools with a mode argument (`mode`, `kind`, `action`, `from`, `isStatic`) serve several related operations; see the CHANGELOG for the names they replace.

### Navigation and query

| Tool | Description | Parameters |
|------|-------------|------------|
| `find_references` | Find references to a C# symbol (mode references) or its call sites (mode callers). Locate it by sourceFile plus symbolName or line/column. Filters judge each site's enclosing member (in callers mode, the calling member), combine with AND, and apply before maxResults. summary returns per-file counts instead of rows in both modes: a files entry per file (count, first line and column, plus definitionCount in references mode; most sites first) and fileCount, over every match (maxResults does not apply). | `sourceFile`, `symbolName`, `line`, `column`, `mode`, `includeDeclaration`, `referenceFile`, `projectPath`, `namespaceFilter`, `accessibilityFilter`, `kindFilter`, `nameFilter`, `staticFilter`, `maxResults`, `summary` |
| `go_to_definition` | Find where a C# symbol is declared: file, line and column of each definition (several for partial types). definitionFile and projectPath filter before maxResults and exclude metadata definitions. summary returns per-file definition counts (files, fileCount, metadataCount) instead of rows and ignores maxResults. | `sourceFile`, `symbolName`, `line`, `column`, `maxResults`, `definitionFile`, `projectPath`, `summary` |
| `get_symbol_info` | Details of a C# symbol: kind, modifiers, type hierarchy, members, parameters, return type and XML docs; metadata types work too. The filters and maxResults apply only to a type's Members (never the target itself, Interfaces or Parameters), judge each member's own symbol, combine with AND and apply before maxResults. Members never include operators, constructors, indexers, accessors or explicit interface implementations. summary returns per-kind member counts (kinds, kindCount) instead of the member list and ignores maxResults. | `sourceFile`, `symbolName`, `line`, `column`, `maxResults`, `kindFilter`, `accessibilityFilter`, `nameFilter`, `namespaceFilter`, `staticFilter`, `abstractFilter`, `sealedFilter`, `summary` |
| `find_implementations` | Find the source implementations of a C# interface or interface member across the solution; class targets and overridden class members return nothing. Filters judge each implementation itself (for a member target, the implementing member), combine with AND and apply before maxResults. Metadata implementers are not listed but count toward totalCount. summary returns per-file counts (files, fileCount, metadataCount) instead of rows and ignores maxResults. | `sourceFile`, `symbolName`, `line`, `column`, `maxResults`, `implementationFile`, `projectPath`, `transitive`, `namespaceFilter`, `accessibilityFilter`, `kindFilter`, `nameFilter`, `staticFilter`, `abstractFilter` |
| `search_symbols` | Find C# symbols declared in source whose name contains query (metadata symbols are never returned). Operators, constructors, indexers, accessors and explicit interface implementations are not searched. Filters judge each symbol itself, combine with AND and apply before maxResults; setting staticFilter, abstractFilter or sealedFilter drops namespaces. summary returns per-kind counts (kinds, kindCount) instead of rows and ignores maxResults. | `query`, `kindFilter`, `maxResults`, `sourceFile`, `caseSensitive`, `exactMatch`, `namespaceFilter`, `projectPath`, `accessibilityFilter`, `staticFilter`, `abstractFilter`, `sealedFilter` |
| `get_type_hierarchy` | Get a C# type's base types, interfaces and derived types (derived types include metadata types). Every filter and maxResults applies only to DerivedTypes, combined with AND and before maxResults; BaseTypes and Interfaces are never filtered or capped. Interface, struct, enum, delegate, static and sealed roots have no DerivedTypes; use find_implementations for implementers. summary returns per-file derived-type counts instead of rows: a files entry per source file (count, first line; most derived types first) plus fileCount and metadataCount (derived types with no in-source location), over every match (maxResults does not apply). | `sourceFile`, `symbolName`, `line`, `column`, `direction`, `maxResults`, `derivedFile`, `projectPath`, `transitive`, `namespaceFilter`, `accessibilityFilter`, `kindFilter`, `nameFilter`, `abstractFilter`, `summary` |
| `get_document_outline` | Outline of the declarations in one C# file (namespaces, types, members) with lines and accessibility. Operators, indexers, finalizers, accessors and local functions are not listed. Filters judge each entry's own symbol (namespaces never match the accessibility, static and abstract filters), combine with AND, keep matches plus their containing types and namespaces, and apply before maxDepth and maxResults. summary returns per-kind counts (kinds, kindCount) instead of the tree and ignores maxDepth and maxResults. | `sourceFile`, `maxResults`, `maxDepth`, `kindFilter`, `nameFilter`, `accessibilityFilter`, `namespaceFilter`, `staticFilter`, `abstractFilter`, `summary` |
| `roslyn_query_symbols` | Return the solution's symbols that match a SymbolPredicate, evaluated in one pass. Fields set on one predicate object combine with AND; nameMatches takes a glob, /regex/ or substring. summary returns per-kind symbol counts (kinds, kindCount) instead of rows and ignores maxResults. | `predicate`, `maxResults`, `summary` |

### Analysis

| Tool | Description | Parameters |
|------|-------------|------------|
| `get_diagnostics` | Compiler diagnostics for the solution, one project or one file. The site filters (namespace, accessibility, kind, name, static) judge each diagnostic's site: the member it is attached to, else the enclosing member or type, looking through lambdas and local functions; namespace-level diagnostics and those with no source location never match them. All filters combine with AND and apply before maxResults; when truncated, note gives the next offset. summary returns per-ID counts instead of rows: a summary entry per diagnostic ID (count, fileCount, most severe severity, first message and location; most frequent first) and severityCounts, over every match (offset and maxResults do not apply). | `sourceFile`, `severityFilter`, `maxResults`, `offset`, `diagnosticIds`, `excludeDiagnosticIds`, `projectPath`, `namespaceFilter`, `accessibilityFilter`, `messageFilter`, `kindFilter`, `nameFilter`, `staticFilter`, `summary` |
| `get_code_metrics` | Calculate cyclomatic complexity, lines of code, maintainability index, class coupling and inheritance depth for a C# type, method or whole file. With no symbolName or line, measures the file; column counts only with line. | `sourceFile`, `symbolName`, `line`, `column` |
| `analyze_flow` | Analyze a region of C# code. kind control: reachability, returns, exit points (break, continue, goto, throw) and entry points. kind data: variables read, written, captured, and flowing in and out. The region is whole lines unless startColumn/endColumn trim it. kind control: summary returns per-kind exit and entry counts (exitKinds, entryKinds) and totals (returnCount, exitCount, entryCount) instead of rows. | `sourceFile`, `kind`, `startLine`, `endLine`, `startColumn`, `endColumn`, `summary` |
| `diagnose` | Check the Roslyn MCP server's environment and workspace health. | `verbose` |

### Using directives and formatting

| Tool | Description | Parameters |
|------|-------------|------------|
| `organize_usings` | Organize using directives: add missing, remove unused, then sort (each step on by default). In preview, each step is computed against the current file. | `sourceFile`, `allFiles`, `add`, `removeUnused`, `sort`, `systemFirst`, `preview` |
| `format_document` | Format a C# file with Roslyn's formatter, or with allFiles every C# file in the solution (sourceFile optional then). | `sourceFile`, `allFiles`, `preview` |

### Rename and move

| Tool | Description | Parameters |
|------|-------------|------------|
| `rename_symbol` | Rename a C# symbol and update every reference in the solution. Single-site needs sourceFile. allFiles applies to every eligible declaration named symbolName and excludes line and column. | `sourceFile`, `allFiles`, `symbolName`, `newName`, `line`, `column`, `renameOverloads`, `renameImplementations`, `renameFile`, `renameInComments`, `renameInStrings`, `preview`, `tidy` |
| `rename_namespace` | Rename a C# namespace: declarations, usings and qualified references. Single-site needs sourceFile and namespaceName; line with column picks the smallest namespace covering that column. allFiles applies to every eligible top-level namespace declaration and excludes namespaceName, line and column. renameInComments and renameInStrings apply only to last-segment renames. | `sourceFile`, `allFiles`, `namespaceName`, `newName`, `line`, `column`, `updateFolders`, `renameInComments`, `renameInStrings`, `preview`, `tidy` |
| `rename_file_to_match_type` | Rename a source file to match the primary type it declares; the type is not renamed. Single-site needs sourceFile; typeName, or line with column (smallest type covering it), picks among several types. allFiles applies to every unambiguous mismatched single-type file and excludes typeName, line and column. | `sourceFile`, `allFiles`, `typeName`, `line`, `column`, `preview` |
| `move_type_to_file` | Move a C# type declaration to another file and update references. Single-site needs sourceFile, symbolName and targetFile; several same-named top-level types without a picking line (declaration or identifier line, plus column) fail as ambiguous. allFiles moves every eligible top-level type to {directory}/{TypeName}.cs and excludes symbolName, targetFile, line and column. | `sourceFile`, `allFiles`, `symbolName`, `line`, `column`, `targetFile`, `createTargetFile`, `preview`, `tidy` |
| `move_type_to_namespace` | Move a C# type to another namespace and update usings and qualified references. Single-site needs sourceFile and symbolName; several same-named top-level types without a picking line (declaration or identifier line, plus column) fail as ambiguous. allFiles moves every eligible top-level type and excludes symbolName, line and column. | `sourceFile`, `allFiles`, `symbolName`, `line`, `column`, `targetNamespace`, `updateFileLocation`, `preview`, `tidy` |

### Extract and introduce

| Tool | Description | Parameters |
|------|-------------|------------|
| `extract_method` | Extract a selection into a new method; parameters and return values are detected. Single-site needs sourceFile, the selection range and methodName. allFiles applies to every eligible run of 2+ statements (naming each method from its text) and excludes the range and methodName; sites that cannot honor visibility or makeStatic are skipped. | `sourceFile`, `allFiles`, `startLine`, `startColumn`, `endLine`, `endColumn`, `methodName`, `visibility`, `makeStatic`, `preview`, `tidy` |
| `extract_variable` | Extract an expression into a local variable. Single-site needs sourceFile, the expression range and variableName. allFiles applies to every eligible outermost non-trivial expression (naming each variable from its text) and excludes the range and variableName; sites that cannot honor useVar or replaceAll are skipped. | `sourceFile`, `allFiles`, `startLine`, `startColumn`, `endLine`, `endColumn`, `variableName`, `useVar`, `replaceAll`, `preview`, `tidy` |
| `extract_constant` | Extract a literal into a named constant. Single-site needs sourceFile, the literal range and constantName. allFiles applies to every eligible compile-time literal (naming each constant from its value) and excludes the range and constantName; sites that cannot honor visibility or replaceAll are skipped. | `sourceFile`, `allFiles`, `startLine`, `startColumn`, `endLine`, `endColumn`, `constantName`, `visibility`, `replaceAll`, `preview`, `tidy` |
| `extract_interface` | Extract an interface from a type's public members, indexers included. Single-site needs sourceFile, typeName and interfaceName; line and column pick among same-named types. allFiles writes I{TypeName} to a sibling I{TypeName}.cs for every eligible non-static type and excludes typeName, line, column, interfaceName, members and targetFile. | `sourceFile`, `allFiles`, `typeName`, `line`, `column`, `interfaceName`, `members`, `targetFile`, `separateFile`, `addInterfaceToType`, `preview`, `tidy` |
| `extract_base_class` | Move members, indexers included, into a new base class. Single-site needs sourceFile, typeName, baseClassName and members; line and column pick among same-named types. allFiles writes {TypeName}Base to a sibling {TypeName}Base.cs for every eligible non-static class and excludes typeName, line, column, baseClassName, members and targetFile. | `sourceFile`, `allFiles`, `typeName`, `line`, `column`, `baseClassName`, `members`, `targetFile`, `separateFile`, `makeAbstract`, `preview`, `tidy` |
| `introduce_field` | Turn a selected local or expression into a field of its class. Single-site needs sourceFile, the selection range and fieldName. allFiles promotes every eligible local (naming each field from it) and excludes the range and fieldName; sites that cannot honor the options are skipped. | `sourceFile`, `allFiles`, `startLine`, `startColumn`, `endLine`, `endColumn`, `fieldName`, `isReadonly`, `isStatic`, `initializeInConstructor`, `replaceAll`, `preview`, `tidy` |
| `introduce_parameter` | Promote a local variable to a parameter of its method and update every call site. Single-site needs sourceFile and line; variableName or column picks the local, and with column the line may be a continuation line. allFiles promotes every eligible local and excludes variableName, line and column. | `sourceFile`, `allFiles`, `variableName`, `line`, `column`, `preview`, `tidy` |

### Inline and delete

| Tool | Description | Parameters |
|------|-------------|------------|
| `inline_symbol` | Inline a local variable (its initializer), a method (its body at call sites) or a const field (its value) by kind. | `sourceFile`, `kind`, `name`, `typeName`, `line`, `column`, `callSiteLocation`, `removeDeclaration`, `allFiles`, `preview`, `tidy` |
| `safe_delete` | Delete a selected symbol only if nothing references it; otherwise fail with the usage locations. Single-site needs sourceFile and the symbol's range. allFiles applies to every unused private or local declaration and excludes the range and symbolName. | `sourceFile`, `allFiles`, `startLine`, `startColumn`, `endLine`, `endColumn`, `symbolName`, `preview`, `tidy` |

### Signatures

| Tool | Description | Parameters |
|------|-------------|------------|
| `change_signature` | Add, remove or reorder a method's parameters and update all call sites. Without allFiles, sourceFile is required; allFiles applies the same parameters to every eligible method and excludes methodName, line and column. | `sourceFile`, `allFiles`, `methodName`, `line`, `column`, `parameters`, `preview`, `tidy` |
| `add_parameter` | Add a parameter to a method and update call sites, overrides and interface implementations. Without allFiles, give sourceFile and methodName; allFiles adds the same parameter to every eligible method and excludes methodName, line and column. | `sourceFile`, `allFiles`, `methodName`, `parameterName`, `parameterType`, `defaultValue`, `position`, `line`, `column`, `updateOverrides`, `updateImplementations`, `preview`, `tidy` |
| `remove_parameter` | Remove a parameter from a method and update call sites, overrides and interface implementations. Without allFiles, give sourceFile and methodName; allFiles removes parameterName from every eligible method and excludes methodName, line and column. | `sourceFile`, `allFiles`, `methodName`, `parameterName`, `line`, `column`, `force`, `updateOverrides`, `updateImplementations`, `preview`, `tidy` |
| `reorder_parameters` | Reorder a method's parameters and update call sites, overrides and interface implementations. Without allFiles, give sourceFile and methodName; allFiles applies the same newOrder to every eligible method and excludes methodName, line and column. | `sourceFile`, `allFiles`, `methodName`, `newOrder`, `line`, `column`, `updateOverrides`, `updateImplementations`, `preview`, `tidy` |
| `change_return_type` | Change a method's return type and update return statements, overrides and interface implementations. Without allFiles, sourceFile is required; allFiles changes every eligible method whose return type can safely become newReturnType and excludes methodName, line and column. | `sourceFile`, `allFiles`, `methodName`, `newReturnType`, `line`, `column`, `updateOverrides`, `updateImplementations`, `convertReturnStatements`, `preview`, `tidy` |
| `set_static` | Make a method static (isStatic true; it must not use instance state) or an instance method (false; needs an instance receiver), and update call sites and method groups. | `sourceFile`, `isStatic`, `startLine`, `startColumn`, `endLine`, `endColumn`, `symbolName`, `allFiles`, `preview`, `tidy` |

### Types and hierarchy

| Tool | Description | Parameters |
|------|-------------|------------|
| `encapsulate_field` | Wrap a field in a property, keeping the field as its private backing field; references in the same class stay on the field. Without allFiles, sourceFile is required; allFiles encapsulates every eligible field and excludes fieldName, line, column and propertyName. | `sourceFile`, `allFiles`, `fieldName`, `line`, `column`, `propertyName`, `readOnly`, `updateReferences`, `preview`, `tidy` |
| `pull_members_up` | Move members from a derived type onto an existing base class or interface. Without allFiles, give sourceFile, typeName and members; allFiles pulls every pullable member of each eligible type onto its nearest class base (or its single interface) and excludes typeName, line, column, members and targetBaseType. | `sourceFile`, `allFiles`, `typeName`, `line`, `column`, `members`, `targetBaseType`, `makeAbstract`, `preview`, `tidy` |
| `push_members_down` | Move members from a base type down onto its derived types. Without allFiles, give sourceFile, typeName and members; allFiles pushes every pushable member of each eligible base type onto all its direct derived types and excludes typeName, line, column, members and targetDerivedTypes. | `sourceFile`, `allFiles`, `typeName`, `line`, `column`, `members`, `targetDerivedTypes`, `leaveAbstract`, `preview`, `tidy` |
| `use_base_type` | Replace references to a type with a compatible base type or interface. Without allFiles, give sourceFile and typeName; allFiles rewrites eligible references of every type and excludes typeName, line and column. | `sourceFile`, `allFiles`, `typeName`, `line`, `column`, `targetBaseType`, `preview`, `tidy` |
| `implement_members` | Generate stubs on a type for the members of an interface it declares (kind interface) or for inherited abstract members (kind abstract). | `sourceFile`, `kind`, `typeName`, `interfaceName`, `members`, `explicitImplementation`, `throwNotImplemented`, `replaceExisting`, `line`, `column`, `allFiles`, `preview`, `tidy` |

### Generate

| Tool | Description | Parameters |
|------|-------------|------------|
| `generate_constructor` | Generate a constructor that initializes a type's fields and/or properties. Without allFiles, sourceFile is required; allFiles generates one for every eligible type and excludes typeName, members, line and column. | `sourceFile`, `allFiles`, `typeName`, `line`, `column`, `members`, `includeProperties`, `includeInheritedMembers`, `addNullChecks`, `replaceExisting`, `visibility`, `copyConstructor`, `classBaseCopy`, `callBase`, `preview`, `tidy` |
| `generate_overrides` | Generate overrides (methods, properties, indexers, events) for a type's virtual and abstract base members; abstract ones throw and events get empty add/remove. Without allFiles, sourceFile is required; allFiles generates missing overrides for every eligible type and excludes typeName, members, line and column. | `sourceFile`, `allFiles`, `typeName`, `line`, `column`, `members`, `callBase`, `replaceExisting`, `preview`, `tidy` |
| `generate_equals_hashcode` | Generate Equals and GetHashCode overrides for a type from its fields and properties. Without allFiles, give sourceFile and typeName; line/column pick among same-named types. allFiles applies to every eligible type and excludes typeName, fields, line and column. | `sourceFile`, `allFiles`, `typeName`, `line`, `column`, `fields`, `includeProperties`, `implementIEquatable`, `generateOperators`, `replaceExisting`, `useHashCodeCombine`, `callSuper`, `includeInheritedMembers`, `preview`, `tidy` |
| `generate_tostring` | Generate a ToString override for a type that formats its fields and properties. Without allFiles, give sourceFile and typeName; line/column pick among same-named types. allFiles applies to every eligible type and excludes typeName, fields, line and column. | `sourceFile`, `allFiles`, `typeName`, `line`, `column`, `fields`, `includeProperties`, `format`, `includeInheritedMembers`, `replaceExisting`, `callSuper`, `preview`, `tidy` |
| `generate_property` | Generate an auto-property, or with fieldName a property wrapping that field. The field must be private and have no serialization attribute; use encapsulate_field for a non-private field. Give propertyName and propertyType unless fieldName is set. Without allFiles, give sourceFile and typeName; line/column pick among same-named types. allFiles applies to every eligible type and excludes typeName, line and column. | `sourceFile`, `allFiles`, `typeName`, `line`, `column`, `propertyName`, `propertyType`, `fieldName`, `visibility`, `initOnly`, `replaceExisting`, `preview`, `tidy` |
| `generate_method_stub` | Generate a method for an undefined call, inferring its signature from the call. Without allFiles, give sourceFile, line and column of the call. allFiles applies to every distinct undefined call and excludes line, column and methodName. | `sourceFile`, `allFiles`, `line`, `column`, `methodName`, `returnType`, `visibility`, `generateAsync`, `throwNotImplemented`, `replaceExisting`, `preview`, `tidy` |
| `add_null_checks` | Add null checks for the non-nullable reference-type parameters of a method or constructor. Without allFiles, give sourceFile and methodName; line/column pick among overloads. allFiles applies to every block-bodied method and constructor and excludes methodName, line and column. | `sourceFile`, `allFiles`, `methodName`, `line`, `column`, `style`, `preview`, `tidy` |

### Convert and rewrite

| Tool | Description | Parameters |
|------|-------------|------------|
| `convert_to_async` | Convert a synchronous method to async/await. Without allFiles, give sourceFile and methodName; line/column pick among same-named methods. allFiles applies to every distinct eligible sync method and excludes methodName, line and column. | `sourceFile`, `allFiles`, `methodName`, `line`, `column`, `renameToAsync`, `updateCallers`, `preview`, `tidy` |
| `convert_expression_body` | Convert a member between expression body (=>) and block body. Without allFiles, give sourceFile and memberName or line; column picks among members on that line. allFiles applies to every eligible member and excludes memberName, line and column. | `sourceFile`, `allFiles`, `direction`, `memberName`, `line`, `column`, `preview`, `tidy` |
| `convert_to_block_body` | Convert an expression-bodied member (=> expr), property or accessor to a block body. Without allFiles, give sourceFile and memberName or line; column picks among members on that line. allFiles applies to every expression-bodied member and excludes memberName, line and column. | `sourceFile`, `allFiles`, `memberName`, `line`, `column`, `preview`, `tidy` |
| `convert_property` | Convert a property between auto-property and full property with a backing field. Without allFiles, give sourceFile and propertyName or line; line/column pick among matches. allFiles applies to every distinct eligible property and excludes propertyName, line and column. | `sourceFile`, `allFiles`, `direction`, `propertyName`, `line`, `column`, `preview`, `tidy` |
| `convert_to_named_type` | Convert the anonymous type (to a class) or tuple (to a struct) at line into a named type, and replace same-shape creations in the solution. | `sourceFile`, `from`, `line`, `column`, `newTypeName`, `asRecord`, `preview`, `tidy` |
| `convert_statement` | Rewrite the statement at line, preserving semantics. kind foreach_to_linq: Add/accumulate foreach loops to LINQ. interpolated_string: string.Format or concatenation to $"...". pattern_matching: if/is chains and switch statements to switch expressions. invert_if: negate the condition and swap branches. | `sourceFile`, `kind`, `line`, `column`, `preferQuerySyntax`, `allFiles`, `preview`, `tidy` |
| `edit_braces` | Add or remove braces around single-statement bodies of if, else, for, foreach, while and using, preserving semantics. | `sourceFile`, `action`, `scope`, `line`, `column`, `typeName`, `allFiles`, `preview`, `tidy` |
| `simplify_name` | Remove redundant namespace qualifications where the short name binds to the same symbol; names that would bind differently are skipped and reported. Without allFiles, give sourceFile. allFiles applies to every eligible name and excludes scope location. | `sourceFile`, `allFiles`, `line`, `column`, `scope`, `preview`, `tidy` |

### Transactions

| Tool | Description | Parameters |
|------|-------------|------------|
| `roslyn_transaction` | Apply ordered refactoring, code-generation and rewrite operations to the solution as one atomic transaction. Each step sees the previous steps' result; a new compiler error rolls back the whole transaction unless rollbackOnCompilationErrors is false. | `operations`, `previewDiffOnly`, `rollbackOnCompilationErrors` |

## Preview Mode

Every refactoring tool supports a `preview` parameter. When set to `true`, the tool computes and returns the changes that would be made without writing anything to disk. This lets you review diffs before committing to a refactoring.

Example (as a natural language prompt to Claude):

> "Preview what would happen if I renamed OrderProcessor to OrderHandler in C:/path/to/MySolution.sln"

Claude will call `rename_symbol` with `preview: true` and show you the affected files and diffs.

---

## Troubleshooting

### .NET 9 SDK not found

If you see errors about the SDK not being found:

1. Verify the SDK is installed: `dotnet --list-sdks`
2. Make sure .NET 9.0 or later appears in the list
3. If not, install it from [https://dotnet.microsoft.com/download/dotnet/9.0](https://dotnet.microsoft.com/download/dotnet/9.0)

### MSBuild or solution loading issues

If MSBuild cannot be located or your solution fails to load:

1. Make sure you can build the solution from the command line first: `dotnet build /path/to/MySolution.sln`
2. On Windows, ensure Visual Studio Build Tools or a Visual Studio installation is available
3. Check that `solutionPath` is an absolute path to a valid `.sln`, `.slnx`, or `.csproj` file

### Using the diagnose tool

The `diagnose` tool is the first thing to try when something is not working. It reports:

- Whether Roslyn is loaded and its version
- Whether MSBuild was found and its version
- Whether the .NET SDK is available and its version
- Whether a given solution can be loaded, including project and document counts

Run it through Claude:

> "Run the roslyn diagnose tool with verbose output for C:/path/to/MySolution.sln"

Or without a solution path to check just the environment:

> "Run the roslyn diagnose tool"

---

## NuGet Libraries

In addition to the global tool, the project publishes libraries for building custom integrations:

```bash
# Core library -- refactoring operations and workspace management
dotnet add package RoslynMcp.Core

# Contracts library -- shared models and interfaces
dotnet add package RoslynMcp.Contracts
```

---

## Contributing

Contributions are welcome. See [CONTRIBUTING.md](./CONTRIBUTING.md) for guidelines.

### Build from Source

```bash
git clone https://github.com/JoshuaRamirez/RoslynMcpServer.git
cd RoslynMcpServer
dotnet build -c Release
```

### Run Tests

```bash
# All tests
dotnet test

# Specific test projects
dotnet test tests/RoslynMcp.Core.Tests
dotnet test tests/RoslynMcp.Server.Tests
dotnet test tests/RoslynMcp.Cli.Tests
```

---

## License

This project is licensed under the MIT License. See the [LICENSE](./LICENSE) file for details.

---

## Acknowledgments

- Built with [Roslyn](https://github.com/dotnet/roslyn) -- the .NET Compiler Platform
- Implements the [Model Context Protocol](https://modelcontextprotocol.io)

## Support

- **Issues**: [GitHub Issues](https://github.com/JoshuaRamirez/RoslynMcpServer/issues)
- **Discussions**: [GitHub Discussions](https://github.com/JoshuaRamirez/RoslynMcpServer/discussions)
