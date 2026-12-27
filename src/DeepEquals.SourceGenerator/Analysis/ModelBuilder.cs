// Copyright 2026 The DeepEquals source generator project contributors. All rights reserved.
// Source code is available at https://github.com/jeremy-morren/DeepEquals.SourceGenerator
// Use of this source code is governed by the MIT License as found in the LICENSE.txt file

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DeepEquals.SourceGenerator.Model;
using Microsoft.CodeAnalysis;
using TypeKind = DeepEquals.SourceGenerator.Model.TypeKind;
using RoslynTypeKind = Microsoft.CodeAnalysis.TypeKind;

namespace DeepEquals.SourceGenerator.Analysis;

/// <summary>
/// Freezes the symbol-level closure into the equatable model:
/// names, the core call graph, guards, state, hash levels.
/// </summary>
internal sealed class ModelBuilder
{
    private enum NodeKind
    {
        Dispatch,
        Semantic,
        Boxed,
    }

    private readonly INamedTypeSymbol _context;
    private readonly ContextOptions _options;
    private readonly TargetCapabilities _capabilities;
    private readonly ClosureResult _closure;
    private readonly List<DiagnosticInfo> _diagnostics;
    private readonly CancellationToken _cancellationToken;
    private readonly List<ClosureType> _types;
    private readonly Dictionary<ClosureType, string> _shortNames = new();
    private readonly Dictionary<ITypeSymbol, ClosureType> _typeBySymbol = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<INamedTypeSymbol, (string Short, string Global)> _declaringNames = new(SymbolEqualityComparer.IncludeNullability);
    private readonly Dictionary<(ClosureType, NodeKind), int> _nodes = new();
    private readonly List<(ClosureType Type, NodeKind Kind)> _nodeList = [];
    private readonly List<List<int>> _edges = [];
    private int[] _scc = [];
    private List<int>[] _componentNodes = [];
    private bool[] _cyclic = [];
    private bool[] _guarded = [];
    private bool[] _reachesCyclic = [];
    private bool[] _reachesUnsafe = [];
    private readonly Dictionary<ClosureType, int> _guardKinds = new();
    private readonly Dictionary<ClosureType, int> _boxedGuardKinds = new();
    private readonly Dictionary<ClosureType, int> _sizeEstimates = new();

