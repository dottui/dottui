// SPDX-License-Identifier: MIT

using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using DotTui.Web;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests;

[TestClass]
public sealed class WebClientAssetsTests
{
    private const string Prefix = "DotTui.Web.Assets.";
    private const string VendoredPrefix = Prefix + "xterm.";
    private static readonly Assembly s_web = typeof(WebSocketTerminalTransport).Assembly;

    private static byte[] ReadResource(string name)
    {
        using var stream = s_web.GetManifestResourceStream(name) ?? throw new AssertFailedException($"The embedded resource {name} is missing.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    [TestMethod]
    [TestCategory("acceptance:web-assets")]
    public void EveryVendoredClientFileMatchesItsManifestSha256()
    {
        using var manifest = JsonDocument.Parse(ReadResource(VendoredPrefix + "manifest.json"));
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in manifest.RootElement.GetProperty("files").EnumerateArray())
        {
            var file = entry.GetProperty("file").GetString()!;
            listed.Add(file);
            var actual = Convert.ToHexStringLower(SHA256.HashData(ReadResource(VendoredPrefix + file)));
            Assert.AreEqual(entry.GetProperty("sha256").GetString(), actual, $"{file} no longer matches the vendored checksum.");
            Assert.AreEqual("MIT", entry.GetProperty("license").GetString(), $"{file} must stay under a permissive licence.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(entry.GetProperty("version").GetString()));
        }

        var embedded = s_web.GetManifestResourceNames()
            .Where(n => n.StartsWith(VendoredPrefix, StringComparison.Ordinal))
            .Select(n => n[VendoredPrefix.Length..])
            .Where(n => n is not ("manifest.json" or "LICENSE"))
            .ToHashSet(StringComparer.Ordinal);
        CollectionAssert.AreEquivalent(embedded.ToArray(), listed.ToArray(), "every embedded third-party file must be listed in the manifest, and vice versa.");
        Assert.IsTrue(ReadResource(VendoredPrefix + "LICENSE").Length > 0, "the licence text ships with the vendored files.");
    }
}
