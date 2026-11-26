using System.Reflection;

namespace OpenRevenue.Infrastructure;

/// <summary>Detects when the app is booted by build-time tooling (OpenAPI document generation) rather than served.</summary>
public static class BuildTimeTooling
{
    public static bool IsActive { get; } =
        Assembly.GetEntryAssembly()?.GetName().Name is "GetDocument.Insider";
}
