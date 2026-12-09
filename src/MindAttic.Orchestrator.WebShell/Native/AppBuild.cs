using System.Reflection;

namespace MindAttic.Orchestrator.WebShell.Native;

/// <summary>
/// The host's own vN and build for Dashboard > About (app_build), in the renderer's AppBuild shape: <c>version</c> "v1191"
/// from the host assembly's N.0.0 (left out at the csproj's fallback 1.0.0, when git couldn't be asked) and <c>build</c>
/// from its configuration.
/// </summary>
internal static class AppBuild
{
    public static object Of(Assembly host)
    {
        var configuration = host.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration;
        var build = string.Equals(configuration, "Debug", StringComparison.OrdinalIgnoreCase) ? "Debug" : "Release";
        var informational = host.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        var major = int.TryParse(informational.Split('.', '+')[0], out var n) ? n : 0;
        return major > 1 ? new { version = $"v{major}", build } : new { build };
    }
}
