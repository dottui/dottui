// SPDX-License-Identifier: MIT

using System.Text;

namespace DotTui.Graphics.Presenters;

using DotTui;

/// <summary>
/// Kitty terminal graphics protocol presenter (<see cref="Id"/> = <c>"dot-tui.images.kitty"</c>).
///
/// <para><b>RGBA over PNG:</b> Kitty's escape protocol accepts a raw pixel payload directly
/// (<c>f=32,t=d</c> - format 32bpp RGBA, transmission medium "direct escape code data"). A managed
/// presenter that only has to satisfy the Kitty wire format therefore never needs a PNG/zlib encoder;
/// RGBA is the strictly simpler and equally correct choice here (contrast with the iTerm2 protocol, whose
/// own OSC 1337 wire format mandates an embedded image file and so does require a PNG encoder).</para>
///
/// <para><b>Transaction staging:</b> <see cref="Prepare"/> writes every escape sequence it computes
/// directly into the shared frame transaction via <see cref="FrameLayerContext.WritePrelude"/> (deletes
/// for placements no longer present this frame) and <see cref="FrameLayerContext.WriteEpilogue"/>
/// (transmit/placement commands for this frame's leases) - never buffered for <see cref="Commit"/> to
/// flush, since the whole point of the transaction is that these bytes reach the transport in the same
/// write as the cell diff they relate to. The upload cache (which image/placement ids are actually live
/// on the terminal) is different: it must reflect only bytes that are *confirmed* to have reached the
/// terminal, so <see cref="Prepare"/> only stages cache additions/removals, and <see cref="Commit"/> -
/// called only once the transaction's write has actually succeeded - is what applies them.
/// <see cref="Invalidate"/> discards both the staged changes and the entire retained cache, so the next
/// <see cref="Prepare"/> retransmits every layer under fresh ids rather than risk referencing ids the
/// terminal may never have received.</para>
///
/// <para><b>Acknowledgements:</b> every emitted command carries <c>q=2</c> (quiet: suppress both OK and
/// error responses). Correlating/consuming the terminal's asynchronous APC replies is out of scope for
/// this managed-only unit; nothing in this class reads or expects a reply.</para>
/// </summary>
public sealed class KittyPresenter : IFrameLayerPresenter
{
    private const int MaxChunkChars = 4096;
    private readonly Dictionary<string, CacheEntry> _cache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CacheEntry> _pendingAdds = new(StringComparer.Ordinal);
    private readonly List<string> _pendingRemovals = [];
    private readonly List<int> _orphanedImageIds = [];
    private int _nextImageId = 1;
    private int _nextPlacementId = 1;
    private bool _disposed;
    /// <summary>This presenter's registration id: <c>"dot-tui.images.kitty"</c>.</summary>
    public const string PresenterId = "dot-tui.images.kitty";
    /// <inheritdoc/>
    public string Id => PresenterId;
    internal int TrackedImageCount => _cache.Count;

