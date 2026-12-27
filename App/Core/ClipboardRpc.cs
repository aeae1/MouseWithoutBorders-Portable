// Licensed under the MIT license.
using System.IO.Pipes;
using StreamJsonRpc;

namespace MouseWithoutBorders.Core;

// Only called after pipe ownership, session and executable checks. Use binary
// frames for the bundled helper so compressed data stays binary on this hop.
internal static class ClipboardRpc
{
    private static IJsonRpcMessageHandler Frames(PipeStream pipe) =>
        new LengthHeaderMessageHandler(pipe, pipe, new MessagePackFormatter());

    internal static IClipboardHelper Connect(NamedPipeClientStream client) =>
        JsonRpc.Attach<IClipboardHelper>(Frames(client));

    internal static JsonRpc Serve(NamedPipeServerStream server, object target)
    {
        var rpc = new JsonRpc(Frames(server));
        try
        {
            rpc.AddLocalRpcTarget(target);
            rpc.StartListening();
            return rpc;
        }
        catch
        {
            rpc.Dispose();
            throw;
        }
    }
}
