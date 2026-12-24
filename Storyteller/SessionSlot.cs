namespace CityStoryMod.Storyteller
{
    // Holds what the player's next chat prompt needs to continue the last one:
    // a Conversation for the API providers, a session id for the Claude CLI.
    // The key guarantees that a different city or provider setup never picks up
    // someone else's history.
    //
    // Take and Store run on the run's worker thread and Reset on the main
    // thread, hence the lock. The generation counter covers a reset landing
    // while a run is in flight: that run took the session (or started a new one)
    // under the old generation, so its Store is ignored and the cleared chat
    // stays cleared.
    public sealed class SessionSlot<T> where T : class
    {
        readonly object _lock = new object();
        T _session;
        string _key;
        int _generation;

        // Removes and returns the session if it matches `key`, otherwise null (a
        // mismatched one is discarded). The caller owns it for the duration of
        // the run and hands it back via Store; not handing it back forgets it.
        public T Take(string key, out int generation)
        {
            lock (_lock)
            {
                generation = _generation;
                T session = _key == key ? _session : null;
                _session = null;
                _key = null;
                return session;
            }
        }

        public void Store(string key, T session, int generation)
        {
            lock (_lock)
            {
                if (generation != _generation) return;
                _session = session;
                _key = key;
            }
        }

        // Returns whether there was a session to forget.
        public bool Reset()
        {
            lock (_lock)
            {
                _generation++;
                bool had = _session != null;
                _session = null;
                _key = null;
                return had;
            }
        }
    }
}
