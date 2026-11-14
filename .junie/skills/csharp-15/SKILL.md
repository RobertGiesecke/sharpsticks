---
name: csharp-15
description: Use when reading or changing C# 15 code in this .NET 11 repository, especially union types, exhaustive matching, collection expressions, and new language syntax.
---

# C# 15 in SharpSticks

This repository targets `net11.0` and sets `LangVersion` to `preview` in `Directory.Build.props`. Check that file and the installed SDK before assuming a language feature is available in another project. Consult the current [C# 15 feature overview](https://learn.microsoft.com/en-us/dotnet/csharp/whats-new/csharp-15) and the specific language reference before relying on unfamiliar syntax; do not substitute older C# rules for C# 15 behavior.

## Union types

- `public union LayerReference(Layer, string)` in `src/InputAbstractions/Layer.cs` is a C# 15 union, not an ordinary class/record. Each case type converts implicitly to the union; APIs accepting `LayerReference` can accept either a `Layer` or a `string` without parallel overloads. A `params ReadOnlySpan<LayerReference>` can accept mixed cases in a collection expression.
- Match on the union itself (`reference is Layer layer`, `reference switch { Layer layer => ..., string name => ... }`). Cover every case in a switch expression; compiler exhaustiveness diagnostics matter here. A nullable union (`LayerReference?`) additionally represents absence and should be handled separately.
- A union is generated as a struct with a case value; do not assume that default union equality provides domain-specific semantics. For name-based matching across cases, use the existing `LayerReference.LayerNameComparer` consistently in dictionaries and comparisons; use reference identity only when explicitly required by the API contract.
- Resolve names and prepare lookup tables at build time, not during a layer switch or a per-frame loop. Confirm new union code compiles with the repository's .NET 11 SDK and test both case types.
- Read the [union type reference](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/builtin-types/union) before using advanced union conversion, pattern, nullability, or storage behavior.

## Other C# 15 features

- C# 15 adds collection expression arguments, closed hierarchies, extension indexers, labeled `break`/`continue`, and non-virtual static interface members on older runtimes. Check the [feature overview](https://learn.microsoft.com/en-us/dotnet/csharp/whats-new/csharp-15) for the actual syntax and restrictions before introducing one.
- Updated memory-safety rules remain an opt-in preview feature: the `preview` language setting alone is not sufficient. Check the documented feature flag and project configuration first.
- Match the surrounding C# style (tabs and expanded multiline conditions) and run a focused `dotnet test` or build when adding syntax the existing project does not already use.