    /// <summary>Stages transmit/placement/delete sequences in the transaction buffers and stages cache
    /// changes for <see cref="Commit"/> to apply once the transport write succeeds.</summary>
    public void Prepare(scoped FrameLayerContext context, scoped ReadOnlySpan<IFrameLayer> layers)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _pendingAdds.Clear();
        _pendingRemovals.Clear();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var layer in layers)
        {
            if (layer is not PixelLease lease) continue;
            var cacheKey = BuildCacheKey(lease.Key, lease.Area);
            seen.Add(cacheKey);
            context.Clear(lease.Area);
            if (_cache.TryGetValue(cacheKey, out var entry))
                EmitPlacement(context, entry.ImageId, entry.PlacementId, lease.Area);
            else
            {
                var imageId = _nextImageId++;
                var placementId = _nextPlacementId++;
                EmitTransmit(context, imageId, lease);
                EmitPlacement(context, imageId, placementId, lease.Area);
                _pendingAdds[cacheKey] = new CacheEntry(imageId, placementId);
            }
        }
        foreach (var key in _cache.Keys)
            if (!seen.Contains(key)) _pendingRemovals.Add(key);
        foreach (var key in _pendingRemovals)
            context.WritePrelude(BuildDelete(_cache[key].ImageId));
        foreach (var imageId in _orphanedImageIds)
            context.WritePrelude(BuildDelete(imageId));
    }

    /// <summary>Applies upload-cache changes staged by the most recent <see cref="Prepare"/> after a
    /// successful transaction write.</summary>
    public void Commit()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        foreach (var key in _pendingRemovals) _cache.Remove(key);
        foreach (var (key, entry) in _pendingAdds) _cache[key] = entry;
        _pendingRemovals.Clear();
        _pendingAdds.Clear();
        _orphanedImageIds.Clear();
    }

    /// <summary>Discards staged changes and retained cache so the next prepare retransmits every layer.
    /// Every image id this presenter may have placed is remembered and deleted by the next prepare, so a
    /// retransmitted layer never leaves its previous placement behind on the terminal.</summary>
    public void Invalidate()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        foreach (var entry in _cache.Values) _orphanedImageIds.Add(entry.ImageId);
        foreach (var entry in _pendingAdds.Values) _orphanedImageIds.Add(entry.ImageId);
        _cache.Clear();
        _pendingAdds.Clear();
        _pendingRemovals.Clear();
    }

    /// <summary>Releases local state without writing bytes; orderly terminal cleanup belongs to the
    /// session's empty-layer teardown transaction.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cache.Clear();
        _pendingAdds.Clear();
        _pendingRemovals.Clear();
        _orphanedImageIds.Clear();
    }

    private static void EmitTransmit(scoped FrameLayerContext context, int imageId, PixelLease lease)
    {
        // s/v are the raster's real pixel size, carried by the lease; the placement's c/r (cells) then
        // scale it into the target area whatever cell size the terminal actually has.
        var pixelWidth = lease.PixelWidth;
        var pixelHeight = lease.PixelHeight;
        var base64 = Convert.ToBase64String(lease.Pixels.Span);
        var offset = 0;
        while (offset < base64.Length)
        {
            var take = Math.Min(MaxChunkChars, base64.Length - offset);
            var more = offset + take < base64.Length;
            var chunk = base64.Substring(offset, take);
            var control = offset == 0
                ? $"a=t,f=32,t=d,s={pixelWidth},v={pixelHeight},i={imageId},q=2,m={(more ? 1 : 0)}"
                : $"i={imageId},q=2,m={(more ? 1 : 0)}";
            context.WriteEpilogue(BuildApc(control, chunk));
            offset += take;
        }
    }

    private static void EmitPlacement(scoped FrameLayerContext context, int imageId, int placementId, Rect area)
    {
        context.WriteEpilogue(BuildCup(area.Y, area.X));
        var control = $"a=p,i={imageId},p={placementId},c={Math.Max(1, area.Width)},r={Math.Max(1, area.Height)},q=2";
        context.WriteEpilogue(BuildApc(control));
    }

    private static byte[] BuildDelete(int imageId) => BuildApc($"a=d,d=I,i={imageId},q=2");
    private static byte[] BuildApc(string controlData, string? payload = null)
    {
        var text = payload is null ? $"\u001b_G{controlData}\u001b\\" : $"\u001b_G{controlData};{payload}\u001b\\";
        return Encoding.ASCII.GetBytes(text);
    }
    private static byte[] BuildCup(int y, int x) => Encoding.ASCII.GetBytes($"\u001b[{y + 1};{x + 1}H");
    private static string BuildCacheKey(string key, Rect area) => $"{key}\u0001{area.X},{area.Y},{area.Width},{area.Height}";
    private readonly record struct CacheEntry(int ImageId, int PlacementId);
}
