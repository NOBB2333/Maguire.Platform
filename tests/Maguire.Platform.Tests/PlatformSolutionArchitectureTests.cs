using System.Xml.Linq;
using Xunit;

namespace Maguire.Platform.Tests;

public sealed class PlatformSolutionArchitectureTests
{
    private static readonly string[] ExpectedPlatformProjects =
    [
        "solutions/Maguire.Platform.Solutions.Ecommerce/Maguire.Platform.Solutions.Ecommerce.csproj",
        "src/Maguire.Platform.Api/Maguire.Platform.Api.csproj",
        "src/Maguire.Platform.Application/Maguire.Platform.Application.csproj",
        "src/Maguire.Platform.Domain/Maguire.Platform.Domain.csproj",
        "src/Maguire.Platform.Infrastructure/Maguire.Platform.Infrastructure.csproj",
        "tests/Maguire.Platform.Tests/Maguire.Platform.Tests.csproj",
    ];

    private static readonly Dictionary<string, string[]> PlatformProjectReferenceWhitelist = new(StringComparer.Ordinal)
    {
        ["Maguire.Platform.Domain"] = [],
        ["Maguire.Platform.Application"] = ["Maguire.Platform.Domain"],
        ["Maguire.Platform.Infrastructure"] = ["Maguire.Platform.Application", "Maguire.Platform.Domain"],
        ["Maguire.Platform.Api"] = ["Maguire.Platform.Application", "Maguire.Platform.Infrastructure"],
        ["Maguire.Platform.Solutions.Ecommerce"] = [],
        ["Maguire.Platform.Tests"] =
        [
            "Maguire.Platform.Api",
            "Maguire.Platform.Application",
            "Maguire.Platform.Domain",
            "Maguire.Platform.Infrastructure",
        ],
    };

    private static string FindPlatformRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Maguire.Platform.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate Maguire.Platform.slnx from AppContext.BaseDirectory.");
    }

    private static string NormalizePath(string path) => path.Replace('\\', '/');

    [Fact]
    public void Platform_Root_Contains_Required_Build_Configuration_Files()
    {
        string platformRoot = FindPlatformRoot();

        Assert.True(File.Exists(Path.Combine(platformRoot, "Maguire.Platform.slnx")));
        Assert.True(File.Exists(Path.Combine(platformRoot, "global.json")));
        Assert.True(File.Exists(Path.Combine(platformRoot, "Directory.Build.props")));
        Assert.True(File.Exists(Path.Combine(platformRoot, "Directory.Build.targets")));
        Assert.True(File.Exists(Path.Combine(platformRoot, "Directory.Packages.props")));
        Assert.True(File.Exists(Path.Combine(platformRoot, "NuGet.config")));
    }

    [Fact]
    public void Platform_Solution_Has_Strictly_Six_Projects_Matching_Spec_And_Zero_CrossSolution_ProjectReferences()
    {
        string platformRoot = FindPlatformRoot();
        string platformRootNormalized = NormalizePath(Path.GetFullPath(platformRoot)).TrimEnd('/') + "/";

        string[] diskProjects = Directory
            .EnumerateFiles(platformRoot, "*.csproj", SearchOption.AllDirectories)
            .Select(p => NormalizePath(Path.GetRelativePath(platformRoot, p)))
            .OrderBy(static p => p, StringComparer.Ordinal)
            .ToArray();

        XDocument slnx = XDocument.Load(Path.Combine(platformRoot, "Maguire.Platform.slnx"));
        string[] slnxProjects = slnx.Descendants("Project")
            .Select(static e => e.Attribute("Path")?.Value)
            .Where(static p => !string.IsNullOrWhiteSpace(p))
            .Select(static p => NormalizePath(p!))
            .OrderBy(static p => p, StringComparer.Ordinal)
            .ToArray();

        string[] expectedSorted = ExpectedPlatformProjects
            .OrderBy(static p => p, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(6, diskProjects.Length);
        Assert.Equal(6, slnxProjects.Length);
        Assert.Equal(expectedSorted, diskProjects);
        Assert.Equal(expectedSorted, slnxProjects);

        foreach (string relPath in expectedSorted)
        {
            string fullPath = Path.Combine(platformRoot, relPath);
            string projectDir = Path.GetDirectoryName(fullPath)!;
            string projectName = Path.GetFileNameWithoutExtension(fullPath);

            Assert.True(File.Exists(Path.Combine(projectDir, "packages.lock.json")), $"Missing packages.lock.json for {relPath}");

            XDocument doc = XDocument.Load(fullPath);
            List<XElement> projectRefs = doc.Descendants("ProjectReference").ToList();
            foreach (XElement pr in projectRefs)
            {
                string include = pr.Attribute("Include")!.Value;
                string resolvedTarget = NormalizePath(Path.GetFullPath(Path.Combine(projectDir, include)));
                Assert.True(
                    resolvedTarget.StartsWith(platformRootNormalized, StringComparison.Ordinal),
                    $"Cross-solution ProjectReference detected in {relPath}: {include}");
            }

            string[] actualRefNames = projectRefs
                .Select(static e => Path.GetFileNameWithoutExtension(NormalizePath(e.Attribute("Include")!.Value)))
                .OrderBy(static n => n, StringComparer.Ordinal)
                .ToArray();

            string[] expectedRefs = PlatformProjectReferenceWhitelist[projectName].OrderBy(static n => n, StringComparer.Ordinal).ToArray();
            Assert.Equal(expectedRefs, actualRefNames);
        }

        XDocument packagesDoc = XDocument.Load(Path.Combine(platformRoot, "Directory.Packages.props"));
        List<XElement> versions = packagesDoc.Descendants("PackageVersion").ToList();
        Assert.NotEmpty(versions);
        foreach (XElement pkg in versions)
        {
            string? version = pkg.Attribute("Version")?.Value;
            Assert.False(string.IsNullOrWhiteSpace(version));
            Assert.DoesNotContain("*", version, StringComparison.Ordinal);
            Assert.DoesNotContain("-", version, StringComparison.Ordinal);
        }
    }
}
