namespace Nst.Tests;

/// <summary>The .NET host a test runs nst's dll with: the one running now, not the first dotnet on PATH, which may be another runtime.</summary>
static class DotnetHost
{
    public static readonly string Path = Pick(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH"), System.IO.Path.GetDirectoryName(typeof(object).Assembly.Location)!);

    /// <summary>hostPath when the SDK names one; otherwise the dotnet at the root of the install whose runtime is in runtimeDir;
    /// plain dotnet only when neither is there.</summary>
    /// <remarks>dotnet test does not hand a test DOTNET_HOST_PATH, so the running runtime's own install is the usual answer.</remarks>
    public static string Pick(string? hostPath, string runtimeDir)
    {
        if (!string.IsNullOrEmpty(hostPath)) return hostPath;
        // A runtime lives in <install>/shared/Microsoft.NETCore.App/<version>.
        var install = System.IO.Path.GetFullPath(System.IO.Path.Combine(runtimeDir, "..", "..", ".."));
        var exe = System.IO.Path.Combine(install, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        return File.Exists(exe) ? exe : "dotnet";
    }
}
