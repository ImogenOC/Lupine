using System;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Robust.UnitTesting.Pool;

namespace Robust.UnitTesting.Shared.Testing;

/// <summary>
/// Lupine: a test disposes its pair after returning it, and by then a test running in parallel may have borrowed it.
/// </summary>
[TestFixture]
[TestOf(typeof(TestPair<,>))]
internal sealed class TestPairReturnTest
{
    [Test]
    public async Task DisposingAReturnedPairLeavesItsNextBorrowerAlone()
    {
        var pool = new EngineDummyTestPool();
        pool.Startup();
        try
        {
            var pair = await pool.GetPair();
            await pair.CleanReturnAsync();

            var borrowed = await AsAnotherTest(() => pool.GetPair());
            Assert.That(borrowed, Is.SameAs(pair), "Precondition: the pool gave out another pair.");

            await pair.DisposeAsync();
            Assert.That(pair.State, Is.EqualTo(PairState.InUse), "The first test's dispose took the pair from the second.");

            await AsAnotherTest(async () =>
            {
                await borrowed.RunTicksSync(1);
                await borrowed.CleanReturnAsync();
                return true;
            });
            Assert.That(pair.State, Is.EqualTo(PairState.Ready));
        }
        finally
        {
            pool.Shutdown();
        }
    }

    [Test]
    public async Task DisposingAPairThatWasNotReturnedKillsIt()
    {
        var pool = new EngineDummyTestPool();
        pool.Startup();
        try
        {
            // As another test, because a dirty dispose leaves a warning on whichever test it runs in.
            var state = await AsAnotherTest(async () =>
            {
                var pair = await pool.GetPair();
                await pair.DisposeAsync();
                return pair.State;
            });
            Assert.That(state, Is.EqualTo(PairState.Dead));
        }
        finally
        {
            pool.Shutdown();
        }
    }

    /// <summary>Runs something outside this test's context, where NUnit gives it the identity of another test.</summary>
    private static Task<T> AsAnotherTest<T>(Func<Task<T>> func)
    {
        using (ExecutionContext.SuppressFlow())
        {
            return Task.Run(func);
        }
    }
}
