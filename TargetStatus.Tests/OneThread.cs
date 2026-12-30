using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace Nina.Plugin.TargetStatus.Tests {

    /// <summary>Runs a test with everything after an await on one thread, as on NINA's UI thread, which the view models are made for.</summary>
    internal static class OneThread {
        private sealed class Queue : SynchronizationContext {
            public readonly BlockingCollection<(SendOrPostCallback Work, object State)> Work = new();
            public override void Post(SendOrPostCallback d, object state) { try { Work.Add((d, state)); } catch (InvalidOperationException) { } } // after the end
        }

        public static Task Run(Func<Task> test) => Task.Run(() => {
            var before = SynchronizationContext.Current;
            var queue = new Queue();
            SynchronizationContext.SetSynchronizationContext(queue);
            try {
                var running = test();
                running.ContinueWith(_ => queue.Work.CompleteAdding(), TaskScheduler.Default);
                foreach (var (work, state) in queue.Work.GetConsumingEnumerable()) { work(state); }
                running.GetAwaiter().GetResult();
            } finally { SynchronizationContext.SetSynchronizationContext(before); }
        });
    }
}