    public ModelBuilder(INamedTypeSymbol context, ContextOptions options, TargetCapabilities capabilities, ClosureResult closure, List<DiagnosticInfo> diagnostics, CancellationToken cancellationToken)
    {
        _context = context;
        _options = options;
        _capabilities = capabilities;
        _closure = closure;
        _diagnostics = diagnostics;
        _cancellationToken = cancellationToken;
        _types = closure.Types.OrderBy(t => t.Symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), StringComparer.Ordinal).ToList();
        for (var i = 0; i < _types.Count; i++)
        {
            _types[i].Id = i;
            if (!_typeBySymbol.ContainsKey(_types[i].Symbol))
                _typeBySymbol.Add(_types[i].Symbol, _types[i]);
        }
    }

    public ContextModel Build(string hintNamePrefix, LocationInfo? location)
    {
        AssignNames();
        _cancellationToken.ThrowIfCancellationRequested();
        BuildGraph();
        Tarjan();
        SelectGuards();
        Propagate();
        AssignKinds();
        _cancellationToken.ThrowIfCancellationRequested();
        CheckUserMembers();

        var customs = BuildCustomComparers();
        var holders = new List<AccessorHolderModel>();
        var models = new List<TypeModel>(_types.Count);
        var anyUnsafe = false;
        foreach (var type in _types)
        {
            var model = BuildType(type, customs);
            anyUnsafe |= model.IsUnsafe;
            models.Add(model);
        }

        foreach (var group in _types
            .Where(t => t.IsDeep)
            .SelectMany(t => t.Members
                .Where(m => m.Access == MemberAccess.Delegate)
                .Select(m => (Owner: t, Member: m)))
            .GroupBy(INamedTypeSymbol (x) => x.Member.Declaring, SymbolEqualityComparer.Default)
            .OrderBy(g => g.Key.ToDisplayString(), StringComparer.Ordinal))
        {
            var members = group
                .Select(x => BuildMember(x.Owner, x.Member))
                .GroupBy(m => m.FieldMetadataName, StringComparer.Ordinal)
                .Select(g => g.First())
                .OrderBy(m => m.FieldMetadataName, StringComparer.Ordinal)
                .ToList();
            holders.Add(new AccessorHolderModel(
                GeneratedNames.Accessors(DeclaringShort(group.Key)),
                group.Key.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                group.Key.IsValueType,
                EquatableArray.Create(members)));
        }

        // The namespace and the containing declarations as the emitter writes them: every segment escaped, and each
        // container with the keyword its own declaration uses, so a context inside a struct or record reopens it as one.
        var segments = new List<string>();
        for (var space = _context.ContainingNamespace; space is not null && !space.IsGlobalNamespace; space = space.ContainingNamespace)
            segments.Add(Naming.Identifier(space.Name));

        segments.Reverse();
        var ns = string.Join(".", segments);
        var containing = new List<string>();
        for (var outer = _context.ContainingType; outer is not null; outer = outer.ContainingType)
            containing.Add($"{DeclarationKeyword(outer)} {Naming.TypeIdentifier(outer.Name)}");

        containing.Reverse();

        return new ContextModel(
            hintNamePrefix,
            ns,
            EquatableArray.Create(containing),
            _context.Name,
            AccessibilityKeyword(EffectiveAccessibility(_context)),
            location,
            _options,
            _capabilities,
            EquatableArray.Create(models),
            EquatableArray.Create(customs),
            EquatableArray.Create(holders),
            EquatableArray.Create(CollectSuppressedIds()),
            anyUnsafe,
            EquatableArray.Create(_diagnostics));
    }

    /// <summary>
    /// The keyword a partial declaration of <paramref name="type"/> must repeat:
    /// class, struct, interface, record or record struct.
    /// </summary>
    private static string DeclarationKeyword(INamedTypeSymbol type)
    {
        if (type.IsRecord)
            return type.IsValueType ? "record struct" : "record";

        return type.TypeKind switch
        {
            RoslynTypeKind.Struct => "struct",
            RoslynTypeKind.Interface => "interface",
            _ => "class",
        };
    }

    // ----- naming -----------------------------------------------------------------------------------------------------

    private void AssignNames()
    {
        var rung = _types.ToDictionary(t => t, _ => 0);
        for (var iteration = 0; iteration < 8; iteration++)
        {
            _shortNames.Clear();
            foreach (var type in _types) 
                _shortNames[type] = NameAt(type, rung[type]);

            // Every identifier a type claims is checked against every other type's claims and against the context's own name.
            var claims = new Dictionary<string, ClosureType>(StringComparer.Ordinal);
            var colliding = new HashSet<ClosureType>();
            foreach (var type in _types)
            {
                foreach (var identifier in GeneratedNames.All(_shortNames[type]))
                {
                    if (identifier == _context.Name || Array.IndexOf(Naming.ReservedNames, identifier) >= 0 
                        && identifier == _shortNames[type] 
                        && !Array.Exists(Naming.HazardousNames, h => h == identifier))
                    {
                        colliding.Add(type);
                        continue;
                    }

                    if (claims.TryGetValue(identifier, out var owner))
                    {
                        if (!ReferenceEquals(owner, type))
                        {
                            colliding.Add(type);
                            colliding.Add(owner);
                        }
                    }
                    else
                    {
                        claims[identifier] = type;
                    }
                }
            }

            if (colliding.Count == 0) 
                return;

            var advanced = false;
            foreach (var type in colliding)
            {
                if (rung[type] < 6)
                {
                    rung[type]++;
                    advanced = true;
                }
            }

            if (!advanced)
            {
                var pair = colliding.OrderBy(t => t.Id).Take(2).ToList();
                _diagnostics.Add(DiagnosticInfo.Create(
                    Diagnostics.IdentifierCollision,
                    null,
                    pair[0].Symbol.ToDisplayString(),
                    pair.Count > 1 ? pair[1].Symbol.ToDisplayString() : _context.Name,
                    _shortNames[pair[0]]));
                return;
            }
        }
    }

    private static string NameAt(ClosureType type, int rung) =>
        rung switch
        {
            0 or 1 or 2 or 3 => Naming.Candidate(type.Symbol, rung),
            4 => $"{Naming.Candidate(type.Symbol, 3)}__{Naming.Digest(type.Symbol, 16)}",
            _ => $"{Naming.Candidate(type.Symbol, 3)}__{Naming.Digest(type.Symbol, 64)}"
        };

    private string Short(ClosureType type) => _shortNames[type];

    private string DeclaringShort(INamedTypeSymbol declaring) => DeclaringNames(declaring).Short;

    /// <summary>The short and global names of a member's declaring type, built once per type: a member walk asks for both.</summary>
    private (string Short, string Global) DeclaringNames(INamedTypeSymbol declaring)
    {
        if (_declaringNames.TryGetValue(declaring, out var names))
            return names;

        var shortName = _typeBySymbol.TryGetValue(declaring, out var type) ? Short(type) : Naming.Candidate(declaring, 2);
        names = (shortName, declaring.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
        _declaringNames.Add(declaring, names);
        return names;
    }

    private void CheckUserMembers()
    {
        var generated = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in _types) 
            foreach (var identifier in GeneratedNames.All(Short(type))) 
                generated.Add(identifier);

        foreach (var reserved in Naming.ReservedNames) 
            generated.Add(reserved);

        foreach (var member in _context.GetMembers())
        {
            if (member.IsImplicitlyDeclared || 
                member is IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor })
                continue;

            if (generated.Contains(member.Name)) 
                _diagnostics.Add(DiagnosticInfo.Create(Diagnostics.UserMemberCollision, LocationInfo.From(member), member.Name, member.Name));
        }
    }

    // ----- graph ------------------------------------------------------------------------------------------------------

    private int Node(ClosureType type, NodeKind kind)
    {
        if (_nodes.TryGetValue((type, kind), out var id)) 
            return id;
        
        id = _nodeList.Count;
        _nodes[(type, kind)] = id;
        _nodeList.Add((type, kind));
        _edges.Add([]);

        return id;
    }

    private bool HasNode(ClosureType type, NodeKind kind) => _nodes.ContainsKey((type, kind));

    private int? Entry(ClosureType type) =>
        type.Kind switch
        {
            TypeKind.Leaf => null,
            TypeKind.Nullable => type.Payload is null ? null : Entry(type.Payload),
            TypeKind.Dispatch => Node(type, NodeKind.Dispatch),
            TypeKind.Class => type.Symbol.IsSealed ? Node(type, NodeKind.Semantic) : Node(type, NodeKind.Dispatch),
            _ => Node(type, NodeKind.Semantic)
        };

    private void BuildGraph()
    {
        // Create every node first so ids are stable, then edges.
        foreach (var type in _types)
        {
            if (type.IsDispatchCapable) 
                Node(type, NodeKind.Dispatch);

            if (type.Kind is not (TypeKind.Leaf or TypeKind.Nullable or TypeKind.Dispatch)) 
                Node(type, NodeKind.Semantic);
        }

        foreach (var dispatch in _types.Where(t => t.IsDispatchCapable))
            foreach (var (c, exact, _, _) in dispatch.Cases)
                if (exact && c.IsValueShape) 
                    Node(c, NodeKind.Boxed);

        foreach (var type in _types)
        {
            if (type.IsDeep)
            {
                var body = Node(type, NodeKind.Semantic);
                foreach (var member in type.Members)
                    Link(body, Entry(member.Type));
            }
            else if (type.IsContainer)
            {
                var node = Node(type, NodeKind.Semantic);
                if (type.Kind == TypeKind.Dictionary)
                {
                    Link(node, Entry(type.Key!));
                    Link(node, Entry(type.Value!));
                }
                else
                {
                    Link(node, Entry(type.Element!));
                }
            }
            else if (type.IsProduct)
            {
                var node = Node(type, NodeKind.Semantic);
                if (type.Kind == TypeKind.KeyValuePair)
                {
                    Link(node, Entry(type.Key!));
                    Link(node, Entry(type.Value!));
                }
                else
                {
                    foreach (var item in type.Items)
                        Link(node, Entry(item));
                }
            }

            if (type.IsDispatchCapable)
            {
                var dispatch = Node(type, NodeKind.Dispatch);
                foreach (var (c, exact, _, _) in type.Cases)
                    Link(dispatch, CaseTarget(c, exact));
            }

            if (HasNode(type, NodeKind.Boxed)) 
                Link(Node(type, NodeKind.Boxed), Node(type, NodeKind.Semantic));
        }
    }

    private int? CaseTarget(ClosureType c, bool exact)
    {
        if (c.Kind == TypeKind.Leaf || (exact && c.Symbol.SpecialType == SpecialType.System_Object))
            return null;   // leaves and the zero-member object self case have no core to reach

        if (exact && c.IsValueShape)
            return Node(c, NodeKind.Boxed);

        return c.Kind is TypeKind.Class or TypeKind.Struct || c.IsContainer || c.IsProduct
            ? Node(c, NodeKind.Semantic)
            : Entry(c);
    }

    private void Link(int from, int? to)
    {
        if (to is { } target) 
            _edges[from].Add(target);
    }

    private void Tarjan()
    {
        var n = _nodeList.Count;
        _scc = new int[n];
        _cyclic = new bool[n];
        var index = new int[n];
        var low = new int[n];
        var onStack = new bool[n];
        for (var i = 0; i < n; i++) 
            index[i] = -1;

        var stack = new Stack<int>(n);
        var counter = 0;
        var components = 0;

        // Iterative Tarjan so a large closure cannot overflow the generator's stack.
        for (var root = 0; root < n; root++)
        {
            if (index[root] != -1)
                continue;

            _cancellationToken.ThrowIfCancellationRequested();

            Stack<(int Node, int Next)> frames = new();
            frames.Push((root, 0));
            index[root] = low[root] = counter++;
            stack.Push(root);
            onStack[root] = true;

            while (frames.Count > 0)
            {
                var (v, next) = frames.Pop();
                if (next < _edges[v].Count)
                {
                    frames.Push((v, next + 1));
                    var w = _edges[v][next];
                    if (index[w] == -1)
                    {
                        index[w] = low[w] = counter++;
                        stack.Push(w);
                        onStack[w] = true;
                        frames.Push((w, 0));
                    }
                    else if (onStack[w])
                    {
                        low[v] = Math.Min(low[v], index[w]);
                    }

                    continue;
                }

                if (frames.Count > 0)
                {
                    var parent = frames.Peek().Node;
                    low[parent] = Math.Min(low[parent], low[v]);
                }

                if (low[v] == index[v])
                {
                    int w;
                    do
                    {
                        w = stack.Pop();
                        onStack[w] = false;
                        _scc[w] = components;
                    }
                    while (w != v);

                    components++;
                }
            }
        }

        var sizes = new int[components];
        foreach (var c in _scc) 
            sizes[c]++;

        for (var v = 0; v < n; v++)
            _cyclic[v] = sizes[_scc[v]] > 1 || _edges[v].Contains(v);

        _componentNodes = new List<int>[components];
        for (var c = 0; c < components; c++)
            _componentNodes[c] = new List<int>(sizes[c]);

        for (var v = 0; v < n; v++)
            _componentNodes[_scc[v]].Add(v);
    }

    private void Propagate()
    {
        var n = _nodeList.Count;
        _reachesCyclic = (bool[])_cyclic.Clone();
        _reachesUnsafe = new bool[n];
        for (var v = 0; v < n; v++)
        {
            var (type, kind) = _nodeList[v];
            if (kind == NodeKind.Semantic && 
                type.IsDeep && 
                type.Members.Any(m => m.Access == MemberAccess.Delegate)) 
                _reachesUnsafe[v] = true;
        }

        var changed = true;
        while (changed)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            changed = false;
            for (var v = 0; v < n; v++)
            {
                foreach (var w in _edges[v])
                {
                    if (_reachesCyclic[w] && !_reachesCyclic[v])
                    {
                        _reachesCyclic[v] = true;
                        changed = true;
                    }

                    if (_reachesUnsafe[w] && !_reachesUnsafe[v])
                    {
                        _reachesUnsafe[v] = true;
                        changed = true;
                    }
                }
            }
        }
    }

    private bool IsGuardedNode(int node) => _guarded[node];

    /// <summary>A core that works on references and so can carry a guard: every cycle passes through at least one.</summary>
    private bool IsGuardCandidate(int node)
    {
        if (!_cyclic[node])
            return false;

        var (type, kind) = _nodeList[node];
        return kind switch
        {
            NodeKind.Boxed => true,
            NodeKind.Semantic => type.Kind is TypeKind.Class or TypeKind.Tuple ||
                                 type is { IsContainer: true, Symbol.IsValueType: false },
            _ => false
        };
    }

    /// <summary>
    /// One guard per cycle is enough to terminate, and assuming equality at any cut of the cycles gives the same
    /// coinductive answer. Every candidate starts guarded; containers, then tuples, then boxed adapters give theirs up
    /// whenever the component's unguarded nodes stay acyclic without it. Class bodies go last, so a cyclic class keeps
    /// the one guard its cycle needs and a tree of them enters one pair per node instead of one per node and per list.
    /// </summary>
    private void SelectGuards()
    {
        var n = _nodeList.Count;
        _guarded = new bool[n];
        for (var v = 0; v < n; v++)
            _guarded[v] = IsGuardCandidate(v);

        int RankNode(int v)
        {
            var (type, kind) = _nodeList[v];
            if (kind == NodeKind.Boxed) 
                return 2;
            if (type.IsContainer) 
                return 0;
            return type.Kind == TypeKind.Tuple ? 1 : 3;
        }

        var order = Enumerable.Range(0, n)
            .Where(v => _guarded[v])
            .OrderBy(RankNode)
            .ThenBy(v => v)
            .ToList();

        // With every candidate guarded, a component's unguarded nodes hold no cycle, so the first cycle a removal can
        // create passes through the node it unguards, and a walk from that node alone decides. A component where that
        // does not hold, which no known shape produces, keeps the full check.
        var acyclicWithGuards = new Dictionary<int, bool>();
        foreach (var v in order)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var component = _scc[v];
            if (!acyclicWithGuards.TryGetValue(component, out var acyclic))
                acyclicWithGuards[component] = acyclic = !HasUnguardedCycle(component);

            _guarded[v] = false;
            if (acyclic ? ReachesItselfUnguarded(v) : HasUnguardedCycle(component))
                _guarded[v] = true;
        }
    }

    /// <summary>True when an unguarded path within <paramref name="node"/>'s component leads from it back to it.</summary>
    private bool ReachesItselfUnguarded(int node)
    {
        var walk = BeginWalk();
        var component = _scc[node];
        _frames.Clear();
        _frames.Push((node, 0));
        _walkStamp[node] = walk;
        while (_frames.Count > 0)
        {
            var (v, next) = _frames.Pop();
            if (next >= _edges[v].Count)
                continue;

            _frames.Push((v, next + 1));
            var w = _edges[v][next];
            if (w == node)
                return true;

            if (_scc[w] != component || _guarded[w] || _walkStamp[w] == walk)
                continue;

            _walkStamp[w] = walk;
            _frames.Push((w, 0));
        }

        return false;
    }

    /// <summary>The stamp of a new cycle walk, with the stamp and colour arrays sized to the current nodes.</summary>
    private int BeginWalk()
    {
        var n = _nodeList.Count;
        if (_walkStamp.Length != n)
        {
            _walkStamp = new int[n];
            _colour = new byte[n];
        }

        return ++_walk;
    }

    /// <summary>
    /// The colouring of the last cycle walk: a node coloured by walk <see cref="_walk"/> is on the walk (1) or done (2);
    /// one coloured by an earlier walk is unvisited. Stamping saves clearing the arrays for each of the many walks.
    /// </summary>
    private int[] _walkStamp = [];
    private byte[] _colour = [];
    private int _walk;
    private readonly Stack<(int Node, int Next)> _frames = new();

    /// <summary>True when the unguarded nodes of <paramref name="component"/> contain a cycle, found by an iterative colouring walk.</summary>
    private bool HasUnguardedCycle(int component)
    {
        var walk = BeginWalk();
        foreach (var root in _componentNodes[component])
        {
            if (_guarded[root] || _walkStamp[root] == walk)
                continue;

            _cancellationToken.ThrowIfCancellationRequested();

            _frames.Clear();
            _frames.Push((root, 0));
            _walkStamp[root] = walk;
            _colour[root] = 1;
            while (_frames.Count > 0)
            {
                var (v, next) = _frames.Pop();
                if (next < _edges[v].Count)
                {
                    _frames.Push((v, next + 1));
                    var w = _edges[v][next];
                    if (_scc[w] != component || _guarded[w])
                        continue;

                    if (_walkStamp[w] == walk)
                    {
                        if (_colour[w] == 1)
                            return true;

                        continue;
                    }

                    _walkStamp[w] = walk;
                    _colour[w] = 1;
                    _frames.Push((w, 0));
                    continue;
                }

                _colour[v] = 2;
            }
        }

        return false;
    }

    private void AssignKinds()
    {
        var next = 1;
        foreach (var type in _types)
        {
            if (HasNode(type, NodeKind.Semantic) && IsGuardedNode(Node(type, NodeKind.Semantic)))
                _guardKinds[type] = next++;

            if (HasNode(type, NodeKind.Boxed) && IsGuardedNode(Node(type, NodeKind.Boxed)))
                _boxedGuardKinds[type] = next++;
        }
    }

    private bool SameScc(int? a, int? b) => a is { } x && b is { } y && _scc[x] == _scc[y];

    private bool NeedsState(ClosureType type)
    {
        var entry = Entry(type);
        return entry is { } e && _reachesCyclic[e];
    }

    private bool IsUnsafe(ClosureType type)
    {
        var entry = Entry(type);
        return entry is { } e && _reachesUnsafe[e];
    }

    // ----- type models ------------------------------------------------------------------------------------------------

    private TypeModel BuildType(ClosureType type, List<CustomComparerModel> customs)
    {
        var symbol = type.Symbol;
        var shortName = Short(type);
        var hazardous = Array.IndexOf(Naming.HazardousNames, shortName) >= 0;
        if (hazardous && type.Reached) 
            _diagnostics.Add(DiagnosticInfo.Create(Diagnostics.HazardousConvenienceName, null, symbol.ToDisplayString(), shortName));

        var semantic = HasNode(type, NodeKind.Semantic) ? Node(type, NodeKind.Semantic) : (int?)null;
        var dispatch = HasNode(type, NodeKind.Dispatch) ? Node(type, NodeKind.Dispatch) : (int?)null;
        var boxed = HasNode(type, NodeKind.Boxed) ? Node(type, NodeKind.Boxed) : (int?)null;
        var cyclic = (semantic is { } s && _cyclic[s]) || (dispatch is { } d && _cyclic[d]);

        var members = new List<MemberModel>(type.Members.Count);
        var tailIndex = -1;
        if (type.IsDeep)
        {
            var ordered = type.Members.ToList();
            if (type.Kind == TypeKind.Class && symbol.IsSealed)
            {
                var lastSelf = -1;
                for (var i = 0; i < ordered.Count; i++)
                    if (ReferenceEquals(ordered[i].Type, type)) 
                        lastSelf = i;

                if (lastSelf >= 0)
                {
                    var tail = ordered[lastSelf];
                    ordered.RemoveAt(lastSelf);
                    ordered.Add(tail);
                    tailIndex = ordered.Count - 1;
                }
            }

            members.AddRange(ordered.Select(member => BuildMember(type, member)));
        }

        var cases = new List<DispatchCase>(type.Cases.Count);
        if (type.IsDispatchCapable)
            foreach (var (c, exact, resolved, hoistable) in type.Cases)
                cases.Add(new DispatchCase(c.Id, exact, SameScc(dispatch, CaseTarget(c, exact)), resolved, hoistable));

        var passByValue = true;
        var inline = false;
        if (type.Kind == TypeKind.Struct)
        {
            var estimate = EstimateSize(type, _options.StructPassByValueMaxByteSize + 1);
            passByValue = estimate <= _options.StructPassByValueMaxByteSize;
            inline = type.Members.Count <= 4 && 
                     type.Members.All(m => m.Type.Kind == TypeKind.Leaf && m.Access is MemberAccess.Direct or MemberAccess.Getter && m.Type.LeafRule != LeafRule.Custom);
        }

        var itemsSameScc = new List<bool>(type.Items.Count);
        foreach (var item in type.Items) 
            itemsSameScc.Add(SameScc(semantic, Entry(item)));

        var named = symbol as INamedTypeSymbol;
        var integer = named?.EnumUnderlyingType ?? (type.LeafRule == LeafRule.WideInteger ? symbol : null);
        var unsafeType = IsUnsafe(type);
        var emitWrapper = type.Reached;
        var custom = type.Custom is not null ? customs.FirstOrDefault(c => c.Index == type.Custom.Index) : null;

        return new TypeModel(
            Id: type.Id,
            Kind: type.Kind,
            GlobalName: symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            ShortName: shortName,
            IsValueType: symbol.IsValueType,
            IsSealed: symbol.IsSealed || symbol.IsValueType,
            IsObject: symbol.SpecialType == SpecialType.System_Object,
            Accessibility: AccessibilityKeyword(Min(EffectiveAccessibility(symbol), EffectiveAccessibility(_context))),
            EmitWrapper: emitWrapper,
            EmitConvenienceProperty: emitWrapper && !hazardous,
            IsUnsafe: unsafeType,
            LeafRule: type.LeafRule,
            DefaultCompatible: type.DefaultCompatible,
            ImplementsIEquatable: type.ImplementsIEquatable,
            HasPublicEquatableEquals: type.HasPublicEquatableEquals,
            EnumUnderlyingGlobalName: named?.EnumUnderlyingType?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) ?? string.Empty,
            IntegerWidth: integer is null ? 0 : integer.SpecialType is SpecialType.System_IntPtr or SpecialType.System_UIntPtr ? 0 : type.Width,
            IntegerUnsigned: integer?.SpecialType is SpecialType.System_Byte or SpecialType.System_UInt16 or SpecialType.System_UInt32 or SpecialType.System_UInt64 or SpecialType.System_UIntPtr || integer?.Name == "UInt128",
            AggregateComponents: new EquatableArray<AggregateComponent>(type.AggregateComponents),
            CustomComparerIndex: custom?.Index ?? -1,
            CustomWrapsNullable: type.CustomWrapsNullable,
            PayloadTypeId: type.Payload?.Id ?? -1,
            ElementTypeId: type.Element?.Id ?? -1,
            KeyTypeId: type.Key?.Id ?? -1,
            ValueTypeId: type.Value?.Id ?? -1,
            ItemTypeIds: new EquatableArray<int>(type.Items.Select(i => i.Id).ToArray()),
            ElementIsSameScc: type.Element is not null && SameScc(semantic, Entry(type.Element)),
            KeyIsSameScc: type.Key is not null && SameScc(semantic, Entry(type.Key)),
            ValueIsSameScc: type.Value is not null && SameScc(semantic, Entry(type.Value)),
            ItemsAreSameScc: EquatableArray.Create(itemsSameScc),
            CollectionInterfaceGlobalName: type.CollectionInterface?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) ?? string.Empty,
            Members: EquatableArray.Create(members),
            Cases: EquatableArray.Create(cases),
            TailMemberIndex: tailIndex,
            PassByValue: passByValue,
            InlineAsSmallStruct: inline,
            IsGuarded: _guardKinds.ContainsKey(type),
            NeedsState: NeedsState(type),
            HasBoxedAdapter: boxed is not null,
            BoxedAdapterGuarded: _boxedGuardKinds.ContainsKey(type),
            GuardKind: _guardKinds.TryGetValue(type, out var kind) ? kind : 0,
            BoxedGuardKind: _boxedGuardKinds.TryGetValue(type, out var boxedKind) ? boxedKind : 0,
            HasShallowHash: cyclic && !_options.IsTree,
            MatchHashLevels: MatchHashLevels(cyclic, semantic, dispatch),
            BitBlockSize: BitBlock(type)?.Size ?? 0,
            BitBlockChecks: EquatableArray.Create(BitBlockChecks(type)),
            BytesImplyEqual: BytesImplyEqual(type),
            ObsoleteAttribute: ObsoleteInfo.Find(symbol) is { } obsolete ? ObsoleteInfo.Source(obsolete) : null);
    }

    // ----- matching fingerprint levels ------------------------------------------------------------------------------------
    //
    // Unordered matching buckets the entries of a set or dictionary by a fingerprint. It is never observed, so it can
    // look further into a recursive type than the public hash, which follows one payload edge into a cycle. At
    // MatchingHashDepth k the fingerprint is the level-k hash, and every type in a component some entry type belongs
    // to gets levels 2..k. A level-k hash depends only on the k-deep unrolling of a value, which a rolled cycle and its
    // unrolling share, so equal values still fingerprint alike.

    private HashSet<int>? _matchComponents;

    private int MatchHashLevels(bool cyclic, int? semantic, int? dispatch)
    {
        var depth = _options.IsTree ? 1 : _options.MatchingHashDepth;
        if (depth <= 1 || !cyclic)
            return 1;

        _matchComponents ??= MatchComponents();
        return (semantic is { } s && _matchComponents.Contains(_scc[s])) ||
               (dispatch is { } d && _matchComponents.Contains(_scc[d]))
            ? depth
            : 1;
    }

    /// <summary>The components holding a cyclic entry type of some set or dictionary: the key, the value or the element.</summary>
    private HashSet<int> MatchComponents()
    {
        var components = new HashSet<int>();
        foreach (var type in _types.Where(t => t.Kind is TypeKind.Set or TypeKind.Dictionary))
            foreach (var entry in type.Kind == TypeKind.Dictionary ? [type.Key, type.Value] : new[] { type.Element })
                if (entry is not null && Entry(entry) is { } node && _cyclic[node])
                    components.Add(_scc[node]);

        return components;
    }

    // ----- bit blocks ---------------------------------------------------------------------------------------------------
    //
    // A bit block is a value whose equality under this context is exactly the equality of its storage bytes, with no
    // references and no padding, so a sequence of them is one contiguous block of bytes. Leaves come from a fixed list.
    // A struct qualifies when every field is a bit block, every field is compared, and a declaration-order walk at
    // natural alignment leaves no gap; the emitted code checks the runtime size once more, since the runtime owns layout.

    private readonly Dictionary<ClosureType, (int Size, int Align)?> _bitBlocks = new();

    private (int Size, int Align)? BitBlock(ClosureType type)
    {
        if (_bitBlocks.TryGetValue(type, out var known))
            return known;

        _bitBlocks[type] = null;   // provisional, guards recursion
        var result = type.Kind switch
        {
            TypeKind.Leaf => BitBlockLeaf(type),
            TypeKind.Struct => BitBlockStruct(type),
            _ => null,
        };
        _bitBlocks[type] = result;
        return result;
    }

    private static (int Size, int Align)? BitBlockLeaf(ClosureType type)
    {
        var symbol = type.Symbol;
        return type.LeafRule switch
        {
            LeafRule.Primitive =>
                // bool is excluded: the runtime does not normalize its byte, so two true values can differ in storage.
                symbol.SpecialType == SpecialType.System_Boolean ? null : (type.Width, type.Width),
            LeafRule.WideInteger => symbol.SpecialType switch
            {
                SpecialType.System_Int64 or SpecialType.System_UInt64 => (8, 8),
                // nint and nuint change size with the process, so their bytes are not one definition everywhere.
                SpecialType.System_IntPtr or SpecialType.System_UIntPtr => null,
                _ => symbol.Name is "Int128" or "UInt128" ? (16, 16) : null,
            },
            LeafRule.Enum => (type.Width, type.Width),
            LeafRule.Single => (4, 4),
            LeafRule.Double => (8, 8),
            LeafRule.Half => (2, 2),
            LeafRule.DateTime => (8, 8),
            LeafRule.Guid => (16, 4),
            LeafRule.Decimal => (16, 8), // 8 is the widest alignment any runtime gives it; a narrower one only rejects more
            // The numerics and drawing aggregates are their float or double components and nothing else, and the rule
            // compares every component by its bits. Their layout is the runtime's, so the emitted code checks the size.
            LeafRule.FloatAggregate when type.AggregateComponents.Length > 0 && type.AggregateComponents.All(c => c.IsDouble == type.AggregateComponents[0].IsDouble) =>
                AggregateBlock(type),
            LeafRule.Default =>
                // TimeSpan is one long of ticks, and its default equality is the equality of those ticks.
                symbol is INamedTypeSymbol named && BuiltInLeaves.FullMetadataName(named) == "System.TimeSpan"
                    ? (8, 8)
                    : null,
            _ => null
        };
    }

    // Identical bytes imply equal values for a type that holds no reference and whose rule is a function of its storage
    // alone. Every built-in rule over unmanaged storage is one; a custom comparer or a user type's own Equals need not
    // be (an Equals that compares a double with == is false for a NaN against itself), so those never qualify.

    private readonly Dictionary<ClosureType, bool> _bytesImplyEqual = new();

    private static readonly HashSet<string> SDefaultLeavesOfPlainStorage = new(StringComparer.Ordinal)
    {
        "System.TimeSpan", "System.DateOnly", "System.TimeOnly", "System.Text.Rune", "System.Index", "System.Range",
        "System.Drawing.Point", "System.Drawing.Size", "System.Drawing.Rectangle",
    };

    private bool BytesImplyEqual(ClosureType type)
    {
        if (_bytesImplyEqual.TryGetValue(type, out var known))
            return known;

        _bytesImplyEqual[type] = false;   // provisional, guards recursion
        var result = type.Kind switch
        {
            TypeKind.Leaf => type.LeafRule switch
            {
                LeafRule.Primitive or LeafRule.WideInteger or LeafRule.Enum or LeafRule.Single or LeafRule.Double or LeafRule.Half or
                    LeafRule.Decimal or LeafRule.DateTime or LeafRule.DateTimeOffset or LeafRule.Guid or LeafRule.FloatAggregate => true,
                LeafRule.Default => type.Symbol is INamedTypeSymbol named && SDefaultLeavesOfPlainStorage.Contains(BuiltInLeaves.FullMetadataName(named)),
                _ => false,
            },
            TypeKind.Nullable => type.Payload is not null && BytesImplyEqual(type.Payload),
            // An ignored member is not compared, so it may differ freely; it only must not be a reference.
            TypeKind.Struct => type.Symbol.IsUnmanagedType && type.Members.All(m => BytesImplyEqual(m.Type)),
            _ => false,
        };
        _bytesImplyEqual[type] = result;
        return result;
    }

    /// <summary>A float aggregate whose declared width is exactly its components: no room for padding.</summary>
    private static (int Size, int Align)? AggregateBlock(ClosureType type)
    {
        var component = type.AggregateComponents[0].IsDouble ? 8 : 4;
        return type.Width == component * type.AggregateComponents.Length ? (type.Width, component) : null;
    }

    private (int Size, int Align)? BitBlockStruct(ClosureType type)
    {
        if (type.Symbol is not INamedTypeSymbol named || named.IsGenericType || !named.Locations.Any(l => l.IsInSource))
            return null;   // a referenced assembly's struct layout is not visible to the generator

        for (var outer = named.ContainingType; outer is not null; outer = outer.ContainingType)
            if (outer.IsGenericType)
                return null;

        // Roslyn decodes [StructLayout] into the type's layout and leaves it out of GetAttributes(), so it is read from the
        // declarations. Only plain sequential layout is walked: Explicit, Auto, Pack and Size move bytes the walk cannot see.
        foreach (var reference in named.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax(_cancellationToken) is not Microsoft.CodeAnalysis.CSharp.Syntax.TypeDeclarationSyntax declaration)
                continue;

            foreach (var attribute in declaration.AttributeLists.SelectMany(l => l.Attributes))
            {
                var name = attribute.Name.ToString();
                if (!name.EndsWith("StructLayout", StringComparison.Ordinal) && !name.EndsWith("StructLayoutAttribute", StringComparison.Ordinal))
                    continue;

                var arguments = attribute.ArgumentList?.Arguments;
                var sequential = 
                    arguments is [{ NameEquals: null }] list &&
                    list[0].ToString().EndsWith("LayoutKind.Sequential", StringComparison.Ordinal);
                if (!sequential)
                    return null;
            }
        }

        var fields = named.GetMembers()
            .OfType<IFieldSymbol>()
            .Where(f => !f.IsStatic && !f.IsConst)
            .ToList();
        if (fields.Count == 0 || fields.Count != type.Members.Count || fields.Any(f => f.IsFixedSizeBuffer))
            return null;

        // Every field must be compared: an ignored field would still take part in a byte comparison.
        var compared = new HashSet<IFieldSymbol>(type.Members.Select(m => m.Field), SymbolEqualityComparer.Default);
        if (!fields.All(compared.Contains))
            return null;

        var byField = type.Members
            .ToDictionary(IFieldSymbol (m) => m.Field, m => m.Type, SymbolEqualityComparer.Default);
        var offset = 0;
        var align = 1;
        foreach (var field in fields)
        {
            if (BitBlock(byField[field]) is not { } member)
                return null;

            if (offset % member.Align != 0)
                return null;   // the runtime would pad before this field

            offset += member.Size;
            align = Math.Max(align, member.Align);
        }

        return offset % align == 0 ? (offset, align) : null;
    }

    /// <summary>The runtime size checks a bit-block struct depends on: its own and every nested struct's, outermost first.</summary>
    private List<BitBlockCheck> BitBlockChecks(ClosureType type)
    {
        var checks = new List<BitBlockCheck>();
        var layoutIsRuntimes = type.Kind == TypeKind.Struct || type is { Kind: TypeKind.Leaf, LeafRule: LeafRule.FloatAggregate };
        if (!layoutIsRuntimes || BitBlock(type) is not { } block)
            return checks;

        checks.Add(new BitBlockCheck(type.Symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), block.Size));
        foreach (var member in type.Members.Where(m => m.Type.Kind == TypeKind.Struct || m.Type is { Kind: TypeKind.Leaf, LeafRule: LeafRule.FloatAggregate }))
            foreach (var nested in BitBlockChecks(member.Type))
                if (!checks.Contains(nested))
                    checks.Add(nested);

        return checks;
    }

    private MemberModel BuildMember(ClosureType owner, ClosureMember member)
    {
        var declaringShort = DeclaringShort(member.Declaring);
        var segment = Naming.EscapeSegment(member.Name);
        var body = HasNode(owner, NodeKind.Semantic) ? Node(owner, NodeKind.Semantic) : (int?)null;

        // A generic declaring type gets one accessor per (definition, field) whose type parameters mirror the definition's.
        // The runtime maps a generic static holder's class type parameters to the declaring type's, so one holder per
        // (definition) carries the accessors, and call sites supply the constructed arguments.
        var genericAccessor = member.Access == MemberAccess.UnsafeAccessor && ClosureBuilder.IsGenericContext(member.Declaring);
        var accessorName = $"{declaringShort}_{segment}";
        var holderName = string.Empty;
        var typeParameters = string.Empty;
        var typeArguments = string.Empty;
        var constraints = string.Empty;
        var openDeclaring = string.Empty;
        var openField = string.Empty;
        if (genericAccessor)
        {
            var definition = member.Declaring.OriginalDefinition;
            var parameters = new List<ITypeParameterSymbol>();
            for (var current = definition; current is not null; current = current.ContainingType)
                parameters.InsertRange(0, current.TypeParameters);

            var arguments = new List<ITypeSymbol>();
            for (var current = member.Declaring; current is not null; current = current.ContainingType)
                arguments.InsertRange(0, current.TypeArguments);

            accessorName = segment;
            holderName = GeneratedNames.Accessors($"Generic_{Naming.Candidate(definition, 0)}");
            typeParameters = $"<{string.Join(", ", parameters.Select(p => p.Name))}>";
            typeArguments =
                $"<{string.Join(", ", arguments.Select(a => a.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)))}>";
            constraints = string.Concat(parameters.Select(ConstraintClause));
            openDeclaring = definition.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            openField = member.Field.OriginalDefinition.Type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        }

        return new MemberModel(
            Name: member.Name,
            FieldMetadataName: member.Field.Name,
            AccessorName: accessorName,
            DeclaringTypeGlobalName: DeclaringNames(member.Declaring).Global,
            DeclaringTypeShortName: declaringShort,
            DeclaringTypeIsValueType: member.Declaring.IsValueType,
            TypeId: member.Type.Id,
            Access: member.Access,
            IsSameScc: SameScc(body, Entry(member.Type)),
            DeclarationOrder: member.Order,
            GenericAccessor: genericAccessor,
            GenericHolderName: holderName,
            GenericTypeParameters: typeParameters,
            GenericTypeArguments: typeArguments,
            GenericConstraints: constraints,
            OpenDeclaringTypeGlobalName: openDeclaring,
            OpenFieldTypeGlobalName: openField);
    }

    /// <summary>The where clause the runtime needs to match the declaring type's parameter; notnull has no runtime representation.</summary>
    private static string ConstraintClause(ITypeParameterSymbol parameter)
    {
        var parts = new List<string>(parameter.ConstraintTypes.Length + 2);
        if (parameter.HasUnmanagedTypeConstraint)
            parts.Add("unmanaged");
        else if (parameter.HasValueTypeConstraint) 
            parts.Add("struct");
        else if (parameter.HasReferenceTypeConstraint)
            parts.Add("class");

        foreach (var constraint in parameter.ConstraintTypes)
            parts.Add(constraint.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));

        if (parameter.HasConstructorConstraint)
            parts.Add("new()");

        return parts.Count == 0 ? string.Empty : $" where {parameter.Name} : {string.Join(", ", parts)}";
    }

    private List<CustomComparerModel> BuildCustomComparers()
    {
        var result = new List<CustomComparerModel>(_closure.Registrations.Custom.Count);
        var index = 0;
        foreach (var registration in _closure.Registrations.Custom
                     .Where(c => !c.Ignored)
                     .OrderBy(c => c.Order))
        {
            var target = _types.FirstOrDefault(t => SymbolEqualityComparer.Default.Equals(t.Symbol, registration.Target));
            if (target is null)
                continue;

            registration.Index = index;
            result.Add(new CustomComparerModel(
                index++,
                registration.ComparerType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                registration.Target.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                GeneratedNames.ComparerHolder(Short(target)),
                registration.AcquisitionExpression,
                registration.HolderTypedAsComparer,
                registration.HandleNulls));
        }

        return result;
    }

    // ----- struct size --------------------------------------------------------------------------------------------------

    private int EstimateSize(ClosureType type, int saturate)
    {
        if (_sizeEstimates.TryGetValue(type, out var cached)) 
            return cached;

        _sizeEstimates[type] = saturate;   // provisional, guards recursion
        var total = EstimateSize(type.Symbol, saturate, 0);
        _sizeEstimates[type] = total;
        return total;
    }

    private static int EstimateSize(ITypeSymbol symbol, int saturate, int depth)
    {
        while (true)
        {
            if (depth > 16) 
                return saturate;

            var builtIn = BuiltInLeaves.Find(symbol);
            if (builtIn is not null) 
                return symbol.IsValueType ? Math.Max(1, builtIn.Width) : 8;

            if (symbol.TypeKind == RoslynTypeKind.Enum)
            {
                if (((INamedTypeSymbol)symbol).EnumUnderlyingType is not { } underlying) 
                    return 4;
                
                symbol = underlying;
                ++depth;
                continue;
            }

            if (!symbol.IsValueType || symbol is IPointerTypeSymbol || symbol is IFunctionPointerTypeSymbol) 
                return 8;

            if (symbol is ITypeParameterSymbol || 
                symbol.TypeKind == RoslynTypeKind.Error ||
                symbol is not INamedTypeSymbol named) 
                return saturate;

            var total = 0;
            foreach (var field in named.GetMembers().OfType<IFieldSymbol>())
            {
                if (field.IsStatic || field.IsConst) 
                    continue;

                total += EstimateSize(field.Type, saturate, depth + 1);
                if (total >= saturate) 
                    return saturate;
            }

            return Math.Max(1, total);
        }
    }

    // ----- accessibility ----------------------------------------------------------------------------------------------

    private static Accessibility EffectiveAccessibility(ITypeSymbol symbol)
    {
        while (true)
        {
            switch (symbol)
            {
                case IArrayTypeSymbol array:
                    symbol = array.ElementType;
                    continue;

                case INamedTypeSymbol named:
                    var result = Accessibility.Public;
                    for (var current = named; current is not null; current = current.ContainingType)
                        result = Min(result, current.DeclaredAccessibility == Accessibility.NotApplicable ? Accessibility.Public : current.DeclaredAccessibility);

                    foreach (var argument in named.TypeArguments)
                        result = Min(result, EffectiveAccessibility(argument));

                    return result;
                
                default:
                    return Accessibility.Public;
            }
        }
    }

    private static Accessibility Min(Accessibility a, Accessibility b) => Rank(a) <= Rank(b) ? a : b;

    private static int Rank(Accessibility accessibility) => accessibility switch
    {
        Accessibility.Public => 3,
        Accessibility.ProtectedOrInternal => 2,
        Accessibility.Internal => 2,
        _ => 1,
    };

    private static string AccessibilityKeyword(Accessibility accessibility) => Rank(accessibility) switch
    {
        3 => "public",
        2 => "internal",
        _ => "private",
    };

    // ----- suppressed diagnostics ---------------------------------------------------------------------------------------

    /// <summary>
    /// The warnings generated code cannot avoid, because it has to name what the compared types use: an obsolete type,
    /// containing type or type argument; a member obsolete at warning level where no accessor can read its storage
    /// instead; a custom comparer type; and anything [Experimental] or a preview feature. Each is listed once, with the
    /// symbol that brings it. Nothing is listed inside an obsolete context, where the compiler reports no obsolete use.
    /// </summary>
    private List<SuppressedDiagnostic> CollectSuppressedIds()
    {
        var ids = new Dictionary<string, SuppressedDiagnostic>(StringComparer.Ordinal);
        var obsoleteContext = ObsoleteInfo.InObsoleteContext(_context);

        void Add(string id, string reason)
        {
            if (!ids.ContainsKey(id))
                ids[id] = new SuppressedDiagnostic(id, reason);
        }

        void Obsolete(AttributeData attribute, ISymbol owner)
        {
            if (!obsoleteContext && ObsoleteInfo.WarningId(attribute) is { } id)
                Add(id, $"Suppress the {id} warning for [Obsolete] on {owner.ToDisplayString()}, which generated code names");
        }

        void ObsoleteName(ITypeSymbol type)
        {
            foreach (var attribute in ObsoleteInfo.All(type))
            {
                var owner = attribute.AttributeClass is not null
                    ? AttributeOwner(type, attribute) ?? type
                    : type;
                Obsolete(attribute, owner);
            }
        }

        void Other(ISymbol? symbol)
        {
            if (symbol is null) 
                return;

            foreach (var attribute in SymbolAccess.Attributes(symbol))
            {
                var name = SymbolAccess.AttributeName(attribute, KnownTypes.ExperimentalAttribute, KnownTypes.RequiresPreviewFeaturesAttribute);
                if (name is null)
                    continue;

                var display = symbol.ToDisplayString();
                switch (name)
                {
                    case KnownTypes.ExperimentalAttribute:
                        if (attribute.ConstructorArguments.Length > 0 &&
                            attribute.ConstructorArguments[0].Value is string { Length: > 0 } experimental)
                            Add(experimental, $"Suppress the {experimental} warning for [Experimental] on {display}");

                        break;
                    case KnownTypes.RequiresPreviewFeaturesAttribute:
                        Add("CA2252", $"Suppress the CA2252 warning for [RequiresPreviewFeatures] on {display}");
                        break;
                }
            }
        }

        foreach (var type in _types)
        {
            ObsoleteName(type.Symbol);
            Other(type.Symbol);
            if (type.Symbol is INamedTypeSymbol named)
                foreach (var argument in named.TypeArguments)
                    Other(argument);

            foreach (var member in type.Members)
            {
                // An accessor names the declaring type; the member itself only when it is read directly or through its getter.
                ObsoleteName(member.Field.ContainingType);
                Other(member.Field);
                Other(member.Field.AssociatedSymbol);
                if (member.Access is MemberAccess.Direct or MemberAccess.Getter)
                    foreach (var (symbol, attribute) in ObsoleteInfo.ForMember(member.Field))
                        Obsolete(attribute, symbol);
            }
        }

        foreach (var custom in _closure.Registrations.Custom.Where(c => !c.Ignored))
        {
            ObsoleteName(custom.ComparerType);
            Other(custom.ComparerType);
        }

        return ids.Values.OrderBy(s => s.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>The type in <paramref name="type"/>'s name that carries <paramref name="attribute"/>, for the pragma's comment.</summary>
    private static ISymbol? AttributeOwner(ITypeSymbol type, AttributeData attribute)
    {
        while (true)
        {
            switch (type)
            {
                case IArrayTypeSymbol array:
                    type = array.ElementType;
                    continue;

                case INamedTypeSymbol named:
                    for (var current = named; current is not null; current = current.ContainingType)
                        if (SymbolAccess.Attributes(current).Contains(attribute))
                            return current;

                    foreach (var argument in named.TypeArguments)
                        if (AttributeOwner(argument, attribute) is { } owner)
                            return owner;

                    return null;

                default:
                    return null;
            }
        }
    }
}
