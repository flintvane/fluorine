#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using Xunit;

namespace Fluorine
{
    /// <summary>
    /// PuddleScheduler nested <c>Execute</c> during <see cref="Reaction.Pause(Action)"/>.
    /// The inner and outer runs are the same reaction object. Reads made by the inner run
    /// stay dependencies of that reaction after the pause returns.
    /// </summary>
    public class PuddleSchedulerTests : AcceptanceTest
    {
        [Fact]
        public void NestedExecuteDuringPauseKeepsInnerReadsOnTheSameReaction()
        {
            using var log = new Log();
            using var host = new Host("puddle-nested-reads");
            var scheduler = host.Puddle;
            IRenderScheduler render = scheduler;

            var number = new Register<int>(0);
            var text = new Register<string>("before");
            var flag = new Register<bool>(false);
            var signal = new Register();
            var list = new ReactiveList<int>();
            var watched = new (string Name, Register Register, Action Write)[]
            {
                ("Register<int>", number, () => number.Value = 1),
                ("Register<string>", text, () => text.Value = "after"),
                ("Register<bool>", flag, () => flag.Value = true),
                ("Register", signal, () => signal.TriggerReactions()),
                ("ReactiveList<int>", list, () => list.Add(7)),
            };

            var runs = 0;
            var stage = 0;
            Reaction reaction = null;
            Reaction innerCurrent = null;
            var innerRecording = false;
            Reaction currentAfterNested = null;
            Reaction currentAfterPause = null;
            List<Register> depsAfterPause = null;

            void ReadAll()
            {
                var unusedNumber = number.Value;
                var unusedText = text.Value;
                var unusedFlag = flag.Value;
                signal.RecordRead();
                var unusedCount = list.Count;
            }

            reaction = new Reactor(scheduler).Add("nested-reads", () =>
            {
                Interlocked.Increment(ref runs);
                if (stage == 1)
                {
                    Reaction.Pause(() =>
                    {
                        stage = 2;
                        render.Execute(reaction);
                        currentAfterNested = Reaction.Current;
                        stage = 1;
                    });
                    currentAfterPause = Reaction.Current;
                    depsAfterPause = DependencySnapshot(reaction);
                }
                else if (stage == 2)
                {
                    innerCurrent = Reaction.Current;
                    innerRecording = Reaction.IsRecording;
                    ReadAll();
                }
                else if (stage == 3)
                {
                    ReadAll();
                }
            });

            Harness.Barrier(scheduler);
            AssertNoLog(log);
            Assert.Equal(1, Volatile.Read(ref runs));

            stage = 1;
            render.Execute(reaction);
            AssertNoLog(log);
            Assert.Equal(3, Volatile.Read(ref runs));
            Assert.Same(reaction, innerCurrent);
            Assert.True(innerRecording);
            Assert.Same(reaction, currentAfterNested);
            Assert.Same(reaction, currentAfterPause);

            AssertDependencies("after Pause returned", depsAfterPause, watched);
            AssertDependencies("after the outer run finished", DependencySnapshot(reaction), watched);

            stage = 3;
            foreach (var item in watched)
            {
                var before = Volatile.Read(ref runs);
                item.Write();
                Harness.Barrier(scheduler);
                var after = Volatile.Read(ref runs);
                Assert.True(after == before + 1,
                    item.Name + " did not retrigger the reaction (" + before + " -> " + after + ")");
            }

            AssertNoLog(log);
        }

        static void AssertDependencies(
            string when,
            List<Register> deps,
            (string Name, Register Register, Action Write)[] watched)
        {
            Assert.NotNull(deps);
            var missing = new List<string>();
            foreach (var item in watched)
            {
                if (!deps.Contains(item.Register))
                    missing.Add(item.Name);
            }

            Assert.True(missing.Count == 0,
                "Nested reads missing from the reaction " + when + ": " + string.Join(", ", missing));
        }

        static List<Register> DependencySnapshot(Reaction reaction)
        {
            var field = typeof(Reaction).GetField("_deps", BindingFlags.Instance | BindingFlags.NonPublic);
            var deps = (Dictionary<Register, int>)field.GetValue(reaction);
            return new List<Register>(deps.Keys);
        }

        static void AssertNoLog(Log log)
        {
            var snapshot = log.Snapshot();
            Assert.True(snapshot.Length == 0, snapshot.Length == 0 ? "" : snapshot[0].ToString());
        }

        /// <summary>
        /// Owns one puddle scheduler. Shutdown runs on another thread: from the creating thread,
        /// <see cref="PooledScheduler.Shutdown"/> returns without finishing while that thread is current.
        /// </summary>
        sealed class Host : IDisposable
        {
            public PuddleScheduler Puddle { get; }

            public Host(string name)
            {
                Puddle = PuddleScheduler.CreateNew(name);
            }

            public void Dispose()
            {
                var scheduler = Puddle;
                if (scheduler == null)
                    return;

                using var done = new ManualResetEvent(false);
                Exception error = null;
                var thread = new Thread(() =>
                {
                    try
                    {
                        if (!scheduler.IsFinished)
                        {
                            scheduler.Shutdown();
                            scheduler.WaitUntilFinished();
                        }
                    }
                    catch (Exception ex)
                    {
                        error = ex;
                    }
                    finally
                    {
                        done.Set();
                    }
                })
                {
                    IsBackground = true
                };
                thread.Start();
                Harness.Wait(done, "puddle shutdown");
                if (Fluorine.Scheduler.Current == scheduler)
                    Fluorine.Scheduler.SwapCurrent(null);
                if (error != null)
                    ExceptionDispatchInfo.Capture(error).Throw();
            }
        }
    }
}
#endif
