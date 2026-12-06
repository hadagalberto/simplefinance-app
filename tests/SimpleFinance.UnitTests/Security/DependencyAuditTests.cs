using System.Text.Json;

namespace SimpleFinance.UnitTests.Security;

public class DependencyAuditTests
{
    [Fact]
    public void RuntimeDependencyGraph_ResolvesPatchedPkcs()
    {
        var depsPath = Path.Combine(AppContext.BaseDirectory, "SimpleFinance.UnitTests.deps.json");
        using var document = JsonDocument.Parse(File.ReadAllText(depsPath));
        const string prefix = "System.Security.Cryptography.Pkcs/";
        var resolved = Assert.Single(document.RootElement.GetProperty("libraries").EnumerateObject(),
            package => package.Name.StartsWith(prefix, StringComparison.Ordinal));

        // Both Microsoft advisories list 10.0.13 as the patched version on .NET 10.
        // https://github.com/advisories/GHSA-846f-f764-76mx
        // https://github.com/advisories/GHSA-2fmv-rv2c-59x7
        Assert.True(Version.Parse(resolved.Name[prefix.Length..]) >= new Version(10, 0, 13), resolved.Name);
    }
}
