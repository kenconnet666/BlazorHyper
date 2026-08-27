using System.Collections.Concurrent;
using System.Text;

namespace Zui.Css;

public sealed class CssRegistry
{
    private readonly ConcurrentDictionary<string, TemplateEntry> _templates =
        new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, VariantSet> _variants =
        new(StringComparer.Ordinal);

    public CssTemplateLease Acquire(CssProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        VariantSet variants = _variants.GetOrAdd(
            program.Owner.CallsiteKey,
            static _ => new VariantSet());
        variants.Add(program.StructuralHash, program.Options.StructuralVariantLimit, program.Owner);

        TemplateEntry entry = _templates.AddOrUpdate(
            program.StructuralHash,
            static (_, candidate) => new TemplateEntry(candidate),
            static (_, current, candidate) =>
            {
                current.Acquire(candidate);
                return current;
            },
            program);

        return new CssTemplateLease(this, entry, program);
    }

    public CssRegistrySnapshot Snapshot()
    {
        CssTemplateSnapshot[] templates = _templates.Values
            .Select(static entry => entry.Snapshot())
            .OrderBy(static entry => entry.ClassName, StringComparer.Ordinal)
            .ToArray();

        return new CssRegistrySnapshot(
            templates,
            _variants.Count,
            templates.Sum(static template => template.ReferenceCount),
            templates.Count(static template => template.ContainsUnsafe));
    }

    public void ForgetOwner(string ownerKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerKey);
        foreach ((string key, _) in _variants)
        {
            if (key.StartsWith(ownerKey + "|", StringComparison.Ordinal))
            {
                _variants.TryRemove(key, out _);
            }
        }
    }

    internal void Release(TemplateEntry entry)
    {
        if (entry.Release() == 0)
        {
            _templates.TryRemove(
                new KeyValuePair<string, TemplateEntry>(entry.Program.StructuralHash, entry));
        }
    }

    internal sealed class TemplateEntry
    {
        private int _references = 1;

        public TemplateEntry(CssProgram program)
        {
            Program = program;
        }

        public CssProgram Program { get; }

        public void Acquire(CssProgram candidate)
        {
            if (!string.Equals(
                    Program.CanonicalStructure,
                    candidate.CanonicalStructure,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Runtime CSS structural hash collision for '{Program.StructuralHash}'.");
            }

            Interlocked.Increment(ref _references);
        }

        public int Release() => Interlocked.Decrement(ref _references);

        public CssTemplateSnapshot Snapshot() => new(
            Program.StructuralHash,
            Program.ClassName,
            Program.Stylesheet,
            Program.Owner,
            Volatile.Read(ref _references),
            Program.Slots.Count,
            Program.ContainsUnsafe,
            Program.Options.Layer,
            Program.Options.CspMode);
    }

    private sealed class VariantSet
    {
        private readonly Lock _gate = new();
        private readonly HashSet<string> _hashes = new(StringComparer.Ordinal);

        public void Add(string hash, int limit, CssSourceOwner owner)
        {
            lock (_gate)
            {
                if (_hashes.Contains(hash))
                {
                    return;
                }

                if (_hashes.Count >= limit)
                {
                    throw new CssStructuralVariantLimitException(owner, limit, [.. _hashes]);
                }

                _hashes.Add(hash);
            }
        }
    }
}

public sealed class CssTemplateLease : IDisposable
{
    private CssRegistry? _registry;
    private CssRegistry.TemplateEntry? _entry;

    internal CssTemplateLease(
        CssRegistry registry,
        CssRegistry.TemplateEntry entry,
        CssProgram program)
    {
        _registry = registry;
        _entry = entry;
        Program = program;
    }

    public CssProgram Program { get; }
    public string ClassName => Program.ClassName;
    public string Stylesheet => Program.Stylesheet;

    public IReadOnlyDictionary<string, string> EvaluateVariables()
    {
        var variables = new Dictionary<string, string>(Program.Slots.Count, StringComparer.Ordinal);
        foreach (CssDynamicSlot slot in Program.Slots)
        {
            variables.Add(slot.CustomProperty, slot.Evaluate().Text);
        }

        return variables;
    }

    public string CreateFastStyleAttribute()
    {
        if (Program.Options.CspMode != CssCspMode.Fast)
        {
            throw new InvalidOperationException("Inline style variables are disabled in strict CSP mode.");
        }

        var result = new StringBuilder();
        foreach ((string name, string value) in EvaluateVariables())
        {
            result.Append(name).Append(':').Append(value).Append(';');
        }

        return result.ToString();
    }

    public void Dispose()
    {
        CssRegistry? registry = Interlocked.Exchange(ref _registry, null);
        CssRegistry.TemplateEntry? entry = Interlocked.Exchange(ref _entry, null);
        if (registry is not null && entry is not null)
        {
            registry.Release(entry);
        }
    }
}

public sealed record CssRegistrySnapshot(
    IReadOnlyList<CssTemplateSnapshot> Templates,
    int CallsiteCount,
    int LeaseCount,
    int UnsafeTemplateCount);

public sealed record CssTemplateSnapshot(
    string StructuralHash,
    string ClassName,
    string Stylesheet,
    CssSourceOwner Owner,
    int ReferenceCount,
    int DynamicSlotCount,
    bool ContainsUnsafe,
    CssLayer Layer,
    CssCspMode CspMode);

public sealed class CssStructuralVariantLimitException : InvalidOperationException
{
    public CssStructuralVariantLimitException(
        CssSourceOwner owner,
        int limit,
        IReadOnlyList<string> existingHashes)
        : base($"Runtime CSS callsite '{owner.Callsite}' exceeded its {limit} structural variants.")
    {
        Owner = owner;
        Limit = limit;
        ExistingHashes = existingHashes;
    }

    public CssSourceOwner Owner { get; }
    public int Limit { get; }
    public IReadOnlyList<string> ExistingHashes { get; }
}
