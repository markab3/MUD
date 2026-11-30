using System.Net.Sockets;
using Grpc.Core;
using Grpc.Net.Client;
using MUD.Contracts;

namespace MUD.Web.Services;

// The web's whole view of core is the Admin service on frontends.sock (D22, D31), seen through one interface per area (specs/ADMIN_API.md,
// specs/WEB_BLAZOR.md 4.1b). Every gRPC-backed client derives from GrpcCoreClient, which owns the call and the error mapping.
// Core refused the session token (SessionEnded: unknown, revoked, or its player is retired) or the caller's current role is too low.
public class CoreRefusedException : Exception
{
    public CoreRefusedException(bool sessionEnded) : base("Core refused the request.") { SessionEnded = sessionEnded; }

    public bool SessionEnded { get; }
}

// Core did not answer (not running, restarting, game thread busy). The message is fixed and carries no request values.
public class CoreUnavailableException : Exception
{
    public CoreUnavailableException() : base("Core is not reachable.") { }
}

// Where frontends.sock is. Same rule as core's RunDirectory.ResolvePath (CORE_API 7.3): MUD_RUN_DIRECTORY, else
// $XDG_RUNTIME_DIR/mud, else ~/.local/share/mud/run. The web does not reference MUD.Core, so the rule is repeated here.
public static class CoreSocket
{
    public const string RunDirectoryVariable = "MUD_RUN_DIRECTORY";
    public const string FrontEndsSocketName = "frontends.sock";

    public static string ResolvePath()
    {
        var overridePath = Environment.GetEnvironmentVariable(RunDirectoryVariable);
        var directory = !string.IsNullOrWhiteSpace(overridePath)
            ? overridePath
            : !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"))
                ? Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")!, "mud")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "mud", "run");
        return Path.Combine(Path.GetFullPath(directory), FrontEndsSocketName);
    }

    public static GrpcChannel OpenChannel(string socketPath)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, cancellation) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellation);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        return GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions { HttpHandler = handler, DisposeHttpClient = true });
    }
}

// One gRPC-backed client per area. The call deadline and the mapping of a failed call to CoreRefusedException / CoreUnavailableException are the same for all.
public abstract class GrpcCoreClient
{
    protected static readonly TimeSpan CallDeadline = TimeSpan.FromSeconds(10);

    protected readonly Admin.AdminClient _client;

    protected GrpcCoreClient(Admin.AdminClient client) { _client = client; }

    protected static DateTime Deadline() => DateTime.UtcNow + CallDeadline;

    // Unauthenticated and PermissionDenied are core's answers about the caller; any other failure means core could not answer.
    protected static async Task<T> Call<T>(Func<Grpc.Core.AsyncUnaryCall<T>> call)
    {
        try
        {
            return await call();
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.Unauthenticated)
        {
            throw new CoreRefusedException(sessionEnded: true);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.PermissionDenied)
        {
            throw new CoreRefusedException(sessionEnded: false);
        }
        catch (RpcException)
        {
            throw new CoreUnavailableException();
        }
    }
}
