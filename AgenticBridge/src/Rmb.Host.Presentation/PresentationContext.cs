namespace Rmb.Host.Presentation;

// Engine events can arrive on a worker thread. Commands and bindings are owned by the screen's context.
internal sealed class PresentationContext
{
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;

    internal void Run(Action update)
    {
        if (_context is null || _context == SynchronizationContext.Current)
        {
            update();
        }
        else
        {
            _context.Post(static action => ((Action)action!).Invoke(), update);
        }
    }
}
