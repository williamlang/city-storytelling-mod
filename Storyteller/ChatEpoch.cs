using System.Threading;

namespace CityStoryMod.Storyteller
{
    // Tells whether a run still belongs to the chat on screen. Clearing the
    // chat only asks the run in flight to cancel, so its replies, usage and
    // outcome keep arriving afterwards (possibly with another city loaded) and
    // have to be recognised and dropped.
    //
    // Each clear starts a new epoch, and a run keeps the one it started in.
    // Worker-thread events stamp their output with RunStamp so that whatever
    // was queued around a clear can still be told apart when it is drained.
    public sealed class ChatEpoch
    {
        int _chat;
        int _run;

        public void Cleared() => Interlocked.Increment(ref _chat);
        public void RunStarted() => Volatile.Write(ref _run, Volatile.Read(ref _chat));

        // Epoch of the latest run.
        public int RunStamp => Volatile.Read(ref _run);

        public bool IsCurrent(int stamp) => stamp == Volatile.Read(ref _chat);

        // False once the chat has been cleared, until the next run starts.
        public bool RunIsCurrent => IsCurrent(RunStamp);
    }
}
