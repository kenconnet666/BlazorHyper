using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ZFramework.Abstractions;

namespace ZFramework.Plugins;

public static class PluginManifestSecurity
{
    public const string EcdsaP256Sha256 = "ECDSA-P256-SHA256";

    public static byte[] ComputeSigningHash(
        PluginManifest manifest,
        string algorithm,
        string signer)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(algorithm);
        ArgumentException.ThrowIfNullOrWhiteSpace(signer);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("schema", "blazorhyper.plugin-signature/v1");
            writer.WriteString("algorithm", algorithm);
            writer.WriteString("signer", signer);
            writer.WriteString("id", manifest.Id.Value);
            writer.WriteString("version", manifest.Version.Value);
            writer.WriteString("hostApi", manifest.HostApi.Value);
            writer.WriteString("entryAssembly", NormalizePath(manifest.EntryAssembly));
            writer.WriteString("entryType", manifest.EntryType);
            writer.WriteString("grade", manifest.Grade.ToString());
            WriteDependencies(writer, manifest.Dependencies);
            WriteProvides(writer, manifest.Provides);
            WriteRequires(writer, manifest.Requires);
            writer.WriteString("contentHash", manifest.ContentHash.Value);
            writer.WriteString("generatedSourceHash", manifest.GeneratedSourceHash?.Value ?? string.Empty);
            writer.WriteEndObject();
        }

        return SHA256.HashData(buffer.GetBuffer().AsSpan(0, checked((int)buffer.Length)));
    }

    public static PluginManifest SignEcdsaP256(
        PluginManifest manifest,
        string signer,
        ECDsa privateKey)
    {
        ArgumentNullException.ThrowIfNull(privateKey);
        ECCurve curve = privateKey.ExportParameters(includePrivateParameters: false).Curve;
        if (curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value)
        {
            throw new ArgumentException("Plugin signing requires an ECDSA P-256 key.", nameof(privateKey));
        }

        byte[] signature = privateKey.SignHash(
            ComputeSigningHash(manifest, EcdsaP256Sha256, signer),
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return manifest with
        {
            Signature = new PluginPackageSignature(
                EcdsaP256Sha256,
                signer,
                Convert.ToBase64String(signature))
        };
    }

    private static void WriteDependencies(Utf8JsonWriter writer, IReadOnlyList<PluginDependency> values)
    {
        writer.WriteStartArray("dependencies");
        foreach (PluginDependency value in values
                     .OrderBy(static value => value.PluginId.Value, StringComparer.Ordinal)
                     .ThenBy(static value => value.EntryId?.Value ?? string.Empty, StringComparer.Ordinal)
                     .ThenBy(static value => value.Kind))
        {
            writer.WriteStartObject();
            writer.WriteString("pluginId", value.PluginId.Value);
            writer.WriteString("version", value.Version.Value);
            writer.WriteString("kind", value.Kind.ToString());
            writer.WriteString("entryId", value.EntryId?.Value ?? string.Empty);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private static void WriteProvides(Utf8JsonWriter writer, IReadOnlyList<CapabilityDeclaration> values)
    {
        writer.WriteStartArray("provides");
        foreach (CapabilityDeclaration value in values.OrderBy(static value => value.Id.ToString(), StringComparer.Ordinal))
        {
            writer.WriteStartObject();
            writer.WriteString("id", value.Id.ToString());
            writer.WriteString("assembly", value.ContractAssembly);
            writer.WriteString("type", value.ContractType);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private static void WriteRequires(Utf8JsonWriter writer, IReadOnlyList<CapabilityRequirement> values)
    {
        writer.WriteStartArray("requires");
        foreach (CapabilityRequirement value in values.OrderBy(static value => value.Id.ToString(), StringComparer.Ordinal))
        {
            writer.WriteStartObject();
            writer.WriteString("id", value.Id.ToString());
            writer.WriteString("kind", value.Kind.ToString());
            writer.WriteString("changePolicy", value.ChangePolicy.ToString());
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private static string NormalizePath(string value) => value.Replace('\\', '/');
}
