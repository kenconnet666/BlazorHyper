namespace ZFramework.Mcp;

public sealed record McpControlPlaneOptions(
    IReadOnlySet<string> TrustedLocalScopes,
    bool TrustedLocalApproval,
    int TimelinePageSize = 200)
{
    public static McpControlPlaneOptions DevelopmentTrustedLocal { get; } = new(
        new HashSet<string>(StringComparer.Ordinal)
        {
            "read",
            "write",
            "plugins.manage",
            "diagnostics.capture",
            "reflection.inspect",
            "reflection.invoke"
        },
        TrustedLocalApproval: true);
}
