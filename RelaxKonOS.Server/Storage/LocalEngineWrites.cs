namespace RelaxKonOS.Server.Storage;

// Core owns this admission across collectible execution generations. The Git
// builder may use a private socket alias, so path strings cannot prove two
// engines are distinct. Existing Docker project and resource locks still
// decide which Docker changes can run together. Never wait on another module.
internal static class LocalEngineWrites
{
    private static readonly Lock Gate = new();
    private static bool building;
    private static int changes;

    internal static IDisposable? TryBuild()
    {
        lock (Gate)
        {
            if (building || changes != 0) return null;
            building = true;
            return new Permit(true);
        }
    }

    internal static IDisposable? TryChange()
    {
        lock (Gate)
        {
            if (building) return null;
            ++changes;
            return new Permit(false);
        }
    }

    private sealed class Permit(bool build) : IDisposable
    {
        private bool released;

        public void Dispose()
        {
            lock (Gate)
            {
                if (released) return;
                released = true;
                if (build) building = false;
                else --changes;
            }
        }
    }
}
