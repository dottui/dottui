// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui;
using DotTui.Terminal;

namespace DotTui.UnitTests;

[TestClass]
public sealed class RefStructLifetimeTests
{
    // CellBuffer is a ref struct view over the current frame's owned back-buffer
    // storage. CellBuffer, Frame, FrameLayerContext, ReadOnlySpan<T> views and clip scopes cannot be
    // stored in fields, captured by lambdas, returned, used by an async method or used after their
    // callback returns. This test pins the declarations so a future accidental revert to a normal struct/class
    // (which would silently permit exactly the field-storage/async-capture bugs the contract forbids) is
    // caught by a fast unit test instead of only surfacing much later as a stale-buffer bug.
    [TestMethod]
    public void CellBufferFrameAndFrameLayerContextAreByRefLike()
    {
        Assert.IsTrue(typeof(CellBuffer).IsByRefLike, "CellBuffer must be a ref struct.");
        Assert.IsTrue(typeof(Frame).IsByRefLike, "Frame must be a ref struct.");
        Assert.IsTrue(typeof(FrameLayerContext).IsByRefLike, "FrameLayerContext must be a ref struct.");
    }

    [TestMethod]
    public void FrameAndFrameLayerContextAreReadonly()
    {
        // readonly ref struct: the compiler defensively copies on every mutating-method call through a
        // readonly reference (e.g. FrameLayerContext.PaintFallback), which only stays correct because
        // CellBuffer's mutations always go through its wrapped Cell[] reference rather than reassigning
        // it - regressing that invariant would silently start dropping writes instead of failing to build.
        Assert.IsTrue(typeof(Frame).IsReadOnlyRefStruct(), "Frame must be a readonly ref struct.");
        Assert.IsTrue(typeof(FrameLayerContext).IsReadOnlyRefStruct(), "FrameLayerContext must be a readonly ref struct.");
    }
}

internal static class RefStructLifetimeTestExtensions
{
    // System.Type has no direct "is readonly struct" API; the C# compiler marks a readonly struct with
    // System.Runtime.CompilerServices.IsReadOnlyAttribute on the type itself.
    public static bool IsReadOnlyRefStruct(this System.Type type) =>
        type.GetCustomAttributes(typeof(System.Runtime.CompilerServices.IsReadOnlyAttribute), inherit: false).Length > 0;
}
