using System;
using Godot;
using SpireTimeMachine.UI;

namespace SpireTimeMachine.Tests;

internal static partial class Program
{
    private static void TestUiResourceDelivery()
    {
        int calls = 0;
        UiAsyncAssetLoader.Deliver<Resource>(null, () => false, _ => calls++);
        Assert(calls == 0, "A stale resource request was delivered");
        UiAsyncAssetLoader.Deliver<Resource>(null, () => true, result =>
        {
            Assert(result == null, "Missing resources must be reported to a current subscriber");
            calls++;
        });
        var failure = new InvalidOperationException("subscriber failed");
        try
        {
            UiAsyncAssetLoader.Deliver<Resource>(null, () => true, _ => { calls++; throw failure; });
            throw new Exception("The callback exception disappeared");
        }
        catch (InvalidOperationException ex) when (ReferenceEquals(ex, failure)) { }
        Assert(calls == 2, "A failed resource subscriber was called twice");
    }
}
