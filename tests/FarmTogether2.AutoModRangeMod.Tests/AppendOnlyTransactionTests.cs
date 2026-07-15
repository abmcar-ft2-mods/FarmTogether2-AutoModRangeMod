using System;
using System.Collections.Generic;
using Xunit;

namespace FarmTogether2.AutoModRangeMod;

public sealed class AppendOnlyTransactionTests
{
    [Fact]
    public void FailureRollsBackEveryAppendedItemAndKeepsOriginalException()
    {
        var tiles = new List<string> { "vanilla-a", "vanilla-b" };
        int originalCount = tiles.Count;
        tiles.Add("added-a");
        tiles.Add("added-b");
        var failure = new InvalidOperationException("candidate failed");

        Exception result = AppendOnlyTransaction.RollbackOrCombine(
            failure,
            originalCount,
            () => tiles.Count,
            index => tiles.RemoveAt(index));

        Assert.Same(failure, result);
        Assert.Equal(new[] { "vanilla-a", "vanilla-b" }, tiles);
    }

    [Fact]
    public void RollbackFailurePreservesBothErrors()
    {
        var failure = new InvalidOperationException("candidate failed");

        Exception result = AppendOnlyTransaction.RollbackOrCombine(
            failure,
            originalCount: 1,
            getCount: () => 2,
            removeAt: _ => throw new NotSupportedException("cannot remove"));

        var aggregate = Assert.IsType<AggregateException>(result);
        Assert.Collection(
            aggregate.InnerExceptions,
            error => Assert.Same(failure, error),
            error => Assert.IsType<NotSupportedException>(error));
    }
}
