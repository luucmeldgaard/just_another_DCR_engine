namespace DCR.Server
{
    /* DCR_Engine is not thread-safe, but events arrive over HTTP on several
     * threads at once. Instead of changing the engine, every call into it goes
     * through a gate that lets one caller in at a time.
     *
     *   LockGate         for running without a UI: a plain lock.
     *   DispatcherGate   in the WPF app: moves the call to the UI thread, where
     *                    the window already uses the graphs. It lives in the WPF project.
     */
    public interface IEngineGate
    {
        T Run<T>(Func<T> work);
    }

    public sealed class LockGate : IEngineGate
    {
        private readonly object gate = new();

        public T Run<T>(Func<T> work)
        {
            lock (gate)
            {
                return work();
            }
        }
    }
}
