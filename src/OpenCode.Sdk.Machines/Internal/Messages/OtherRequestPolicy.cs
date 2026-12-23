namespace OpenCode.Sdk.Machines.Internal.Messages;

/// <summary>Answers what this machine does not do: programs, direct links to other machines, and updates.</summary>
internal static class OtherRequestPolicy
{
    private const string NoPrograms = "This machine runs no programs; it only lends files.";

    /// <summary>Gives the refusal, or nothing for a message that expects no answer.</summary>
    public static Task<ArraySegment<byte>> RefuseAsync(MachineRequest request) => request switch
    {
        { Type: "start" or "attach" or "kill", ProcessId: { } id } => MachineReply.ProcessRefusedAsync(id, request.Type, NoPrograms),
        { Type: "stdin", ProcessId: { } id, Request: { } number } => MachineReply.RefusedAsync("stdin", number, id, NoPrograms),
        { Type: "update", Request: { } number } => MachineReply.RefusedAsync("update", number, processId: null, "This machine is part of an application and does not update itself."),
        { Request: { } number } when request.Type.StartsWith("peer-", StringComparison.Ordinal) =>
            MachineReply.RefusedAsync("peer", number, processId: null, "This machine makes no direct links to other machines."),
        _ => Task.FromResult(default(ArraySegment<byte>)),
    };
}
