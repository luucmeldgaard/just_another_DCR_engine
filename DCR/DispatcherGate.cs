using DCR.Server;
using System.Windows.Threading;

namespace DCR
{
    /* The window uses the graphs on the UI thread. An event from outside arrives
     * on another thread, and the engine cannot be used from two threads at once.
     *
     * This gate moves every call from outside over to the UI thread and waits for
     * the answer. So the graphs are only ever touched by one thread, and the view
     * models can keep using them directly, without locks.
     */
    public sealed class DispatcherGate : IEngineGate
    {
        private readonly Dispatcher dispatcher;

        public DispatcherGate(Dispatcher dispatcher)
        {
            this.dispatcher = dispatcher;
        }

        public T Run<T>(Func<T> work)
        {
            return dispatcher.CheckAccess() ? work() : dispatcher.Invoke(work);
        }
    }
}
