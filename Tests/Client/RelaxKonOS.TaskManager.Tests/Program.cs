using RelaxKonOS.Client.Apps.TaskManager;
using RelaxKonOS.Protocol.SystemMonitor;

var success = new KillProcessResultDto(true, false, string.Empty, null);
var denied = new KillProcessResultDto(false, true, "process.permission_denied", null);
var attempts = new List<bool>();
var grants = 0;
var current = true;
Task<KillProcessResultDto> Terminate(bool elevated)
{
    attempts.Add(elevated);
    return Task.FromResult(elevated ? success : denied);
}
Task<KillProcessResultDto> Elevate(Func<Task<KillProcessResultDto>> operation)
{
    grants++;
    return operation();
}
void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
void Reset() { attempts.Clear(); grants = 0; current = true; }

var result = await ProcessTerminationFlow.ExecuteAsync(false, Terminate, Elevate, () => current);
Check(result.Success && attempts.SequenceEqual(new[] { false, true }) && grants == 1,
    "Ordinary permission denial must escalate exactly once.");
Reset();
result = await ProcessTerminationFlow.ExecuteAsync(true, Terminate, Elevate, () => current);
Check(result.Success && attempts.SequenceEqual(new[] { true }) && grants == 1,
    "Administrator termination must pass through the grant broker.");

foreach (var receipt in new[] { success, new KillProcessResultDto(false, false, "process.instance_changed", null),
    new KillProcessResultDto(false, false, "process.termination_unverified", null) })
{
    Reset();
    result = await ProcessTerminationFlow.ExecuteAsync(false, elevated =>
    {
        attempts.Add(elevated);
        return Task.FromResult(receipt);
    }, Elevate, () => current);
    Check(result == receipt && attempts.SequenceEqual(new[] { false }) && grants == 0,
        "Success or a non-permission failure must not escalate.");
}

Reset();
try
{
    await ProcessTerminationFlow.ExecuteAsync(false, elevated =>
    {
        attempts.Add(elevated);
        throw new HttpRequestException("Unknown termination outcome");
    }, Elevate, () => current);
    throw new InvalidOperationException("Expected transport failure.");
}
catch (HttpRequestException) { }
Check(attempts.SequenceEqual(new[] { false }) && grants == 0, "Transport failures must never replay termination.");

Reset();
try
{
    await ProcessTerminationFlow.ExecuteAsync(false, elevated =>
    {
        attempts.Add(elevated);
        if (elevated) throw new HttpRequestException("Unknown elevated termination outcome");
        return Task.FromResult(denied);
    }, Elevate, () => current);
    throw new InvalidOperationException("Expected elevated transport failure.");
}
catch (HttpRequestException) { }
Check(attempts.SequenceEqual(new[] { false, true }) && grants == 1,
    "An unknown elevated result must not cause a second elevated termination.");

Reset();
try
{
    await ProcessTerminationFlow.ExecuteAsync(false, Terminate, operation =>
    {
        current = false; // The user changed session while the elevation dialog was open.
        return operation();
    }, () => current);
    throw new InvalidOperationException("Expected stale session cancellation.");
}
catch (OperationCanceledException) { }
Check(attempts.SequenceEqual(new[] { false }), "A session change must prevent the elevated attempt.");

Reset();
try
{
    await ProcessTerminationFlow.ExecuteAsync(false, Terminate, _ => throw new OperationCanceledException(), () => current);
    throw new InvalidOperationException("Expected elevation cancellation.");
}
catch (OperationCanceledException) { }
Check(attempts.SequenceEqual(new[] { false }), "Cancelled elevation must not terminate again.");

Reset();
result = await ProcessTerminationFlow.ExecuteAsync(false, elevated =>
{
    attempts.Add(elevated);
    return Task.FromResult(denied);
}, Elevate, () => current);
Check(result == denied && attempts.SequenceEqual(new[] { false, true }) && grants == 1,
    "Elevated permission failure must not loop.");

Reset();
result = await ProcessTerminationFlow.ExecuteAsync(false, elevated =>
{
    attempts.Add(elevated);
    return Task.FromResult(new KillProcessResultDto(false, true, "process.instance_changed", null));
}, Elevate, () => current);
Check(grants == 0 && attempts.SequenceEqual([false]), "Contradictory receipt elevated a changed instance.");
Reset();
try
{
    await ProcessTerminationFlow.ExecuteAsync(false, elevated =>
    {
        current = false;
        return Terminate(elevated);
    }, Elevate, () => current);
    throw new Exception("Expired receipt was accepted.");
}
catch (OperationCanceledException) { }
Check(grants == 0 && attempts.SequenceEqual([false]), "Changed connection opened a grant dialog.");
Reset();
try
{
    await ProcessTerminationFlow.ExecuteAsync(true, Terminate, async operation =>
    {
        await operation();
        return await operation();
    }, () => current);
    throw new Exception("Grant broker replay succeeded.");
}
catch (InvalidOperationException) { }
Check(attempts.SequenceEqual([true]), "Grant broker must not replay a submitted termination.");
Reset();
var expired = new UnauthorizedAccessException();
result = await ProcessTerminationFlow.ExecuteAsync(true, elevated =>
{
    attempts.Add(elevated);
    if (attempts.Count == 1) throw expired;
    return Task.FromResult(success);
}, async operation =>
{
    try { return await operation(); }
    catch (UnauthorizedAccessException) { return await operation(); }
}, () => current, error => error == expired);
Check(result.Success && attempts.SequenceEqual([true, true]), "Explicit grant expiration prevented renewal.");
Console.WriteLine("Task manager termination checks passed.");
