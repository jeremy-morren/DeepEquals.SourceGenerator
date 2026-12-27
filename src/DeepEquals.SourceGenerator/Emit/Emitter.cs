// Copyright 2026 The DeepEquals source generator project contributors. All rights reserved.
// Source code is available at https://github.com/jeremy-morren/DeepEquals.SourceGenerator
// Use of this source code is governed by the MIT License as found in the LICENSE.txt file

using System;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DeepEquals.SourceGenerator.Model;
using static DeepEquals.SourceGenerator.Emit.CodeWriter;

// ReSharper disable CommentTypo
// ReSharper disable IdentifierTypo
// ReSharper disable InvertIf
// ReSharper disable SwitchStatementMissingSomeEnumCasesNoDefault

namespace DeepEquals.SourceGenerator.Emit;

/// <summary>
/// A straight walk over the model.
/// No decisions are made here that the model does not already record.
/// </summary>
internal sealed class Emitter
{
    private const int MaxCombineArity = 32;

    private readonly ContextModel _model;
    private readonly CancellationToken _cancellationToken;
    private readonly TypeModel[] _types;
    private readonly HashSet<int> _spanCores = [];

    /// <summary>Bit-block structs whose runtime size flag some emitted path reads; the flags go in the context file.</summary>
    private readonly SortedSet<int> _blockGuards = [];
    private readonly List<(TypeModel Type, List<DispatchCase> Exact)> _pendingDispatchHolders = [];

    /// <summary>The accessors and generic accessor holders written so far, by name: each goes in the first file that needs it.</summary>
    private readonly HashSet<string> _emittedAccessors = new(StringComparer.Ordinal);
    private Dictionary<string, List<MemberModel>>? _genericHolders;

    /// <summary>The writer of the file being emitted; every emit method writes here, and the file loop swaps it.</summary>
    private CodeWriter _w;

    private Emitter(ContextModel model, CancellationToken cancellationToken)
    {
        _model = model;
        _cancellationToken = cancellationToken;
        _types = model.Types.ToArray();
        _w = new CodeWriter(0);
    }

    /// <summary>
    /// The files of a context, the layout System.Text.Json uses: the context file carries what is shared, and each
    /// closure type that has anything to emit gets a file of its own.
    /// </summary>
    public static IReadOnlyList<GeneratedFile> Emit(ContextModel model, CancellationToken cancellationToken)
    {
        var emitter = new Emitter(model, cancellationToken);
        return emitter.EmitFiles();
    }

    private TypeModel Type(int id) => _types[id];

    private bool Annotations => _model.Capabilities.NullableAnnotations;

    // ----- file ---------------------------------------------------------------------------------------------------------

    /// <summary>The package version of the generator, as the header states it.</summary>
    private static string GeneratorVersion => GeneratorInfo.Version;

    private const string CommentIndent = "    ";

    /// <summary>
    /// A name for the block comment: no <c>global::</c>, and no <c>*/</c> that would end the comment early.
    /// </summary>
    private static string Display(string globalName) => 
        globalName.Replace("global::", string.Empty).Replace("*/", "* /");

    /// <summary>
    /// One indented line per entry, or a single "none" line,
    /// for a list placeholder inside the header's block comment.
    /// </summary>
    private static string CommentList(IEnumerable<string> entries, string none = "none")
    {
        var lines = entries.ToArray();
        return lines.Length == 0 
            ? CommentIndent + none 
            : string.Join("\n", lines.Select(l => CommentIndent + l));
    }

    /// <summary>
    /// Every value the header template can ask for, computed once from the model alone so output stays deterministic.
    /// Only the context file shows them all; a type file takes the notice and the directives.
    /// </summary>
    private Dictionary<string, string>? _headerValues;

