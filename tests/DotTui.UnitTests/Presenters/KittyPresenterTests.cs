// SPDX-License-Identifier: MIT

using System.Buffers;
using System.Text;
using DotTui;
using DotTui.Graphics;
using DotTui.Graphics.Presenters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests.Presenters;

[TestClass]
public sealed class KittyPresenterTests
{
    private const string Esc = "\u001b";

    // ---- test-local Kitty APC decoding helpers (black-box: inspect exactly what the presenter wrote) ----

    /// <summary>Splits a continuous byte stream - as staged by <see cref="FrameLayerContext.WritePrelude"/>
    /// <see cref="FrameLayerContext.WriteEpilogue"/>, which concatenate every presenter's bytes into one
    /// buffer rather than keeping them as discrete writer-call chunks - into its individual APC
    /// (<c>ESC _G ... ESC \\</c>) commands, skipping any CUP (<c>ESC [ ... H</c>) cursor-move sequences
    /// interleaved between them.</summary>
    private static IReadOnlyList<(string ControlData, string? Payload)> DecodeApcCommands(ReadOnlySpan<byte> bytes)
    {
        var text = Encoding.ASCII.GetString(bytes);
        var result = new List<(string, string?)>();
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] != '\u001b') { i++; continue; }
            if (i + 1 < text.Length && text[i + 1] == '[')
            {
                var end = text.IndexOf('H', i);
                Assert.IsTrue(end >= 0, "a CUP sequence must terminate with 'H'.");
                i = end + 1;
                continue;
            }
            if (i + 2 < text.Length && text[i + 1] == '_' && text[i + 2] == 'G')
            {
                var terminator = text.IndexOf(Esc + "\\", i + 3, StringComparison.Ordinal);
                Assert.IsTrue(terminator >= 0, "APC sequence must terminate with ESC \\.");
                var body = text[(i + 3)..terminator];
                var separator = body.IndexOf(';');
                result.Add(separator < 0 ? (body, null) : (body[..separator], body[(separator + 1)..]));
                i = terminator + 2;
                continue;
            }
            i++;
        }
        return result;
    }

    private static Dictionary<string, string> ParseControlData(string controlData)
    {
        var map = new Dictionary<string, string>();
        foreach (var pair in controlData.Split(','))
        {
            var eq = pair.IndexOf('=');
            map[pair[..eq]] = pair[(eq + 1)..];
        }
        return map;
    }

    private static FrameLayerContext MakeContext(CellBuffer buffer, ArrayBufferWriter<byte> prelude, ArrayBufferWriter<byte> epilogue) => new(buffer, prelude, epilogue);

    private static PixelLease MakeLease(string key, Rect area, int seed = 1)
    {
        const int cellPixelWidth = 8, cellPixelHeight = 16;
        var (pixelWidth, pixelHeight) = (area.Width * cellPixelWidth, area.Height * cellPixelHeight);
        var pixels = new byte[pixelWidth * pixelHeight * 4];
        new Random(seed).NextBytes(pixels);
        return new PixelLease(key, area, pixels, pixelWidth, pixelHeight);
    }

    // ---- 1: chunking never exceeds the 4096 encoded-byte-per-sequence limit ----

    [TestMethod]
    public void TransmitChunksNeverExceedMaxBase64Length()
    {
        using var presenter = new KittyPresenter();
        var area = new Rect(0, 0, 4, 4);
        using var lease = MakeLease("big", area);
        var buffer = new CellBuffer(new Size(20, 20));
        var prelude = new ArrayBufferWriter<byte>();
        var epilogue = new ArrayBufferWriter<byte>();
        presenter.Prepare(MakeContext(buffer, prelude, epilogue), [lease]);
        presenter.Commit();

        var commands = DecodeApcCommands(epilogue.WrittenSpan);
        var transmitChunks = commands.Where(c => ParseControlData(c.ControlData).GetValueOrDefault("m") is not null).ToList();
        Assert.IsTrue(transmitChunks.Count > 1, "Expected the large payload to require multiple chunks.");
        foreach (var (controlData, payload) in transmitChunks)
        {
            Assert.IsNotNull(payload, $"Transmit chunk '{controlData}' must carry a base64 payload.");
            Assert.IsTrue(payload!.Length <= 4096, $"Chunk payload was {payload.Length} base64 chars, exceeding the 4096 limit.");
        }
        var reassembled = string.Concat(transmitChunks.Select(c => c.Payload));
        CollectionAssert.AreEqual(lease.Pixels.ToArray(), Convert.FromBase64String(reassembled));
        for (var i = 0; i < transmitChunks.Count; i++)
        {
            var m = ParseControlData(transmitChunks[i].ControlData)["m"];
            Assert.AreEqual(i == transmitChunks.Count - 1 ? "0" : "1", m);
        }
    }

    // ---- 2: Prepare stages bytes into the context directly - Commit does not perform the write ----

    [TestMethod]
    public void PrepareWritesEpilogueBytesBeforeCommitIsCalled()
    {
        using var presenter = new KittyPresenter();
        var buffer = new CellBuffer(new Size(20, 20));
        using var lease = MakeLease("solo", new Rect(0, 0, 2, 2), seed: 3);
        var prelude = new ArrayBufferWriter<byte>();
        var epilogue = new ArrayBufferWriter<byte>();

        presenter.Prepare(MakeContext(buffer, prelude, epilogue), [lease]);

        Assert.IsTrue(epilogue.WrittenCount > 0, "Prepare must write transmit/placement bytes directly into the epilogue buffer, not defer them to Commit.");
        var commands = DecodeApcCommands(epilogue.WrittenSpan);
        Assert.IsTrue(commands.Any(c => ParseControlData(c.ControlData).ContainsKey("s")), "Expected a transmit command to already be staged after Prepare alone.");
    }

    // ---- 3: stable/monotonic image ids across repeated Prepare/Commit cycles; cache hit skips retransmission ----

    [TestMethod]
    public void CacheHitReusesImageIdAndSkipsRetransmission()
    {
        using var presenter = new KittyPresenter();
        var area = new Rect(1, 2, 2, 2);
        using var lease = MakeLease("stable-key", area, seed: 7);
        var buffer = new CellBuffer(new Size(20, 20));

        var prelude1 = new ArrayBufferWriter<byte>();
        var epilogue1 = new ArrayBufferWriter<byte>();
        presenter.Prepare(MakeContext(buffer, prelude1, epilogue1), [lease]);
        presenter.Commit();
        var firstTransmit = DecodeApcCommands(epilogue1.WrittenSpan).Single(c => ParseControlData(c.ControlData).ContainsKey("s"));
        var firstImageId = ParseControlData(firstTransmit.ControlData)["i"];

        using var leaseAgain = MakeLease("stable-key", area, seed: 7);
        var prelude2 = new ArrayBufferWriter<byte>();
        var epilogue2 = new ArrayBufferWriter<byte>();
        presenter.Prepare(MakeContext(buffer, prelude2, epilogue2), [leaseAgain]);
        presenter.Commit();
        var secondCommands = DecodeApcCommands(epilogue2.WrittenSpan);
        Assert.IsFalse(secondCommands.Any(c => ParseControlData(c.ControlData).ContainsKey("s")), "Cache hit must not re-transmit the bitmap (no 's=' transmit command expected).");
        var placement = secondCommands.Single(c => ParseControlData(c.ControlData).GetValueOrDefault("a") == "p");
        Assert.AreEqual(firstImageId, ParseControlData(placement.ControlData)["i"], "Image id must stay stable across a cache hit.");

        using var otherLease = MakeLease("other-key", area, seed: 9);
        var prelude3 = new ArrayBufferWriter<byte>();
        var epilogue3 = new ArrayBufferWriter<byte>();
        presenter.Prepare(MakeContext(buffer, prelude3, epilogue3), [otherLease]);
        presenter.Commit();
        var thirdTransmit = DecodeApcCommands(epilogue3.WrittenSpan).Single(c => ParseControlData(c.ControlData).ContainsKey("s"));
        var thirdImageId = int.Parse(ParseControlData(thirdTransmit.ControlData)["i"]);
        Assert.AreEqual(int.Parse(firstImageId) + 1, thirdImageId, "A new key must receive the next monotonically increasing image id.");
    }

    // ---- 4: stale-key removal goes to the prelude, never the epilogue ----

    [TestMethod]
    public void StaleKeyRemovalGoesToPreludeNotEpilogue()
    {
        using var presenter = new KittyPresenter();
        var buffer = new CellBuffer(new Size(20, 20));
        using var lease = MakeLease("only-key", new Rect(0, 0, 2, 2), seed: 5);

        var prelude1 = new ArrayBufferWriter<byte>();
        var epilogue1 = new ArrayBufferWriter<byte>();
        presenter.Prepare(MakeContext(buffer, prelude1, epilogue1), [lease]);
        presenter.Commit();
        Assert.AreEqual(0, prelude1.WrittenCount, "the first frame transmits a new key; nothing is stale yet.");

        var prelude2 = new ArrayBufferWriter<byte>();
        var epilogue2 = new ArrayBufferWriter<byte>();
        presenter.Prepare(MakeContext(buffer, prelude2, epilogue2), []);

        Assert.AreEqual(0, epilogue2.WrittenCount, "an empty frame has nothing to upload or place.");
        var deletes = DecodeApcCommands(prelude2.WrittenSpan);
        Assert.HasCount(1, deletes, "the absent key's image must be deleted exactly once.");
        Assert.AreEqual("d", ParseControlData(deletes[0].ControlData)["a"]);
    }

    // ---- 5: Dispose is idempotent and prevents further use ----

    [TestMethod]
    public void DisposeIsIdempotentAndRejectsFurtherPrepareCalls()
    {
        var presenter = new KittyPresenter();
        var buffer = new CellBuffer(new Size(20, 20));
        using var leaseA = MakeLease("a", new Rect(0, 0, 2, 2), seed: 1);
        using var leaseB = MakeLease("b", new Rect(3, 0, 2, 2), seed: 2);
        var prelude = new ArrayBufferWriter<byte>();
        var epilogue = new ArrayBufferWriter<byte>();
        presenter.Prepare(MakeContext(buffer, prelude, epilogue), [leaseA, leaseB]);
        presenter.Commit();
        presenter.Dispose();
        presenter.Dispose();

        var disposedPrepareRejected = false;
        try { presenter.Prepare(MakeContext(buffer, prelude, epilogue), [leaseA, leaseB]); }
        catch (ObjectDisposedException) { disposedPrepareRejected = true; }
        Assert.IsTrue(disposedPrepareRejected, "a disposed presenter must reject future preparation.");
    }

    // ---- 6: non-PixelLease layers are ignored ----

    [TestMethod]
    public void PrepareIgnoresNonPixelLeaseLayers()
    {
        using var presenter = new KittyPresenter();
        var buffer = new CellBuffer(new Size(10, 10));
        var prelude = new ArrayBufferWriter<byte>();
        var epilogue = new ArrayBufferWriter<byte>();
        presenter.Prepare(MakeContext(buffer, prelude, epilogue), [new FakeLayer("x", new Rect(0, 0, 1, 1))]);
        presenter.Commit();
        Assert.AreEqual(0, prelude.WrittenCount);
        Assert.AreEqual(0, epilogue.WrittenCount);
    }

    private sealed class FakeLayer(string key, Rect area) : IFrameLayer
    {
        public string PresenterId => "dot-tui.images.kitty";
        public string Key => key;
        public Rect Area => area;
        public void Dispose() { }
    }
}
