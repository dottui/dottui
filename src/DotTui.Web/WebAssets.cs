// SPDX-License-Identifier: MIT

namespace DotTui.Web;

/// <summary>The browser client files embedded in this assembly, keyed by the URL path they are served on.</summary>
internal static class WebAssets
{
    private sealed class Asset(string resource, string contentType)
    {
        private readonly Lazy<byte[]> _bytes = new(() => Load(resource));
        public string ContentType { get; } = contentType;
        public byte[] Bytes => _bytes.Value;
    }

    private static readonly Dictionary<string, Asset> s_assets = new(StringComparer.Ordinal)
    {
        ["/"] = new("DotTui.Web.Assets.index.html", "text/html; charset=utf-8"),
        ["/xterm.js"] = new("DotTui.Web.Assets.xterm.xterm.js", "text/javascript; charset=utf-8"),
        ["/xterm.css"] = new("DotTui.Web.Assets.xterm.xterm.css", "text/css; charset=utf-8"),
        ["/addon-fit.js"] = new("DotTui.Web.Assets.xterm.addon-fit.js", "text/javascript; charset=utf-8"),
        ["/dottui-client.js"] = new("DotTui.Web.Assets.dottui-client.js", "text/javascript; charset=utf-8"),
    };

    /// <summary>Finds the asset served at <paramref name="path"/> (the request path without its query string).</summary>
    public static bool TryGet(string path, out byte[] content, out string contentType)
    {
        if (s_assets.TryGetValue(path, out var asset))
        {
            content = asset.Bytes;
            contentType = asset.ContentType;
            return true;
        }
        content = [];
        contentType = "";
        return false;
    }

    private static byte[] Load(string resource)
    {
        using var stream = typeof(WebAssets).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"The embedded web asset {resource} is missing from DotTui.Web.");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }
}
