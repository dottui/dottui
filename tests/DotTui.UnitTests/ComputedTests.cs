// SPDX-License-Identifier: MIT

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotTui.UnitTests;

[TestClass]
[TestCategory("acceptance:computed")]
public sealed class ComputedTests
{
    [TestMethod]
    public void ValueIsLazyAndFollowsItsDependencies()
    {
        var a = new State<int>(2);
        var evaluations = 0;
        using var doubled = new Computed<int>(() => { evaluations++; return a.Value * 2; });
        Assert.AreEqual(0, evaluations);

        Assert.AreEqual(4, doubled.Value);
        Assert.AreEqual(4, doubled.Value);
        Assert.AreEqual(1, evaluations);

        a.Value = 5;
        Assert.AreEqual(10, doubled.Value);
        Assert.AreEqual(2, evaluations);
    }

    [TestMethod]
    public void DiamondDependenciesRecomputeTheJoinOncePerChange()
    {
        var source = new State<int>(1);
        using var left = new Computed<int>(() => source.Value + 1);
        using var right = new Computed<int>(() => source.Value * 10);
        var joins = 0;
        var seen = new List<(int Left, int Right)>();
        using var join = new Computed<int>(() => { joins++; seen.Add((left.Value, right.Value)); return left.Value + right.Value; });
        Assert.AreEqual(12, join.Value);
        Assert.AreEqual(1, joins);

        source.Value = 2;

        Assert.AreEqual(2, joins);
        Assert.AreEqual(23, join.Value);
        Assert.AreEqual(2, joins);
        Assert.AreEqual((3, 20), seen[^1], "the join must never observe a half-updated pair");
    }

    [TestMethod]
    public void ADependencySetThatShrinksUnsubscribesTheOldDependency()
    {
        var useFirst = new State<bool>(true);
        var first = new State<int>(1);
        var second = new State<int>(100);
        var evaluations = 0;
        using var picked = new Computed<int>(() => { evaluations++; return useFirst.Value ? first.Value : second.Value; });
        Assert.AreEqual(1, picked.Value);

        useFirst.Value = false;
        Assert.AreEqual(100, picked.Value);
        var afterSwitch = evaluations;

        first.Value = 2;
        Assert.AreEqual(afterSwitch, evaluations, "the abandoned dependency must no longer trigger recomputation");

        second.Value = 200;
        Assert.AreEqual(200, picked.Value);
        Assert.AreEqual(afterSwitch + 1, evaluations);

        useFirst.Value = true;
        Assert.AreEqual(2, picked.Value);
        var afterReturn = evaluations;
        second.Value = 300;
        Assert.AreEqual(afterReturn, evaluations);
    }

    [TestMethod]
    public void ADependencyCycleThrowsAndDoesNotPoisonTheValue()
    {
        Computed<int>? self = null;
        self = new Computed<int>(() => self!.Value + 1);
        var ex = Assert.ThrowsExactly<InvalidOperationException>(() => _ = self.Value);
        Assert.AreEqual("Computed dependency cycle detected.", ex.Message);

        Computed<int>? b = null;
        var a = new Computed<int>(() => b!.Value);
        b = new Computed<int>(() => a.Value);
        var mutual = Assert.ThrowsExactly<InvalidOperationException>(() => _ = a.Value);
        Assert.AreEqual("Computed dependency cycle detected.", mutual.Message);
    }

    [TestMethod]
    public async Task EqualRecomputedValuesDoNotNotifyAndChangedOnesDo()
    {
        await using var dispatcher = new Dispatcher();
        var source = new State<int>(1);
        using var parity = new Computed<int>(() => source.Value % 2);
        var applied = new List<string>();
        IDisposable? binding = null;

        await dispatcher.PostAsync(() => binding = Binding.Create(parity, value => value == 0 ? "even" : "odd", applied.Add));
        await dispatcher.PostAsync(() => source.Value = 3);
        await dispatcher.PostAsync(() => source.Value = 4);
        await dispatcher.PostAsync(() => source.Value = 6);
        await dispatcher.PostAsync(() => source.Value = 7);

        CollectionAssert.AreEqual(new[] { "odd", "even", "odd" }, applied);
        binding!.Dispose();
        await dispatcher.PostAsync(() => source.Value = 8);
        Assert.HasCount(3, applied);
    }

    [TestMethod]
    public void DisposeUnsubscribesFromEveryDependencyAndIsIdempotent()
    {
        var source = new State<int>(1);
        var evaluations = 0;
        var computed = new Computed<int>(() => { evaluations++; return source.Value; });
        _ = computed.Value;

        computed.Dispose();
        computed.Dispose();
        source.Value = 2;

        Assert.AreEqual(1, evaluations);
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = computed.Value);
    }

    [TestMethod]
    public async Task ABoundComputedAndItsDependenciesBelongToTheBindingDispatcher()
    {
        await using var dispatcher = new Dispatcher();
        var source = new State<int>(1);
        using var computed = new Computed<int>(() => source.Value + 1);
        await dispatcher.PostAsync(() => Binding.Create(computed, value => value, _ => { }));

        Assert.ThrowsExactly<InvalidOperationException>(() => _ = computed.Value);
        Assert.ThrowsExactly<InvalidOperationException>(() => source.Value = 5);
        await dispatcher.PostAsync(() => source.Value = 5);
        var read = 0;
        await dispatcher.PostAsync(() => read = computed.Value);
        Assert.AreEqual(6, read);
    }

    [TestMethod]
    public void AFailingEvaluationRetriesOnTheNextReadAndTheNextDependencyChange()
    {
        var source = new State<int>(0);
        using var inverse = new Computed<int>(() => 10 / source.Value);
        Assert.ThrowsExactly<DivideByZeroException>(() => _ = inverse.Value);

        source.Value = 2;
        Assert.AreEqual(5, inverse.Value);
        source.Value = 5;
        Assert.AreEqual(2, inverse.Value);
    }
}
