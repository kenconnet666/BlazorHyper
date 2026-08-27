using System.Text.Json;
using ZFramework.Abstractions;

namespace ZFramework.Plugins;

public static class PluginManifestJson
{
    public const string FileName = "plugin.manifest.json";
    public const string Schema = "blazorhyper.plugin/v1";
    private const long MaximumBytes = 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    public static async ValueTask WriteAsync(
        string path,
        PluginManifest manifest,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(manifest);
        string fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        await using FileStream stream = new(
            fullPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            16 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await JsonSerializer.SerializeAsync(
                stream,
                Document.FromManifest(manifest),
                Json,
                cancellationToken)
            .ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async ValueTask<PluginManifest> ReadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        var info = new FileInfo(fullPath);
        if (!info.Exists) throw new FileNotFoundException("Plugin manifest was not found.", fullPath);
        if (info.Length is <= 0 or > MaximumBytes)
        {
            throw new PluginPackageVerificationException(
                $"Plugin manifest size {info.Length} is outside the accepted range.");
        }

        await using FileStream stream = new(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            16 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        Document document;
        try
        {
            document = await JsonSerializer.DeserializeAsync<Document>(stream, Json, cancellationToken)
                           .ConfigureAwait(false)
                       ?? throw new PluginPackageVerificationException("Plugin manifest is empty.");
        }
        catch (JsonException exception)
        {
            throw new PluginPackageVerificationException("Plugin manifest JSON is invalid.", exception);
        }

        return document.ToManifest();
    }

    private sealed record Document(
        string Schema,
        string Id,
        string Version,
        string HostApi,
        string EntryAssembly,
        string EntryType,
        string Grade,
        IReadOnlyList<DependencyDocument> Dependencies,
        IReadOnlyList<ProvidesDocument> Provides,
        IReadOnlyList<RequiresDocument> Requires,
        string ContentHash,
        string? GeneratedSourceHash,
        SignatureDocument? Signature)
    {
        public static Document FromManifest(PluginManifest manifest) => new(
            PluginManifestJson.Schema,
            manifest.Id.Value,
            manifest.Version.Value,
            manifest.HostApi.Value,
            manifest.EntryAssembly.Replace('\\', '/'),
            manifest.EntryType,
            manifest.Grade.ToString(),
            manifest.Dependencies
                .OrderBy(static value => value.PluginId.Value, StringComparer.Ordinal)
                .Select(static value => new DependencyDocument(
                    value.PluginId.Value,
                    value.Version.Value,
                    value.Kind.ToString(),
                    value.EntryId?.Value))
                .ToArray(),
            manifest.Provides
                .OrderBy(static value => value.Id.ToString(), StringComparer.Ordinal)
                .Select(static value => new ProvidesDocument(
                    value.Id.Contract,
                    value.Id.Qualifier,
                    value.ContractAssembly,
                    value.ContractType))
                .ToArray(),
            manifest.Requires
                .OrderBy(static value => value.Id.ToString(), StringComparer.Ordinal)
                .Select(static value => new RequiresDocument(
                    value.Id.Contract,
                    value.Id.Qualifier,
                    value.Kind.ToString(),
                    value.ChangePolicy.ToString()))
                .ToArray(),
            manifest.ContentHash.Value,
            manifest.GeneratedSourceHash?.Value,
            manifest.Signature is null
                ? null
                : new SignatureDocument(
                    manifest.Signature.Algorithm,
                    manifest.Signature.Signer,
                    manifest.Signature.Value));

        public PluginManifest ToManifest()
        {
            if (string.IsNullOrWhiteSpace(Schema) || string.IsNullOrWhiteSpace(Id) ||
                string.IsNullOrWhiteSpace(Version) || string.IsNullOrWhiteSpace(HostApi) ||
                string.IsNullOrWhiteSpace(EntryAssembly) || string.IsNullOrWhiteSpace(EntryType) ||
                string.IsNullOrWhiteSpace(Grade) || Dependencies is null || Provides is null ||
                Requires is null || string.IsNullOrWhiteSpace(ContentHash))
            {
                throw new PluginPackageVerificationException(
                    "Plugin manifest is missing one or more required fields.");
            }
            if (!string.Equals(Schema, PluginManifestJson.Schema, StringComparison.Ordinal))
            {
                throw new PluginPackageVerificationException($"Unsupported plugin manifest schema '{Schema}'.");
            }

            PluginManifest manifest;
            try
            {
                manifest = new PluginManifest(
                    new PluginId(Id),
                    new SemanticVersion(Version),
                    new SemanticVersionRange(HostApi),
                    EntryAssembly,
                    EntryType,
                    Enum.Parse<PluginGrade>(Grade, ignoreCase: false),
                    Dependencies.Select(static value => new PluginDependency(
                        new PluginId(value.PluginId),
                        new SemanticVersionRange(value.Version),
                        Enum.Parse<PluginDependencyKind>(value.Kind, ignoreCase: false),
                        value.EntryId is null ? null : new PluginEntryId(value.EntryId))).ToArray(),
                    Provides.Select(static value => new CapabilityDeclaration(
                        new CapabilityId(value.Contract, value.Qualifier),
                        value.ContractAssembly,
                        value.ContractType)).ToArray(),
                    Requires.Select(static value => new CapabilityRequirement(
                        new CapabilityId(value.Contract, value.Qualifier),
                        Enum.Parse<CapabilityRequirementKind>(value.Kind, ignoreCase: false),
                        Enum.Parse<OptionalCapabilityChangePolicy>(value.ChangePolicy, ignoreCase: false))).ToArray(),
                    new ContentHash(ContentHash),
                    Signature is null
                        ? null
                        : new PluginPackageSignature(Signature.Algorithm, Signature.Signer, Signature.Value));
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                throw new PluginPackageVerificationException("Plugin manifest values are invalid.", exception);
            }

            return manifest with
            {
                GeneratedSourceHash = string.IsNullOrWhiteSpace(GeneratedSourceHash)
                    ? null
                    : new ContentHash(GeneratedSourceHash)
            };
        }
    }

    private sealed record DependencyDocument(string PluginId, string Version, string Kind, string? EntryId);
    private sealed record ProvidesDocument(
        string Contract,
        string? Qualifier,
        string ContractAssembly,
        string ContractType);
    private sealed record RequiresDocument(
        string Contract,
        string? Qualifier,
        string Kind,
        string ChangePolicy);
    private sealed record SignatureDocument(string Algorithm, string Signer, string Value);
}
