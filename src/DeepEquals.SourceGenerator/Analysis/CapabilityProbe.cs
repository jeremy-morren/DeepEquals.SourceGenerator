// Copyright 2026 The DeepEquals source generator project contributors. All rights reserved.
// Source code is available at https://github.com/jeremy-morren/DeepEquals.SourceGenerator
// Use of this source code is governed by the MIT License as found in the LICENSE.txt file

using System;
using System.Linq;
using DeepEquals.SourceGenerator.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace DeepEquals.SourceGenerator.Analysis;

/// <summary>Decides every capability from the compilation's references, never from the target framework name.</summary>
internal static class CapabilityProbe
{
    public static TargetCapabilities Probe(Compilation compilation, LanguageVersion languageVersion)
    {
        // Runtime capabilities come from the identity of the core library, which a package cannot fake.
        var core = compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly;
        var runtimeFamily = core.Name is "System.Runtime" or "System.Private.CoreLib";
        var coreMajor = runtimeFamily ? core.Identity.Version.Major : 0;
        var hasUnsafeAccessor = coreMajor >= 8;
        var hasGenericUnsafeAccessor = coreMajor >= 9;

        var hashCode = Find(compilation, KnownTypes.HashCode);
        // The framework asset a consumer resolves may predate a BCL type the consumer has
        // (a net7.0 consumer gets the net6.0 asset, which has no Int128),
        // so framework overloads are probed on the asset, never inferred from the BCL.
        var hasHash128 = hashCode is not null &&
                         hashCode.GetMembers("Hash").OfType<IMethodSymbol>().Any(m => m.Parameters is [{ Type.Name: "Int128" }]);
        var nullable = Find(compilation, "System.Nullable");
        var @decimal = Find(compilation, "System.Decimal");
        var requiresUnreferencedCode = Find(compilation, KnownTypes.RequiresUnreferencedCode);

        return new TargetCapabilities(
            LanguageVersion: (int)languageVersion,
            HasReadOnlySpan: Find(compilation, KnownTypes.ReadOnlySpan) is not null,
            HasMemory: Find(compilation, KnownTypes.Memory) is not null && Find(compilation, KnownTypes.ReadOnlyMemory) is not null,
            HasCollectionsMarshal: HasMethod(Find(compilation, KnownTypes.CollectionsMarshal), "AsSpan"),
            HasMemoryMarshal: HasMethod(Find(compilation, KnownTypes.MemoryMarshal), "Cast"),
            HasIReadOnlySet: Find(compilation, KnownTypes.IReadOnlySet) is not null,
            HasImmutableArray: Find(compilation, KnownTypes.ImmutableArray) is not null,
            // Older System.Collections.Immutable releases, which .NET Framework consumers can resolve, predate AsSpan().
            HasImmutableArrayAsSpan: HasMethod(Find(compilation, KnownTypes.ImmutableArray), "AsSpan"),
            HasUnsafeAccessor: hasUnsafeAccessor,
            HasGenericUnsafeAccessor: hasGenericUnsafeAccessor,
            HasFrameworkHash128: hasHash128,
            HasNullableGetValueRefOrDefaultRef: HasMethod(nullable, "GetValueRefOrDefaultRef"),
            HasDecimalGetBitsSpan: @decimal is not null && @decimal.GetMembers("GetBits").OfType<IMethodSymbol>().Any(m => m.Parameters.Length == 2),
            // From .NET 6; .NET 5 has Half without it.
            HasBitConverterHalfBits: HasMethod(Find(compilation, "System.BitConverter"), "HalfToUInt16Bits"),
            HasRequiresUnreferencedCode: requiresUnreferencedCode is not null,
            // .NET 5's in-box attribute targets constructors and methods only; .NET 6 added classes.
            HasRequiresUnreferencedCodeOnClasses: AllowsClasses(requiresUnreferencedCode),
            HasRequiresDynamicCode: Find(compilation, KnownTypes.RequiresDynamicCode) is not null,
            HasUnconditionalSuppressMessage: Find(compilation, KnownTypes.UnconditionalSuppressMessage) is not null,
            // The netstandard2.1 asset has no block helpers: System.IO.Hashing warns on the runtimes it serves.
            HasFrameworkBlocks: Find(compilation, KnownTypes.Blocks) is not null,
            // The netstandard2.0 asset has no SameBytes: System.Memory cannot make a span of bytes over a nullable.
            HasFrameworkSameBytes: HasMethod(Find(compilation, KnownTypes.Collections), "SameBytes"),
            // From .NET 8: the offset as the whole minutes it is stored in.
            HasTotalOffsetMinutes: Find(compilation, "System.DateTimeOffset")?.GetMembers("TotalOffsetMinutes").Length > 0,
            // Measured on .NET 10 and .NET 11: the generic span stream, shared code for every reference type, reaches each
            // element hash through a runtime lookup, and a streaming loop in generated code is ahead of it wherever the
            // element hash is a real call (a list of objects under Tree: 22% on both). Earlier runtimes were not measured.
            StreamReferenceSpans: coreMajor >= 10);
    }

    /// <summary>
    /// The first accessible, non-error candidate for a metadata name,
    /// preferring the core library so that an in-box type beats a backfill package that defines the same name.
    /// Deterministic for a given set of references.
    /// </summary>
    public static INamedTypeSymbol? Find(Compilation compilation, string metadataName)
    {
        // The core library ranks first, so a type it has is the answer without a search over every reference.
        var core = compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly;
        if (core.GetTypeByMetadataName(metadataName) is { TypeKind: not Microsoft.CodeAnalysis.TypeKind.Error } inCore &&
            SymbolAccess.IsAccessibleWithin(compilation, inCore, compilation.Assembly))
            return inCore;

        INamedTypeSymbol? best = null;
        foreach (var candidate in compilation.GetTypesByMetadataName(metadataName))
        {
            if (candidate.TypeKind == Microsoft.CodeAnalysis.TypeKind.Error || 
                !SymbolAccess.IsAccessibleWithin(compilation, candidate, compilation.Assembly))
                continue;

            if (best is null || Rank(compilation, candidate) < Rank(compilation, best))
                best = candidate;
        }

        return best;
    }

    private static int Rank(Compilation compilation, INamedTypeSymbol candidate)
    {
        var core = compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly;
        if (SymbolEqualityComparer.Default.Equals(candidate.ContainingAssembly, core))
            return 0;

        return SymbolEqualityComparer.Default.Equals(candidate.ContainingAssembly, compilation.Assembly) ? 2 : 1;
    }

    private static bool HasMethod(INamedTypeSymbol? type, string name)
        => type is not null && type.GetMembers(name).OfType<IMethodSymbol>().Any();

    /// <summary>Whether an attribute type's <c>[AttributeUsage]</c> admits classes. An attribute without one admits every target.</summary>
    private static bool AllowsClasses(INamedTypeSymbol? attribute)
    {
        if (attribute is null)
            return false;

        var usage = attribute.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.AttributeUsageAttribute");
        return usage is not { ConstructorArguments: [{ Value: int targets }, ..] } ||
               ((AttributeTargets)targets & AttributeTargets.Class) != 0;
    }
}
