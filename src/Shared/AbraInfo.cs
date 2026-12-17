using System.Reflection;

namespace Abra.Shared
{
    /// <summary>The program's name and version, as every page, log and match file shows them.</summary>
    internal static class AbraInfo
    {
        public const string FullName = "Aagaard's Bridge Robot Arena";

        /// <summary>"1.0.0": the version in Directory.Build.props, without the commit the SDK may append.</summary>
        public static string Version { get; } =
            (typeof(AbraInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown").Split('+')[0];

        /// <summary>"ABRA 1.0.0 - Aagaard's Bridge Robot Arena".</summary>
        public static string Title { get; } = $"ABRA {Version} - {FullName}";
    }
}
