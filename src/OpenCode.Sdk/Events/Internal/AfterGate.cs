namespace OpenCode.Sdk.Internal;

/// <summary>Runs every deferred callback outside the gate, even when selection or another callback fails.</summary>
/// <remarks>Every event passes the gate twice and nearly never defers or fails, so each list is made only when it is needed.</remarks>
internal sealed class AfterGate
{
    private List<Action>? _items;
    private List<Exception>? _failures;

    public void Add(Action item) => (_items ??= []).Add(item);

    public void RecordFailure(Exception exception) => (_failures ??= []).Add(exception);

    public void Run(Action gateSection)
    {
        try
        {
            gateSection();
        }
        catch (Exception exception)
        {
            RecordFailure(exception);
        }
        finally
        {
            Run();
        }
    }

    public void Run()
    {
        if (_items is not null)
        {
            foreach (var item in _items)
            {
                try
                {
                    item();
                }
                catch (Exception exception)
                {
                    RecordFailure(exception);
                }
            }
        }

        if (_failures is not null)
        {
            throw new AggregateException(_failures);
        }
    }
}
