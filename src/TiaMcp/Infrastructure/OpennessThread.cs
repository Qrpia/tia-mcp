using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace TiaMcp.Infrastructure
{
    /// <summary>
    /// One dedicated STA thread for every Openness call. MCP requests arrive on thread-pool threads;
    /// Openness objects are used from this single thread only, one request at a time.
    /// </summary>
    public sealed class OpennessThread : IDisposable
    {
        private readonly BlockingCollection<Action> _queue = new BlockingCollection<Action>();
        private readonly Thread _thread;

        public OpennessThread()
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "Openness" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        public Task<T> Run<T>(Func<T> work)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                _queue.Add(() =>
                {
                    try { tcs.SetResult(work()); }
                    catch (Exception ex) { tcs.SetException(ex); }
                });
            }
            catch (InvalidOperationException)
            {
                tcs.SetException(new ObjectDisposedException("OpennessThread", "The server is shutting down."));
            }
            return tcs.Task;
        }

        private void Loop()
        {
            foreach (var action in _queue.GetConsumingEnumerable())
            {
                try { action(); }
                catch (Exception ex) { Log.Error("Unhandled exception on the Openness thread", ex); }
            }
        }

        public void Dispose()
        {
            _queue.CompleteAdding();
            _thread.Join(TimeSpan.FromSeconds(30));
        }
    }
}