    private Dictionary<string, string> HeaderValues()
    {
        // The comment shows the names as written, without the escaping the declarations need.
        var contextName = (_model.Namespace.Length > 0 ? $"{_model.Namespace}.{_model.Name}" : _model.Name).Replace("@", string.Empty);
        var c = _model.Capabilities;
        var o = _model.Options;

        (string Name, bool Present)[] capabilities =
        [
            ("ReadOnlySpan<T>", c.HasReadOnlySpan),
            ("Memory<T>", c.HasMemory),
            ("CollectionsMarshal.AsSpan", c.HasCollectionsMarshal),
            ("MemoryMarshal", c.HasMemoryMarshal),
            ("IReadOnlySet<T>", c.HasIReadOnlySet),
            ("ImmutableArray<T>", c.HasImmutableArray),
            ("ImmutableArray<T>.AsSpan", c.HasImmutableArrayAsSpan),
            ("[UnsafeAccessor]", c.HasUnsafeAccessor),
            ("[UnsafeAccessor] on generic types", c.HasGenericUnsafeAccessor),
            ("framework Hash(Int128)", c.HasFrameworkHash128),
            ("Nullable.GetValueRefOrDefaultRef", c.HasNullableGetValueRefOrDefaultRef),
            ("decimal.GetBits(Span<int>)", c.HasDecimalGetBitsSpan),
            ("BitConverter.HalfToUInt16Bits", c.HasBitConverterHalfBits),
            ("framework bit blocks", c.BitBlocks),
            ("framework byte pre-check", c.BytePrecheck),
            ("[RequiresUnreferencedCode]", c.HasRequiresUnreferencedCode),
            ("[RequiresUnreferencedCode] on classes", c.HasRequiresUnreferencedCodeOnClasses),
            ("[RequiresDynamicCode]", c.HasRequiresDynamicCode),
            ("[UnconditionalSuppressMessage]", c.HasUnconditionalSuppressMessage)
        ];

        // Generated code is written to raise no warning of its own; the tests compile every generated file at the highest
        // warning level with documentation diagnostics and fail on any. What remains are the warnings the compared
        // types' own APIs raise, which the consuming project already accepted by using them.
        static string Pragmas(IEnumerable<SuppressedDiagnostic> diagnostics) =>
            string.Join("\n", diagnostics
                .OrderBy(d => d.Id, StringComparer.Ordinal)
                .Select(d => $"#pragma warning disable {d.Id} // {d.Reason}"));

        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Version"] = GeneratorVersion,
            ["ContextName"] = contextName,
            ["ContextShortName"] = _model.Name,
            ["ContextAccessibility"] = _model.Accessibility,
            ["CustomComparers"] = CommentList(_model.CustomComparers.Select(cc => $"{Display(cc.TargetTypeGlobalName)}  by {Display(cc.ComparerTypeGlobalName)}{(cc.HandleNulls ? ", handles null itself" : string.Empty)}")),
            ["FileNotice"] = string.Empty,
            ["MaxSwitchCases"] = o.MaxSwitchCases.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["MaxUnorderedCollisionRun"] = o.MaxUnorderedCollisionRun.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["MaxComparisonPairs"] = o.MaxComparisonPairs.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + (o.CycleHandling switch
            {
                CycleHandling.Path => " (under Path: the ancestors of the pair being compared)",
                CycleHandling.Tree => " (not used under Tree)",
                _ => string.Empty,
            }),
            ["MaxBinaryExpressionArity"] = o.MaxBinaryExpressionArity.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["StructPassByValueMaxByteSize"] = o.StructPassByValueMaxByteSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["ExcludeInterfacesByPrefix"] = o.ExcludeInterfacesByPrefix.Count == 0 ? "(none)" : string.Join(", ", o.ExcludeInterfacesByPrefix),
            ["CycleHandling"] = o.CycleHandling.ToString(),
            ["MaxDepth"] = o.IsTree ? o.MaxDepth.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) : $"{o.MaxDepth.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} (not used under {o.CycleHandling})",
            ["MatchingHashDepth"] = o.IsTree ? $"{o.MatchingHashDepth} (not used under Tree: the fingerprint is the full hash)" : o.MatchingHashDepth.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["LanguageVersion"] = $"{c.LanguageVersion / 100}.{c.LanguageVersion % 100}",
            ["CapabilitiesPresent"] = string.Join(", ", capabilities.Where(x => x.Present).Select(x => x.Name)).OrDefault("(none)"),
            ["CapabilitiesAbsent"] = string.Join(", ", capabilities.Where(x => !x.Present).Select(x => x.Name)).OrDefault("(none)"),
            ["Diagnostics"] = CommentList(_model.Diagnostics.Select(d => 
                $"{d.Descriptor.Id}: {string.Format(System.Globalization.CultureInfo.InvariantCulture, d.Descriptor.MessageFormat.ToString(System.Globalization.CultureInfo.InvariantCulture), d.Arguments.Cast<object>().ToArray()).Replace("*/", "* /")}")),
            ["UserSuppressions"] = Pragmas(_model.SuppressedDiagnostics),
            ["NullableDirective"] = Annotations ? "#nullable enable" : string.Empty,
        };
    }

    /// <summary>
    /// The trimming notice of a type whose comparison reads private fields through reflection-built delegates, itself or
    /// through a type it reaches: it goes in that type's own file, below the auto-generated notice, and names the
    /// attributes its public comparer carries. Starts with a newline, so the header keeps a blank line before it.
    /// </summary>
    private string TrimmingNotice(TypeModel type)
    {
        var reason = type.ReadsThroughDelegates
            ? "its private fields are read through reflection-built delegates"
            : "it reaches types whose private fields are read through reflection-built delegates";

        var attributes = new List<string>(2);
        if (_model.Capabilities.HasRequiresUnreferencedCode)
            attributes.Add("[RequiresUnreferencedCode]");

        if (_model.Capabilities.HasRequiresDynamicCode)
            attributes.Add("[RequiresDynamicCode]");

        var notice = $"\n// Trimming: {Display(type.GlobalName)} is compared through delegate field accessors:\n// {reason}, and trimming can remove those fields.";
        if (type.EmitWrapper && attributes.Count > 0)
            notice += $"\n// Its public comparer is marked {string.Join(" and ", attributes)}.";

        return notice;
    }

    /// <summary>The header of a plain type file, the same text for every one, built once per context.</summary>
    private string? _typeFileHeader;

    /// <summary>
    /// The header of a file, ending in a blank line: the context file's, a type file's, or the type file's with the
    /// trimming notice of a type that reads through delegates.
    /// </summary>
    private string HeaderText(TypeModel? type)
    {
        if (type is { IsUnsafe: false } && _typeFileHeader is not null)
            return _typeFileHeader;

        var previous = _w;
        _w = new CodeWriter(1024);
        var values = _headerValues ??= HeaderValues();
        if (type is { IsUnsafe: true })
            values = new Dictionary<string, string>(values, StringComparer.Ordinal)
                { ["FileNotice"] = TrimmingNotice(type) };

        EmitHeader(values, contextFile: type is null);
        if (!_w.EndsWithBlankLine)
            _w.Line();

        var text = _w.ToString();
        _w = previous;
        if (type is { IsUnsafe: false })
            _typeFileHeader = text;

        return text;
    }

    /// <summary>
    /// Writes the header. The context file gets all of it; a type file gets the one-line <c>// &lt;auto-generated/&gt;</c>
    /// marker, which tools read as the full notice, and the compiler directives. The notice's text, the generator's
    /// version and the block comment describing the context live in the context file alone; each comparer class also
    /// carries the version in its <c>[GeneratedCode]</c>.
    /// </summary>
    private void EmitHeader(Dictionary<string, string> values, bool contextFile)
    {
        if (contextFile)
            EmitTemplate(FileHeaderTemplate.Preamble, values);
        else
            _w.Line("// <auto-generated/>");

        EmitTemplate(FileHeaderTemplate.Body, values);
    }

    private void EmitTemplate(string[] template, Dictionary<string, string> values)
    {
        foreach (var templateLine in template)
        {
            var line = values.Aggregate(
                templateLine,
                (current, value) => current.Replace("{{" + value.Key + "}}", value.Value));

            if (line.Length == 0 && templateLine.Length > 0)
                continue; // a placeholder that expanded to nothing leaves no blank line behind

            _w.Line(line);
        }
    }

    /// <summary>
    /// One file being written: its header and skeleton first, then the class body into the same writer, which is
    /// never copied. A file whose body received nothing is dropped when it closes, so a type with nothing to emit
    /// costs a few header lines and no file. The body stays open until every body is complete, because a span core
    /// lands in its element's file only once the containers that call it have been emitted.
    /// </summary>
    private sealed class OpenFile
    {
        public OpenFile(string hintName, TypeModel? type, CodeWriter body, int aliasInsertAt, int aliasIndent, int bodyStart)
        {
            HintName = hintName;
            Type = type;
            Body = body;
            AliasInsertAt = aliasInsertAt;
            AliasIndent = aliasIndent;
            BodyStart = bodyStart;
        }

        public string HintName { get; }

        /// <summary>The type whose file this is, or null for the context file.</summary>
        public TypeModel? Type { get; }

        public CodeWriter Body { get; }

        /// <summary>Where the alias directives go, inside the namespace declaration, and how far in.</summary>
        public int AliasInsertAt { get; }

        public int AliasIndent { get; }

        /// <summary>The length of the header and skeleton: a body that added nothing leaves the writer here.</summary>
        public int BodyStart { get; }

        /// <summary>The body has passed its public surface; what follows is written oblivious.</summary>
        public bool PrivateRegion { get; set; }
    }

    private List<GeneratedFile> EmitFiles()
    {
        // Roslyn compares hint names case-insensitively, so two types differing only by case share a stem.
        var hintNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var contextFile = Open($"{_model.HintNamePrefix}.g.cs", null, 4096 + _types.Length * 256);
        hintNames.Add(contextFile.HintName);

        var typeFiles = new OpenFile[_types.Length];
        foreach (var type in _types)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var stem = $"{_model.HintNamePrefix}.{type.ShortName}";
            var hintName = $"{stem}.g.cs";
            for (var n = 2; !hintNames.Add(hintName); n++)
                hintName = $"{stem}_{n}.g.cs";

            var file = typeFiles[type.Id] = Open(hintName, type, 2048);
            _w = file.Body;
            _oblivious = false;
            EmitKinds(type);
            EmitConvenienceProperty(type);
            if (type.EmitWrapper)
                EmitWrapper(type);

            // The private region starts here; a type with no private code leaves no directive behind.
            var beforePrivate = file.Body.Length;
            EnterPrivate(file);
            var afterDirective = file.Body.Length;
            EmitCores(type);
            EmitDispatchHolders();
            EmitAccessors(type);
            if (file.Body.Length == afterDirective)
            {
                file.Body.Truncate(beforePrivate);
                file.PrivateRegion = false;
            }
        }

        // Span cores are requested by the containers emitted above and belong to the element they compare.
        foreach (var element in _spanCores.OrderBy(i => i))
        {
            _w = typeFiles[element].Body;
            EnterPrivate(typeFiles[element]);
            EmitSpanCores(Type(element));
        }

        _w = contextFile.Body;
        EnterPrivate(contextFile);
        EmitConstants();
        EmitBlockGuards();
        EmitLookup();
        EmitAccessorHolders();
        EmitCustomComparerHolders();

        var files = new List<GeneratedFile>(_types.Length + 1) { Close(contextFile)! };
        foreach (var file in typeFiles)
            if (Close(file) is { } generated)
                files.Add(generated);

        return files;
    }

    /// <summary>A namespace written <c>namespace X;</c>, from C# 10: every line of the file is one level less indented.</summary>
    private bool FileScopedNamespace => _model.Namespace.Length > 0 && _model.Capabilities.FileScopedNamespace;

    /// <summary>The blocks around a class body: a block namespace, containing types and the context class itself.</summary>
    private int SkeletonDepth => (_model.Namespace.Length > 0 && !FileScopedNamespace ? 1 : 0) + _model.ContainingTypes.Count + 1;

    /// <summary>A file's writer with its header and skeleton written, positioned at the class body's indentation.</summary>
    private OpenFile Open(string hintName, TypeModel? type, int capacity)
    {
        var previous = _w;
        _w = new CodeWriter(capacity);
        _w.AppendRaw(HeaderText(type));

        if (FileScopedNamespace)
        {
            _w.Line($"namespace {_model.Namespace};");
            _w.Line();
        }
        else if (_model.Namespace.Length > 0)
        {
            _w.Open($"namespace {_model.Namespace}");
        }

        var aliasInsertAt = _w.Length;
        var aliasIndent = _w.Indent;
        foreach (var containing in _model.ContainingTypes)
            _w.Open($"partial {containing}");

        _w.Open($"{_model.Accessibility} partial class {Analysis.Naming.TypeIdentifier(_model.Name)}");
        var file = new OpenFile(hintName, type, _w, aliasInsertAt, aliasIndent, _w.Length);
        _w = previous;
        return file;
    }

    /// <summary>
    /// Closes the skeleton around a body that received something, adds the aliases it uses, and returns the file; null
    /// for an empty body. The context file is always emitted, since the lookup lives there.
    /// </summary>
    private GeneratedFile? Close(OpenFile file)
    {
        if (file.Body.Length == file.BodyStart && file.Type is not null)
            return null;

        _w = file.Body;
        for (var i = 0; i < SkeletonDepth; i++)
            _w.Close();

        var aliases = Aliases(file);
        if (aliases.Length > 0)
            _w.Insert(file.AliasInsertAt, aliases);

        return new GeneratedFile(file.HintName, _w.ToString());
    }

    /// <summary>
    /// A short alias for each framework class the body names, so a call reads <c>_DeqHelpers.FloatBits(x)</c> rather
    /// than repeating the class's global:: name at every use. They sit inside the namespace declaration: an alias
    /// there shadows a type of the same name in an enclosing namespace and a <c>global using</c> alias, and clashes
    /// only with a type of that name declared in the context's own namespace. The writer noted which aliases the
    /// text names as it was written, so only those are declared; an alias matched in a user type's name costs one
    /// unused line.
    /// </summary>
    private static string Aliases(OpenFile file)
    {
        var text = new StringBuilder();
        var indent = new string(' ', 4 * file.AliasIndent);
        for (var i = 0; i < KnownTypes.FrameworkAliases.Length; i++)
        {
            if (!file.Body.UsedAliases[i])
                continue;

            var (alias, target) = KnownTypes.FrameworkAliases[i];
            text.Append(indent).Append("using ").Append(alias).Append(" = ").Append(target).Append(";\n");
        }

        if (text.Length > 0)
            text.Append('\n');

        return text.ToString();
    }

    private void EmitConstants()
    {
        _w.Line($"private const int MaxComparisonPairs = {_model.Options.MaxComparisonPairs};");
        _w.Line($"private const int MaxUnorderedCollisionRun = {_model.Options.MaxUnorderedCollisionRun};");
        if (IsTree)
            _w.Line($"private const int MaxDepth = {_model.Options.MaxDepth};");

        _w.Line();
    }

    /// <summary>The cycle-guard kinds of a type, read only by its own cores.</summary>
    private void EmitKinds(TypeModel type)
    {
        if (type is { IsGuarded: false, BoxedAdapterGuarded: false })
            return;

        if (type.IsGuarded)
            _w.Line($"private const int {GeneratedNames.Kind(type.ShortName)} = {type.GuardKind};");

        if (type.BoxedAdapterGuarded)
            _w.Line($"private const int {GeneratedNames.BoxedKind(type.ShortName)} = {type.BoxedGuardKind};");

        _w.Line();
    }

    private void EmitLookup()
    {
        var mapped = _types.Where(t => t.EmitWrapper).ToList();
        EmitTypeMap("ComparerMap", "Value", "object", mapped.Select(t => (t.GlobalName, $"{GeneratedNames.Comparer(t.ShortName)}.Instance")).ToList());
        _w.Line();
        using (_w.Block("private static class Cache<T>"))
            _w.Line($"internal static readonly {KnownTypes.GlobalIEqualityComparer}<T>{Q()} Value = LookupEqualityComparer<T>(ComparerMap.Value);");
        _w.Line();
        // The public lookup keeps its annotations, inside the context file's private region.
        if (Annotations)
            _w.Line("#nullable enable annotations");

        _oblivious = false;
        _w.Line("/// <summary>");
        _w.Line("/// The deep, by-value comparer for <typeparamref name=\"T\"/>. Throws");
        _w.Line($"/// <see cref=\"{KnownTypes.GlobalFramework}.DeepEqualsMissingComparerException\"/> when <typeparamref name=\"T\"/> has no comparer in this context.");
        _w.Line("/// </summary>");
        EmitUnsafeAttributes(_model.HasUnsafeTypes);
        _w.Arrow(
            $"public static {KnownTypes.GlobalIEqualityComparer}<T> GetEqualityComparer<T>()", 
            "RequireEqualityComparer<T>(Cache<T>.Value)");
        _oblivious = true;
        if (Annotations)
            _w.Line(ObliviousDirective);

        _w.Line();
    }

    private void EmitConvenienceProperty(TypeModel type)
    {
        if (!type.EmitConvenienceProperty)
            return;

        _w.Line($"/// <summary>The deep, by-value comparer for <c>{DocName(type)}</c>.</summary>");
        if (type.ObsoleteAttribute is { } obsolete)
            _w.Line(obsolete);

        if (type.IsUnsafe)
        {
            // The attributes belong on the getter: RequiresUnreferencedCode targets methods, not properties.
            using (_w.Block($"{type.Accessibility} static {GeneratedNames.Comparer(type.ShortName)} {Identifier(type.ShortName)}"))
            {
                EmitUnsafeAttributes(true);
                _w.Arrow("get", $"{GeneratedNames.Comparer(type.ShortName)}.Instance");
            }
        }
        else
        {
            _w.Arrow(
                $"{type.Accessibility} static {GeneratedNames.Comparer(type.ShortName)} {Identifier(type.ShortName)}",
                $"{GeneratedNames.Comparer(type.ShortName)}.Instance");
        }

        _w.Line();
    }

    private void EmitUnsafeAttributes(bool unsafeType)
    {
        if (!unsafeType) 
            return;

        EmitRequiresAttributes(
            "This comparer reads private fields through reflection-built delegates; trimming can remove them.",
            "This comparer compiles expression trees for private field access.");
    }

    /// <summary>
    /// <c>[RequiresUnreferencedCode]</c> and <c>[RequiresDynamicCode]</c> with their messages, each where the target
    /// defines it, and on a class only where the target's attribute admits classes.
    /// </summary>
    private void EmitRequiresAttributes(string unreferencedCode, string dynamicCode, bool onClass = false)
    {
        if (onClass ? _model.Capabilities.HasRequiresUnreferencedCodeOnClasses : _model.Capabilities.HasRequiresUnreferencedCode)
            _w.Line($"[global::System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode(\"{unreferencedCode}\")]");

        if (_model.Capabilities.HasRequiresDynamicCode)
            _w.Line($"[global::System.Diagnostics.CodeAnalysis.RequiresDynamicCode(\"{dynamicCode}\")]");
    }

    private void EmitSuppressions(TypeModel type)
    {
        if (!_model.Capabilities.HasUnconditionalSuppressMessage || 
            !type.ReadsThroughDelegates) 
            return;

        _w.Line("[global::System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage(\"Trimming\", \"IL2026\", Justification = \"The warning is surfaced on the context's convenience property and GetEqualityComparer<T>().\")]");
        _w.Line("[global::System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage(\"AOT\", \"IL3050\", Justification = \"The warning is surfaced on the context's convenience property and GetEqualityComparer<T>().\")]");
    }

    /// <summary>Suppressions for a method, then the method itself: the attributes and what they decorate are one unit.</summary>
    private Scope Method(TypeModel type, string signature)
    {
        EmitSuppressions(type);
        return _w.Member(signature);
    }

    /// <summary>Same reference is equal and one null is not; every reference-type Equals_ starts here.</summary>
    private void EmitReferencePrelude()
    {
        _w.If(RefEq("x", "y"), "return true;");
        _w.If("x is null || y is null", "return false;");
    }

    /// <summary>
    /// The cycle guard, for the types that need one: a pair already being compared is taken as equal, which is what
    /// bounds the recursion. The boxed adapter has its own kind, and its own reason to be guarded.
    /// </summary>
    private Scope GuardScope(TypeModel type, bool boxed = false)
    {
        if (!(boxed ? type.BoxedAdapterGuarded : type.IsGuarded))
            return NoScope;

        if (IsTree)
        {
            EmitDepthGuard(type);
            return NoScope;
        }

        if (!_model.Options.IsPath)
        {
            EmitTryEnter(type, boxed);
            return NoScope;
        }

        // Path: the pair is an ancestor only while this core runs, so it leaves the state on every return.
        _w.Local("int pathMark = state.Mark();");
        EmitTryEnter(type, boxed);
        return _w.TryFinally("state.Rollback(pathMark);");
    }

    /// <summary>The state of Brent's cycle detection, declared before a tail loop: no saved node yet, and a first power of one.</summary>
    private void EmitBrentStart(TypeModel type)
    {
        _w.Local($"{type.GlobalName}{Q()} tortoise = null;");
        _w.Local("int power = 1;");
        _w.Local("int lambda = 1;");
    }

    /// <summary>
    /// One step of Brent's cycle detection over the chain in <paramref name="cursor"/>, run once per node after the node is
    /// compared or hashed: meeting the saved node again means a cycle; the saved node moves to the cursor whenever the
    /// step count reaches the next power of two, so a cycle of length L after a prefix of P is found within about 2(P + L)
    /// steps.
    /// </summary>
    private void EmitBrentStep(TypeModel type, string cursor)
    {
        _w.If(RefEq(cursor, "tortoise"), $"{KnownTypes.DeqHelpers}.ThrowCycle(typeof({type.GlobalName}));");
        using (_w.If("lambda++ == power"))
        {
            _w.Line($"tortoise = {cursor};");
            _w.Line("power <<= 1;");
            _w.Line("lambda = 1;");
        }
    }

    private void EmitTryEnter(TypeModel type, bool boxed = false) =>
        _w.If($"!state.TryEnter({(boxed ? GeneratedNames.BoxedKind(type.ShortName) : GeneratedNames.Kind(type.ShortName))}, x, y)", "return true;");

    /// <summary>
    /// Under Path, a tail loop is the chain of its ancestors: every node's pair stays entered while the loop walks on,
    /// exactly as nested calls would keep them, and all of them leave together when the loop ends, however it ends.
    /// </summary>
    private Scope TailLoopScope(TypeModel type)
    {
        if (!type.IsGuarded || !_model.Options.IsPath)
            return NoScope;

        // The pairs entered since leave on every return.
        _w.Local("int pathMark = state.Mark();");
        return _w.TryFinally("state.Rollback(pathMark);");
    }

    // ----- helpers -----------------------------------------------------------------------------------------------------

    /// <summary>Returns the nullable annotation symbol if it is available, otherwise empty string.</summary>
    private string Q() => Annotations && !_oblivious ? "?" : string.Empty;

    /// <summary>
    /// Writing the private implementation: its declarations are nullability-oblivious, so no <c>?</c> is written. One
    /// core serves every nullability spelling of a type, since <c>List&lt;string&gt;</c> and <c>List&lt;string?&gt;</c> are
    /// one runtime type, and C# checks the nested nullability of a generic or tuple argument at every call (CS8620); an
    /// oblivious parameter accepts every spelling. Bodies keep full flow analysis.
    /// </summary>
    private bool _oblivious;

    private const string ObliviousDirective = "#nullable disable annotations";

    /// <summary>Starts the private region of a file once: its declarations are oblivious from here on.</summary>
    private void EnterPrivate(OpenFile file)
    {
        _oblivious = true;
        if (file.PrivateRegion || !Annotations)
            return;

        file.Body.Line(ObliviousDirective);
        file.PrivateRegion = true;
    }

    private string Param(TypeModel type) => type.IsValueType ? type.GlobalName : type.GlobalName + Q();

    /// <summary>
    /// Returns csharp-safe identifier for a name (@ prefixed if it is a keyword).
    /// </summary>
    private static string Identifier(string name) => Analysis.Naming.Identifier(name);

    /// <summary>Whether we are emitting a context that uses the Tree cycle handling</summary>
    private bool IsTree => _model.Options.IsTree;

    /// <summary>
    /// The comparison state a core that reaches a cycle takes: the pair table under Graph and Path, the nesting depth
    /// under Tree. Everything the model records as needing state needs depth instead under Tree.
    /// </summary>
    private string StateParam(TypeModel type) => !type.NeedsState ? string.Empty : StateParamAlways;

    private string StateArg(TypeModel type) => !type.NeedsState ? string.Empty : StateArgAlways;

    /// <summary>The state parameter for a core that has one whatever its type says: a guarded boxed adapter, <c>EqualsExact_T</c>.</summary>
    private string StateParamAlways => IsTree ? ", int depth" : $", ref {KnownTypes.DeqState} state";

    private string StateArgAlways => IsTree ? ", depth" : ", ref state";

    /// <summary>Under Tree a hash core that reaches a cycle carries the depth too; under Graph and Path hashing needs no state.</summary>
    private string HashDepthParam(TypeModel type) => IsTree && type.NeedsState ? ", int depth" : string.Empty;

    private string HashDepthArg(TypeModel type) => IsTree && type.NeedsState ? ", depth" : string.Empty;

    /// <summary>
    /// The Tree guard in a hash core: the same guarded types as equality, since every cycle of the hash call graph passes
    /// through the same cores, so hashing a cycle the traversal enters throws where comparing it would.
    /// </summary>
    private void EmitHashGuard(TypeModel type)
    {
        if (IsTree && type.IsGuarded)
            EmitDepthGuard(type);
    }

    /// <summary>The Tree guard: one more level, a throw past MaxDepth, and a stack check, since MaxDepth bounds cycles, not the stack.</summary>
    private void EmitDepthGuard(TypeModel type)
    {
        _w.If("++depth > MaxDepth", $"{KnownTypes.DeqHelpers}.ThrowDepthExceeded(typeof({type.GlobalName.TrimEnd('?')}), MaxDepth);");
        _w.Line($"{KnownTypes.GlobalRuntimeHelpers}.EnsureSufficientExecutionStack();");
    }

    /// <summary>Call <see cref="object.ReferenceEquals"/></summary>
    private static string RefEq(string x, string y) => $"{KnownTypes.GlobalObject}.ReferenceEquals({x}, {y})";

    // ----- hash streams -------------------------------------------------------------------------------------------------

    /// <summary>A count as a hash: the shallow hash of a collection is its count, 1 when empty.</summary>
    private static string CountHash(string count) => $"({count} == 0 ? 1 : {count})";

    /// <summary>
    /// One word of a member, product or entry hash stream: an <c>int</c> expression, or a <c>ulong</c> expression when
    /// <paramref name="Wide"/>. A leaf of 64 bits is one wide word and a 16-byte leaf two, read at their own width.
    /// </summary>
    private readonly record struct HashWord(string Expression, bool Wide, bool IsString = false)
    {
        public static HashWord Narrow(string expression) => new(expression, false);

        public static HashWord Of64(string expression) => new(expression, true);

        /// <summary>The 32-bit hash word of a value of <paramref name="type"/>, marked when it is a string's hash.</summary>
        public static HashWord Of(TypeModel type, string expression) =>
            new(expression, false, type is { Kind: TypeKind.Leaf, LeafRule: LeafRule.String });
    }

    /// <summary>
    /// One <c>Combine64</c> stream over the words, nested above the arity cap. The stream takes 64-bit words, so two
    /// 32-bit words travel as one: each is paired with the next 32-bit word of the stream, and an odd one out is widened.
    /// </summary>
    private static string Combine(List<HashWord> words)
    {
        if (words.Count == 0)
            return "1";

        var inputs = Pack(words);
        while (inputs.Count > MaxCombineArity)
        {
            // One round of grouping: each group of at most MaxCombineArity inputs becomes a nested call, whose 32-bit
            // results pair up in turn.
            var nested = new List<HashWord>(capacity: inputs.Count / MaxCombineArity + 1);
            for (var i = 0; i < inputs.Count; i += MaxCombineArity)
            {
                var group = inputs.GetRange(i, Math.Min(MaxCombineArity, inputs.Count - i));
                nested.Add(HashWord.Narrow(ItemList($"{KnownTypes.DeqHashCode}.Combine64(", group, ",", ")")));
            }

            inputs = Pack(nested);
        }

        return ItemList($"{KnownTypes.DeqHashCode}.Combine64(", inputs, ",", ")");
    }

    /// <summary>The 64-bit words of a stream, as expressions: wide words as they are, 32-bit words two to a word.</summary>
    private static List<string> Pack(List<HashWord> words)
    {
        var packed = new List<string>(words.Count);
        var pending = -1;   // the index in `packed` of a 32-bit word still waiting for its partner
        string? first = null;
        foreach (var word in words)
        {
            if (word.Wide)
            {
                packed.Add(word.Expression);
            }
            else if (first is null)
            {
                first = word.Expression;
                pending = packed.Count;
                packed.Add(string.Empty);
            }
            else
            {
                packed[pending] = $"{KnownTypes.DeqHashCode}.Pack({first}, {word.Expression})";
                first = null;
            }
        }

        if (first is not null)
            packed[pending] = $"{KnownTypes.DeqHashCode}.Pack({first})";

        return packed;
    }

    private void EmitPredicates<T>(IEnumerable<T> items, Func<T, string> selector, bool terminalReturnTrue) => 
        EmitPredicates(items.Select(selector).ToList(), terminalReturnTrue);
    
    /// <summary>
    /// Emits a predicate chain as chunks of at most MaxBinaryExpressionArity,
    /// returning false on the first failed chunk.
    /// </summary>
    private void EmitPredicates(List<string> predicates, bool terminalReturnTrue)
    {
        var arity = _model.Options.MaxBinaryExpressionArity;
        if (predicates.Count == 0)
        {
            if (terminalReturnTrue)
                _w.Return("true");

            return;
        }

        if (predicates.Count <= arity && terminalReturnTrue)
        {
            // Several predicates start on the line after "return" (or after the arrow), 
            // since a single one is the only case that fits beside it.
            _w.Return(ItemList(string.Empty, predicates, " &&", string.Empty));
            return;
        }

        for (var i = 0; i < predicates.Count; i += arity)
        {
            var chunk = predicates.GetRange(i, Math.Min(arity, predicates.Count - i));
            _w.If(ItemList("!(", chunk, " &&", ")"), "return false;");
        }

        if (terminalReturnTrue)
            _w.Return("true");
    }

    // ----- member reads ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// The expression that reads a member from a receiver of the declaring type;
    /// <paramref name="inReceiver"/> when the receiver is an in parameter.
    /// </summary>
    private static string Read(MemberModel member, string receiver, bool inReceiver)
    {
        switch (member.Access)
        {
            case MemberAccess.Direct:
                return $"{receiver}.{Identifier(member.FieldMetadataName)}";

            case MemberAccess.Getter:
                return $"{receiver}.{Identifier(member.Name)}";
            
            case MemberAccess.UnsafeAccessor:
                var accessor = member.GenericAccessor 
                    ? $"{member.GenericHolderName}{member.GenericTypeArguments}.{member.AccessorName}"
                    : member.AccessorName;
                return member.DeclaringTypeIsValueType
                    ? $"{accessor}(ref {WritableReceiver(receiver, inReceiver)})"
                    : $"{accessor}({receiver})";

            case MemberAccess.Delegate:
            default:
                return member.DeclaringTypeIsValueType
                    ? $"{GeneratedNames.Accessors(member.DeclaringTypeShortName)}.{member.AccessorName}(ref {WritableReceiver(receiver, inReceiver)})"
                    : $"{GeneratedNames.Accessors(member.DeclaringTypeShortName)}.{member.AccessorName}({receiver})";
        }
    }

    /// <summary>
    /// The payload of a nullable whose <c>HasValue</c> has already been checked. A struct or decimal payload is reached by
    /// reference through the runtime's <c>Nullable.GetValueRefOrDefaultRef</c> where it exists (.NET 7 and later), so a
    /// nullable read in place is also compared in place; everything else is the copy <c>GetValueOrDefault()</c> returns.
    /// No <c>in</c> at the call site: a getter's value then binds through a temporary, and the header suppresses the
    /// warnings the <c>ref readonly</c> parameter raises for either argument.
    /// </summary>
    private string NullablePayload(TypeModel payload, string nullable, bool reference) =>
        _model.Capabilities.HasNullableGetValueRefOrDefaultRef && 
        (reference || IsIdentifier(nullable)) &&
        (payload.Kind == TypeKind.Struct || payload.LeafRule == LeafRule.Decimal)
            ? $"global::System.Nullable.GetValueRefOrDefaultRef(in {nullable})"
            : $"{nullable}.GetValueOrDefault()";

    /// <summary>A parameter or local: a variable that <c>in</c> can pass by reference.</summary>
    private static bool IsIdentifier(string expression) =>
        expression.Length > 0 &&
        (char.IsLetter(expression[0]) || expression[0] == '_') && 
        expression.All(c => char.IsLetterOrDigit(c) || c == '_');

    private static string WritableReceiver(string receiver, bool inReceiver) =>
        inReceiver ? $"global::System.Runtime.CompilerServices.Unsafe.AsRef(in {receiver})" : receiver;

    // ----- equality expressions ---------------------------------------------------------------------------------------------

    /// <summary>
    /// A boolean expression comparing two values of <paramref name="type"/>; state is passed when the type needs it.
    /// </summary>
    /// <param name="type">The type of the values being compared.</param>
    /// <param name="x">The first value to compare.</param>
    /// <param name="y">The second value to compare.</param>
    /// <param name="references">
    /// Whether the operands are variables, a field read directly or through an accessor,
    /// so a nullable's payload can be reached by reference; a getter's result is a value and is copied instead.
    /// </param>
    private string Eq(TypeModel type, string x, string y, bool references = false)
    {
        switch (type.Kind)
        {
            case TypeKind.Leaf:
                return LeafEq(type, x, y);
            
            case TypeKind.Nullable:
                var payload = Type(type.PayloadTypeId);
                return $"({x}.HasValue == {y}.HasValue && (!{x}.HasValue || {Eq(payload, NullablePayload(payload, x, references), NullablePayload(payload, y, references))}))";
            
            case TypeKind.Struct:
                if (type.InlineAsSmallStruct)
                {
                    var predicates = type.Members.Select(m => Eq(Type(m.TypeId), Read(m, x, false), Read(m, y, false))).ToList();
                    return predicates.Count == 0 ? "true" : ItemList("(", predicates, " &&", ")");
                }

                // An `in` parameter binds by reference without the keyword at the call site; writing `in` would require a
                // variable, and arguments such as `e.Value` or `GetValueOrDefault()` are not (CS8156).
                return $"{GeneratedNames.Equals(type.ShortName)}({x}, {y}{StateArg(type)})";
            
            default:
                return $"{GeneratedNames.Equals(type.ShortName)}({x}, {y}{StateArg(type)})";
        }
    }

    private string LeafEq(TypeModel type, string x, string y)
    {
        switch (type.LeafRule)
        {
            case LeafRule.Primitive:
            case LeafRule.WideInteger:
            case LeafRule.Guid:
                return $"{x} == {y}";
            
            case LeafRule.Enum:
                return $"({type.EnumUnderlyingGlobalName}){x} == ({type.EnumUnderlyingGlobalName}){y}";
            
                        case LeafRule.String:
                return $"{x} == {y}";
            
            case LeafRule.Single:
                return $"{FloatBits(x)} == {FloatBits(y)}";

            case LeafRule.Double:
                return $"{DoubleBits(x)} == {DoubleBits(y)}";

            case LeafRule.Half:
                return $"{HalfBits(x)} == {HalfBits(y)}";
            
            case LeafRule.Decimal:
                return $"{KnownTypes.DeqHelpers}.DecimalEquals({x}, {y})";
            
            case LeafRule.DateTime:
                return $"{KnownTypes.DeqHelpers}.DateTimeBits({x}) == {KnownTypes.DeqHelpers}.DateTimeBits({y})";
            
            case LeafRule.DateTimeOffset:
                // The stored instant and the offset, which identify the same value as the clock time and the offset do.
                // Ticks is computed and validated from the instant on every read; UtcTicks is the field. The offset is
                // whole minutes, read as such where the runtime exposes them (.NET 8) rather than built into a TimeSpan.
                return _model.Capabilities.HasTotalOffsetMinutes
                    ? $"({x}.UtcTicks == {y}.UtcTicks && {x}.TotalOffsetMinutes == {y}.TotalOffsetMinutes)"
                    : $"({x}.UtcTicks == {y}.UtcTicks && {x}.Offset == {y}.Offset)";
            
            case LeafRule.FloatAggregate:
                // Matrix4x4 is sixteen of these; a component is as much a member as a property is.
                return ItemList("(", type.AggregateComponents.Select(c => c.IsDouble
                    ? $"{DoubleBits($"{x}.{c.Expression}")} == {DoubleBits($"{y}.{c.Expression}")}"
                    : $"{FloatBits($"{x}.{c.Expression}")} == {FloatBits($"{y}.{c.Expression}")}").ToList(), " &&", ")");
            
            case LeafRule.Uri:
                return RefLeaf(x, y, 
                    $"(string.Equals({x}.OriginalString, {y}.OriginalString, {KnownTypes.GlobalStringComparison}.Ordinal) && {x}.IsAbsoluteUri == {y}.IsAbsoluteUri)");
            
            case LeafRule.Regex:
                return RefEq(x, y);
            
            case LeafRule.Custom:
                return CustomEq(type, x, y);
            
            case LeafRule.UserSimple:
            case LeafRule.Default:
            default:
                return type.IsValueType ? DefaultEq(type, x, y) : RefLeaf(x, y, DefaultEq(type, x, y));
        }
    }

    /// <summary>
    /// The default-equality rule for two non-null operands of the exact static type.
    /// A type implementing <c>IEquatable{Self}</c> is called directly:
    /// <c>x.Equals(y)</c> when that implementation is a public method on a struct or sealed class, otherwise through the constrained framework shim.
    /// Everything else, including a derived type that only inherits <c>IEquatable{Base}</c>, keeps <c>EqualityComparer{T}.Default</c>.
    /// Both direct forms are what the default comparer does for such a type after its null checks.
    /// Every operand builder yields a primary expression, a cast arriving already parenthesised, so <c>x</c> takes the call as it is.
    /// </summary>
    private static string DefaultEq(TypeModel type, string x, string y)
    {
        if (!type.ImplementsIEquatable)
            return $"{KnownTypes.GlobalEqualityComparer}<{type.GlobalName}>.Default.Equals({x}, {y})";

        return type is { HasPublicEquatableEquals: true, IsSealed: true }
            ? $"{x}.Equals({y})"
            : $"{KnownTypes.DeqHelpers}.EquatableEquals<{type.GlobalName}>({x}, {y})";
    }

    private static string RefLeaf(string x, string y, string rule) => 
        $"({RefEq(x, y)} || (!({x} is null) && !({y} is null) && {rule}))";

    // ----- bit blocks -----------------------------------------------------------------------------------------------------
    //
    // A sequence of bit-block elements is one block of bytes: it compares with the runtime's vectorized memory compare
    // and hashes with seeded XxHash3. The hash of such a sequence is defined that way for every container shape of its
    // declared type, so every path of a core that hashes one goes through the block helpers. A bit-block struct is one
    // only when the runtime lays it out without padding, which a flag computed once per process confirms; the flag is a
    // constant for the process, so the paths it selects never mix.

    /// <summary>True when sequences of <paramref name="element"/> take the byte paths.</summary>
    private bool BlockElement(TypeModel element) => _model.Capabilities.BitBlocks && element.IsBitBlock;

    /// <summary>The flag a struct's byte paths depend on, or null for a leaf, which needs none.</summary>
    private string? BlockGuard(TypeModel element)
    {
        if (element.BitBlockChecks.Count == 0)
            return null;

        _blockGuards.Add(element.Id);
        return $"{GeneratedNames.IsBitBlock(element.ShortName)}";
    }

    /// <summary>
    /// Emits <paramref name="body"/>, the byte path of a hash or comparison, ahead of the per-element path. Returns true
    /// when the byte path is unconditional and nothing after it may be emitted; a struct's path runs under its flag and
    /// falls through to the per-element path when the flag is false.
    /// </summary>
    private bool EmitBlockPath(TypeModel element, Action body)
    {
        var guard = BlockGuard(element);
        if (guard is null)
        {
            body();
            return true;
        }

        using (_w.If(guard))
            body();

        return false;
    }

    /// <summary>One flag per bit-block struct some path reads: the runtime size of it and of every struct nested in it.</summary>
    private void EmitBlockGuards()
    {
        foreach (var id in _blockGuards)
        {
            var type = Type(id);
            var checks = type.BitBlockChecks.Select(c => $"{KnownTypes.DeqBlocks}.HasSize<{c.GlobalName}>({c.Size})");
            _w.Line($"private static readonly bool {GeneratedNames.IsBitBlock(type.ShortName)} = {string.Join(" && ", checks)};");
        }

        if (_blockGuards.Count > 0)
            _w.Line();
    }

    /// <summary>
    /// The block-hash helper call over <paramref name="argument"/>: <c>HashBlock</c>, <c>HashReadOnlyList</c>, <c>HashList</c> or <c>HashEnumerable</c>.
    /// </summary>
    private static string BlockHash(string helper, TypeModel element, string argument) =>
        $"{KnownTypes.DeqBlocks}.{helper}<{element.GlobalName}>({argument})";

    /// <summary>
    /// The byte path of an interface-typed sequence's hash: an immutable array through its span, anything else through
    /// the helper for its interface, which takes an array's or a list's span itself and copies everything else.
    /// </summary>
    private void EmitInterfaceBlockHash(TypeModel element, string iface)
    {
        if (_model.Capabilities.HasImmutableArray)
        {
            var immutable = $"global::System.Collections.Immutable.ImmutableArray<{element.GlobalName}>";
            // Named apart from the per-element path's local, which a struct's guarded byte path sits in front of.
            if (ImmutableSpans)
                _w.If($"o is {immutable} ib", $"return ib.IsDefault ? 0 : {BlockHash("HashBlock", element, "ib.AsSpan()")};");
            else
                _w.If($"o is {immutable} ib && ib.IsDefault", "return 0;");
        }

        const string generic = "global::System.Collections.Generic.";
        if (iface.StartsWith($"{generic}IReadOnlyList<", StringComparison.Ordinal))
            _w.Return(BlockHash("HashReadOnlyList", element, $"({iface})o"));
        else if (iface.StartsWith($"{generic}IList<", StringComparison.Ordinal))
            _w.Return(BlockHash("HashList", element, $"({iface})o"));
        else
            _w.Return(BlockHash("HashEnumerable", element, $"({generic}IEnumerable<{element.GlobalName}>)o"));
    }

    // The storage bits of a floating-point value, through the framework shims that pick the fastest reinterpretation
    // each asset has. Never a numeric conversion: NaN payloads and the sign of zero stay distinct.

    private static string FloatBits(string value) => $"{KnownTypes.DeqHelpers}.FloatBits({value})";

    private static string DoubleBits(string value) => $"{KnownTypes.DeqHelpers}.DoubleBits({value})";

    /// <summary>
    /// .NET 5 has <c>Half</c> but no <c>BitConverter</c> method for it, so there the value is reinterpreted through
    /// <c>Unsafe</c>, which is in-box wherever <c>Half</c> is; <c>AsRef</c> takes it by <c>in</c>, which accepts any
    /// expression. Generated code does this itself rather than through a framework helper, so it depends on no
    /// framework member that a mismatched package could lack.
    /// </summary>
    private string HalfBits(string value) => _model.Capabilities.HasBitConverterHalfBits
        ? $"global::System.BitConverter.HalfToUInt16Bits({value})"
        : $"global::System.Runtime.CompilerServices.Unsafe.As<global::System.Half, ushort>(ref global::System.Runtime.CompilerServices.Unsafe.AsRef({value}))";

    /// <summary>The four bytes of a float as a narrow hash word.</summary>
    private static string FloatWord(string value) => $"unchecked((int){FloatBits(value)})";

    /// <summary>
    /// A call on a custom comparer's instance. A registration for <c>S?</c> serving <c>S</c> gets each operand as <c>S?</c>.
    /// </summary>
    private string CustomCall(TypeModel type, string method, params string[] operands)
    {
        var arguments = type.CustomWrapsNullable
            ? operands.Select(o => $"(global::System.Nullable<{type.GlobalName}>){o}")
            : operands;
        return $"{_model.CustomComparers[type.CustomComparerIndex].HolderName}.Value.{method}({string.Join(", ", arguments)})";
    }

    /// <summary>
    /// Whether a custom comparer's call needs no null rule around it: the comparer handles nulls itself, the type has no
    /// null, or the registration is for <c>S?</c> and takes the value as is.
    /// </summary>
    private bool CustomTakesOperandsAsIs(TypeModel type) =>
        type.CustomWrapsNullable || _model.CustomComparers[type.CustomComparerIndex].HandleNulls || (type.IsValueType && !IsNullableName(type));

    private string CustomEq(TypeModel type, string x, string y)
    {
        var call = CustomCall(type, "Equals", x, y);
        if (CustomTakesOperandsAsIs(type))
            return call;

        return type.IsValueType
            ? $"({x}.HasValue == {y}.HasValue && (!{x}.HasValue || {call}))"
            : RefLeaf(x, y, call);
    }

    private static bool IsNullableName(TypeModel type) => type.GlobalName.EndsWith("?", StringComparison.Ordinal);

    // ----- hash expressions ------------------------------------------------------------------------------------------------

    /// <summary>The hash of a value reached through an edge; null means the edge is omitted at this level.</summary>
    private string? HashOrOmit(TypeModel type, string value, int level, bool sameScc, bool reference = false)
    {
        switch (type.Kind)
        {
            case TypeKind.Leaf:
                return LeafHash(type, value);

            case TypeKind.Nullable:
                var payload = HashOrOmit(Type(type.PayloadTypeId), NullablePayload(Type(type.PayloadTypeId), value, reference), level, sameScc);
                return payload is { } p ? $"({value}.HasValue ? {p} : 0)" : null;

            case TypeKind.Struct:
                if (type.InlineAsSmallStruct)
                {
                    // In expression context: a 64-bit leaf is still one word of the struct's stream, and so are the two
                    // words of a 16-byte leaf that is a field, read in place; one behind a getter, which would need a
                    // local to be read once, contributes its own seeded hash.
                    var words = new List<HashWord>(type.Members.Count);
                    foreach (var m in type.Members)
                    {
                        var leaf = Type(m.TypeId);
                        var read = Read(m, value, false);
                        if (Bits64Of(leaf, read) is { } bits)
                            words.Add(HashWord.Of64(bits));
                        else if (m.Access == MemberAccess.Direct && leaf.LeafRule is LeafRule.Guid or LeafRule.Decimal)
                            Bits128(read, leaf.LeafRule == LeafRule.Guid ? "Guid" : "Decimal", words);
                        else
                            words.Add(HashWord.Of(leaf, LeafHash(leaf, read)));
                    }

                    return Combine(words);
                }

                break;
        }

        // An edge that leaves the component calls the full hash. Inside it, a structural edge keeps the caller's level
        // and a payload edge steps one level down, and is left out entirely at level 0.
        if (!sameScc)
            return $"{HashName(type, 1)}({value}{HashDepthArg(type)})";

        if (IsContainerOrProduct(type))
            return $"{HashName(type, level)}({value}{HashDepthArg(type)})";

        return level == 0 ? null : $"{HashName(type, level - 1)}({value}{HashDepthArg(type)})";
    }

    /// <summary>
    /// The hash core of <paramref name="type"/> at <paramref name="level"/>: <c>GetHashCode_T</c> at level 1, the public
    /// one; <c>ShallowHashCode_T</c> at level 0; <c>MatchHashCode_T_L{n}</c> for the deeper levels the matching
    /// fingerprint uses. A type without levels has only the first.
    /// </summary>
    private static string HashName(TypeModel type, int level) =>
        GeneratedNames.Hash(type.ShortName, type.HasShallowHash ? level : 1);

    /// <summary>The members-only hash of a class at <paramref name="level"/>, which dispatch calls after it has tested the runtime type.</summary>
    private static string MembersHashName(TypeModel type, int level) => GeneratedNames.MembersHash(type.ShortName, level);

    /// <summary>The levels a type's hash cores exist at: 1, then 0 for a cyclic type, then 2..k where the fingerprint reaches.</summary>
    private static IEnumerable<int> HashLevels(TypeModel type)
    {
        yield return 1;
        if (!type.HasShallowHash)
            yield break;

        yield return 0;
        for (var level = 2; level <= type.MatchHashLevels; level++)
            yield return level;
    }

    /// <summary>The levels above 1 a type's hash cores exist at, for the containers whose deeper cores are a plain walk.</summary>
    private static IEnumerable<int> MatchLevels(TypeModel type) => HashLevels(type).Where(l => l > 1);

    /// <summary>
    /// The fingerprint of one set element, dictionary key or dictionary value for unordered matching: the level-k hash,
    /// which follows payload edges k deep into a cycle where the public hash follows one. An acyclic type's full hash
    /// already sees everything.
    /// </summary>
    private string FingerprintWord(TypeModel type, string value)
    {
        if (type.Kind == TypeKind.Nullable)
        {
            var payload = FingerprintWord(Type(type.PayloadTypeId), $"{value}.GetValueOrDefault()");
            return $"({value}.HasValue ? {payload} : 0)";
        }

        if (type is { HasShallowHash: true, MatchHashLevels: > 1 })
            return $"{HashName(type, type.MatchHashLevels)}({value}{HashDepthArg(type)})";

        return HashOrOmit(type, value, 1, sameScc: false) ?? "0";
    }

    /// <summary>The hash of a value reached through an edge as a word of the stream's type; <c>0</c> when the edge is omitted.</summary>
    private string HashWordExpr(TypeModel type, string value, int level, bool sameScc) =>
        HashOrOmit(type, value, level, sameScc) ?? "0";

    /// <summary>
    /// The words a member contributes to its owner's hash stream, in statement context. A leaf of 64 bits is one wide
    /// word; a 16-byte leaf is read once into a local named <paramref name="local"/>, or in place when it is reached by
    /// reference, and contributes two, so the owner mixes them into one seeded stream instead of finishing a nested hash
    /// per member; an inlined struct contributes its members' words. Everything else contributes the single 32-bit word
    /// of its own hash, or nothing when the level omits it.
    /// </summary>
    private void HashWords(TypeModel type, string value, int level, bool sameScc, string local, List<HashWord> words, bool reference = false)
    {
        switch (type.Kind)
        {
            case TypeKind.Leaf when WideLeafWords(type, value, local, words, reference):
                return;

            case TypeKind.Struct when type.InlineAsSmallStruct:
                var k = 0;
                foreach (var member in type.Members)
                    HashWords(Type(member.TypeId), Read(member, value, false), level, sameScc, $"{local}_{k++}", words);

                return;
        }

        var single = HashOrOmit(type, value, level, sameScc, reference);
        if (single != null)
            words.Add(HashWord.Of(type, single));
    }

    /// <summary>
    /// The 64 storage bits of a leaf that is exactly one wide word, as a <c>ulong</c> expression that reads
    /// <paramref name="value"/> once: always the storage bits and never a numeric conversion. Null for any other leaf.
    /// </summary>
    private static string? Bits64Of(TypeModel type, string value)
    {
        // ReSharper disable once SwitchStatementHandlesSomeKnownEnumValuesWithDefault
        switch (type.LeafRule)
        {
            case LeafRule.WideInteger when type.IntegerWidth != 16:
            case LeafRule.Enum when type.IntegerWidth == 8:
                // nint and nuint widen to 64 bits, which keeps every bit of the native word.
                return type.IntegerUnsigned ? $"(ulong){value}" : $"unchecked((ulong)(long){value})";

            case LeafRule.Double:
                return DoubleBits(value);

            case LeafRule.DateTime:
                return $"{KnownTypes.DeqHelpers}.DateTimeBits({value})";

            default:
                return null;
        }
    }

    /// <summary>
    /// Appends the 64-bit words of a wide leaf: always the storage bits and never a numeric conversion. A leaf of one
    /// word is read where it stands. A 16-byte leaf or a <c>DateTimeOffset</c> is read into <paramref name="local"/> first,
    /// so its two words come from one read, unless it is reached by <paramref name="reference"/> (a field, or an
    /// accessor's <c>ref</c>): then both words are read in place and no copy stands between the storage and the stream.
    /// False when the leaf is not wide.
    /// </summary>
    private bool WideLeafWords(TypeModel type, string value, string local, List<HashWord> words, bool reference = false)
    {
        if (Bits64Of(type, value) is { } bits)
        {
            words.Add(HashWord.Of64(bits));
            return true;
        }

        // ReSharper disable once SwitchStatementHandlesSomeKnownEnumValuesWithDefault
        switch (type.LeafRule)
        {
            case LeafRule.DateTimeOffset:
                if (!reference)
                    _w.Local($"global::System.DateTimeOffset {local} = {value};");
                var dto = reference ? value : local;
                words.Add(HashWord.Of64($"unchecked((ulong){dto}.UtcTicks)"));
                words.Add(HashWord.Of64($"unchecked((ulong){dto}.Offset.Ticks)"));
                return true;

            case LeafRule.Guid:
                if (reference)
                {
                    Bits128(value, "Guid", words);
                    return true;
                }

                _w.Local($"global::System.Guid {local} = {value};");
                Bits128(local, "Guid", words);
                return true;

            case LeafRule.Decimal:
                if (reference)
                {
                    Bits128(value, "Decimal", words);
                    return true;
                }

                _w.Local($"decimal {local} = {value};");
                Bits128(local, "Decimal", words);
                return true;

            case LeafRule.FloatAggregate:
                _w.Local($"{type.GlobalName} {local} = {value};");
                var k = 0;
                foreach (var component in type.AggregateComponents)
                {
                    words.Add(component.IsDouble
                        ? HashWord.Of64(DoubleBits($"{local}.{component.Expression}"))
                        : HashWord.Narrow(FloatWord($"{local}.{component.Expression}")));

                    k++;
                }

                return true;

            default:
                return false;
        }
    }

    /// <summary>A 16-byte leaf in a variable: its two 64-bit words, through the helper reader named <paramref name="prefix"/>.</summary>
    private static void Bits128(string variable, string prefix, List<HashWord> words)
    {
        for (var i = 0; i < 2; i++)
            words.Add(HashWord.Of64($"{KnownTypes.DeqHelpers}.{prefix}Bits({variable}, {i})"));
    }

    /// <summary>The ops struct a container's span hash goes through: a shallow one when its element is in its own cycle.</summary>
    private static string OpsName(TypeModel container) =>
        container.ElementIsSameScc ? $"{GeneratedNames.ShallowOps(container.ShortName)}" : $"{GeneratedNames.Ops(container.ShortName)}";

    /// <summary>The hash words of <paramref name="members"/> read from <c>o</c>, a delegate read of a value hoisted into a local first.</summary>
    private List<HashWord> MemberHashWords(IEnumerable<MemberModel> members, int level, bool inReceiver)
    {
        var words = new List<HashWord>();
        foreach (var member in members)
            HashWords(Type(member.TypeId), HoistedRead(member, "o", inReceiver, "O"), level, member.IsSameScc, $"w{member.DeclarationOrder}", words, IsReference(member));

        return words;
    }

    /// <summary>The count a sequence advertises through <c>ICollection&lt;T&gt;</c> or <c>IReadOnlyCollection&lt;T&gt;</c>, or -1.</summary>
    private static string AdvertisedCount(string operand, TypeModel element, string collection, string readOnly) =>
        $"{operand} is global::System.Collections.Generic.ICollection<{element.GlobalName}> {collection} ? {collection}.Count : " +
        $"({operand} is global::System.Collections.Generic.IReadOnlyCollection<{element.GlobalName}> {readOnly} ? {readOnly}.Count : -1)";

    private static bool IsContainerOrProduct(TypeModel type) => type.Kind.IsContainer() || type.Kind.IsProduct();

    /// <summary>The 32-bit hash of a leaf: the rule of the documented representation, never a numeric conversion.</summary>
    private string LeafHash(TypeModel type, string value)
    {
        switch (type.LeafRule)
        {
            case LeafRule.Primitive:
                return PrimitiveHash(type, value);
            case LeafRule.WideInteger:
                if (type.IntegerWidth == 0)   // nint and nuint widen to 64 bits, which keeps every bit of the native word
                    return type.IntegerUnsigned
                        ? $"{KnownTypes.DeqHashCode}.Hash((ulong){value})"
                        : $"{KnownTypes.DeqHashCode}.Hash((long){value})";

                if (type.IntegerWidth == 16 && !_model.Capabilities.HasFrameworkHash128)
                    // The resolved framework asset predates Int128: both 64-bit halves as the two words of one stream.
                    return $"{KnownTypes.DeqHashCode}.Combine64(unchecked((ulong){value}), unchecked((ulong)({value} >> 64)))";

                return $"{KnownTypes.DeqHashCode}.Hash({value})";

            case LeafRule.Guid:
                return $"{KnownTypes.DeqHashCode}.Hash({value})";

            case LeafRule.Enum:
                return type.IntegerWidth switch
                {
                    8 => type.IntegerUnsigned ? $"{KnownTypes.DeqHashCode}.Hash((ulong){value})" : $"{KnownTypes.DeqHashCode}.Hash((long){value})",
                    4 => type.IntegerUnsigned ? $"unchecked((int)(uint){value})" : $"(int){value}",
                    _ => $"(int)({type.EnumUnderlyingGlobalName}){value}",
                };

            case LeafRule.String:
                return $"{KnownTypes.DeqHashCode}.Hash({value})";

            case LeafRule.Single:
                return FloatWord(value);

            case LeafRule.Double:
                return $"{KnownTypes.DeqHashCode}.Hash({DoubleBits(value)})";

            case LeafRule.Half:
                return $"(int){HalfBits(value)}";

            case LeafRule.Decimal:
                return $"{KnownTypes.DeqHashCode}.Hash({value})";

            case LeafRule.DateTime:
                return $"{KnownTypes.DeqHashCode}.Hash({KnownTypes.DeqHelpers}.DateTimeBits({value}))";

            case LeafRule.DateTimeOffset:
                return $"{KnownTypes.DeqHashCode}.Combine64(unchecked((ulong){value}.UtcTicks), unchecked((ulong){value}.Offset.Ticks))";

            case LeafRule.FloatAggregate:
                return Combine(type.AggregateComponents.Select(c => c.IsDouble
                        ? HashWord.Of64(DoubleBits($"{value}.{c.Expression}"))
                        : HashWord.Narrow(FloatWord($"{value}.{c.Expression}"))).ToList());

            case LeafRule.Uri:
                return $"({value} is null ? 0 : {KnownTypes.DeqHashCode}.Combine64({KnownTypes.DeqHashCode}.Pack({KnownTypes.DeqHashCode}.Hash({value}.OriginalString), {value}.IsAbsoluteUri ? 1 : 0)))";

            case LeafRule.Regex:
                return $"{KnownTypes.GlobalRuntimeHelpers}.GetHashCode({value})";

            case LeafRule.Custom:
                return CustomHash(type, value);

            case LeafRule.UserSimple:
            case LeafRule.Default:
            default:
                return type.IsValueType
                    ? $"{value}.GetHashCode()"
                    : $"({value} is null ? 0 : {value}.GetHashCode())";
        }
    }

    private static string PrimitiveHash(TypeModel type, string value) =>
        type.GlobalName switch
        {
            "int" => value,
            "uint" => $"unchecked((int){value})",
            "bool" => $"({value} ? 1 : 0)",
            _ => $"(int){value}"
        };

    private string CustomHash(TypeModel type, string value)
    {
        var call = CustomCall(type, "GetHashCode", value);
        if (CustomTakesOperandsAsIs(type))
            return call;

        return type.IsValueType 
            ? $"({value}.HasValue ? {call} : 0)" 
            : $"({value} is null ? 0 : {call})";
    }

    // ----- wrappers -----------------------------------------------------------------------------------------------------

    /// <summary>A type's name for an XML documentation comment: no <c>global::</c>, and markup characters escaped.</summary>
    private static string DocName(TypeModel type) =>
        Display(type.GlobalName).Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private const string AggressiveInlining =
        "[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]";

    private void EmitWrapper(TypeModel type)
    {
        var name = $"{GeneratedNames.Comparer(type.ShortName)}";

        _w.Line($"/// <summary>Deep, by-value equality for <c>{DocName(type)}</c>.</summary>");
        // The comparer of an obsolete type is as obsolete as the type: a caller sees the same warning or error, and the
        // comparer's own members, an obsolete context, name the type without one.
        if (type.ObsoleteAttribute is { } obsolete)
            _w.Line(obsolete);

        _w.Line($"[global::System.CodeDom.Compiler.GeneratedCode(\"DeepEquals.SourceGenerator\", \"{GeneratorVersion}\")]");
        
        // A reference-type wrapper accepts null on both sides, so under nullable annotations it implements IEqualityComparer<T?>.
        using (_w.Block($"{type.Accessibility} sealed class {name} : {KnownTypes.GlobalIEqualityComparer}<{Param(type)}>"))
        {
            _w.Line("/// <summary>The comparer's single instance.</summary>");
            _w.Line($"public static readonly {name} Instance = new {name}();");
            _w.Line($"private {name}() {{ }}");
            _w.Line();
            
            // A struct is passed by value: unless the call inlines, the caller copies both operands to the stack and the
            // body reads them back, where a record's own Equals inlines and reads the fields in place. A stateful body
            // holds a try/finally the JIT does not inline, so only a stateless one asks.
            var inline = type is { IsValueType: true, NeedsState: false };

            // The comparer for object declares an instance Equals(object, object),
            // which hides the static one every class inherits from object; `new` states that this is meant.
            _w.Line("/// <inheritdoc/>");
            if (inline)
                _w.Line(AggressiveInlining);

            using (Method(type, $"public {(type.IsObject ? "new " : string.Empty)}bool Equals({Param(type)} x, {Param(type)} y)"))
            {
                // Only a closure with a cycle can recurse without bound, and only its Equals: the hash stops one payload
                // edge into a cycle, and an acyclic closure is as deep as its declarations. Every cycle also passes
                // through a guard, whose TryEnter checks the stack again at each turn.
                var body = WrapperEqualsBody(type);
                if (type.NeedsState && IsTree)
                {
                    _w.Line($"{KnownTypes.GlobalRuntimeHelpers}.EnsureSufficientExecutionStack();");
                    _w.Local("int depth = 0;");
                    _w.Return(body);
                }
                else if (type.NeedsState)
                {
                    _w.Line($"{KnownTypes.GlobalRuntimeHelpers}.EnsureSufficientExecutionStack();");
                    _w.Local($"{KnownTypes.DeqState} state = new {KnownTypes.DeqState}(MaxComparisonPairs);");
                    using (_w.TryFinally("state.Dispose();"))
                        _w.Return(body);
                }
                else
                {
                    _w.Return(body);
                }
            }
            
            _w.Line();
            _w.Line("/// <inheritdoc/>");
            if (inline)
                _w.Line(AggressiveInlining);

            using (Method(type, $"public int GetHashCode({Param(type)} o)"))
            {
                // Under Tree a hash walks the whole value, bounded by the same depth as equality.
                if (type.NeedsState && IsTree)
                    _w.Local("int depth = 0;");

                _w.Return(WrapperHashBody(type));
            }
        }
        _w.Line();
    }

    private string WrapperEqualsBody(TypeModel type) => Eq(type, "x", "y");

    private string WrapperHashBody(TypeModel type)
    {
        var hash = HashOrOmit(type, "o", 1, sameScc: false);
        return hash ?? "1";
    }

    // ----- cores per kind ----------------------------------------------------------------------------------------------------

    private void EmitCores(TypeModel type)
    {
        switch (type.Kind)
        {
            case TypeKind.Leaf:
            case TypeKind.Nullable:
                break;
            
            case TypeKind.Class:
                EmitClassCores(type);
                break;
            
            case TypeKind.Struct:
                EmitStructCores(type);
                break;
            
            case TypeKind.Dispatch:
                EmitDispatchCores(type);
                break;
            
            case TypeKind.Array:
            case TypeKind.List:
                EmitArrayOrListCores(type);
                break;
            
            case TypeKind.ListInterface:
                EmitListInterfaceCores(type);
                break;
            
            case TypeKind.EnumerableInterface:
                EmitEnumerableCores(type);
                break;
            
            case TypeKind.Set:
            case TypeKind.Dictionary:
                EmitUnorderedCores(type);
                break;
            
            case TypeKind.KeyValuePair:
            case TypeKind.ValueTuple:
            case TypeKind.Tuple:
                EmitProductCores(type);
                break;
            
            case TypeKind.Memory:
            case TypeKind.ImmutableArray:
            case TypeKind.ArraySegment:
                EmitValueSequenceCores(type);
                break;
            
            default:
                throw new NotSupportedException($"The {type.Kind} shape ({type.GlobalName}) is not implemented by this generator version yet.");
        }

        if (type.HasBoxedAdapter && type.Kind != TypeKind.Struct) 
            EmitBoxedAdapter(type);
    }

    /// <summary>
    /// The reference-valued guard boundary of a boxed value shape:
    /// guards on the original boxes, then unboxes into the value body.
    /// </summary>
    private void EmitBoxedAdapter(TypeModel type)
    {
        var unboxX = Unbox(type, "x");
        var unboxY = Unbox(type, "y");
        var stateParam = type.BoxedAdapterGuarded || type.NeedsState ? StateParamAlways : string.Empty;
        using (_w.Member($"private static bool {GeneratedNames.EqualsBoxed(type.ShortName)}(object x, object y{stateParam})"))
        {
            using (GuardScope(type, boxed: true))
                _w.Return($"{GeneratedNames.Equals(type.ShortName)}({unboxX}, {unboxY}{StateArg(type)})");
        }
        _w.Line();
    }

    /// <summary>Memory, ReadOnlyMemory, ImmutableArray and ArraySegment: value shapes whose represented sequence is compared in order.</summary>
    private void EmitValueSequenceCores(TypeModel type)
    {
        var element = Type(type.ElementTypeId);
        var p = type.GlobalName;
        // An immutable array needs AsSpan() as well as the span type; older immutable-collections releases lack it.
        var spans = type.Kind == TypeKind.ImmutableArray ? ImmutableSpans : _model.Capabilities.HasReadOnlySpan;
        var span = $"global::System.ReadOnlySpan<{element.GlobalName}>";

        using (_w.Member($"private static bool {GeneratedNames.Equals(type.ShortName)}({p} x, {p} y{StateParam(type)})"))
        {
            switch (type.Kind)
            {
                case TypeKind.Memory:
                    _w.If("x.Length != y.Length", "return false;");
                    _spanCores.Add(element.Id);
                    _w.Return($"{GeneratedNames.EqualsSpanOf(element.ShortName)}(x.Span, y.Span{StateArg(element)})");
                    break;
            
                case TypeKind.ImmutableArray:
                    _w.If("x.IsDefault || y.IsDefault", "return x.IsDefault && y.IsDefault;");
                    _w.If("x.Length != y.Length", "return false;");
                    if (spans)
                    {
                        _spanCores.Add(element.Id);
                        _w.Return($"{GeneratedNames.EqualsSpanOf(element.ShortName)}(x.AsSpan(), y.AsSpan(){StateArg(element)})");
                    }
                    else
                    {
                        _w.Local("int n = x.Length;");
                        using (_w.For("n")) _w.If($"!({Eq(element, "x[i]", "y[i]")})", "return false;");
                        _w.Return("true");
                    }
                
                    break;
            
                default:
                    _w.If("x.Count != y.Count", "return false;");
                    _w.If("x.Count == 0", "return true;");
                    if (spans)
                    {
                        _spanCores.Add(element.Id);
                        _w.Return($"{GeneratedNames.EqualsSpanOf(element.ShortName)}(({span})x, ({span})y{StateArg(element)})");
                    }
                    else
                    {
                        _w.Local("int n = x.Count;");
                        using (_w.For("n")) _w.If($"!({Eq(element, "x.Array![x.Offset + i]", "y.Array![y.Offset + i]").Replace("![", Annotations ? "![" : "[")})", "return false;");
                        _w.Return("true");
                    }

                    break;
            }

        }

        // Level 1 hash over the represented sequence; ImmutableArray default hashes to 0.
        using (_w.Member($"private static int {GeneratedNames.Hash(type.ShortName, 1)}({p} o{HashDepthParam(type)})"))
        {
            if (type.Kind == TypeKind.ImmutableArray)
                _w.If("o.IsDefault", "return 0;");

            var spanOf = type.Kind switch
            {
                TypeKind.Memory => "o.Span",
                TypeKind.ImmutableArray => "o.AsSpan()",
                _ => $"({span})o",
            };
            if (BlockElement(element) && EmitBlockPath(element, () => _w.Return(spans
                    ? BlockHash("HashBlock", element, spanOf)
                    : BlockHash("HashReadOnlyList", element, "o"))))
            {
            }
            else if (spans)
            {
                if (type.Kind == TypeKind.ArraySegment)
                    _w.If("o.Count == 0", "return 1;");
                EmitSpanHashReturn(type, element, spanOf);
            }
            else
            {
                EmitStreamingWalk(type, element, p, 1);
            }
        }

        if (type.HasShallowHash)
        {
            var count = type.Kind == TypeKind.ArraySegment ? "o.Count" : "o.Length";
            var guard = type.Kind == TypeKind.ImmutableArray ? "o.IsDefault ? 0 : " : string.Empty;
            _w.Arrow(
                $"private static int {GeneratedNames.Hash(type.ShortName, 0)}({p} o)",
                $"{guard}{CountHash(count)}");
        }

        EmitMatchSequenceHashes(type, element, p, p);

        EmitHashOps(type, element);

        _w.Line();
    }

    // ----- classes ------------------------------------------------------------------------------------------------------------

    private void EmitClassCores(TypeModel type)
    {
        var p = Param(type);
        var dispatch = !type.IsSealed;

        // Equals_T: the entry core.
        using (Method(type, $"private static bool {GeneratedNames.Equals(type.ShortName)}({p} x, {p} y{StateParam(type)})"))
        {
            if (dispatch)
            {
                EmitDispatchEqualsBody(type);
            }
            else if (type.TailMemberIndex >= 0)
            {
                if (IsTree)
                {
                    // Tree: one guard for the whole chain, so a long list keeps its depth flat, and Brent's detector on
                    // the left chain to stop a real cycle. A finite chain on either side ends the loop at its null.
                    EmitReferencePrelude();
                    if (type.IsGuarded)
                        EmitDepthGuard(type);

                    EmitBrentStart(type);
                }

                using (TailLoopScope(type))
                using (_w.While("true"))
                {
                    EmitReferencePrelude();
                    if (type.IsGuarded && !IsTree)
                        EmitTryEnter(type);

                    var predicates = type.Members
                        .Where((_, i) => i != type.TailMemberIndex)
                        .Select(t => MemberEq(t, type, "x", "y"))
                        .ToList();

                    EmitPredicates(predicates, false);

                    // After this node is compared, so a finite side that differs or ends first still decides.
                    if (IsTree)
                        EmitBrentStep(type, "x");

                    var tail = type.Members[type.TailMemberIndex];
                    _w.Local($"{type.GlobalName}{Q()} nextX = {Read(tail, "x", false)};");
                    _w.Local($"{type.GlobalName}{Q()} nextY = {Read(tail, "y", false)};");
                    _w.Line("x = nextX;");
                    _w.Line("y = nextY;");
                }
            }
            else
            {
                EmitReferencePrelude();
                using (GuardScope(type))
                    _w.Return($"{GeneratedNames.EqualsMembers(type.ShortName)}(x, y{StateArg(type)})");
            }

        }

        // EqualsMembers_T: the member chain, called from dispatch cores and from Equals_T.
        using (Method(type, $"private static bool {GeneratedNames.EqualsMembers(type.ShortName)}({type.GlobalName} x, {type.GlobalName} y{StateParam(type)})"))
            EmitPredicates(type.Members, m => MemberEq(m, type, "x", "y"), true);

        if (type.IsGuarded)
        {
            using (_w.Member($"private static bool {GeneratedNames.EqualsExact(type.ShortName)}({type.GlobalName} x, {type.GlobalName} y{StateParamAlways})"))
            {
                using (GuardScope(type))
                    _w.Return($"{GeneratedNames.EqualsMembers(type.ShortName)}(x, y{StateArgAlways})");
            }
        }

        // Hashes.
        if (dispatch)
        {
            foreach (var level in HashLevels(type))
                EmitDispatchHash(type, level);

            foreach (var level in HashLevels(type))
                EmitMembersHash(type, level, membersOnly: true);
        }
        else
        {
            foreach (var level in HashLevels(type))
                EmitMembersHash(type, level, membersOnly: false);
        }

        _w.Line();
    }

    private string MemberEq(MemberModel member, TypeModel owner, string x, string y)
    {
        var inReceiver = owner is { Kind: TypeKind.Struct, PassByValue: false };
        return Eq(
            Type(member.TypeId),
            HoistedRead(member, x, inReceiver, "X"),
            HoistedRead(member, y, inReceiver, "Y"),
            IsReference(member));
    }

    /// <summary>A member read that yields a variable: the field itself, or the reference an accessor returns.</summary>
    private static bool IsReference(MemberModel member) => member.Access is MemberAccess.Direct or MemberAccess.UnsafeAccessor;

    /// <summary>A delegate-accessor read of a struct or nullable member is evaluated once into a local; every other read is inline.</summary>
    private string HoistedRead(MemberModel member, string receiver, bool inReceiver, string suffix)
    {
        var type = Type(member.TypeId);
        var copies = 
            member.Access == MemberAccess.Delegate && 
            (type.Kind == TypeKind.Nullable || type.Kind == TypeKind.Struct || IsContainerOrProduct(type) && type.IsValueType);
        if (!copies)
            return Read(member, receiver, inReceiver);

        var local = $"h{member.DeclarationOrder}_{suffix}";
        _w.Local($"{Param(type)} {local} = {Read(member, receiver, inReceiver)};");
        return local;
    }

    /// <summary>
    /// GetHashCode_T / ShallowHashCode_T (null-checked entry) or
    /// HashMembers_T / ShallowHashMembers_T (members only, for dispatch).
    /// </summary>
    private void EmitMembersHash(TypeModel type, int level, bool membersOnly)
    {
        var name = membersOnly ? MembersHashName(type, level) : HashName(type, level);
        var inReceiver = type is { Kind: TypeKind.Struct, PassByValue: false };
        var param = type.Kind == TypeKind.Struct 
            ? inReceiver ? $"in {type.GlobalName} o" : $"{type.GlobalName} o" 
            : membersOnly ? $"{type.GlobalName} o" : $"{Param(type)} o";
        using (Method(type, $"private static int {name}({param}{HashDepthParam(type)})"))
        {
            if (!membersOnly && type.Kind == TypeKind.Class)
                _w.If("o is null", "return 0;");

            // A sealed class carries its guard in GetHashCode_T; an unsealed one in HashMembers_T, behind its dispatch.
            if (type.Kind == TypeKind.Class && (membersOnly || type.IsSealed))
                EmitHashGuard(type);

            if (IsTree && type.TailMemberIndex >= 0 && !membersOnly)
            {
                EmitTreeChainHash(type, inReceiver);
                return;
            }

            var inputs = MemberHashWords(type.Members, level, inReceiver);

            _w.Return(Combine(inputs));
        }
    }

    /// <summary>
    /// Under Tree the hash of a chain type walks the chain, since its tail no longer stops at a shallow level: one stream
    /// word per node, the combine of that node's other members, in a loop that keeps the depth flat and stops a real
    /// cycle with Brent's detector, as the comparison loop does. The node words are the definition, so equal chains hash
    /// alike whatever their length.
    /// </summary>
    private void EmitTreeChainHash(TypeModel type, bool inReceiver)
    {
        var tail = type.Members[type.TailMemberIndex];
        EmitBrentStart(type);
        _w.Local($"{KnownTypes.DeqHashCode}.Streaming h = default;");
        using (_w.While("true"))
        {
            var inputs = MemberHashWords(type.Members.Where((_, i) => i != type.TailMemberIndex), 1, inReceiver);

            _w.Line($"h.Add({Combine(inputs)});");
            EmitBrentStep(type, "o");
            _w.Local($"{type.GlobalName}{Q()} next = {Read(tail, "o", inReceiver)};");
            _w.If("next is null", "break;");
            _w.Line("o = next;");
        }

        _w.Return("h.ToHashCode()");
    }

    // ----- structs ------------------------------------------------------------------------------------------------------------

    private void EmitStructCores(TypeModel type)
    {
        var param = type.PassByValue ? $"{type.GlobalName}" : $"in {type.GlobalName}";
        using (Method(type, $"private static bool {GeneratedNames.Equals(type.ShortName)}({param} x, {param} y{StateParam(type)})"))
            EmitPredicates(type.Members, m => MemberEq(m, type, "x", "y"), true);

        if (type.HasBoxedAdapter) 
            EmitBoxedAdapter(type);

        foreach (var level in HashLevels(type))
            EmitMembersHash(type, level, membersOnly: false);

        _w.Line();
    }

    // ----- dispatch -----------------------------------------------------------------------------------------------------------

    private void EmitDispatchCores(TypeModel type)
    {
        var p = Param(type);
        using (_w.Member($"private static bool {GeneratedNames.Equals(type.ShortName)}({p} x, {p} y{StateParam(type)})")) EmitDispatchEqualsBody(type);
        
        foreach (var level in HashLevels(type))
            EmitDispatchHash(type, level);
        
        _w.Line();
    }

    private void EmitDispatchEqualsBody(TypeModel type)
    {
        EmitReferencePrelude();
        var plan = DispatchPlan(type);

        foreach (var c in plan.Hoisted)
            EmitAssignableCaseEquals(c, bothSides: false);

        if (plan.UseSwitch)
        {
            foreach (var c in plan.Chained)
            {
                using (_w.If(ExactTest("x", Type(c.TypeId))))
                    EmitKnownCaseEquals(type, c, plan.Assignable);
            }

            using (_w.Block($"switch ({GeneratedNames.Dispatch(type.ShortName)}.CaseIndex.TryGetValue({MapKey("x")}, out int i) ? i : -1)"))
            {
                for (var k = 0; k < plan.Exact.Count; k++)
                {
                    _w.Line($"case {k}:");
                    using (_w.Block())
                        EmitKnownCaseEquals(type, plan.Exact[k], plan.Assignable);
                }

                _w.Line("default: break;");
            }
        }
        else
        {
            foreach (var c in plan.Exact)
            {
                using (_w.If(ExactTest("x", Type(c.TypeId))))
                    EmitKnownCaseEquals(type, c, plan.Assignable);
            }
        }

        // A hoisted case has already taken every x of its type; only its y test is left to do.
        foreach (var c in plan.Assignable)
        {
            if (c.Hoistable)
                _w.If($"y is {Type(c.TypeId).GlobalName}", "return false;");
            else
                EmitAssignableCaseEquals(c, bothSides: true);
        }

        // Neither side matched a case: different runtime types are unequal, the same unknown type cannot be compared.
        _w.If("x.GetType() != y.GetType()", "return false;");
        _w.Line($"throw new {KnownTypes.GlobalUnknownTypeException}(x.GetType());");
    }

        /// <summary>
    /// An assignable case: both sides must match it, and its rule decides. <paramref name="bothSides"/> adds the test that
    /// a y matching it, when x did not, is unequal.
    /// </summary>
    private void EmitAssignableCaseEquals(DispatchCase c, bool bothSides)
    {
        var target = Type(c.TypeId);
        var local = $"c{c.TypeId}";
        using (_w.If($"x is {target.GlobalName} x{local}"))
        {
            _w.If($"!(y is {target.GlobalName} y{local})", "return false;");
            _w.Return($"{AssignableEq(target, $"x{local}", $"y{local}")}");
        }

        if (bothSides)
            _w.If($"y is {target.GlobalName}", "return false;");
    }

    /// <summary>
    /// The body of a known exact case, with <c>x</c> established as the case type: the other side must be the same
    /// exact type, or, when the case type converts to an assignable case, must match that case as the chain would demand.
    /// </summary>
    private void EmitKnownCaseEquals(TypeModel type, DispatchCase c, List<DispatchCase> assignable)
    {
        var target = Type(c.TypeId);
        if (c.ResolvedAssignable >= 0)
        {
            var a = Type(assignable[c.ResolvedAssignable].TypeId);
            var local = $"y{a.Id}";
            _w.If($"!(y is {a.GlobalName} {local})", "return false;");
            _w.Return(AssignableEq(a, AsCase(a, "x"), local));
            return;
        }

        _w.If($"!({ExactTest("y", target)})", "return false;");
        _w.Return(ExactEq(type, target));
    }

    /// <summary>
    /// The order a dispatch core tries its cases, the same for equality and every hash level, so both select the same
    /// case for a runtime type. Sealed assignable cases no earlier case accepts (<see cref="Hoisted"/>, string above
    /// all) come first, one method-table compare each. Then the runtime types the closure knows (<see cref="Exact"/>):
    /// a sealed or value type is one method-table compare, an unsealed class one GetType compare, and above
    /// <c>MaxSwitchCases</c> one lookup in a prebuilt map (<see cref="UseSwitch"/>), with the cases most likely behind
    /// the static type tested ahead of the map (<see cref="Chained"/>): the leaves that dominate real payloads, then the
    /// closure's own types, up to <c>MaxSwitchCases</c> of them. A test costs 0.3 ns on .NET 10 and 1.5 ns on .NET 8
    /// against a map lookup of 4 and 22 (FutureNotes 2.7), so the chain wins for a dozen cases, and a user type behind
    /// <c>object</c> is likelier than a cold BCL leaf. Last, for runtime types the closure does not know, the first
    /// assignable case a side matches decides.
    /// </summary>
    private sealed class DispatchCases
    {
        public List<DispatchCase> Assignable { get; init; } = [];
        public List<DispatchCase> Hoisted { get; init; } = [];
        public List<DispatchCase> Exact { get; init; } = [];
        public bool UseSwitch { get; init; }
        public List<DispatchCase> Chained { get; init; } = [];
    }

    private DispatchCases DispatchPlan(TypeModel type)
    {
        var assignable = type.Cases.Where(c => !c.IsExact).ToList();
        var exact = type.Cases.Where(c => c.IsExact).ToList();
        var useSwitch = exact.Count > _model.Options.MaxSwitchCases;
        if (useSwitch && _pendingDispatchHolders.All(p => p.Type.Id != type.Id))
            _pendingDispatchHolders.Add((type, exact));

        return new DispatchCases
        {
            Assignable = assignable,
            // string first: the hoisted tests are disjoint exact-type compares, so their order changes only the cost.
            Hoisted = assignable.Where(c => c.Hoistable).OrderBy(c => Type(c.TypeId).GlobalName == "string" ? 0 : 1).ToList(),
            Exact = exact,
            UseSwitch = useSwitch,
            Chained = useSwitch 
                ? HotLeafCases(exact).Concat(OwnCases(exact).Take(_model.Options.MaxSwitchCases)).ToList() 
                : [],
        };
    }

    /// <summary>
    /// The exact cases that are the closure's own rather than built-in leaves, landing on their own rule: deep types,
    /// collections, tuples, enums, simple and custom leaves. Value types first, since an id, an enum or a money struct
    /// is what a payload boxes most often, then reference types, each in the exact order.
    /// </summary>
    private IEnumerable<DispatchCase> OwnCases(List<DispatchCase> exact) =>
        exact.Where(c => 
                c.ResolvedAssignable < 0 && 
                Type(c.TypeId) is var t &&
                (t.Kind != TypeKind.Leaf || t.LeafRule is LeafRule.Enum or LeafRule.UserSimple or LeafRule.Custom))
            .OrderBy(c => Type(c.TypeId).IsValueType ? 0 : 1);

    /// <summary>The built-in leaves that most object-typed values are, in the order they are tested ahead of a dispatch map.</summary>
    private static readonly string[] HotLeafNames =
        ["string", "int", "long", "decimal", "double", "bool", "global::System.Guid", "global::System.DateTime", "global::System.DateTimeOffset"];

    /// <summary>The exact cases among <see cref="HotLeafNames"/> that land on their own rule, in that order.</summary>
    private IEnumerable<DispatchCase> HotLeafCases(List<DispatchCase> exact) =>
        HotLeafNames
            .Select(name => exact.FirstOrDefault(c => c.ResolvedAssignable < 0 && Type(c.TypeId) is { Kind: TypeKind.Leaf } t && t.GlobalName == name))
            .Where(c => c is not null);

    /// <summary>
    /// An exact runtime-type test the JIT lowers to a method-table compare: <c>is</c> for a sealed or value type,
    /// where it is exact, and <c>GetType() == typeof</c> for an unsealed class and for <c>object</c> itself.
    /// </summary>
    private static string ExactTest(string value, TypeModel target) =>
        !target.IsObject && (target.IsSealed || target.IsValueType) && !target.GlobalName.StartsWith("(", StringComparison.Ordinal)
            ? $"{value} is {target.GlobalName}"
            : $"{value}.GetType() == typeof({target.GlobalName})";   // tuple syntax after `is` is a pattern, not a type, before C# 9

    /// <summary>
    /// A value whose runtime type is exactly the case, as that type: a leaf by cast, since its rule takes the value; a
    /// struct unboxed in place; a class or tuple viewed without a check. Unboxing a wide leaf in place instead was
    /// measured and dropped (FutureNotes 2.7): no gain, and a Tier0 frame slot per reference in the dispatch core.
    /// </summary>
    private static string ExactOperand(TypeModel target, string value) =>
        target.Kind == TypeKind.Leaf ? $"(({target.GlobalName}){value})"
        : target.IsValueType ? Unbox(target, value)
        : $"{KnownTypes.GlobalUnsafe}.As<{target.GlobalName}>({value})";

    /// <summary>A known reference viewed as an assignable case type, which is always a reference type, without a cast check.</summary>
    private static string AsCase(TypeModel caseType, string value) =>
        caseType.IsValueType ? $"(({caseType.GlobalName}){value})" : $"{KnownTypes.GlobalUnsafe}.As<{caseType.GlobalName}>({value})";

    /// <summary>
    /// A static class <paramref name="holder"/> whose <paramref name="field"/> is a <c>Dictionary&lt;Type, TValue&gt;</c>
    /// built on first use, one <c>Add</c> per entry; the explicit static constructor keeps the build lazy.
    /// </summary>
    private void EmitTypeMap(string holder, string field, string valueType, List<(string Type, string Value)> entries, bool byHandle = false)
    {
        // A dispatch map keyed by the runtime type handle's address is the same lookup as by Type without
        // Type.GetHashCode and Type.Equals, virtual calls that cost 30 ns on .NET 8 (MapByHandle says where it wins).
        var key = byHandle ? "global::System.IntPtr" : KnownTypes.GlobalType;
        var dictionary = $"global::System.Collections.Generic.Dictionary<{key}, {valueType}>";
        using (_w.Block($"private static class {holder}"))
        {
            _w.Line($"static {holder}() {{ }}");
            _w.Line($"internal static readonly {dictionary} {field} = Build();");
            using (_w.Member($"private static {dictionary} Build()"))
            {
                _w.Local($"{dictionary} map = new {dictionary}({entries.Count});");
                foreach (var (type, value) in entries)
                    _w.Line(byHandle ? $"map.Add(typeof({type}).TypeHandle.Value, {value});" : $"map.Add(typeof({type}), {value});");

                _w.Return("map");
            }
        }
    }

    /// <summary>
    /// Whether a dispatch map is keyed by type handle rather than Type: on .NET 8 and later,
    /// where the lookup measured 4 to 12 ns faster (FutureNotes 2.7).
    /// On .NET Framework <c>IntPtr</c> has no <c>IEquatable</c>, so the default comparer boxes,
    /// and <c>TypeHandle.Value</c> is a 3.6 ns call: the handle map measured 12.6 ns against 9.6 by Type.
    /// </summary>
    private bool MapByHandle => _model.Capabilities.HasUnsafeAccessor;

    /// <summary>The key a dispatch map is probed with for <paramref name="value"/>'s runtime type.</summary>
    private string MapKey(string value) => MapByHandle ? $"{value}.GetType().TypeHandle.Value" : $"{value}.GetType()";

    /// <summary>The Dictionary{Type, int} holders of large dispatch shapes, emitted after the cores of the type that asked for them.</summary>
    private void EmitDispatchHolders()
    {
        foreach (var (type, exact) in _pendingDispatchHolders)
        {
            var cases = exact.Select((c, k) => (Type(c.TypeId).GlobalName, k.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToList();
            EmitTypeMap($"{GeneratedNames.Dispatch(type.ShortName)}", "CaseIndex", "int", cases, byHandle: MapByHandle);
            _w.Line();
        }

        _pendingDispatchHolders.Clear();
    }

    /// <summary>
    /// Equality of two operands that both selected an assignable case;
    /// the operands are non-null and typed as the case.
    /// </summary>
    private string AssignableEq(TypeModel target, string x, string y)
    {
        if (target.Kind != TypeKind.Leaf) 
            return Eq(target, x, y);
        
        switch (target.LeafRule)
        {
            case LeafRule.Custom:
                return CustomCall(target, "Equals", x, y);
            
            case LeafRule.UserSimple:
            case LeafRule.Default:
                return DefaultEq(target, x, y);
            
            default:
                return LeafEq(target, x, y);
        }
    }

    /// <summary>
    /// Equality of two operands whose exact runtime type is the case;
    /// lands past the reference, null and type checks.
    /// </summary>
    private string ExactEq(TypeModel dispatch, TypeModel target)
    {
        if (target.IsObject)
            return "true";   // two non-null values whose runtime type is exactly object have no state to differ in

        var stateArg = StateArg(target);
        var (cx, cy) = target.Id == dispatch.Id ? ("x", "y") : (ExactOperand(target, "x"), ExactOperand(target, "y"));
        switch (target.Kind)
        {
            case TypeKind.Class:
                return target.IsGuarded
                    ? $"{GeneratedNames.EqualsExact(target.ShortName)}({cx}, {cy}{StateArgAlways})"
                    : $"{GeneratedNames.EqualsMembers(target.ShortName)}({cx}, {cy}{stateArg})";

            case TypeKind.Leaf:
                return LeafEq(target, cx, cy);

            default:
                // A boxed value in a cycle has its guard on the boxed adapter, which takes the boxes as they are.
                return target.BoxedAdapterGuarded
                    ? $"{GeneratedNames.EqualsBoxed(target.ShortName)}(x, y{StateArgAlways})"
                    : $"{GeneratedNames.Equals(target.ShortName)}({cx}, {cy}{stateArg})";
        }
    }

    private static string Unbox(TypeModel target, string value) 
        => $"{KnownTypes.GlobalUnsafe}.Unbox<{target.GlobalName}>({value})";

    private void EmitDispatchHash(TypeModel type, int level)
    {
        using (_w.Member($"private static int {HashName(type, level)}({Param(type)} o{HashDepthParam(type)})"))
        {
            _w.If("o is null", "return 0;");
            var plan = DispatchPlan(type);

            foreach (var c in plan.Hoisted)
                EmitAssignableCaseHash(type, c, level);

            if (plan.UseSwitch)
            {
                foreach (var c in plan.Chained)
                    _w.If(ExactTest("o", Type(c.TypeId)), $"return {KnownCaseHash(type, c, plan.Assignable, level)};");

                using (_w.Block($"switch ({GeneratedNames.Dispatch(type.ShortName)}.CaseIndex.TryGetValue({MapKey("o")}, out int i) ? i : -1)"))
                {
                    for (var k = 0; k < plan.Exact.Count; k++)
                        _w.Line($"case {k}: return {KnownCaseHash(type, plan.Exact[k], plan.Assignable, level)};");

                    _w.Line("default: break;");
                }
            }
            else
            {
                foreach (var c in plan.Exact)
                    _w.If(ExactTest("o", Type(c.TypeId)), $"return {KnownCaseHash(type, c, plan.Assignable, level)};");
            }

            foreach (var c in plan.Assignable)
            {
                if (!c.Hoistable)
                    EmitAssignableCaseHash(type, c, level);
            }

            _w.Line($"throw new {KnownTypes.GlobalUnknownTypeException}(o.GetType());");
        }
    }

    private void EmitAssignableCaseHash(TypeModel type, DispatchCase c, int level)
    {
        var target = Type(c.TypeId);
        var local = $"c{c.TypeId}";
        _w.If($"o is {target.GlobalName} {local}", $"return {CaseHash(type, target, local, level, c.IsSameScc, isExact: false)};");
    }

    /// <summary>The hash of a known exact case: the case type's own rule, or the assignable case its type converts to.</summary>
    private string KnownCaseHash(TypeModel type, DispatchCase c, List<DispatchCase> assignable, int level)
    {
        if (c.ResolvedAssignable >= 0)
        {
            var a = assignable[c.ResolvedAssignable];
            var target = Type(a.TypeId);
            return CaseHash(type, target, AsCase(target, "o"), level, a.IsSameScc, isExact: false);
        }

        return CaseHash(type, Type(c.TypeId), "o", level, c.IsSameScc, isExact: true);
    }

    /// <summary>
    /// The hash of a dispatch case at the level the dispatch preserves, as a word of the stream's type: a same-SCC case
    /// keeps the level, any other is full.
    /// </summary>
    private string CaseHash(TypeModel dispatch, TypeModel target, string value, int level, bool sameScc, bool isExact)
    {
        if (target.IsObject)
            return "1";

        var caseLevel = sameScc ? level : 1;
        var operand = isExact ? ExactOperand(target, value) : value;
        switch (target.Kind)
        {
            case TypeKind.Leaf:
                return target.LeafRule == LeafRule.Custom
                    ? CustomCall(target, "GetHashCode", operand)

                    // UserSimple and Default hash through LeafHash's direct GetHashCode() call, which is all the default comparer does.
                    : LeafHash(target, operand);

            case TypeKind.Class:
                if (target.Id == dispatch.Id) return $"{MembersHashName(target, caseLevel)}(o{HashDepthArg(target)})";

                return target.IsSealed
                    ? $"{HashName(target, caseLevel)}({operand}{HashDepthArg(target)})"
                    : $"{MembersHashName(target, caseLevel)}({operand}{HashDepthArg(target)})";

            case TypeKind.Struct:
                // A boxed struct in a cycle has its guard on the boxed adapter, which hashing never passes through, so the
                // Tree guard sits here, in the argument.
                var boxedDepth = IsTree && target.BoxedAdapterGuarded
                    ? $", {KnownTypes.DeqHelpers}.Descend(depth, MaxDepth, typeof({target.GlobalName}))"
                    : HashDepthArg(target);
                return $"{HashName(target, caseLevel)}({operand}{boxedDepth})";

            default:
                return $"{HashName(target, caseLevel)}({operand}{HashDepthArg(target)})";
        }
    }

    // ----- ordered collections ------------------------------------------------------------------------------------------------

    private bool SpanAvailable(TypeModel type) => type.Kind switch
    {
        TypeKind.Array => _model.Capabilities.HasReadOnlySpan,
        TypeKind.List => _model.Capabilities is { HasReadOnlySpan: true, HasCollectionsMarshal: true },
        _ => false,
    };

    private static string SpanOf(TypeModel type, string value) => 
        type.Kind == TypeKind.List
            ? $"global::System.Runtime.InteropServices.CollectionsMarshal.AsSpan({value})"
            : value;

    /// <summary>The hash of one element at the container's level, as a word of the stream's type.</summary>
    private string ElementHashForContainer(TypeModel container, TypeModel element, string value)
        => HashWordExpr(element, value, 1, container.ElementIsSameScc);

    private void EmitArrayOrListCores(TypeModel type)
    {
        var element = Type(type.ElementTypeId);
        var p = Param(type);
        var count = type.Kind == TypeKind.Array ? "Length" : "Count";

        using (_w.Member($"private static bool {GeneratedNames.Equals(type.ShortName)}({p} x, {p} y{StateParam(type)})"))
        {
            _w.If(RefEq("x", "y"), "return true;");
            _w.If($"x is null || y is null || x.{count} != y.{count}", "return false;");
            using (GuardScope(type))
            {
                if (SpanAvailable(type))
                {
                    _spanCores.Add(element.Id);
                    _w.Return($"{GeneratedNames.EqualsSpanOf(element.ShortName)}({SpanOf(type, "x")}, {SpanOf(type, "y")}{StateArg(type)})");
                }
                else
                {
                    _w.Local($"int n = x.{count};");
                    using (_w.For("n")) _w.If($"!({Eq(element, "x[i]", "y[i]")})", "return false;");
                    _w.Return("true");
                }
            }

        }

        // Level 1 hash.
        var blockOnly = false;
        using (_w.Member($"private static int {GeneratedNames.Hash(type.ShortName, 1)}({p} o{HashDepthParam(type)})"))
        {
            _w.If("o is null", "return 0;");
            EmitHashGuard(type);
            if (BlockElement(element))
                blockOnly = EmitBlockPath(element, () => _w.Return(SpanAvailable(type)
                    ? BlockHash("HashBlock", element, SpanOf(type, "o"))
                    : BlockHash("HashReadOnlyList", element, "o")));

            if (blockOnly)
            {
            }
            else if (SpanAvailable(type))
            {
                EmitSpanHashReturn(type, element, SpanOf(type, "o"));
            }
            else
            {
                EmitStreamingWalk(type, element, p, 1);
            }

        }

        if (type.HasShallowHash)
            _w.Arrow($"private static int {GeneratedNames.Hash(type.ShortName, 0)}({p} o)", $"o is null ? 0 : {CountHash($"o.{count}")}");

        EmitMatchSequenceHashes(type, element, p, p);

        EmitHashOps(type, element);

        _w.Line();
    }

    /// <summary>
    /// The deeper hash levels of an ordered container that a matching fingerprint reaches: one stream over the elements
    /// at that level, walked the same way for every runtime shape, so every shape agrees. Only a cyclic container has
    /// them, and its element is then in its component, so no span or bit-block shortcut applies.
    /// </summary>
    private void EmitMatchSequenceHashes(TypeModel type, TypeModel element, string p, string iface)
    {
        foreach (var level in MatchLevels(type))
        {
            var immutable = $"global::System.Collections.Immutable.ImmutableArray<{element.GlobalName}>";
            using (_w.Member($"private static int {HashName(type, level)}({p} o{HashDepthParam(type)})"))
            {
                switch (type.Kind)
                {
                    case TypeKind.ImmutableArray:
                        _w.If("o.IsDefault", "return 0;");
                        break;
                    
                    case TypeKind.Memory:
                    case TypeKind.ArraySegment:
                        break;
                    
                    default:
                        _w.If("o is null", "return 0;");
                        if (type.Kind is TypeKind.ListInterface or TypeKind.EnumerableInterface && _model.Capabilities.HasImmutableArray)
                            _w.If($"o is {immutable} io && io.IsDefault", "return 0;");
                        break;
                }

                EmitStreamingWalk(type, element, iface, level);
            }
        }
    }

    /// <summary>
    /// One xxHash32 stream over a container's elements at <paramref name="level"/>, walked the way its shape allows:
    /// the span of a memory, the indexer of a list or array, the view of a list interface, the enumerator of anything
    /// else. Every runtime shape of one declared type walks the same way, so every shape agrees.
    /// </summary>
    private void EmitStreamingWalk(TypeModel type, TypeModel element, string iface, int level)
    {
        string Item(string value) => HashWordExpr(element, value, level, type.ElementIsSameScc);
        _w.Local($"{KnownTypes.DeqHashCode}.Streaming h = default;");
        switch (type.Kind)
        {
            case TypeKind.EnumerableInterface:
                using (_w.Foreach($"{element.GlobalName} e in ({iface})o")) _w.Line($"h.Add({Item("e")});");
                break;
            case TypeKind.ListInterface:
                _w.Local($"{iface} oi = o;");
                _w.Local("int n = oi.Count;");
                using (_w.For("n")) _w.Line($"h.Add({Item("oi[i]")});");
                break;
            case TypeKind.Memory:
                _w.Local($"global::System.ReadOnlySpan<{element.GlobalName}> s = o.Span;");
                using (_w.For("s.Length")) _w.Line($"h.Add({Item("s[i]")});");
                break;
            case TypeKind.ArraySegment:
                _w.Local("int n = o.Count;");
                using (_w.For("n")) _w.Line($"h.Add({Item(Annotations ? "o.Array![o.Offset + i]" : "o.Array[o.Offset + i]")});");
                break;
            default:
                _w.Local($"int n = o.{(type.Kind == TypeKind.List ? "Count" : "Length")};");
                using (_w.For("n")) _w.Line($"h.Add({Item("o[i]")});");
                break;
        }

        _w.Return("h.ToHashCode()");
    }

    /// <summary>The containers whose hash went through <c>HashSpan</c>, and so need the ops struct <see cref="EmitHashOps"/> writes.</summary>
    private readonly HashSet<int> _hashSpanUsers = [];

    /// <summary>A container's hash through <c>HashSpan</c> over <paramref name="span"/>, with the ops struct that carries its element rule.</summary>
    private string HashSpanCall(TypeModel container, TypeModel element, string span)
    {
        _hashSpanUsers.Add(container.Id);
        return $"{KnownTypes.DeqHashCode}.HashSpan<{element.GlobalName}, {OpsName(container)}>({span}{HashDepthArg(container)})";
    }

    /// <summary>Whether a span of <paramref name="element"/> is hashed by a loop in the generated core rather than through <c>HashSpan</c>.</summary>
    /// <remarks>
    /// Not where the element is in the container's own cycle: there the level-1 hash of an element is shallow, a
    /// count or a few words, and the unrolled generic loop is the faster form for such cheap hashes.
    /// </remarks>
    private bool StreamsSpanOf(TypeModel container, TypeModel element) =>
        !element.IsValueType && !container.ElementIsSameScc && _model.Capabilities.StreamReferenceSpans;

    /// <summary>
    /// Returns a container's hash over <paramref name="span"/>. Value-type elements go through <c>HashSpan</c>, which the
    /// JIT specializes and inlines the element hash into. For a reference type that generic loop is code shared by
    /// every reference type, and each element hash in it is an indirect call through a runtime lookup; the same stream
    /// written here as a loop calls the element hash directly. Both forms produce the same value. The Mono interpreter,
    /// which Blazor runs by default, is the exception: the loop costs it a call and a branch on the position for every
    /// element, so a browser keeps <c>HashSpan</c>. The pointer size comes first because it is a constant when the JIT
    /// reads the method, and the call after it then costs the core nothing elsewhere.
    /// </summary>
    private void EmitSpanHashReturn(TypeModel container, TypeModel element, string span)
    {
        if (!StreamsSpanOf(container, element))
        {
            _w.Return(HashSpanCall(container, element, span));
            return;
        }

        _w.Local($"global::System.ReadOnlySpan<{element.GlobalName}> items = {span};");
        _w.If($"{KnownTypes.GlobalUnsafe}.SizeOf<global::System.IntPtr>() == 4 && global::System.OperatingSystem.IsBrowser()", $"return {HashSpanCall(container, element, "items")};");
        _w.Local($"{KnownTypes.DeqHashCode}.Streaming stream = default;");
        using (_w.For("items.Length"))
            _w.Line($"stream.Add({ElementHashForContainer(container, element, "items[i]")});");

        _w.Return("stream.ToHashCode()");
    }

    /// <summary>The ops struct of a container whose hash called <c>HashSpan</c>; nothing for one that did not.</summary>
    private void EmitHashOps(TypeModel container, TypeModel element)
    {
        if (!_hashSpanUsers.Remove(container.Id))
            return;

        var name = OpsName(container);
        var depth = IsTree && container.NeedsState;
        var opsInterface = !depth ? KnownTypes.GlobalHashOps : KnownTypes.GlobalDepthHashOps;
        using (_w.Block($"private struct {name} : {opsInterface}<{element.GlobalName}>"))
        {
            _w.Arrow($"public int GetHashCode({element.GlobalName} value{HashDepthParam(container)})", ElementHashForContainer(container, element, "value"));
        }
    }

    private void EmitSpanCores(TypeModel element)
    {
        var stateParam = StateParam(element);
        var span = $"global::System.ReadOnlySpan<{element.GlobalName}>";
        using (_w.Member($"private static bool {GeneratedNames.EqualsSpanOf(element.ShortName)}({span} xs, {span} ys{stateParam})"))
        {
            _w.If("xs.Length != ys.Length", "return false;");

            // A bit-block element's rule is the equality of its bytes, so the whole span is one memory compare: exactly the
            // bitwise relation, NaN payloads and the sign of zero included.
            if (BlockElement(element) && EmitBlockPath(element, () => _w.Return($"{KnownTypes.DeqBlocks}.BlockEquals<{element.GlobalName}>(xs, ys)")))
            {
            }
            else if (element is { Kind: TypeKind.Leaf, DefaultCompatible: true, ImplementsIEquatable: true } &&
                element.LeafRule != LeafRule.Custom && element.LeafRule != LeafRule.Enum) _w.Return("global::System.MemoryExtensions.SequenceEqual(xs, ys)");
            else
            {
                // Identical bytes are equal values, so one memory compare answers for two equal spans whose padding
                // agrees, the common case; the loop below decides for everything else. A bit-block leaf on an asset
                // without the block helpers gets the same compare this way.
                if (_model.Capabilities.BytePrecheck && element.BytesImplyEqual && !BlockElement(element))
                    _w.If($"{KnownTypes.DeqCollections}.SameBytes(xs, ys, {(element.Kind == TypeKind.Nullable ? "false" : "true")})", "return true;");

                using (_w.For("xs.Length")) _w.If($"!({Eq(element, "xs[i]", "ys[i]")})", "return false;");
                _w.Return("true");
            }

        }
        _w.Line();
    }

    private bool ImmutableSpans => _model.Capabilities is { HasImmutableArray: true, HasImmutableArrayAsSpan: true, HasReadOnlySpan: true };

    private void EmitListInterfaceCores(TypeModel type)
    {
        var element = Type(type.ElementTypeId);
        var p = Param(type);
        var iface = type.CollectionInterfaceGlobalName.Length > 0 ? type.CollectionInterfaceGlobalName : type.GlobalName;
        var block = BlockElement(element);

        using (_w.Member($"private static bool {GeneratedNames.Equals(type.ShortName)}({p} x, {p} y{StateParam(type)})"))
        {
            EmitReferencePrelude();
            EmitSpanCapture(element, "x", "y");
            _w.Local($"{iface} xi = x;");
            _w.Local($"{iface} yi = y;");
            _w.Local("int count = xi.Count;");
            _w.If("count != yi.Count", "return false;");
            using (GuardScope(type))
            {
                EmitSpanCompare(element);

                // A side without a span is nearly always a collection all the same: above a count that pays for two
                // rented buffers, each such side is copied in one block and the blocks compare as bytes. The element loop is
                // then a method of its own: the JIT compiles a method from what its first calls did, and where those were
                // all long lists a loop in here would count as never run, and stay slow for the short lists that follow.
                if (block)
                {
                    var flag = BlockGuard(element) is { } guard ? $"{guard} && " : string.Empty;
                    _w.If($"{flag}count >= {KnownTypes.DeqBlocks}.CopyEqualsMinimumCount && {KnownTypes.DeqBlocks}.TryCopyEquals<{element.GlobalName}>(xi, yi, count, out bool copied)", "return copied;");
                    _w.Return($"{GeneratedNames.EqualsElements(type.ShortName)}(xi, yi, count)");
                }
                else
                {
                    EmitElementLoop();
                }
            }
        }

        // Bit-block elements are leaves: comparing them needs no state.
        if (block)
        {
            using (_w.Member($"private static bool {GeneratedNames.EqualsElements(type.ShortName)}({iface} xi, {iface} yi, int count)"))
                EmitElementLoop();
        }

        void EmitElementLoop()
        {
            using (_w.For("count")) _w.If($"!({Eq(element, "xi[i]", "yi[i]")})", "return false;");
            _w.Return("true");
        }

        var listBlockOnly = false;
        using (_w.Member($"private static int {GeneratedNames.Hash(type.ShortName, 1)}({p} o{HashDepthParam(type)})"))
        {
            _w.If("o is null", "return 0;");
            EmitHashGuard(type);
            if (BlockElement(element))
                listBlockOnly = EmitBlockPath(element, () => EmitInterfaceBlockHash(element, iface));

            if (!listBlockOnly)
            {
                EmitSpanHash(type, element, "o");
                EmitStreamingWalk(type, element, iface, 1);
            }
        }

        if (type.HasShallowHash)
            _w.Arrow($"private static int {GeneratedNames.Hash(type.ShortName, 0)}({p} o)", $"o is null ? 0 : {CountHash($"(({iface})o).Count")}");

        EmitMatchSequenceHashes(type, element, p, iface);

        EmitHashOps(type, element);

        _w.Line();
    }

    /// <summary>
    /// The span each side of an interface-typed collection exposes, when it is an array, a list, or an immutable array,
    /// captured before anything reads the view. A default immutable array equals only another default one; nothing else
    /// may touch it, because its members throw.
    /// </summary>
    private void EmitSpanCapture(TypeModel element, string x, string y)
    {
        if (_model.Capabilities.HasReadOnlySpan)
        {
            _spanCores.Add(element.Id);
            var span = $"global::System.ReadOnlySpan<{element.GlobalName}>";
            _w.Local($"{span} {x}s = default;");
            _w.Local($"bool {x}Span = false;");
            _w.Local($"{span} {y}s = default;");
            _w.Local($"bool {y}Span = false;");
        }

        if (!_model.Capabilities.HasImmutableArray)
            return;

        var immutable = $"global::System.Collections.Immutable.ImmutableArray<{element.GlobalName}>";
        if (ImmutableSpans)
        {
            using (_w.If($"{x} is {immutable} i{x}"))
            {
                _w.If($"i{x}.IsDefault", $"return {y} is {immutable} i{y}d && i{y}d.IsDefault;");
                _w.Line($"{x}s = i{x}.AsSpan();");
                _w.Line($"{x}Span = true;");
            }

            using (_w.If($"{y} is {immutable} i{y}"))
            {
                _w.If($"i{y}.IsDefault", "return false;");
                _w.Line($"{y}s = i{y}.AsSpan();");
                _w.Line($"{y}Span = true;");
            }
        }
        else
        {
            _w.Local($"bool {x}Default = {x} is {immutable} i{x} && i{x}.IsDefault;");
            _w.Local($"bool {y}Default = {y} is {immutable} i{y} && i{y}.IsDefault;");
            _w.If($"{x}Default || {y}Default", $"return {x}Default && {y}Default;");
        }
    }

    /// <summary>Compares through the span core when both sides captured or expose a span; otherwise falls through.</summary>
    private void EmitSpanCompare(TypeModel element)
    {
        if (!_model.Capabilities.HasReadOnlySpan)
            return;

        var xSpan = $"(xSpan || {KnownTypes.DeqCollections}.TryGetSpan(x, out xs))";
        var ySpan = $"(ySpan || {KnownTypes.DeqCollections}.TryGetSpan(y, out ys))";
        _w.If($"{xSpan} && {ySpan}", $"return {GeneratedNames.EqualsSpanOf(element.ShortName)}(xs, ys{StateArg(element)});");
    }

    /// <summary>The hash of an interface-typed collection through its span, when it has one; otherwise falls through. A default immutable array hashes to 0.</summary>
    private void EmitSpanHash(TypeModel container, TypeModel element, string o)
    {
        if (_model.Capabilities.HasImmutableArray)
        {
            var immutable = $"global::System.Collections.Immutable.ImmutableArray<{element.GlobalName}>";
            if (ImmutableSpans && !StreamsSpanOf(container, element))
                _w.If($"{o} is {immutable} io", $"return io.IsDefault ? 0 : {HashSpanCall(container, element, "io.AsSpan()")};");
            else if (ImmutableSpans)
            {
                using (_w.If($"{o} is {immutable} io"))
                {
                    _w.If("io.IsDefault", "return 0;");
                    EmitSpanHashReturn(container, element, "io.AsSpan()");
                }
            }
            else
                _w.If($"{o} is {immutable} io && io.IsDefault", "return 0;");
        }

        if (_model.Capabilities.HasReadOnlySpan && !StreamsSpanOf(container, element))
            _w.If($"{KnownTypes.DeqCollections}.TryGetSpan({o}, out global::System.ReadOnlySpan<{element.GlobalName}> s)", $"return {HashSpanCall(container, element, "s")};");
        else if (_model.Capabilities.HasReadOnlySpan)
        {
            using (_w.If($"{KnownTypes.DeqCollections}.TryGetSpan({o}, out global::System.ReadOnlySpan<{element.GlobalName}> s)"))
                EmitSpanHashReturn(container, element, "s");
        }
    }

    private void EmitEnumerableCores(TypeModel type)
    {
        var element = Type(type.ElementTypeId);
        var p = Param(type);
        var enumerable = $"global::System.Collections.Generic.IEnumerable<{element.GlobalName}>";

        using (_w.Member($"private static bool {GeneratedNames.Equals(type.ShortName)}({p} x, {p} y{StateParam(type)})"))
        {
            EmitReferencePrelude();
            EmitSpanCapture(element, "x", "y");

            // One guard over everything after it. It used to be emitted twice when spans exist, and the second TryEnter
            // then found the pair the first had entered and returned true without comparing a side that has no span.
            var guard = GuardScope(type);

            // Both sides have spans: their lengths decide, and no interface is consulted.
            EmitSpanCompare(element);


            _w.Local($"int xCount = {AdvertisedCount("x", element, "xc", "xr")};");
            _w.Local($"int yCount = {AdvertisedCount("y", element, "yc", "yr")};");
            _w.If("xCount >= 0 && yCount >= 0 && xCount != yCount", "return false;");
            _w.Local("int n = 0;");
            using (_w.Block($"using (global::System.Collections.Generic.IEnumerator<{element.GlobalName}> ex = (({enumerable})x).GetEnumerator())"))
            {
                using (_w.Block($"using (global::System.Collections.Generic.IEnumerator<{element.GlobalName}> ey = (({enumerable})y).GetEnumerator())"))
                {
                    using (_w.While("true"))
                    {
                        _w.Local("bool mx = ex.MoveNext();");
                        _w.Local("bool my = ey.MoveNext();");
                        _w.If("mx != my", "return false;");
                        _w.If("!mx", "break;");
                        _w.Local($"{Param(element)} cx = ex.Current;");
                        _w.Local($"{Param(element)} cy = ey.Current;");
                        _w.If($"!({Eq(element, "cx", "cy")})", "return false;");
                        _w.Line("n++;");
                    }
                }
            }
            _w.If("(xCount >= 0 && n != xCount) || (yCount >= 0 && n != yCount)", "throw new global::System.InvalidOperationException(\"A collection enumerated a different number of elements than its Count advertised.\");");
            _w.Return("true");
            guard.Dispose();
        }

        var enumerableBlockOnly = false;
        using (_w.Member($"private static int {GeneratedNames.Hash(type.ShortName, 1)}({p} o{HashDepthParam(type)})"))
        {
            _w.If("o is null", "return 0;");
            EmitHashGuard(type);
            if (BlockElement(element))
                enumerableBlockOnly = EmitBlockPath(element, () => EmitInterfaceBlockHash(element, enumerable));

            if (!enumerableBlockOnly)
            {
                EmitSpanHash(type, element, "o");
                EmitStreamingWalk(type, element, enumerable, 1);
            }
        }

        if (type.HasShallowHash)
        {
            using (_w.Member($"private static int {GeneratedNames.Hash(type.ShortName, 0)}({p} o)"))
            {
                _w.If("o is null", "return 0;");
                _w.Local($"int count = {AdvertisedCount("o", element, "c", "r")};");
                using (_w.If("count < 0"))
                {
                    _w.Line("count = 0;");
                    _w.Foreach($"{element.GlobalName} e in ({enumerable})o", "count++;");
                }
                _w.Return(CountHash("count"));
            }
        }

        EmitMatchSequenceHashes(type, element, p, enumerable);

        EmitHashOps(type, element);

        _w.Line();
    }

    // ----- unordered collections -----------------------------------------------------------------------------------------------

    private void EmitUnorderedCores(TypeModel type)
    {
        var dictionary = type.Kind == TypeKind.Dictionary;
        var key = dictionary ? Type(type.KeyTypeId) : Type(type.ElementTypeId);
        var value = dictionary ? Type(type.ValueTypeId) : null;
        var elementName = dictionary ? $"global::System.Collections.Generic.KeyValuePair<{key.GlobalName}, {value!.GlobalName}>" : key.GlobalName;
        var p = Param(type);
        var iface = type.CollectionInterfaceGlobalName.Length > 0 ? type.CollectionInterfaceGlobalName : type.GlobalName;
        var ops = $"{GeneratedNames.Ops(type.ShortName)}";
        var concrete = dictionary
            ? $"global::System.Collections.Generic.Dictionary<{key.GlobalName}, {value!.GlobalName}>"
            : $"global::System.Collections.Generic.HashSet<{key.GlobalName}>";

        // The static type is the framework collection itself: no view, no runtime test, direct Count and enumerator.
        var isConcrete = type.GlobalName == concrete;

        // The key's rule is what EqualityComparer<K>.Default does, so a collection built on that comparer already
        // groups by the context's equality and can be walked through its own lookup, with no materialization or sort.
        var keyIsDefault = key is { Kind: TypeKind.Leaf, DefaultCompatible: true } && key.LeafRule != LeafRule.Custom;

        using (_w.Member($"private static bool {GeneratedNames.Equals(type.ShortName)}({p} x, {p} y{StateParam(type)})"))
        {
            EmitReferencePrelude();
            string xs, ys;
            if (isConcrete)
            {
                xs = "x";
                ys = "y";
                _w.Local("int count = x.Count;");
                _w.If("count != y.Count", "return false;");
            }
            else
            {
                xs = "xi";
                ys = "yi";
                _w.Local($"{iface} xi = x;");
                _w.Local($"{iface} yi = y;");
                _w.Local("int count = xi.Count;");
                _w.If("count != yi.Count", "return false;");
            }

            var unorderedGuard = GuardScope(type);

            if (keyIsDefault)
            {
                var (cx, cy) = isConcrete ? ("x", "y") : ("hx", "hy");
                var test = isConcrete
                    ? $"{DefaultComparerTest(key, "x.Comparer")} && {DefaultComparerTest(key, "y.Comparer")}"
                    : $"x is {concrete} hx && y is {concrete} hy && {DefaultComparerTest(key, "hx.Comparer")} && {DefaultComparerTest(key, "hy.Comparer")}";
                using (_w.If(test))
                {
                    if (!dictionary)
                    {
                        _w.Return($"{cx}.SetEquals({cy})");
                    }
                    else
                    {
                        using (_w.Foreach($"{elementName} e in {cx}"))
                        {
                            _w.Local($"{Param(value!)} v;");
                            _w.If($"!{cy}.TryGetValue(e.Key, out v) || !({Eq(value!, "e.Value", "v")})", "return false;");
                        }

                        _w.Return("true");
                    }
                }
            }

            var call = dictionary
                ? $"{KnownTypes.DeqUnordered}.DictionaryEquals<{key.GlobalName}, {value!.GlobalName}, {ops}>({xs}, {ys}, count, MaxUnorderedCollisionRun{StateArg(type)})"
                : $"{KnownTypes.DeqUnordered}.SetEquals<{key.GlobalName}, {ops}>({xs}, {ys}, count, MaxUnorderedCollisionRun{StateArg(type)})";
            _w.Return(call);
            unorderedGuard.Dispose();
        }

        // Ops struct: equality and full hash of one entry.
        var opsInterface = !type.NeedsState ? KnownTypes.GlobalStatelessElementOps : IsTree ? KnownTypes.GlobalDepthElementOps : KnownTypes.GlobalElementOps;
        using (_w.Block($"private struct {ops} : {opsInterface}<{elementName}>"))
        {
            var stateParam = StateParam(type);
            var entryEq = dictionary
                ? $"{Eq(key, "a.Key", "b.Key")} && {Eq(value!, "a.Value", "b.Value")}"
                : Eq(key, "a", "b");
            _w.Arrow($"public bool Equals({elementName} a, {elementName} b{stateParam})", entryEq);
            // The matching fingerprint stays 32-bit: it keys the packed (hash, index) entries of the unordered runtime.
            using (_w.Member($"public int GetHashCode({elementName} a{HashDepthParam(type)})"))
                _w.Return(EntryHash(type, key, value, "a", forMatching: true));
        }

        // Level 1 hash, and the deeper levels a fingerprint reaches: the count and the sum of entry hashes as one word, with empty-zero finalization.
        foreach (var level in HashLevels(type).Where(l => l != 0))
        {
            using (_w.Member($"private static int {HashName(type, level)}({p} o{HashDepthParam(type)})"))
            {
                _w.If("o is null", "return 0;");
                EmitHashGuard(type);
                _w.Local("int sum = 0;");
                
                void SumLoop(string source)
                {
                    using (_w.Foreach($"{elementName} e in {source}"))
                        _w.Line($"sum = unchecked(sum + {EntryHash(type, key, value, "e", forMatching: false, level)});");
                }

                if (isConcrete)
                {
                    _w.Local("int count = o.Count;");
                    SumLoop("o");
                }
                else
                {
                    _w.Local($"{iface} oi = o;");
                    _w.Local("int count = oi.Count;");
                    using (_w.If($"o is {concrete} known"))
                        SumLoop("known");
                    using (_w.Else())
                        SumLoop($"(global::System.Collections.Generic.IEnumerable<{elementName}>)o");
                }

                _w.Local($"int h = {KnownTypes.DeqHashCode}.Combine64({KnownTypes.DeqHashCode}.Pack(count, sum));");
                _w.Return("count == 0 && h == 0 ? 1 : h");
            }
        }

        if (type.HasShallowHash)
            _w.Arrow(
                $"private static int {GeneratedNames.Hash(type.ShortName, 0)}({p} o)", 
                isConcrete
                    ? $"o is null ? 0 : {CountHash("o.Count")}"
                    : $"o is null ? 0 : {CountHash($"(({iface})o).Count")}");

        _w.Line();
    }

    /// <summary>
    /// True when a framework set or dictionary compares its keys the way the context does: the default comparer, or
    /// for string keys the ordinal comparer, which is the same equality under another instance.
    /// </summary>
    private static string DefaultComparerTest(TypeModel key, string comparer)
    {
        var isDefault = RefEq(comparer, $"{KnownTypes.GlobalEqualityComparer}<{key.GlobalName}>.Default");
        return key.GlobalName == "string"
            ? $"({isDefault} || {RefEq(comparer, "global::System.StringComparer.Ordinal")})"
            : isDefault;
    }

    /// <summary>
    /// The hash of one set element or dictionary pair. Matching uses the fingerprint of each part; the container's own
    /// hash at <paramref name="level"/> uses the component rule, like every other edge.
    /// </summary>
    /// <remarks>
    /// The container sums its entry hashes, so an entry hash that enters the sum is always the result of a seeded,
    /// finalized stream: a sum of raw words is linear, and <c>{1, 4}</c> would hash like <c>{2, 3}</c> under every seed.
    /// A set element of one 32-bit word therefore goes through the stream too. The exceptions need none: a string's
    /// hash is already seeded per process, and a matching fingerprint is never summed into a hash, only sorted and
    /// compared.
    /// </remarks>
    private string EntryHash(TypeModel container, TypeModel key, TypeModel? value, string entry, bool forMatching, int level = 1)
    {
        var words = new List<HashWord>();
        if (value is null)
        {
            EntryWords(key, entry, forMatching, level, container.ElementIsSameScc, $"{entry}w", words);
            return words is [{ Wide: false } only] && (forMatching || only.IsString) ? only.Expression : Combine(words);
        }

        EntryWords(key, $"{entry}.Key", forMatching, level, container.KeyIsSameScc, $"{entry}k", words);
        EntryWords(value, $"{entry}.Value", forMatching, level, container.ValueIsSameScc, $"{entry}v", words);
        return Combine(words);
    }

    /// <summary>
    /// The words one part of an entry contributes to the entry's hash, in statement context: a wide leaf is read once
    /// into <paramref name="local"/> and split into its words, so the entry mixes them into one stream instead of
    /// finishing a nested hash first; anything else contributes its single fingerprint or hash word, <c>0</c> when omitted.
    /// </summary>
    private void EntryWords(TypeModel part, string value, bool forMatching, int level, bool sameScc, string local, List<HashWord> words)
    {
        if (part.Kind == TypeKind.Leaf && WideLeafWords(part, value, local, words))
            return;

        words.Add(HashWord.Of(part, forMatching
            ? FingerprintWord(part, value)
            : HashOrOmit(part, value, level, sameScc) ?? "0"));
    }

    // ----- products -------------------------------------------------------------------------------------------------------------

    private static string TupleItem(int index)
    {
        var path = string.Empty;
        while (index >= 7)
        {
            path += "Rest.";
            index -= 7;
        }

        return $"{path}Item{index + 1}";
    }

    private void EmitProductCores(TypeModel type)
    {
        var reference = type.Kind == TypeKind.Tuple;
        var p = reference ? Param(type) : type.GlobalName;
        List<(TypeModel Type, string Path, bool SameScc)> items = new(type.Kind == TypeKind.KeyValuePair ? 2 : type.ItemTypeIds.Count);
        if (type.Kind == TypeKind.KeyValuePair)
        {
            items.Add((Type(type.KeyTypeId), "Key", type.KeyIsSameScc));
            items.Add((Type(type.ValueTypeId), "Value", type.ValueIsSameScc));
        }
        else
            items.AddRange(type.ItemTypeIds.Select((t, i) => (Type(t), TupleItem(i), type.ItemsAreSameScc[i])));

        using (_w.Member($"private static bool {GeneratedNames.Equals(type.ShortName)}({p} x, {p} y{StateParam(type)})"))
        {
            if (reference)
                EmitReferencePrelude();

            using (reference ? GuardScope(type) : NoScope)
                EmitPredicates(items, i => Eq(i.Type, $"x.{i.Path}", $"y.{i.Path}"), terminalReturnTrue: true);
        }

        foreach (var level in HashLevels(type))
        {
            using (_w.Member($"private static int {HashName(type, level)}({p} o{HashDepthParam(type)})"))
            {
                if (reference)
                {
                    _w.If("o is null", "return 0;");
                    EmitHashGuard(type);
                }

                var inputs = new List<HashWord>(items.Count);
                var k = 0;
                foreach (var (itemType, path, sameScc) in items)
                    HashWords(itemType, $"o.{path}", level, sameScc, $"w{k++}", inputs);

                _w.Return(Combine(inputs));
            }
        }

        _w.Line();
    }

    // ----- accessors ------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The <c>[UnsafeAccessor]</c> externs the members of <paramref name="type"/> read through, in this type's file.
    /// Every type that reads a field shares its accessor, and every construction of a generic definition shares its
    /// holder, so each is written once, in the file of the first type in emission order that needs it; a later file
    /// calls it like any other member of the partial context.
    /// </summary>
    private void EmitAccessors(TypeModel type)
    {
        var any = false;
        foreach (var member in type.Members)
        {
            if (member.Access != MemberAccess.UnsafeAccessor || member.GenericAccessor || !_emittedAccessors.Add(member.AccessorName))
                continue;

            var fieldType = Type(member.TypeId);
            var receiver = member.DeclaringTypeIsValueType ? $"ref {member.DeclaringTypeGlobalName} o" : $"{member.DeclaringTypeGlobalName} o";
            _w.Line($"[{KnownTypes.GlobalUnsafeAccessor}({KnownTypes.GlobalUnsafeAccessorKind}.Field, Name = \"{member.FieldMetadataName}\")]");
            _w.Line($"private static extern ref {Param(fieldType)} {member.AccessorName}({receiver});");
            any = true;
        }

        if (any)
            _w.Line();

        // The runtime maps the holder's class type parameters onto the declaring type's,
        // so one holder per definition carries every accessor of that definition, whichever types read them
        // Call sites name the constructed arguments
        foreach (var member in type.Members)
        {
            if (member.Access != MemberAccess.UnsafeAccessor || 
                !member.GenericAccessor || 
                !_emittedAccessors.Add(member.GenericHolderName))
                continue;

            using (_w.Block($"private static class {member.GenericHolderName}{member.GenericTypeParameters}{member.GenericConstraints}"))
            {
                foreach (var accessor in GenericHolders()[member.GenericHolderName])
                {
                    var openReceiver = accessor.DeclaringTypeIsValueType 
                        ? $"ref {accessor.OpenDeclaringTypeGlobalName} o" 
                        : $"{accessor.OpenDeclaringTypeGlobalName} o";
                    _w.Line($"[{KnownTypes.GlobalUnsafeAccessor}({KnownTypes.GlobalUnsafeAccessorKind}.Field, Name = \"{accessor.FieldMetadataName}\")]");
                    _w.Line($"internal static extern ref {accessor.OpenFieldTypeGlobalName} {accessor.AccessorName}({openReceiver});");
                }
            }

            _w.Line();
        }
    }

    /// <summary>
    /// Every generic accessor holder with its accessors in name order, over the whole closure; built on first use.
    /// </summary>
    private Dictionary<string, List<MemberModel>> GenericHolders()
    {
        if (_genericHolders is not null)
            return _genericHolders;

        _genericHolders = new Dictionary<string, List<MemberModel>>(StringComparer.Ordinal);
        foreach (var type in _types)
        {
            foreach (var member in type.Members)
            {
                if (member.Access != MemberAccess.UnsafeAccessor || !member.GenericAccessor)
                    continue;

                if (!_genericHolders.TryGetValue(member.GenericHolderName, out var list))
                    _genericHolders[member.GenericHolderName] = list = [];

                if (list.All(m => m.AccessorName != member.AccessorName))
                    list.Add(member);
            }
        }

        foreach (var list in _genericHolders.Values)
            list.Sort((a, b) => string.CompareOrdinal(a.AccessorName, b.AccessorName));

        return _genericHolders;
    }

    private void EmitAccessorHolders()
    {
        foreach (var holder in _model.AccessorHolders)
        {
            EmitRequiresAttributes(
                "Reads private fields by name through reflection-built delegates.",
                "Compiles expression trees for private field access.",
                onClass: true);

            using (_w.Block($"private static class {holder.HolderName}"))
            {
                _w.Line($"static {holder.HolderName}() {{ }}");
                foreach (var member in holder.Members)
                {
                    var fieldType = Type(member.TypeId);
                    var getter = $"{KnownTypes.GlobalFieldGetter}<{holder.DeclaringTypeGlobalName}, {Param(fieldType)}>";
                    _w.Line($"private static readonly {getter} s_{member.AccessorName} = {KnownTypes.DeqReflection}.CreateFieldGetter<{holder.DeclaringTypeGlobalName}, {Param(fieldType)}>(typeof({holder.DeclaringTypeGlobalName}), \"{member.FieldMetadataName}\");");
                    _w.Line(holder.DeclaringTypeIsValueType
                        ? $"internal static {Param(fieldType)} {member.AccessorName}(ref {holder.DeclaringTypeGlobalName} o) => s_{member.AccessorName}(ref o);"
                        : $"internal static {Param(fieldType)} {member.AccessorName}({holder.DeclaringTypeGlobalName} o) => s_{member.AccessorName}(ref o);");
                }

            }
            _w.Line();
        }
    }

    private void EmitCustomComparerHolders()
    {
        foreach (var custom in _model.CustomComparers)
        {
            var fieldType = custom.HolderTypedAsComparer ? custom.ComparerTypeGlobalName : $"{KnownTypes.GlobalIEqualityComparer}<{custom.TargetTypeGlobalName}>";
            using (_w.Block($"private static class {custom.HolderName}"))
            {
                _w.Line($"static {custom.HolderName}() {{ }}");
                _w.Line($"internal static readonly {fieldType} Value = {custom.AcquisitionExpression};");
            }
            _w.Line();
        }
    }
}

/// <summary>One output of a context: the hint name Roslyn files it under and its text.</summary>
internal sealed record GeneratedFile(string HintName, string Source);

internal static class HeaderStringExtensions
{
    /// <summary>The string, or the fallback when it is empty.</summary>
    public static string OrDefault(this string value, string fallback) => value.Length == 0 ? fallback : value;
}
