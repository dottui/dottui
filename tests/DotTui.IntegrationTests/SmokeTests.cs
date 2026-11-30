// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DotTui;
using DotTui.Testing;
using DotTui.Widgets;
namespace DotTui.IntegrationTests;

[TestClass]
public sealed class SmokeTests
{
    [TestMethod] public async Task TestApplicationCapturesRenderedLabel() { await using var app = new TestApplication(new Label("hello"), new Size(10, 2)); var frame = app.CaptureFrame(); Assert.AreEqual("hello", string.Concat(Enumerable.Range(0, 5).Select(i => frame[i, 0].Glyph))); }
    [TestMethod] public void ParserPreservesFragmentedText() { var parser = new DotTui.Terminal.InputParser(); var events = parser.Parse("hello"u8); Assert.AreEqual("hello", ((TextInputEvent)events[0]).Text); }
}
